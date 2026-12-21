# The interview story

One project that covers concurrency, transactions, messaging and testing, with real numbers.

## 30-second version

> "I built a ticket booking API in .NET and wrote a k6 test that sends 500 requests for the same
> seat at the same moment. The naive check-then-insert version double-booked the seat in 10 of
> 13 runs, once with 221 bookings for one seat. I fixed it three ways and measured each one.
> Optimistic concurrency with Postgres' `xmin` came out at 126 ms p95. Pessimistic
> `SELECT ... FOR UPDATE` came out at 462 ms, because every request queues on one row lock.
> A Redis `SET NX` hold in front answered in 34 ms, because the 499 losers never touch the database.
> Then I made the payment callback idempotent and added a transactional outbox, so the
> confirmation email survives a RabbitMQ outage. The load test and an outage drill each caught
> a bug that the unit-level tests had missed."

## STAR version

**Situation.** Ticket sales are a textbook hot-row problem. Everyone wants the same seats when
sales open, and payment providers retry webhooks aggressively.

**Task.** Guarantee that a seat is sold once, a payment is applied once, and the confirmation
email is never lost. Prove all three under load, not just in theory.

**Action.**
1. Built the naive version first and wrote a k6 burst test (500 VUs, one request each, one seat)
   plus an admin endpoint that counts double-booked seats. This gave the "before" numbers.
2. Added three fixes behind separate endpoints so they could be compared side by side on the
   same test: `xmin` row version, `FOR UPDATE`, and a Redis `SET NX EX 600` hold. Kept a unique
   partial index underneath as a safety net.
3. Made the payment webhook idempotent: an `Idempotency-Key` with a unique index, a stored body
   hash (same key with a different body returns 422), and an HMAC signature.
4. Wrote a transactional outbox by hand: the event row commits with the booking, and a dispatcher
   uses `FOR UPDATE SKIP LOCKED` and publisher confirms. The consumer keeps an inbox table, so a
   redelivered message never sends a second email.
5. Put it all in CI: 12 Testcontainers integration tests, then Docker Compose + k6 + an outage drill
   that fail the build on any double booking, extra payment or missing email.

**Result.**

| | Before | After |
|---|---|---|
| Double bookings (500 concurrent, one seat) | 10 of 13 runs, up to 220 extra | 0 in 30 of 30 runs |
| Duplicate payment callbacks (500 at once) | up to 260 wrong 409s | 1 payment, 1 email, 10 of 10 runs |
| Broker down during payment | email lost (consumer stuck) | email 4–5 s after recovery |

## The two bugs the tests found (good follow-up material)

1. **Idempotency TOCTOU.** The handler checked "have I seen this key?", then read the booking. A
   retry that committed between the two reads made later requests see `Confirmed` and answer
   `409`. The data stayed correct because the unique index held, but the provider would have
   kept retrying. Fix: re-check the key before returning a conflict. *Lesson: the database
   guaranteed correctness, but the API contract still needed care.*
2. **Consumer never re-attached after a broker restart.** The shared connection was rebuilt, and
   the consumer stayed bound to a dead channel. Fix: wait on `ChannelShutdownAsync` and re-attach,
   with client auto-recovery turned off so there is only one reconnect path. *Lesson: "it
   reconnects" means nothing until you kill the broker on purpose.*

## Likely questions and short answers

**Optimistic or pessimistic: which would you ship?**
For "many buyers, one seat", optimistic: most requests lose, and losing should be cheap. For
rare conflicts where a retry is expensive, or for a transaction that has to read and then update
several rows consistently, pessimistic. In practice I'd put the Redis hold in front, so the
database only sees the one winner.

**Why `xmin` and not a `rowversion` column?**
Postgres already updates `xmin` on every row change. Npgsql maps it with `IsRowVersion()`, so
there's no extra column and no trigger. The trade-off: it's Postgres-specific, and it changes on
any update to the row, which is exactly what you want for a concurrency token.

**What if Redis goes down?**
Holds are a fast path, not the source of truth. Bookings still go through the `xmin` check and
the unique index, so correctness doesn't depend on Redis, only latency does. In production I'd
add a circuit breaker so booking can continue without holds.

**Isn't the outbox just "at-least-once" with extra steps?**
Yes, deliberately. Exactly-once delivery isn't available across Postgres and RabbitMQ, so the
design is at-least-once publish plus an idempotent consumer (the inbox table). One honest gap
remains: a crash between a successful SMTP send and the inbox commit can send a duplicate email.

**Why not MassTransit?**
MassTransit v9 needs a commercial licence and v8 support ends with 2026. Writing the outbox
myself took about 150 lines, and I can explain every guarantee in it. On a team that already
licenses MassTransit, I'd use its EF Core outbox instead.

**How does it scale to several API instances?**
The dispatcher uses `FOR UPDATE SKIP LOCKED`, so instances share the outbox without publishing
the same row twice. Holds live in Redis, and every invariant is enforced by the database, not by
in-memory state.

**What would you add next?**
Expire unpaid `PendingPayment` bookings, move the consumer into its own worker, add
OpenTelemetry traces across API → outbox → RabbitMQ → consumer, and add a spread-out load test
(many users across many seats) to compare throughput rather than just hot-row behaviour.
