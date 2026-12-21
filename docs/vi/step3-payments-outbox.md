# Bước 3: Thanh toán idempotent và email không bao giờ mất

Hai cam kết:

1. **Một khoản thanh toán chỉ được áp dụng đúng một lần**, dù cổng thanh toán gửi lại callback bao nhiêu lần.
2. **"Booking đã xác nhận" luôn dẫn tới email**, kể cả khi RabbitMQ đang chết đúng lúc đó.

## Luồng xử lý

```
POST /optimistic/seats/{id}/book      -> booking PendingPayment, ghế Booked
                                          |
cổng TT --POST /payments/callback-->   SignatureVerificationDecorator: kiểm tra X-Signature
           Idempotency-Key: pay-...       |
                                        IdempotencyDecorator: key đã có? -> trả lại kết quả cũ (200, Idempotent-Replayed: true)
                                          |                                hoặc 422 nếu body khác
                                          |
                                        PaymentCallbackProcessor, MỘT transaction:
                                              INSERT payments (unique idempotency key)
                                              UPDATE bookings SET Confirmed (row version xmin)
                                              INSERT outbox_messages (BookingConfirmed)
                                                  |
OutboxDispatcher (mỗi 1 giây) ------------------ SELECT ... FOR UPDATE SKIP LOCKED
                                                  publish có publisher confirm -> RabbitMQ
                                                  chỉ đánh dấu ProcessedAt sau khi broker xác nhận
                                                  |
BookingConfirmedEmailConsumer <-- queue email.booking-confirmed
    INSERT processed_messages (message id)  <- giao lại? unique violation -> ack, bỏ qua
    gửi email qua SMTP (Mailpit)
    COMMIT, ACK
```

## Kết quả (21/12/2026)

### "Bão retry": 500 callback có chữ ký giống hệt nhau cùng lúc (`loadtests/callback-storm.js`)

| Lần | 200 OK | Replay | Lỗi | Payment | Email | p95 |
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

\* lần đầu sau khi khởi động.

**Load test tìm ra race condition thứ hai.** Bản đầu tiên kiểm tra key, rồi mới đọc booking. Nếu một
request giống hệt commit xen vào giữa hai bước đó, request sau thấy booking đã `Confirmed` và trả
`409 booking_not_pending` thay vì trả lại kết quả cũ. Lỗi xảy ra 3/5 lần chạy, 35 đến 260 lần 409 sai
mỗi lần. Dữ liệu vẫn đúng (1 payment, 1 email) nhờ unique index, nhưng cổng thanh toán thật sẽ coi các
callback đó là thất bại và tiếp tục gửi lại. Cách sửa: trước khi trả xung đột, tra key lần nữa và trả
lại kết quả nếu giờ key đã có. Sau khi refactor, logic này nằm ở phần "sau" của `IdempotencyDecorator`.
Sau khi sửa: 10/10 lần sạch.

### Drill tắt broker (`loadtests/outage-drill.sh`)

Tắt RabbitMQ, gửi callback thanh toán, rồi bật RabbitMQ lại.

| Lần | Thời gian tắt | Callback lúc tắt | Outbox lúc tắt | Email sau khi bật lại |
|---:|---:|---|---|---|
| 1 | 20 s | 200 OK, booking Confirmed | 1 pending, 0 email | tới sau **4 s** |
| 2 | 10 s | 200 OK, booking Confirmed | 1 pending, 0 email | tới sau **5 s** |
| 3 | 10 s | 200 OK, booking Confirmed | 1 pending, 0 email | tới sau **5 s** |

Lần drill đầu tiên cũng tìm ra một lỗi: sau khi broker restart, consumer vẫn bám vào một channel đã
chết và email không bao giờ tới (drill bỏ cuộc sau 90 giây). Giờ consumer chờ `ChannelShutdownAsync`
và gắn lại, còn auto-recovery phía client được tắt, nên chỉ còn một đường kết nối lại.

## Quyết định thiết kế

- **Idempotency nằm ở database.** `ux_payments_idempotency_key` phân xử giữa các request giống hệt
  nhau chạy đồng thời. Bước tra cứu trước chỉ là đường tắt cho các retry đến muộn.
- **Cùng key, khác body thì trả 422.** SHA-256 của body được lưu cùng payment, nên replay phải khớp
  tuyệt đối. Điều này bắt được lỗi client dùng lại key.
- **Mỗi booking chỉ một payment thành công**, kể cả với key khác:
  `ux_payments_booking_succeeded` cộng row version `xmin` trên `bookings`.
- **Webhook có chữ ký.** HMAC-SHA256 trên raw bytes, so sánh constant-time. Secret lấy từ cấu hình
  (`Payments__WebhookSecret`), và app không khởi động nếu thiếu.
- **Tự viết outbox thay vì dùng MassTransit.** MassTransit v9 cần license thương mại, còn v8 hết hỗ trợ
  cuối 2026. Outbox ở đây khoảng 150 dòng, và tự viết cho thấy rõ cơ chế: cùng transaction,
  `FOR UPDATE SKIP LOCKED` (chạy an toàn với nhiều instance API), publisher confirm, đánh dấu sau khi
  được xác nhận.
- **At-least-once, có chống trùng.** Dispatcher có thể publish một message hai lần, nếu nó chết sau khi
  broker xác nhận nhưng trước khi commit. Bảng inbox của consumer (`processed_messages`) biến lần giao
  thứ hai thành không làm gì. Khe gửi email trùng duy nhất còn lại là process chết giữa lúc gửi SMTP
  thành công và lúc commit inbox. Đó là giới hạn thật nếu không có nhà cung cấp mail hỗ trợ transaction.
- **Thanh toán thất bại** sẽ huỷ booking và trả ghế lại. Không gửi email.

## Integration test

Trong `PaymentTests` (Testcontainers: Postgres, Redis, RabbitMQ, Mailpit):

- callback thành công xác nhận booking và đúng một email tới Mailpit
- 50 callback giống hệt nhau đồng thời: tất cả 200, 49 replay, 1 payment, 1 dòng outbox, 1 email
- cùng key khác body: 422
- sai chữ ký: 401, không ghi gì
- thanh toán thất bại: booking Cancelled, ghế Available, không có message outbox
- consumer bỏ qua message id bị giao lại

## Chưa làm (có chủ đích)

- Booking `PendingPayment` chưa thanh toán chưa tự hết hạn. Một job quét giống job quét hold sẽ huỷ
  chúng sau N phút.
- Email consumer chạy trong process của API. Môi trường thật nên tách thành worker riêng.
