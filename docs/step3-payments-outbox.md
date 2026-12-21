# Step 3: idempotent payments and guaranteed emails

Two promises:

1. **A payment is applied exactly once**, however many times the provider retries the callback.
2. **"Booking confirmed" always produces the email**, even if RabbitMQ is down at that moment.

## Flow

```
POST /optimistic/seats/{id}/book      -> booking PendingPayment, seat Booked
                                          |
provider --POST /payments/callback-->  verify X-Signature (HMAC-SHA256 of raw body)
            Idempotency-Key: pay-...    |
                                        +-- key seen before? -> replay stored result (200, Idempotent-Replayed: true)
                                        |                        or 422 if the body differs
                                        |
                                        +-- ONE transaction:
                                              INSERT payments (unique idempotency key)
                                              UPDATE bookings SET Confirmed (xmin row version)
                                              INSERT outbox_messages (BookingConfirmed)
                                                  |
OutboxDispatcher (every 1 s) ------------------- SELECT ... FOR UPDATE SKIP LOCKED
                                                  publish with publisher confirms -> RabbitMQ
                                                  mark ProcessedAt only after the broker confirms
                                                  |
BookingConfirmedEmailConsumer <-- queue email.booking-confirmed
    INSERT processed_messages (message id)  <- duplicate delivery? unique violation -> ack, skip
    send email via SMTP (Mailpit)
    COMMIT, ACK
```

## Results (2026-12-21)

### Retry storm: 500 identical signed callbacks at once (`loadtests/callback-storm.js`)

| Run | 200 OK | Replayed | Errors | Payments | Emails | p95 |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 500 | 499 | 0 | 1 | 1 | 1698 ms* |
| 2 | 500 | 499 | 0 | 1 | 1 | 598 ms |
| 3 | 500 | 499 | 0 | 1 | 1 | 457 ms |
| 4 | 500 | 499 | 0 | 1 | 1 | 119 ms |
| 5 | 500 | 499 | 0 | 1 | 1 | 356 ms |
| 6 | 500 | 499 | 0 | 1 | 1 | 156 ms |
| 7 | 500 | 499 | 0 | 1 | 1 | 181 ms |
| 8 | 500 | 499 | 0 | 1 | 1 | 525 ms |
| 9 | 500 | 499 | 0 | 1 | 1 | 148 ms |
| 10 | 500 | 499 | 0 | 1 | 1 | 377 ms |

\* first run after start-up.

**The load test found a second race.** The first version of the handler checked the key, then
read the booking. When an identical retry committed between those two reads, the request saw
the booking already `Confirmed` and answered `409 booking_not_pending` instead of replaying the
result. That happened in 3 of 5 runs, with 35 to 260 wrong 409s per run. The data stayed correct
(1 payment, 1 email), because the unique index held, but a real provider would have marked those
callbacks as failed and kept retrying. Fix: before returning a conflict, check the key again and
replay if it is now there. After the fix, 10 of 10 runs were clean.

### Broker outage drill (`loadtests/outage-drill.sh`)

RabbitMQ is stopped, the payment callback arrives, then RabbitMQ is started again.

| Run | Outage | Callback during outage | Outbox during outage | Email after restart |
|---:|---:|---|---|---|
| 1 | 20 s | 200 OK, booking Confirmed | 1 pending, 0 emails | delivered **4 s** after RabbitMQ started |
| 2 | 10 s | 200 OK, booking Confirmed | 1 pending, 0 emails | delivered **5 s** after RabbitMQ started |
| 3 | 10 s | 200 OK, booking Confirmed | 1 pending, 0 emails | delivered **5 s** after RabbitMQ started |

The first drill also found a bug: after the broker restarted, the consumer stayed attached to a
dead channel and the email never arrived (the drill gave up after 90 s). The consumer now waits on
`ChannelShutdownAsync` and re-attaches, and client-side auto-recovery is off, so there is only one
reconnect path.

## Design decisions

- **Idempotency lives in the database.** `ux_payments_idempotency_key` decides between concurrent
  identical requests. The pre-check is only a fast path for retries that arrive later.
- **Same key, different body returns 422.** The SHA-256 of the body is stored with the payment, so
  a replay must match exactly. This catches client bugs that reuse keys.
- **One successful payment per booking**, even with different keys:
  `ux_payments_booking_succeeded` plus an `xmin` row version on `bookings`.
- **Signed webhook.** HMAC-SHA256 over the raw bytes, compared in constant time. The secret
  comes from configuration (`Payments__WebhookSecret`), and startup fails if it is missing.
- **Hand-written outbox instead of MassTransit.** MassTransit v9 needs a commercial licence and
  v8 support ends with 2026. The outbox is about 150 lines here, and writing it shows the
  mechanics: same transaction, `FOR UPDATE SKIP LOCKED` (safe with several API instances),
  publisher confirms, and mark-after-confirm.
- **At-least-once, deduplicated.** The dispatcher can publish a message twice: if it crashes after
  the broker confirms but before its commit. The consumer's inbox table (`processed_messages`)
  makes the second delivery a no-op. The only remaining duplicate-email window is a crash between
  a successful SMTP send and the inbox commit. That's the honest limit without a transactional
  mail provider.
- **A failed payment** cancels the booking and frees the seat. No email is sent.

## Integration tests (12, all passing)

New in `PaymentTests` (Testcontainers: Postgres, Redis, RabbitMQ, Mailpit):

- a successful callback confirms the booking and exactly one email arrives in Mailpit
- 50 concurrent identical callbacks: all 200, 49 replayed, 1 payment, 1 outbox row, 1 email
- same key with a different body: 422
- invalid signature: 401, nothing written
- failed payment: booking Cancelled, seat Available, no outbox message
- the consumer ignores a redelivered message id

## Not done yet (on purpose)

- Unpaid `PendingPayment` bookings don't expire yet. A sweep like the hold expiry job would
  cancel them after N minutes.
- The email consumer runs inside the API process. In production it would be a separate worker.
