// Run with k6 against an isolated ProductsFlow lab or staging environment.
import http from 'k6/http';
import { check, sleep } from 'k6';
import exec from 'k6/execution';
import encoding from 'k6/encoding';
import { SharedArray } from 'k6/data';
import { Counter, Rate, Trend } from 'k6/metrics';

const mode = __ENV.MODE || 'smoke';
const base = (__ENV.BASE_URL || 'http://127.0.0.1:8080').replace(/\/+$/, '');
const prefix = '/api/ios/v1';
const duration = __ENV.DURATION || '30s';
const searchTerms = (__ENV.SEARCH_TERMS || 'кофе,чай,книги').split(',').map(term => term.trim()).filter(Boolean);

function integer(name, fallback, min = 1) {
  const value = Number(__ENV[name] ?? fallback);
  if (!Number.isSafeInteger(value) || value < min) throw new Error(name + ' must be an integer >= ' + min);
  return value;
}

if (!['smoke', 'read', 'checkout'].includes(mode)) throw new Error('MODE must be smoke, read, or checkout');
if (!/^https?:\/\/[^/?#@]+$/.test(base)) throw new Error('BASE_URL must be an HTTP origin');
if (!searchTerms.length) throw new Error('SEARCH_TERMS must contain at least one term');

const allocated = mode === 'smoke' ? 1 : integer('ALLOCATED_VUS', 4);
const maxVUs = mode === 'smoke' ? 1 : integer('MAX_VUS', allocated, allocated);
const minTokenTtl = integer('MIN_TOKEN_TTL_S', 120);
const replayEvery = integer('REPLAY_EVERY', 0, 0);
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const users = new SharedArray('test users', function () {
  const rows = JSON.parse(open(__ENV.POOL || './pool.json'));
  if (!Array.isArray(rows) || rows.length < maxVUs) throw new Error('Provide at least MAX_VUS test users');
  const subjects = new Set();
  for (const [index, row] of rows.entries()) {
    let claims;
    try {
      const pieces = row.jwt.split('.');
      if (pieces.length !== 3) throw new Error();
      claims = JSON.parse(encoding.b64decode(pieces[1], 'rawurl', 's'));
    } catch {
      throw new Error('Invalid JWT format in pool row ' + (index + 1));
    }
    const subject = claims.pf_user_id || claims.sub;
    if (!subject || subjects.has(subject)) throw new Error('Missing or duplicate buyer identity in the pool');
    if (!(claims.exp >= Date.now() / 1000 + minTokenTtl)) throw new Error('JWT lifetime is too short for this run');
    subjects.add(subject);
    if (mode !== 'read' &&
        (!uuid.test(row.product_id || '') || typeof row.payment_method_token !== 'string' || !row.payment_method_token)) {
      throw new Error('Checkout requires product_id and a test PSP payment_method_token in each pool row');
    }
  }
  return rows;
});

const started = new Counter('lab_attempts_started');
const finished = new Counter('lab_attempts_finished');
const requests = new Counter('lab_http_sent');
const contract = new Rate('lab_contract_ok');
const checkoutAccepted = new Rate('lab_checkout_accepted');
const idempotencyOk = new Rate('lab_idempotency_ok');
const replays = new Counter('lab_replays_checked');
const sagaWithinBudget = new Rate('lab_saga_within_60s');
const sagaTime = new Trend('lab_saga_ms', true);
const accepted = new Counter('lab_checkouts_accepted');
const completed = new Counter('lab_sagas_completed');

const readRoutes = ['catalog', 'search', 'profile', 'cart_read'];
const checkoutRoutes = ['cart_read', 'cart_write', 'quote', 'checkout', 'order_poll'];
const budgets = {
  catalog: [100, 200], search: [150, 300], profile: [150, 300],
  cart_read: [100, 200], cart_write: [200, 400], quote: [200, 400],
  checkout: [350, 700], checkout_result: [100, 200], order_poll: [100, 200],
};
const thresholds = { http_req_failed: ['rate<0.005'], lab_contract_ok: ['rate>=0.995'] };
if (mode !== 'smoke') {
  thresholds.dropped_iterations = ['count==0'];
  for (const route of mode === 'read' ? readRoutes : checkoutRoutes) {
    const [p95, p99] = budgets[route];
    thresholds['http_req_failed{route:' + route + '}'] = ['rate<0.005'];
    thresholds['http_reqs{route:' + route + '}'] = ['count>0'];
    thresholds['http_req_duration{route:' + route + ',expected_response:true}'] = ['p(95)<' + p95, 'p(99)<' + p99];
  }
}
if (mode !== 'read') {
  thresholds.lab_checkout_accepted = ['rate>=0.995'];
  thresholds.lab_saga_within_60s = ['rate>=0.995'];
  thresholds.lab_checkouts_accepted = ['count>0'];
  if (mode === 'smoke' || replayEvery) {
    thresholds.lab_idempotency_ok = ['rate==1'];
    thresholds.lab_replays_checked = ['count>0'];
  }
}
export const options = {
  summaryTrendStats: ['count', 'avg', 'med', 'p(95)', 'p(99)', 'max'],
  systemTags: ['status', 'method', 'name', 'group', 'check', 'error_code', 'scenario', 'expected_response'],
  thresholds,
  scenarios: {
    [mode]: mode === 'smoke'
      ? { executor: 'shared-iterations', vus: 1, iterations: 1, maxDuration: '90s' }
      : {
          executor: 'constant-arrival-rate', rate: integer('RATE', 5), timeUnit: '1s', duration,
          preAllocatedVUs: allocated, maxVUs, gracefulStop: mode === 'checkout' ? '70s' : '5s',
        },
  },
};

const okResponse = http.expectedStatuses(200);
const createdResponse = http.expectedStatuses(201);

function send(user, route, path, { body, key, created = false } = {}) {
  const headers = { Authorization: 'Bearer ' + user.jwt, Accept: 'application/json' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (key) headers['Idempotency-Key'] = key;
  requests.add(1, { route });
  return http.request(body === undefined ? 'GET' : 'POST', base + prefix + path, body ?? null, {
    headers, redirects: 0, timeout: '3s', tags: { name: route, route },
    responseCallback: created ? createdResponse : okResponse,
  });
}

function data(response, status) {
  if (response.status !== status) return null;
  try { return response.json('data') ?? null; } catch { return null; }
}

function verify(name, success) {
  contract.add(Boolean(success), { step: name });
  return check(success, { [name]: Boolean });
}

function read(user) {
  const index = exec.scenario.iterationInInstance;
  const step = index % 20;
  if (step < 10) {
    verify('catalog: envelope', data(send(user, 'catalog', '/catalog/products?limit=20'), 200));
  } else if (step < 15) {
    const query = searchTerms[(Math.floor(index / 20) * 5 + step - 10) % searchTerms.length];
    verify('search: envelope', data(send(user, 'search', '/catalog/search?q=' + encodeURIComponent(query) + '&limit=20'), 200));
  } else if (step < 18) {
    verify('me: envelope', data(send(user, 'profile', '/me'), 200));
  } else {
    verify('cart: version', data(send(user, 'cart_read', '/cart'), 200)?.cart_version);
  }
}

function locationPath(response, orderId) {
  if (!uuid.test(orderId || '')) return null;
  const path = '/orders/' + orderId;
  const location = response.headers.Location;
  return location === prefix + path || location === base + prefix + path ? path : null;
}

function poll(user, path, id, start) {
  const deadline = start + 60000;
  const intervals = [2, 4, 8, 15, 15, 15];
  for (const interval of intervals) {
    const remaining = deadline - Date.now();
    if (remaining <= 0) break;
    sleep(Math.min(interval, remaining / 1000));
    const order = data(send(user, 'order_poll', path), 200);
    if (!verify('poll: same order', order?.order_id === id)) return false;
    if (['completed', 'cancelled', 'expired', 'failed'].includes(order.status)) {
      const elapsed = Date.now() - start;
      sagaTime.add(elapsed);
      return order.status === 'completed' && elapsed <= 60000;
    }
  }
  return false;
}

// Each VU owns one buyer. A failed or unresolved flow stops that VU from mutating its cart again.
let usableBuyer = true;

function checkout(user) {
  let orderAccepted = false;
  let sagaSucceeded = false;
  try {
    if (!verify('buyer: previous flow resolved', usableBuyer)) return;
    usableBuyer = false;

    if (mode === 'smoke' && !verify('JWT: profile accessible', data(send(user, 'profile', '/me'), 200))) return;
    const initial = data(send(user, 'cart_read', '/cart'), 200);
    if (!verify('cart: empty and unlocked', Array.isArray(initial?.lines) && !initial.lines.length && !initial.has_locked_lines)) return;

    const added = send(user, 'cart_write', '/cart/lines', {
      body: JSON.stringify({ product_id: user.product_id, quantity: 1 }),
    });
    if (!verify('cart: item added', added.status === 200)) return;

    const cart = data(send(user, 'cart_read', '/cart'), 200);
    if (!verify('cart: prepared item and version', cart?.cart_version && cart.lines?.some(
      line => line.product_id === user.product_id && line.quantity === 1))) return;
    const quote = data(send(user, 'quote', '/orders/checkout-quote?cart_version=' + encodeURIComponent(cart.cart_version)), 200);
    if (!verify('quote: version and amount', quote?.cart_version === cart.cart_version &&
        Number.isSafeInteger(quote?.total?.amount_minor) && quote.total.currency === 'RUB')) return;

    const key = crypto.randomUUID();
    const body = JSON.stringify({
      cart_version: quote.cart_version, expected_total: quote.total, payment_method_token: user.payment_method_token,
    });
    const start = Date.now();
    let created = send(user, 'checkout', '/orders/checkout', { body, key, created: true });
    let order = data(created, 201);
    if (!order && (created.status === 0 || created.status >= 500)) {
      created = send(user, 'checkout_result', '/orders/checkout-result', { key });
      order = data(created, 200);
    }

    const orderId = order?.order_id;
    const path = locationPath(created, orderId);
    orderAccepted = verify('checkout: order and valid Location', path);
    if (!orderAccepted) return;
    accepted.add(1);

    if (mode === 'smoke' || (replayEvery && exec.scenario.iterationInInstance % replayEvery === 0)) {
      const replay = data(send(user, 'checkout', '/orders/checkout', { body, key, created: true }), 201);
      const recovery = data(send(user, 'checkout_result', '/orders/checkout-result', { key }), 200);
      const sameOrder = replay?.order_id === orderId && recovery?.order_id === orderId;
      replays.add(1);
      idempotencyOk.add(sameOrder);
      if (!verify('idempotency: both return the same order', sameOrder)) return;
    }
    sagaSucceeded = poll(user, path, orderId, start);
    if (verify('saga: completed within 60s', sagaSucceeded)) {
      completed.add(1);
      usableBuyer = true;
    }
  } finally {
    checkoutAccepted.add(orderAccepted);
    sagaWithinBudget.add(sagaSucceeded);
  }
}

export default function () {
  const user = users[exec.vu.idInInstance - 1];
  started.add(1);
  try {
    if (mode === 'read') read(user);
    else checkout(user);
  } finally {
    finished.add(1);
  }
}
