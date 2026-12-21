// The payment provider retries the SAME signed callback 500 times at once
// (a retry storm). A correct system records 1 payment and sends 1 email.
//
//   docker compose --profile loadtest run --rm k6 run /scripts/callback-storm.js
import http from 'k6/http';
import crypto from 'k6/crypto';
import { check, sleep } from 'k6';
import { Counter } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const MAILPIT_URL = __ENV.MAILPIT_URL || 'http://localhost:8025';
const SECRET = __ENV.WEBHOOK_SECRET || 'dev-webhook-secret-change-me';
const VUS = Number(__ENV.VUS || 500);
const SEAT_ID = '00000000-0000-0000-0004-000000000001'; // D1, 80.00

const ok = new Counter('callback_ok');
const replayed = new Counter('callback_replayed');
const failed = new Counter('callback_error');

export const options = {
  scenarios: {
    retry_storm: { executor: 'per-vu-iterations', vus: VUS, iterations: 1, maxDuration: '60s' },
  },
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
  thresholds: {
    callback_error: ['count==0'],
    checks: ['rate==1'], // includes "exactly 1 payment" and "exactly 1 email" from teardown
  },
};

export function setup() {
  http.post(`${BASE_URL}/api/v1/admin/reset`);
  http.del(`${MAILPIT_URL}/api/v1/messages`);
  const res = http.post(`${BASE_URL}/api/v1/optimistic/seats/${SEAT_ID}/book`,
    JSON.stringify({ userId: 'storm-user' }), { headers: { 'Content-Type': 'application/json' } });
  if (res.status !== 201) throw new Error(`booking failed: ${res.status}`);
  const bookingId = res.json('bookingId');
  const body = JSON.stringify({ bookingId, amount: 80.0, status: 'succeeded', providerReference: 'pi_storm' });
  return { body, key: `pay-${bookingId}`, sig: crypto.hmac('sha256', SECRET, body, 'hex') };
}

export default function (d) {
  const res = http.post(`${BASE_URL}/api/v1/payments/callback`, d.body, {
    headers: { 'Content-Type': 'application/json', 'Idempotency-Key': d.key, 'X-Signature': d.sig },
  });
  if (res.status === 200) {
    ok.add(1);
    if (res.headers['Idempotent-Replayed'] === 'true') replayed.add(1);
  } else {
    failed.add(1);
  }
  check(res, { 'status is 200': (r) => r.status === 200 });
}

export function teardown() {
  sleep(5); // let the outbox dispatcher and email consumer finish
  const s = http.get(`${BASE_URL}/api/v1/admin/stats`).json();
  const emails = http.get(`${MAILPIT_URL}/api/v1/messages`).json('total');
  console.log(`RESULT payments=${s.payments} confirmed=${s.confirmedBookings} outboxPublished=${s.outboxPublished} emails=${emails}`);
  check(s, { 'exactly 1 payment': (x) => x.payments === 1 });
  check(emails, { 'exactly 1 email': (n) => n === 1 });
}

export function handleSummary(data) {
  const m = data.metrics;
  const v = (n, k) => (m[n] && m[n].values[k] !== undefined ? m[n].values[k] : 0);
  return {
    stdout: [
      '',
      `=== callback storm | ${VUS} identical callbacks ===`,
      `200 OK      : ${v('callback_ok', 'count')} (replayed: ${v('callback_replayed', 'count')})`,
      `errors      : ${v('callback_error', 'count')}`,
      `latency p95 : ${v('http_req_duration', 'p(95)').toFixed(1)} ms`,
      '',
    ].join('\n'),
  };
}
