# Ticket Booking System

A ticket/event booking API built to answer one question: **what happens when
500 people try to book the same seat at the same moment?**

Stack: .NET 10, ASP.NET Core minimal APIs, EF Core 10 + Npgsql, PostgreSQL 17,
Redis, RabbitMQ (MassTransit), Mailpit, k6, Docker Compose.

## Status

| Step | What | State |
|---|---|---|
| 1 | Skeleton + deliberately racy booking endpoint + k6 baseline | ✅ done, [results](docs/step1-baseline.md) |
| 2 | Redis seat holds (10 min TTL), optimistic `xmin` vs pessimistic `FOR UPDATE`, measured | ⏳ next |
| 3 | Idempotent payment callback (`Idempotency-Key`) + outbox so confirmation emails are never lost | ⏳ |
| 4 | Write-up, architecture diagram, CI | ⏳ |

**Baseline result:** 10 of 13 runs double-booked one seat, with up to 221 bookings for a single seat.

## Run it

```bash
docker compose up -d --build          # API on http://localhost:8080, Mailpit UI on :8025, RabbitMQ UI on :15672
curl localhost:8080/api/v1/events/11111111-1111-1111-1111-111111111111/seats

# Load test: 500 concurrent requests for seat A1, repeated 10 times
./loadtests/run.sh naive 10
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
| POST | `/api/v1/naive/seats/{seatId}/book` | body `{ "userId": "..." }`, **racy on purpose** |
| POST | `/api/v1/admin/reset` | test support, Development only |
| GET | `/api/v1/admin/stats` | counts double-booked seats, Development only |

The seed data creates one event (`11111111-1111-1111-1111-111111111111`) with 200 seats
(rows A to J, 20 seats each). Seat ids are deterministic: A1 is `00000000-0000-0000-0001-000000000001`.
