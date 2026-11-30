// Прямой нагрузочный сценарий Catalog (спецификация docs/architecture/catalog-highload-spec.md §6):
// - Публичная витрина PostgreSQL Read-Model (GET /api/v1/catalog/cards, P99 < 100ms) с заголовком X-Catalog-Tenant;
// - Публичная карточка товара (GET /api/v1/catalog/cards/{id}, P99 < 100ms), если указан PRODUCT_ID или возвращён из списка;
// - Полнотекстовый поиск OpenSearch + Redis (GET /api/v1/products/search, P99 < 200ms);
// - Доля технических ошибок < 0.5%.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE_URL, authHeaders, expectOk, profile, thresholds } from './lib/common.js';

const p = profile();
const TENANT_ID = __ENV.TENANT_ID || '11111111-1111-1111-1111-111111111111';
const STATIC_PRODUCT_ID = __ENV.PRODUCT_ID || '';

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: {
    ...thresholds(200, 0.005),
    'http_req_duration{scenario:list}': ['p(99)<100'],
    'http_req_duration{scenario:card}': ['p(99)<100'],
    'http_req_duration{scenario:search}': ['p(99)<200'],
  },
};

const SEARCH_TERMS = ['laptop', 'phone', 'monitor', 'keyboard', 'camera', 'кофе'];

function catalogHeaders() {
  return {
    ...authHeaders(),
    'Accept-Encoding': 'br, gzip',
    'X-Catalog-Tenant': TENANT_ID,
  };
}

export default function () {
  // 1. Публичная витрина из PostgreSQL Read-Model (Dapper + Redis cache) с обязательным tenant.
  const list = http.get(`${BASE_URL}/api/v1/catalog/cards?limit=20`, {
    headers: catalogHeaders(),
    tags: { scenario: 'list' },
  });
  expectOk(list, 'catalog read-model list');

  let productId = STATIC_PRODUCT_ID;
  if (!productId && list.status === 200) {
    try {
      const body = list.json();
      const first = body && Array.isArray(body.data) && body.data.length > 0 ? body.data[0] : null;
      if (first && first.product_id) {
        productId = first.product_id;
      }
    } catch (_) {
      // Игнорируем ошибку разбора в случае пустого ответа.
    }
  }

  // 2. Карточка товара из PostgreSQL Read-Model (если известен product_id).
  if (productId) {
    const card = http.get(`${BASE_URL}/api/v1/catalog/cards/${productId}`, {
      headers: catalogHeaders(),
      tags: { scenario: 'card' },
    });
    check(card, {
      'catalog read-model card: status 200 or 404': (r) => r.status === 200 || r.status === 404,
    });
  }

  // 3. Полнотекстовый поиск OpenSearch + межрепличный Redis-кэш 1-й страницы.
  const term = SEARCH_TERMS[Math.floor(Math.random() * SEARCH_TERMS.length)];
  const search = http.get(`${BASE_URL}/api/v1/products/search?q=${encodeURIComponent(term)}&limit=20`, {
    headers: catalogHeaders(),
    tags: { scenario: 'search' },
  });
  expectOk(search, 'catalog search');

  sleep(0.2);
}
