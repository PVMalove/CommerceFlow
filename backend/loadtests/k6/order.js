// Нагрузочный сценарий Order: чтение корзины и идемпотентный checkout (3-фазный, без сетевых вызовов в транзакции БД).
// SLO: checkout успешных > 99.5%, P99 < 500ms. Требует BEARER_TOKEN покупателя и PAYMENT_METHOD_TOKEN.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE_URL, authHeaders, getJson, expectOk, profile } from '../lib/common.js';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: {
    http_req_failed: ['rate<0.005'],
    'http_req_duration{scenario:cart}': ['p(99)<100'],
    'http_req_duration{scenario:checkout}': ['p(99)<500'],
    checks: ['rate>0.995'],
  },
};

const PAYMENT_TOKEN = __ENV.PAYMENT_METHOD_TOKEN || 'tok_load_test';

export default function () {
  const cart = getJson('/api/v1/cart', { tags: { scenario: 'cart' } });
  expectOk(cart, 'order cart');

  // Уникальный Idempotency-Key на итерацию; повтор того же ключа обязан вернуть тот же заказ.
  const key = `k6-${__VU}-${__ITER}-${Date.now()}`;
  const headers = { ...authHeaders(), 'Content-Type': 'application/json', 'Idempotency-Key': key };
  const body = JSON.stringify({ payment_method_token: PAYMENT_TOKEN });

  const first = http.post(`${BASE_URL}/api/v1/orders/checkout`, body, { headers, tags: { scenario: 'checkout' } });
  check(first, {
    'checkout: accepted or empty cart': (r) => r.status === 200 || r.status === 201 || r.status === 409 || r.status === 422,
  });

  if (first.status === 200 || first.status === 201) {
    const replay = http.post(`${BASE_URL}/api/v1/orders/checkout`, body, { headers, tags: { scenario: 'checkout' } });
    check(replay, { 'checkout: idempotent replay': (r) => r.status === first.status });
  }

  sleep(0.5);
}
