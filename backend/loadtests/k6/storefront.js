// Нагрузочный сценарий Storefront API (bff-spec.md §5 и §11):
// 45% каталог, 20% поиск, 15% корзина (чтение/изменения), 10% профиль, 5% заказы, 5% checkout.
// Пороги SLO:
// - catalog/cart/order-read: p95 < 100ms, p99 < 200ms
// - search/profile: p95 < 150ms, p99 < 300ms
// - cart-mutation/quote: p95 < 200ms, p99 < 400ms
// - checkout: p95 < 350ms, p99 < 700ms
import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE_URL, authHeaders, profile } from '../lib/common.js';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: {
    http_req_failed: ['rate<0.005'],
    'http_req_duration{route:catalog}': ['p(95)<100', 'p(99)<200'],
    'http_req_duration{route:search}': ['p(95)<150', 'p(99)<300'],
    'http_req_duration{route:profile}': ['p(95)<150', 'p(99)<300'],
    'http_req_duration{route:cart_read}': ['p(95)<100', 'p(99)<200'],
    'http_req_duration{route:cart_write}': ['p(95)<200', 'p(99)<400'],
    'http_req_duration{route:checkout}': ['p(95)<350', 'p(99)<700'],
    checks: ['rate>0.995'],
  },
};

const CHANNEL_PREFIX = __ENV.BFF_CHANNEL_PREFIX || '/api/ios/v1';
const SEARCH_QUERY = __ENV.SEARCH_QUERY || 'кофе';
const PAYMENT_TOKEN = __ENV.PAYMENT_METHOD_TOKEN || 'tok_bff_load_test';
const PRODUCT_ID = __ENV.PRODUCT_ID || '';

export default function () {
  const roll = Math.random();

  if (roll < 0.45) {
    const res = http.get(`${BASE_URL}${CHANNEL_PREFIX}/catalog/products?limit=20`, {
      tags: { route: 'catalog' },
    });
    check(res, {
      'bff catalog 200': (r) => r.status === 200,
      'bff request-id present': (r) => Boolean(r.headers['X-Request-Id']),
    });
  } else if (roll < 0.65) {
    const res = http.get(`${BASE_URL}${CHANNEL_PREFIX}/catalog/search?q=${encodeURIComponent(SEARCH_QUERY)}&limit=20`, {
      tags: { route: 'search' },
    });
    check(res, { 'bff search 200': (r) => r.status === 200 });
  } else if (roll < 0.75) {
    const res = http.get(`${BASE_URL}${CHANNEL_PREFIX}/me`, {
      headers: authHeaders(),
      tags: { route: 'profile' },
    });
    check(res, { 'bff profile 200 or 401': (r) => r.status === 200 || r.status === 401 });
  } else if (roll < 0.90) {
    const cart = http.get(`${BASE_URL}${CHANNEL_PREFIX}/cart`, {
      headers: authHeaders(),
      tags: { route: 'cart_read' },
    });
    check(cart, { 'bff cart 200 or 401': (r) => r.status === 200 || r.status === 401 });

    if (PRODUCT_ID && cart.status === 200) {
      const add = http.post(
        `${BASE_URL}${CHANNEL_PREFIX}/cart/lines`,
        JSON.stringify({ product_id: PRODUCT_ID, quantity: 1 }),
        {
          headers: { ...authHeaders(), 'Content-Type': 'application/json' },
          tags: { route: 'cart_write' },
        },
      );
      check(add, { 'bff cart write ok/conflict': (r) => r.status === 200 || r.status === 409 });
    }
  } else if (roll < 0.95) {
    const key = '00000000-0000-4000-8000-000000000001';
    const res = http.get(`${BASE_URL}${CHANNEL_PREFIX}/orders/checkout-result`, {
      headers: { ...authHeaders(), 'Idempotency-Key': key },
      tags: { route: 'cart_read' },
    });
    check(res, { 'bff checkout-result 200/404/401': (r) => r.status === 200 || r.status === 404 || r.status === 401 });
  } else {
    const cart = http.get(`${BASE_URL}${CHANNEL_PREFIX}/cart`, {
      headers: authHeaders(),
      tags: { route: 'cart_read' },
    });
    if (cart.status === 200) {
      const body = cart.json();
      const cartVersion = body && body.data ? body.data.cart_version : null;
      if (cartVersion) {
        const quote = http.get(
          `${BASE_URL}${CHANNEL_PREFIX}/orders/checkout-quote?cart_version=${encodeURIComponent(cartVersion)}`,
          { headers: authHeaders(), tags: { route: 'cart_write' } },
        );
        if (quote.status === 200) {
          const quoteData = quote.json().data;
          const idempotencyKey = crypto.randomUUID();
          const checkout = http.post(
            `${BASE_URL}${CHANNEL_PREFIX}/orders/checkout`,
            JSON.stringify({
              cart_version: quoteData.cart_version,
              expected_total: quoteData.total,
              payment_method_token: PAYMENT_TOKEN,
            }),
            {
              headers: {
                ...authHeaders(),
                'Content-Type': 'application/json',
                'Idempotency-Key': idempotencyKey,
              },
              tags: { route: 'checkout' },
            },
          );
          check(checkout, {
            'bff checkout 201 or conflict': (r) => r.status === 201 || r.status === 409,
          });
        }
      }
    }
  }

  sleep(0.2);
}
