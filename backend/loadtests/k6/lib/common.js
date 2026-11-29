// Общие утилиты и SLO-пороги для нагрузочных тестов ProductsFlow (k6).
// SLO из docs/highload_architecture.md §10: API каталога P99 < 100ms, checkout > 99.5% успеха, поиск < 200ms.
import http from 'k6/http';
import { check } from 'k6';

export const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
export const BEARER_TOKEN = __ENV.BEARER_TOKEN || '';

// Профили нагрузки: smoke (быстрая проверка в CI), load (штатная), stress (пиковая).
const PROFILES = {
  smoke: { vus: 5, duration: '30s' },
  load: { vus: 50, duration: '3m' },
  stress: { vus: 200, duration: '5m' },
};

export function profile() {
  const name = __ENV.LOAD_PROFILE || 'smoke';
  return PROFILES[name] || PROFILES.smoke;
}

// Пороги: при нарушении k6 завершается с кодом 99 и стадия Jenkins падает.
export function thresholds(p99Ms, maxErrorRate) {
  return {
    http_req_failed: [`rate<${maxErrorRate}`],
    http_req_duration: [`p(99)<${p99Ms}`],
    checks: ['rate>0.99'],
  };
}

export function authHeaders() {
  const headers = { Accept: 'application/json' };
  if (BEARER_TOKEN) {
    headers.Authorization = `Bearer ${BEARER_TOKEN}`;
  }
  return headers;
}

export function getJson(path, params = {}) {
  const response = http.get(`${BASE_URL}${path}`, {
    headers: { ...authHeaders(), 'Accept-Encoding': 'br, gzip' },
    ...params,
  });
  return response;
}

export function expectOk(response, name) {
  return check(response, {
    [`${name}: status 200`]: (r) => r.status === 200,
  });
}
