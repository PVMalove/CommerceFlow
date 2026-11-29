// Нагрузочный сценарий Identity: горячий путь GET /api/v1/users/me (30с Single-Flight кэш профиля).
// SLO: P99 < 100ms, доля ошибок < 0.5%. Требует BEARER_TOKEN с аудиторией identity-profile.
import { sleep } from 'k6';
import { getJson, expectOk, profile, thresholds } from '../lib/common.js';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: thresholds(100, 0.005),
};

export default function () {
  const me = getJson('/api/v1/users/me');
  expectOk(me, 'identity users/me');
  sleep(0.1);
}
