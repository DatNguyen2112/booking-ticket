# Step 1: baseline (naive check-then-act)

**Endpoint:** `POST /api/v1/naive/seats/{seatId}/book`
**Test:** `loadtests/double-booking.js`: 500 virtual users, 1 request each, all for seat A1, fired at once.
**A correct system:** exactly 1 booking (201) and 499 rejections (409).

## Results (2026-12-20, 13 runs)

| Run | Bookings for 1 seat | Extra (double) bookings | Errors | p95 latency |
|----:|--------------------:|------------------------:|-------:|------------:|
| 1   | 221 | 220 | 0 | 1155 ms* |
| 2   | 67  | 66  | 0 | 430 ms |
| 3   | 1   | 0   | 0 | 227 ms |
| 4   | 22  | 21  | 0 | 213 ms |
| 5   | 49  | 48  | 0 | 261 ms |
| 6   | 103 | 102 | 0 | 356 ms |
| 7   | 1   | 0   | 0 | 138 ms |
| 8   | 107 | 106 | 0 | 329 ms |
| 9   | 1   | 0   | 0 | 121 ms |
| 10  | 102 | 101 | 0 | 354 ms |
| 11  | 2   | 1   | 0 | 122 ms |
| 12  | 155 | 154 | 0 | 484 ms |
| 13  | 1   | 0   | 0 | 142 ms |

\* first run after start-up (cold JIT and connection pool).

**10 of 13 runs double-booked the seat, up to 221 bookings for one seat.**
The 3 clean runs matter just as much for the story: the bug is timing-dependent,
which is why it passes manual testing and only shows up under real concurrency.

Environment: API run with `dotnet` (Release) on the host, PostgreSQL 17 in Docker,
k6 in Docker with host networking, all on one Linux VM. Absolute latencies will differ
on your machine; the double-booking counts are the point.

## Why it breaks

```
Request A: SELECT seat -> Available
Request B: SELECT seat -> Available      <- both pass the check
Request A: UPDATE seat = Booked; INSERT booking
Request B: UPDATE seat = Booked; INSERT booking   <- second booking, no error
```

Nothing stops the second write: no lock, no row version, no unique constraint on
`bookings.seat_id`. Step 2 fixes this three ways and reruns the same test.
