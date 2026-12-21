# Ticket Booking System

A ticket/event booking API built to answer one question: **what happens when
500 people try to book the same seat at the same moment?**

Stack: .NET 10, ASP.NET Core minimal APIs, EF Core 10 + Npgsql, PostgreSQL 17,
Redis, RabbitMQ (MassTransit), Mailpit, k6, Docker Compose.

## Status

| Step | What | State |
|---|---|---|
| 1 | Skeleton + deliberately racy booking endpoint + k6 baseline | ✅ done, [results](docs/step1-baseline.md) |
| 2 | Redis seat holds (10 min TTL), optimistic `xmin` vs pessimistic `FOR UPDATE`, measured | ✅ done, [results](docs/step2-concurrency.md) |
| 3 | Idempotent payment callback (`Idempotency-Key`) + outbox so confirmation emails are never lost | ✅ done, [results](docs/step3-payments-outbox.md) |
| 4 | Write-up, architecture diagram, CI | ⏳ next |

**Before:** 10 of 13 runs double-booked one seat, with up to 221 bookings for a single seat.
**After:** optimistic, pessimistic and Redis-hold approaches each pass 10 of 10 runs with zero double
bookings and zero errors. Optimistic p95 is 126 ms vs 462 ms for pessimistic, and a Redis hold answers in 34 ms.
**Payments:** 500 identical callbacks at once give 1 payment and 1 email (10 of 10 runs). With RabbitMQ stopped,
the payment still succeeds and the email arrives about 5 s after the broker comes back.

## Run it

```bash
docker compose up -d --build          # API on http://localhost:8080, Mailpit UI on :8025, RabbitMQ UI on :15672
curl localhost:8080/api/v1/events/11111111-1111-1111-1111-111111111111/seats

# Load test: 500 concurrent requests for seat A1, repeated 10 times
./loadtests/run.sh naive 10          # or: optimistic | pessimistic | hold

# Payment retry storm (500 identical callbacks) and broker outage drill
docker run --rm --network host -v $PWD/loadtests:/scripts grafana/k6 run /scripts/callback-storm.js
./loadtests/outage-drill.sh

# Integration tests (needs Docker for Testcontainers)
dotnet test
```

On Windows, run the k6 test directly:

```bash
docker compose --profile loadtest run --rm -e ENDPOINT=naive k6 run /scripts/double-booking.js
```

### Run the API from your IDE instead

```bash
docker compose up -d postgres redis rabbitmq mailpit
dotnet run --project src/Booking.Api     # uses appsettings.json -> localhost:5432
```

## API (so far)

| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/events` | |
| GET | `/api/v1/events/{eventId}/seats` | |
| POST | `/api/v1/seats/{seatId}/hold` | body `{ "userId": "..." }`, holds the seat for 10 minutes (Redis) |
| DELETE | `/api/v1/seats/{seatId}/hold?userId=...` | release your hold |
| POST | `/api/v1/optimistic/seats/{seatId}/book` | `xmin` row version, conflict returns 409 |
| POST | `/api/v1/pessimistic/seats/{seatId}/book` | `SELECT ... FOR UPDATE` |
| POST | `/api/v1/naive/seats/{seatId}/book` | **racy on purpose** (kept for comparison) |
| POST | `/api/v1/payments/callback` | provider webhook: `Idempotency-Key` + `X-Signature` (HMAC-SHA256) headers |
| POST | `/api/v1/admin/reset` | test support, Development only |
| GET | `/api/v1/admin/stats` | counts double-booked seats, Development only |
| POST | `/api/v1/admin/expire-holds` | runs the hold expiry sweep now, Development only |
| POST | `/api/v1/admin/sign-callback` | signs a callback body for curl/Swagger demos, Development only |

Bookings start as `PendingPayment`; the payment callback confirms them (and emails via the outbox)
or cancels them and frees the seat. The webhook secret for Development is in
`appsettings.Development.json`. Set `Payments__WebhookSecret` everywhere else.

The seed data creates one event (`11111111-1111-1111-1111-111111111111`) with 200 seats
(rows A to J, 20 seats each). Seat ids are deterministic: A1 is `00000000-0000-0000-0001-000000000001`.
