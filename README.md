# Ticket Booking System

[![CI](https://github.com/DatNguyen2112/booking-ticket/actions/workflows/ci.yml/badge.svg)](https://github.com/DatNguyen2112/booking-ticket/actions/workflows/ci.yml)

🇻🇳 **Tiếng Việt:** [docs/vi/README.md](docs/vi/README.md)

A ticket/event booking API built around one question: **what happens when 500 people try to
book the same seat at the same moment, and then the payment provider retries its callback 500 times?**

.NET 6 · ASP.NET Core minimal APIs · EF Core 6 + Npgsql · PostgreSQL 17 · Redis · RabbitMQ · Mailpit · k6 · Testcontainers · Docker Compose · GitHub Actions

> **This is the .NET 6 / C# 10 branch.** It has the same Decorator design and behaviour as the .NET 10 version.
> What had to change is listed in [docs/vi/dotnet6.md](docs/vi/dotnet6.md) (Vietnamese).
> .NET 6 has been out of support since 12 November 2024, so use the .NET 10 version for anything new.

## Results at a glance

These figures were measured on the .NET 10 version.

| Problem | Before | After |
|---|---|---|
| 500 concurrent bookings for one seat | **10 of 13 runs double-booked**, up to 221 bookings for 1 seat | 0 double bookings in 30 of 30 runs (optimistic, pessimistic, Redis hold) |
| Which fix is fastest? | n/a | p95: Redis hold **34 ms**, optimistic `xmin` **126 ms**, pessimistic `FOR UPDATE` **462 ms** |
| 500 identical payment callbacks at once | up to 260 wrong `409`s per run (found by k6) | **1 payment, 1 email**, 500 × `200` in 10 of 10 runs |
| RabbitMQ down when payment succeeds | consumer stuck after restart (found by drill) | payment `200`, email arrives **4–5 s** after the broker is back |

Full write-ups: [step 1 baseline](docs/step1-baseline.md) · [step 2 concurrency](docs/step2-concurrency.md) ·
[step 3 payments + outbox](docs/step3-payments-outbox.md) · [interview story](docs/interview-story.md) ·
Vietnamese docs incl. Decorator design: [docs/vi](docs/vi/README.md)

## Architecture

```mermaid
flowchart LR
    client([Client]) -->|hold / book| api[Booking API<br/>ASP.NET Core]
    provider([Payment provider]) -->|signed callback<br/>Idempotency-Key| api

    api -->|SET NX EX 600| redis[(Redis<br/>seat holds)]
    api -->|EF Core<br/>xmin / FOR UPDATE| pg[(PostgreSQL<br/>seats, bookings, payments,<br/>outbox, inbox)]

    subgraph workers [Background services]
        dispatcher[Outbox dispatcher<br/>FOR UPDATE SKIP LOCKED]
        consumer[Email consumer<br/>inbox dedupe]
        expiry[Hold expiry sweep]
    end

    pg --> dispatcher -->|publisher confirms| mq[[RabbitMQ<br/>booking.events]]
    mq -->|email.booking-confirmed| consumer -->|SMTP| mail[(Mailpit)]
    consumer --> pg
    expiry --> pg
```

### Decorator pattern

Cross-cutting concerns are decorators around a small core, all behind one interface:

```
Booking:   Metrics -> Logging -> HoldAware -> { OptimisticBookingService | PessimisticBookingService }
Payments:  SignatureVerification -> Idempotency -> PaymentCallbackProcessor
```

Each decorator is unit-tested alone against a fake inner component (`tests/Booking.Api.Tests/Unit`).
Design notes, in Vietnamese: [docs/vi/decorator-pattern.md](docs/vi/decorator-pattern.md).

### Booking and payment flow

```mermaid
sequenceDiagram
    autonumber
    actor U as User
    participant A as API
    participant R as Redis
    participant P as PostgreSQL
    participant D as Outbox dispatcher
    participant Q as RabbitMQ
    participant E as Email consumer

    U->>A: POST /seats/{id}/hold
    A->>R: SET hold:seat:{id} user NX EX 600
    R-->>A: OK (only one caller wins)
    A->>P: UPDATE seats SET Held WHERE Available
    U->>A: POST /optimistic/seats/{id}/book
    A->>P: UPDATE seats ... WHERE xmin = @original<br/>INSERT booking (PendingPayment)
    Note over A,P: loser updates 0 rows -> 409

    actor PSP as Payment provider
    PSP->>A: POST /payments/callback (X-Signature, Idempotency-Key)
    A->>P: one transaction: INSERT payment (unique key)<br/>UPDATE booking Confirmed, INSERT outbox
    A-->>PSP: 200 (retries get the same 200, Idempotent-Replayed)

    loop every second
        D->>P: SELECT unprocessed FOR UPDATE SKIP LOCKED
        D->>Q: publish (persistent, confirmed)
        D->>P: mark ProcessedAt
    end
    Q->>E: BookingConfirmed
    E->>P: INSERT processed_messages (dedupe)
    E->>E: send email (SMTP)
    E->>Q: ack
```

## Defense in depth

| Layer | Guards against | Where |
|---|---|---|
| Redis `SET NX EX` hold | 499 losers hitting the database at all | `Infrastructure/SeatHoldStore.cs` |
| `xmin` row version (optimistic) | lost updates on seats and bookings | `OptimisticBookingService` |
| `SELECT ... FOR UPDATE` (pessimistic) | same, by serializing | `PessimisticBookingService` |
| Unique partial index `ux_bookings_seat_active` | any code path creating a second active booking | migration `Step2_*` |
| Unique `ux_payments_idempotency_key` + body hash | duplicate or tampered payment retries | `IdempotencyDecorator` |
| Unique `ux_payments_booking_succeeded` | paying one booking twice with different keys | migration `Step3_*` |
| Transactional outbox | "booking confirmed but event lost" | `Messaging/Outbox*.cs` |
| Inbox table | duplicate email on redelivery | `Messaging/BookingConfirmedEmailConsumer.cs` |
| HMAC-SHA256 webhook signature | forged payment callbacks | `SignatureVerificationDecorator` |

## Run it

```bash
docker compose up -d --build     # API :8080 · Mailpit UI :8025 · RabbitMQ UI :15672 (guest/guest)
curl localhost:8080/api/v1/events/11111111-1111-1111-1111-111111111111/seats
```

Or run the API from Rider / Visual Studio against the containers:

```bash
docker compose up -d postgres redis rabbitmq mailpit
dotnet run --project src/Booking.Api      # needs the .NET 6 SDK; Swagger UI at http://localhost:5232/swagger
```

### Tests and load tests

```bash
dotnet test                                   # 19 tests (12 integration + 7 unit), needs Docker

./loadtests/run.sh naive 10                   # 500 concurrent bookings for one seat, 10 runs
./loadtests/run.sh optimistic 10              # also: pessimistic | hold
docker run --rm --network host -v $PWD/loadtests:/scripts grafana/k6 run /scripts/callback-storm.js
./loadtests/outage-drill.sh                   # stops RabbitMQ mid-payment, checks the email still arrives
```

On Windows without bash, run k6 through Compose:
`docker compose --profile loadtest run --rm -e ENDPOINT=optimistic k6 run /scripts/double-booking.js`

### CI

Every push and PR runs:
1. `dotnet build -warnaserror` and all 19 tests (Testcontainers integration + unit tests)
2. `docker compose up --build`, then k6 bursts (100 VUs) against optimistic, pessimistic and hold,
   the payment retry storm, and the RabbitMQ outage drill

k6 thresholds fail the build on any double booking, extra payment, missing email or 5xx.

## API

| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/events` | |
| GET | `/api/v1/events/{eventId}/seats` | |
| POST | `/api/v1/seats/{seatId}/hold` | body `{ "userId": "..." }`, 10-minute hold in Redis |
| DELETE | `/api/v1/seats/{seatId}/hold?userId=...` | release your hold |
| POST | `/api/v1/optimistic/seats/{seatId}/book` | `xmin` row version; conflict returns 409 |
| POST | `/api/v1/pessimistic/seats/{seatId}/book` | `SELECT ... FOR UPDATE` |
| POST | `/api/v1/naive/seats/{seatId}/book` | **racy on purpose**, kept for comparison |
| POST | `/api/v1/payments/callback` | `Idempotency-Key` + `X-Signature` (hex HMAC-SHA256 of raw body) |
| POST | `/api/v1/admin/reset` · `GET /api/v1/admin/stats` | test support, Development only |
| POST | `/api/v1/admin/expire-holds` · `/api/v1/admin/sign-callback` | test support, Development only |

Bookings start as `PendingPayment`. A successful callback confirms the booking and emails the
user through the outbox. A failed one cancels the booking and frees the seat. The seed data
creates one event (`11111111-1111-1111-1111-111111111111`) with 200 seats (rows A to J,
20 seats each). Seat A1 is `00000000-0000-0000-0001-000000000001`.

Configuration outside Development: `ConnectionStrings__Postgres`, `ConnectionStrings__Redis`,
`RabbitMq__*`, `Email__*`, and `Payments__WebhookSecret` (required, 16+ characters).

## Project layout

```
src/Booking.Api/
  Domain/            entities
  Data/              DbContext, migrations, seed data
  Features/          vertical slices: Events, Holds, Booking, Payments, Admin
    Booking/Services/    IBookingService, 2 strategies, 3 decorators
    Payments/Handling/   IPaymentCallbackHandler, processor, 2 decorators
  Infrastructure/    Redis seat-hold store
  Messaging/         outbox, dispatcher, RabbitMQ connection, email consumer
tests/Booking.Api.Tests/   Testcontainers integration tests + Unit/ decorator tests
loadtests/                 k6 scripts, run.sh, outage-drill.sh
docs/                      per-step results and the interview story
docs/vi/                   Vietnamese docs (README, steps, Decorator design, interview story)
```

## Known limits and next steps

- Unpaid `PendingPayment` bookings don't expire yet. A sweep like the hold expiry would cancel them.
- The email consumer runs in the API process. In production it would be its own worker.
- One duplicate-email window remains: a crash between a successful SMTP send and the inbox commit.
- Hot-seat latency figures come from one VM. Compare the approaches with each other, not with
  production numbers.
