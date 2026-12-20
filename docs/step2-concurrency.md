# Step 2: fixing the race

Same test as step 1: 500 virtual users, 1 request each, all for seat A1, fired at once.
10 runs per approach. Pass criteria: **exactly 1 winner, 499 clean 409s, 0 errors.**

## Results (2026-12-20)

| Approach | Endpoint | Runs passing | Double bookings | 500 errors | p95 latency (median of 10 runs) |
|---|---|---:|---:|---:|---:|
| Step 1 baseline (no unique index) | `naive` | 3 / 13 | up to **220 extra** | 0 | ~230 ms |
| Naive + unique index only | `naive` | 3 / 10 | 0 | up to **152 per run** | 141 ms |
| Optimistic (`xmin` row version) | `optimistic` | **10 / 10** | 0 | 0 | **126 ms** |
| Pessimistic (`SELECT ... FOR UPDATE`) | `pessimistic` | **10 / 10** | 0 | 0 | 462 ms |
| Redis hold (`SET NX EX 600`) | `hold` | **10 / 10** | n/a (exactly 1 hold) | 0 | **34 ms** |

Raw p95 per run (ms):

- naive + index: 138, 109, 190, 380, 113, 438, 84, 144, 83, 335 (errors per run: 17, 6, 28, 84, 0, 152, 0, 22, 0, 150)
- optimistic: 124, 271, 100, 229, 128, 144, 185, 116, 95, 104
- pessimistic: 1460 (first run after restart), 724, 480, 479, 337, 361, 295, 469, 455, 381
- hold: 26, 27, 107, 36, 27, 55, 46, 31, 37, 21

Same environment as step 1 (one Linux VM, API in Release, Postgres/Redis/k6 in Docker).
Compare approaches against each other, not against your laptop.

## What each layer does

1. **Unique partial index** `ux_bookings_seat_active` on `bookings(SeatId) WHERE Status <> Cancelled`.
   The database refuses a second active booking no matter what the code does. It turns silent
   corruption into errors, but the user still sees a 500. It's a safety net, not the fix.
2. **Optimistic concurrency.** `Seat.Version` maps to Postgres' `xmin` system column
   (`IsRowVersion()`), so EF Core writes `UPDATE seats ... WHERE "Id" = @id AND xmin = @original`.
   The loser updates 0 rows, gets `DbUpdateConcurrencyException`, and the API returns 409.
   No locks are held, so losers fail fast.
3. **Pessimistic locking.** `SELECT *, xmin FROM seats WHERE "Id" = @id FOR UPDATE` inside a transaction.
   All 500 requests queue on one row lock and run one at a time. It's always correct, but on a hot
   row the queue shows up directly in latency, which is why it's about 3.7x slower here.
4. **Redis seat hold.** `SET hold:seat:{id} {userId} NX EX 600` is atomic, so exactly one caller
   gets the key and the other 499 are turned away **without touching Postgres**. The key expires on
   its own after 10 minutes, and `HoldExpiryService` sweeps Postgres every 30 s to return expired
   `Held` seats to `Available`. Release uses a Lua compare-and-delete, so a slow request can't delete
   someone else's newer hold.

## Takeaways (the interview version)

- The bug only showed up under concurrency, and not even on every run (10 of 13). Manual testing
  would never have caught it. A k6 burst test did, and now it guards against regressions.
- **Optimistic wins for "many people, one seat"**: almost everyone loses, and losing is cheap.
  Pessimistic makes every loser wait in line for a lock just to be told no.
- Pessimistic still has a place: when conflicts are rare but a retry is expensive, or when one
  transaction has to read and then update several rows consistently.
- **The biggest win is architectural.** Put the Redis hold in front, and the database only sees the
  one user who actually got the seat.
- Keep the unique index anyway. Defense in depth costs one index.

## Integration tests

`tests/Booking.Api.Tests` (xUnit + Testcontainers for Postgres 17 and Redis 7, run with `dotnet test`):

- 100 concurrent optimistic bookings: exactly 1 created, 99 conflicts
- 100 concurrent pessimistic bookings: exactly 1 created, 99 conflicts
- naive endpoint: the unique index keeps the database at 1 active booking
- 100 concurrent holds: exactly 1 winner
- held seat: only the holder can book it
- expired hold: the sweep releases the seat and another user can hold it
