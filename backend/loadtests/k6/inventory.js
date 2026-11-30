// Нагрузочный сценарий Inventory (docs/architecture/inventory-highload-spec.md §5):
// - Чтение подготовленных остатков из MongoDB Read-Model с проверкой тела и инварианта 0 <= reserved <= quantity.
// - Поддержка горячего SKU (HOT_SKU_SHARE = 0.0 / 0.2 / 0.5) для стресс-профилей.
// - Отдельная контрольная когорта 404 (MISSING_PRODUCT_ID), вынесенная из валидных 200-запросов.
// - Опциональное чтение резерва заказа (ORDER_ID + BEARER_TOKEN).
// SLO (§5): прямые чтения P99 < 100ms, технические ошибки < 0.5%.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { getJson, profile } from './lib/common.js';

const p = profile();

const PRODUCT_IDS = (__ENV.PRODUCT_IDS || __ENV.PRODUCT_ID || '11111111-1111-1111-1111-111111111101')
  .split(',')
  .map((s) => s.trim())
  .filter((s) => s.length > 0);
const HOT_SKU_SHARE = Math.min(1, Math.max(0, Number(__ENV.HOT_SKU_SHARE || '0.2')));
const MISSING_PRODUCT_ID = __ENV.MISSING_PRODUCT_ID || '00000000-0000-0000-0000-000000000404';
const MISSING_SAMPLE_RATE = Math.min(1, Math.max(0, Number(__ENV.MISSING_SAMPLE_RATE || '0.05')));
const ORDER_ID = __ENV.ORDER_ID || '';
const BEARER_TOKEN = __ENV.BEARER_TOKEN || '';

const missingCallback = http.expectedStatuses(404);

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: {
    checks: ['rate>0.995'],
    'http_req_failed{cohort:valid}': ['rate<0.005'],
    'http_req_duration{cohort:valid}': ['p(99)<100'],
    'http_req_duration{scenario:stock_read}': ['p(99)<100'],
    'http_req_duration{scenario:missing_control}': ['p(99)<100'],
  },
};

function pickProductId() {
  if (PRODUCT_IDS.length === 1 || Math.random() < HOT_SKU_SHARE) {
    return PRODUCT_IDS[0];
  }
  const idx = 1 + Math.floor(Math.random() * (PRODUCT_IDS.length - 1));
  return PRODUCT_IDS[idx];
}

export default function () {
  const productId = pickProductId();
  const stockRes = getJson(`/api/v1/inventory/${productId}`, {
    tags: { cohort: 'valid', scenario: 'stock_read' },
  });

  check(stockRes, {
    'inventory stock: status 200': (r) => r.status === 200,
    'inventory stock: valid body and invariant 0 <= reserved <= quantity': (r) => {
      if (r.status !== 200) return false;
      try {
        const body = r.json();
        const data = body && body.data ? body.data : body;
        return (
          data &&
          typeof data.quantity === 'number' &&
          typeof data.reserved === 'number' &&
          typeof data.available === 'number' &&
          data.quantity >= 0 &&
          data.reserved >= 0 &&
          data.reserved <= data.quantity &&
          data.available === data.quantity - data.reserved
        );
      } catch {
        return false;
      }
    },
    'inventory stock: projection version header present': (r) =>
      r.status === 200 && Boolean(r.headers['X-Inventory-Projection-Version']),
  });

  // Контрольная когорта отсутствующего SKU (404 ожидается и не портит valid-метрику).
  if (Math.random() < MISSING_SAMPLE_RATE) {
    const missingRes = getJson(`/api/v1/inventory/${MISSING_PRODUCT_ID}`, {
      tags: { cohort: 'control_missing', scenario: 'missing_control' },
      responseCallback: missingCallback,
    });
    check(missingRes, {
      'inventory missing control: status 404': (r) => r.status === 404,
    });
  }

  // Опциональное чтение резерва по order_id при переданном BEARER_TOKEN и ORDER_ID.
  if (ORDER_ID && BEARER_TOKEN) {
    const res = getJson(`/api/v1/inventory/reservations/${ORDER_ID}`, {
      tags: { cohort: 'valid', scenario: 'reservation_read' },
    });
    check(res, {
      'inventory reservation: status 200': (r) => r.status === 200,
      'inventory reservation: valid body': (r) => {
        if (r.status !== 200) return false;
        try {
          const body = r.json();
          const data = body && body.data ? body.data : body;
          return Boolean(data && data.order_id && data.status);
        } catch {
          return false;
        }
      },
    });
  }

  sleep(0.05);
}
