// 500 virtual users try to book the SAME seat at the same moment.
// A correct system creates exactly 1 booking (or hold). The step 1 baseline will not.
//
//   docker compose --profile loadtest run --rm -e ENDPOINT=optimistic k6 run /scripts/double-booking.js
//   ENDPOINT = naive (default) | optimistic | pessimistic | hold
import http from 'k6/http';
import { check } from 'k6';
import { Counter } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const ENDPOINT = __ENV.ENDPOINT || 'naive';
const VUS = Number(__ENV.VUS || 500);
// Seat A1 of the seeded demo event.
const SEAT_ID = __ENV.SEAT_ID || '00000000-0000-0000-0001-000000000001';

const booked = new Counter('booking_created');
const rejected = new Counter('booking_rejected');
const failed = new Counter('booking_error');

export const options = {
  scenarios: {
    same_seat_burst: {
      executor: 'per-vu-iterations',
      vus: VUS,
      iterations: 1,
      maxDuration: '60s',
    },
  },
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
  thresholds: {
    booking_created: ['count==1'], // exactly one winner
    booking_error: ['count==0'],   // losers get a clean 409, not a 500
    checks: ['rate==1'],           // includes "zero double bookings" from teardown
  },
};

const PATHS = {
  naive: `/api/v1/naive/seats/${SEAT_ID}/book`,
  optimistic: `/api/v1/optimistic/seats/${SEAT_ID}/book`,
  pessimistic: `/api/v1/pessimistic/seats/${SEAT_ID}/book`,
  hold: `/api/v1/seats/${SEAT_ID}/hold`,
};
if (!PATHS[ENDPOINT]) throw new Error(`unknown ENDPOINT ${ENDPOINT}`);

export function setup() {
  const res = http.post(`${BASE_URL}/api/v1/admin/reset`);
  if (res.status !== 204) throw new Error(`reset failed: ${res.status}`);
}

export default function () {
  const res = http.post(
    `${BASE_URL}${PATHS[ENDPOINT]}`,
    JSON.stringify({ userId: `user-${__VU}` }),
    { headers: { 'Content-Type': 'application/json' } },
  );
  if (res.status === 201 || res.status === 200) booked.add(1);
  else if (res.status === 409) rejected.add(1);
  else failed.add(1);
  check(res, { 'status is 2xx or 409': (r) => (r.status >= 200 && r.status < 300) || r.status === 409 });
}

export function teardown() {
  const stats = http.get(`${BASE_URL}/api/v1/admin/stats`).json();
  console.log(`RESULT endpoint=${ENDPOINT} vus=${VUS} totalBookings=${stats.totalBookings} ` +
    `doubleBookedSeats=${stats.doubleBookedSeats} extraBookings=${stats.extraBookings}`);
  check(stats, { 'zero double bookings': (s) => s.extraBookings === 0 });
}

export function handleSummary(data) {
  const out = {};
  out[`/scripts/results/${ENDPOINT}-summary.json`] = JSON.stringify(data, null, 2);
  out.stdout = textSummary(data);
  return out;
}

function textSummary(data) {
  const m = data.metrics;
  const v = (name, key) => (m[name] && m[name].values[key] !== undefined ? m[name].values[key] : 0);
  return [
    '',
    `=== ${ENDPOINT} | ${VUS} concurrent requests for one seat ===`,
    `succeeded   : ${v('booking_created', 'count')}`,
    `409 Conflict: ${v('booking_rejected', 'count')}`,
    `errors      : ${v('booking_error', 'count')}`,
    `latency p50 : ${v('http_req_duration', 'p(50)').toFixed(1)} ms`,
    `latency p95 : ${v('http_req_duration', 'p(95)').toFixed(1)} ms`,
    `latency p99 : ${v('http_req_duration', 'p(99)').toFixed(1)} ms`,
    '',
  ].join('\n');
}
