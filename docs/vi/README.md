# Hệ thống đặt vé (Ticket Booking System)

> Bản tiếng Việt. Bản tiếng Anh: [README.md](../../README.md)

Một API đặt vé sự kiện được xây dựng quanh một câu hỏi: **chuyện gì xảy ra khi 500 người cùng đặt
một ghế vào cùng một thời điểm, rồi cổng thanh toán gửi lại callback 500 lần?**

.NET 6 · ASP.NET Core Minimal API · EF Core 6 + Npgsql · PostgreSQL 17 · Redis · RabbitMQ · Mailpit · k6 · Testcontainers · Docker Compose · GitHub Actions

> **Đây là nhánh .NET 6 / C# 10.** Thiết kế Decorator và hành vi giống bản .NET 10.
> Những chỗ phải đổi nằm ở [dotnet6.md](dotnet6.md). .NET 6 đã hết hỗ trợ từ 12/11/2024, nên dự án mới hãy dùng bản .NET 10.

## Kết quả tóm tắt

Các số đo dưới đây lấy trên bản .NET 10.

| Vấn đề | Trước | Sau |
|---|---|---|
| 500 request đặt cùng một ghế | **10/13 lần chạy bị đặt trùng**, có lần 221 booking cho 1 ghế | 0 đặt trùng trong 30/30 lần chạy (optimistic, pessimistic, Redis hold) |
| Cách nào nhanh nhất? | - | p95: Redis hold **34 ms**, optimistic `xmin` **126 ms**, pessimistic `FOR UPDATE` **462 ms** |
| 500 callback thanh toán giống hệt nhau cùng lúc | tới 260 lỗi `409` sai mỗi lần (k6 phát hiện) | **1 payment, 1 email**, 500 × `200` trong 10/10 lần |
| RabbitMQ chết đúng lúc thanh toán thành công | consumer bị treo sau khi restart (drill phát hiện) | thanh toán vẫn `200`, email tới **4–5 giây** sau khi broker sống lại |

Tài liệu chi tiết:
[Bước 1: baseline](step1-baseline.md) ·
[Bước 2: xử lý đồng thời](step2-concurrency.md) ·
[Bước 3: thanh toán + outbox](step3-payments-outbox.md) ·
[Decorator Pattern](decorator-pattern.md) ·
[Khác biệt trên .NET 6](dotnet6.md) ·
[Câu chuyện phỏng vấn](interview-story.md)

## Kiến trúc

```mermaid
flowchart LR
    client([Người dùng]) -->|giữ ghế / đặt ghế| api[Booking API<br/>ASP.NET Core]
    provider([Cổng thanh toán]) -->|callback có chữ ký<br/>Idempotency-Key| api

    api -->|SET NX EX 600| redis[(Redis<br/>giữ ghế)]
    api -->|EF Core<br/>xmin / FOR UPDATE| pg[(PostgreSQL<br/>ghế, booking, payment,<br/>outbox, inbox)]

    subgraph workers [Dịch vụ nền]
        dispatcher[Outbox dispatcher<br/>FOR UPDATE SKIP LOCKED]
        consumer[Email consumer<br/>chống trùng bằng inbox]
        expiry[Quét hold hết hạn]
    end

    pg --> dispatcher -->|publisher confirms| mq[[RabbitMQ<br/>booking.events]]
    mq -->|email.booking-confirmed| consumer -->|SMTP| mail[(Mailpit)]
    consumer --> pg
    expiry --> pg
```

Bên trong API, các mối quan tâm cắt ngang (giữ ghế, idempotency, chữ ký, log, metrics) được tách bằng
**Decorator Pattern**. Xem [decorator-pattern.md](decorator-pattern.md).

```
Đặt chỗ:     Metrics → Logging → HoldAware → { Optimistic | Pessimistic }
Thanh toán:  SignatureVerification → Idempotency → PaymentCallbackProcessor
```

## Phòng thủ nhiều lớp

| Lớp | Chống lại | Ở đâu |
|---|---|---|
| Redis `SET NX EX` | 499 người thua vẫn đập vào DB | `Infrastructure/SeatHoldStore.cs`, `HoldAwareBookingDecorator` |
| Row version `xmin` (optimistic) | lost update trên ghế và booking | `OptimisticBookingService` |
| `SELECT ... FOR UPDATE` (pessimistic) | như trên, bằng cách xếp hàng | `PessimisticBookingService` |
| Unique partial index `ux_bookings_seat_active` | bất kỳ đường code nào tạo booking thứ hai | migration `Step2_*` |
| Unique `ux_payments_idempotency_key` + hash body | callback lặp lại hoặc bị sửa | `IdempotencyDecorator` |
| Unique `ux_payments_booking_succeeded` | trả tiền 2 lần cho 1 booking bằng 2 key khác nhau | migration `Step3_*` |
| Transactional outbox | "booking đã xác nhận nhưng mất sự kiện" | `Messaging/Outbox*.cs` |
| Bảng inbox | gửi email trùng khi message bị giao lại | `BookingConfirmedEmailConsumer` |
| Chữ ký HMAC-SHA256 | callback giả mạo | `SignatureVerificationDecorator` |

