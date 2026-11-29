// Нагрузочный сценарий Catalog: чтение витрины (keyset-пагинация) и поиск (Redis Single-Flight кэш первой страницы).
// SLO: список P99 < 100ms, поиск P99 < 200ms, доля ошибок < 0.5%.
import { sleep } from 'k6';
import { getJson, expectOk, profile, thresholds } from '../lib/common.js';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: {
    ...thresholds(200, 0.005),
    'http_req_duration{scenario:list}': ['p(99)<100'],
    'http_req_duration{scenario:search}': ['p(99)<200'],
  },
};

const SEARCH_TERMS = ['laptop', 'phone', 'monitor', 'keyboard', 'camera'];

export default function () {
  const list = getJson('/api/v1/products?limit=20', { tags: { scenario: 'list' } });
  expectOk(list, 'catalog list');

  const term = SEARCH_TERMS[Math.floor(Math.random() * SEARCH_TERMS.length)];
  const search = getJson(`/api/v1/catalog/search?q=${term}&limit=20`, { tags: { scenario: 'search' } });
  expectOk(search, 'catalog search');

  sleep(0.2);
}
