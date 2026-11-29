// Нагрузочный сценарий Inventory: чтение остатков и резервов из MongoDB Read-Model.
// SLO: P99 < 100ms, доля ошибок < 0.5%. PRODUCT_ID и ORDER_ID задаются переменными окружения.
import { sleep } from 'k6';
import { getJson, profile, thresholds } from '../lib/common.js';
import { check } from 'k6';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: thresholds(100, 0.005),
};

const PRODUCT_ID = __ENV.PRODUCT_ID || '00000000-0000-0000-0000-000000000001';
const ORDER_ID = __ENV.ORDER_ID || '00000000-0000-0000-0000-000000000002';

export default function () {
  const stock = getJson(`/api/v1/inventory/${PRODUCT_ID}`);
  // 404 допустим для несуществующего тестового товара: проверяем отсутствие 5xx и 429.
  check(stock, { 'inventory stock: no server error': (r) => r.status < 500 && r.status !== 429 });

  const reservation = getJson(`/api/v1/inventory/reservations/${ORDER_ID}`);
  check(reservation, { 'inventory reservation: no server error': (r) => r.status < 500 && r.status !== 429 });

  sleep(0.1);
}