## Chạy thử

```bash
docker compose up -d --build     # API :8080 · Mailpit :8025 · RabbitMQ UI :15672 (guest/guest)
curl localhost:8080/api/v1/events/11111111-1111-1111-1111-111111111111/seats
```

Hoặc chạy API từ Rider / Visual Studio, còn hạ tầng chạy trong Docker:

```bash
docker compose up -d postgres redis rabbitmq mailpit
dotnet run --project src/Booking.Api      # cần .NET 6 SDK; Swagger UI ở http://localhost:5232/swagger
```

### Test và load test

```bash
dotnet test                                   # 19 test (12 integration + 7 unit), cần Docker

./loadtests/run.sh naive 10                   # 500 request đặt 1 ghế, chạy 10 lần
./loadtests/run.sh optimistic 10              # hoặc: pessimistic | hold
docker run --rm --network host -v $PWD/loadtests:/scripts grafana/k6 run /scripts/callback-storm.js
./loadtests/outage-drill.sh                   # tắt RabbitMQ giữa lúc thanh toán, kiểm tra email vẫn tới
```

Trên Windows không có bash:
`docker compose --profile loadtest run --rm -e ENDPOINT=optimistic k6 run /scripts/double-booking.js`

### CI (GitHub Actions)

Mỗi lần push hoặc mở PR:
1. `dotnet build -warnaserror` và chạy toàn bộ test
2. `docker compose up --build`, chạy k6 (100 VU) với optimistic, pessimistic, hold, bài "bão retry"
   thanh toán, và drill tắt RabbitMQ

Ngưỡng (threshold) của k6 làm CI đỏ nếu có đặt trùng, thanh toán thừa, thiếu email, hoặc lỗi 5xx.

## API

| Method | Đường dẫn | Ghi chú |
|---|---|---|
| GET | `/api/v1/events` | |
| GET | `/api/v1/events/{eventId}/seats` | |
| POST | `/api/v1/seats/{seatId}/hold` | body `{ "userId": "..." }`, giữ ghế 10 phút trong Redis |
| DELETE | `/api/v1/seats/{seatId}/hold?userId=...` | bỏ giữ ghế |
| POST | `/api/v1/optimistic/seats/{seatId}/book` | row version `xmin`; xung đột trả 409 |
| POST | `/api/v1/pessimistic/seats/{seatId}/book` | `SELECT ... FOR UPDATE` |
| POST | `/api/v1/naive/seats/{seatId}/book` | **cố ý có race condition**, giữ lại để so sánh |
| POST | `/api/v1/payments/callback` | header `Idempotency-Key` + `X-Signature` (hex HMAC-SHA256 của raw body) |
| POST | `/api/v1/admin/reset` · `GET /api/v1/admin/stats` | hỗ trợ test, chỉ ở Development |
| POST | `/api/v1/admin/expire-holds` · `/api/v1/admin/sign-callback` | hỗ trợ test, chỉ ở Development |

Booking bắt đầu ở trạng thái `PendingPayment`. Callback thành công sẽ xác nhận booking và gửi email
qua outbox. Callback thất bại sẽ huỷ booking và trả ghế lại. Dữ liệu mẫu có 1 sự kiện
(`11111111-1111-1111-1111-111111111111`) với 200 ghế (hàng A đến J, mỗi hàng 20 ghế). Ghế A1 là
`00000000-0000-0000-0001-000000000001`.

Cấu hình ngoài Development: `ConnectionStrings__Postgres`, `ConnectionStrings__Redis`, `RabbitMq__*`,
`Email__*`, và `Payments__WebhookSecret` (bắt buộc, tối thiểu 16 ký tự).

## Cấu trúc thư mục

```
src/Booking.Api/
  Domain/                     entity
  Data/                       DbContext, migration, seed data
  Features/Booking/Services/  IBookingService, 2 chiến lược, 3 decorator
  Features/Payments/Handling/ IPaymentCallbackHandler, processor, 2 decorator
  Features/...                Events, Holds, Admin
  Infrastructure/             kho giữ ghế Redis
  Messaging/                  outbox, dispatcher, kết nối RabbitMQ, email consumer
tests/Booking.Api.Tests/      integration test (Testcontainers) + Unit/ (decorator)
loadtests/                    script k6, run.sh, outage-drill.sh
docs/  docs/vi/               tài liệu tiếng Anh và tiếng Việt
```

## Giới hạn hiện tại

- Booking `PendingPayment` chưa thanh toán chưa tự hết hạn. Cần một job quét giống job quét hold.
- Email consumer chạy chung process với API. Môi trường thật nên tách thành worker riêng.
- Vẫn còn một khe gửi email trùng: process chết sau khi gửi SMTP thành công nhưng trước khi commit inbox.
- Số đo latency lấy trên một VM. Hãy so sánh các cách với nhau, không so với production.
