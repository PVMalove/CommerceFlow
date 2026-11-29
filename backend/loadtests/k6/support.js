// Нагрузочный сценарий Support: чтение доски обращений оператором (JWT локально + кэш профиля Identity 15с).
// SLO: P99 < 150ms, доля ошибок < 0.5%. Требует BEARER_TOKEN оператора.
import { sleep } from 'k6';
import { getJson, expectOk, profile, thresholds } from '../lib/common.js';

const p = profile();

export const options = {
  vus: p.vus,
  duration: p.duration,
  thresholds: thresholds(150, 0.005),
};

export default function () {
  const board = getJson('/api/v1/support/board');
  expectOk(board, 'support board');
  sleep(0.2);
}
