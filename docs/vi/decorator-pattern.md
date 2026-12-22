# Decorator Pattern trong dự án

## Vấn đề trước khi refactor

Ở bước 2 và 3, mỗi endpoint tự làm mọi việc trong một hàm dài:

- `OptimisticAsync` / `PessimisticAsync`: kiểm tra hold trong Redis, kiểm tra trạng thái ghế, ghi DB, bắt exception, giải phóng hold.
- `PaymentCallbackEndpoints.HandleAsync`: xác thực chữ ký, tra `Idempotency-Key`, parse body, áp dụng thanh toán, ghi outbox, xử lý race condition.

Hậu quả: logic nghiệp vụ lẫn với các "mối quan tâm cắt ngang" (cross-cutting concerns) như hold, idempotency, bảo mật, logging. Muốn thêm metrics thì phải sửa cả hai endpoint. Muốn test riêng logic idempotency thì phải dựng cả Postgres.

## Ý tưởng của Decorator

> Bọc một đối tượng bằng một đối tượng khác **cùng interface**, để thêm hành vi **trước và/hoặc sau** lời gọi, mà không sửa đối tượng gốc.

```
Client ──> Decorator A ──> Decorator B ──> Concrete Component
           (trước/sau)     (trước/sau)     (logic chính)
```

Bốn vai trò:

| Vai trò | Trong dự án |
|---|---|
| **Component** (interface) | `IBookingService`, `IPaymentCallbackHandler` |
| **Concrete Component** (logic chính) | `OptimisticBookingService`, `PessimisticBookingService`, `PaymentCallbackProcessor` |
| **Decorator** (cùng interface, giữ tham chiếu `inner`) | `HoldAwareBookingDecorator`, `LoggingBookingDecorator`, `MetricsBookingDecorator`, `IdempotencyDecorator`, `SignatureVerificationDecorator` |
| **Client** | các endpoint Minimal API |

## 1. Đặt chỗ (Booking)

```mermaid
flowchart LR
    ep[Endpoint] --> m[MetricsBookingDecorator<br/>đếm lượt + đo thời gian]
    m --> l[LoggingBookingDecorator<br/>log kết quả]
    l --> h[HoldAwareBookingDecorator<br/>quy tắc giữ ghế Redis]
    h --> o[OptimisticBookingService<br/>xmin]
    h -.-> p[PessimisticBookingService<br/>FOR UPDATE]
```

Hai chiến lược đồng thời (optimistic, pessimistic) là hai **Concrete Component** thay thế được cho nhau. Cả hai dùng chung một chồng decorator:

| Decorator | Trước khi gọi `inner` | Sau khi gọi `inner` |
|---|---|---|
| `MetricsBookingDecorator` | bấm giờ | tăng counter `booking.attempts{strategy,outcome}`, ghi histogram `booking.duration` |
| `LoggingBookingDecorator` | bấm giờ | log `Information` khi đặt được, `Debug` khi bị từ chối |
| `HoldAwareBookingDecorator` | người khác đang giữ ghế → trả `SeatHeld` ngay, **không chạm DB**; mình giữ ghế → đặt `HoldVerified = true` | đặt thành công → giải phóng hold |

**Mặc định an toàn:** nếu bỏ `HoldAwareBookingDecorator`, `HoldVerified` luôn là `false`, nên ghế đang `Held` không bao giờ đặt được. Quên gắn decorator chỉ làm hệ thống khắt khe hơn, không làm nó sai.

Ghép chồng decorator (viết tay để thấy rõ pattern), trong `BookingServiceFactory.cs`:

```csharp
IBookingService service = core;                                   // Optimistic hoặc Pessimistic
service = new HoldAwareBookingDecorator(service, _holds);
service = new LoggingBookingDecorator(service, strategy, _log);
service = new MetricsBookingDecorator(service, strategy, _metrics);
```

.NET 6 chưa có keyed services (chỉ có từ .NET 8). Vì vậy endpoint nhận `IBookingServiceFactory` và gọi
`Create("optimistic")` hoặc `Create("pessimistic")`. Factory trả về chiến lược đã được bọc đủ decorator.

## 2. Thanh toán (Payment callback)

```mermaid
flowchart LR
    ep[Endpoint<br/>đọc header + raw body] --> s[SignatureVerificationDecorator<br/>HMAC-SHA256]
    s --> i[IdempotencyDecorator<br/>Idempotency-Key]
    i --> c[PaymentCallbackProcessor<br/>payment + booking + outbox<br/>trong 1 transaction]
```

| Decorator | Trước | Sau |
|---|---|---|
| `SignatureVerificationDecorator` (ngoài cùng) | sai chữ ký → `401`, **không chạy gì thêm** | - |
| `IdempotencyDecorator` | key đã có → trả lại kết quả cũ (`Idempotent-Replayed: true`), hoặc `422` nếu body khác | `inner` báo `BookingNotPending` (thua race) → tra key lần nữa; nếu một request giống hệt vừa commit thì trả lại kết quả đó thay vì `409` |

**Thứ tự quan trọng.** Chữ ký phải nằm **ngoài** idempotency. Nếu đảo lại, kẻ tấn công không có secret vẫn dò được key nào đã tồn tại (nhận `200`/`422` thay vì `401`).

Phần "sau" của `IdempotencyDecorator` chính là bản sửa cho lỗi race mà bài test k6 tìm ra ở bước 3. Trước đây nó là một khối `if` nằm lẫn trong endpoint. Giờ nó có tên, có chỗ riêng, và có lý do rõ ràng.

`PaymentCallbackProcessor` giờ chỉ biết một việc: áp dụng thanh toán. Nó không biết gì về chữ ký hay retry.

## Lợi ích đo được

| | Trước | Sau |
|---|---|---|
| Endpoint đặt chỗ | file 96 dòng, 2 hàm lặp logic hold | file 40 dòng, 1 hàm map kết quả sang HTTP |
| Endpoint thanh toán | file 134 dòng trộn 5 trách nhiệm | file 69 dòng chỉ lo HTTP + 3 lớp, mỗi lớp một trách nhiệm |
| Thêm metrics | sửa mọi endpoint | thêm 1 decorator, sửa 1 dòng đăng ký |
| Test logic hold / chữ ký | cần Postgres + Redis (Testcontainers) | unit test với fake `inner`, không cần container (`tests/.../Unit/DecoratorTests.cs`) |
| Hành vi | | **không đổi**: 12 integration test cũ vẫn xanh, k6 vẫn 0 double booking, 1 payment, 1 email |

Tổng số test: 19 (12 integration + 6 unit cho decorator + 1 unit cho `UuidV7`).

## Khi nào **không** nên dùng Decorator

- Khi thứ tự giữa các lớp không rõ ràng hoặc thay đổi theo từng request. Lúc đó pipeline/middleware có điều kiện hợp hơn.
- Khi chỉ có một lớp bọc và không bao giờ có lớp thứ hai: một lời gọi hàm là đủ.
- Với các mối quan tâm ở tầng HTTP (CORS, auth cho toàn app), hãy dùng ASP.NET Core middleware hoặc endpoint filter, vì đó cũng là Decorator nhưng do framework cung cấp.

## Câu hỏi phỏng vấn thường gặp

**Decorator khác Proxy thế nào?**
Cấu trúc giống nhau. Khác nhau ở mục đích: Proxy **kiểm soát truy cập** tới đối tượng (lazy load, remote, phân quyền), còn Decorator **thêm hành vi** và thường được xếp chồng nhiều lớp. `SignatureVerificationDecorator` nằm ở ranh giới, vì nó vừa thêm hành vi vừa chặn truy cập.

**Khác Chain of Responsibility?**
Trong Chain, mỗi mắt xích có thể **tự xử lý và dừng chuỗi**. Decorator thường **luôn gọi `inner`** và chỉ thêm việc xung quanh. Ở đây `HoldAware` và `Signature` đôi khi dừng sớm, nên chúng mượn một chút tinh thần của Chain. Điều đó chấp nhận được khi việc dừng là quy tắc nghiệp vụ rõ ràng.

**Sao không dùng Scrutor `services.Decorate<>()`?**
Hoàn toàn được, và trong dự án thật mình sẽ cân nhắc. Ở đây ghép tay để người đọc thấy ngay thứ tự các lớp, không cần biết thêm thư viện. Vì phải chọn chiến lược theo tên lúc chạy, ghép tay trong factory cũng rõ ràng hơn.

**ASP.NET Core có dùng Decorator không?**
Có: middleware pipeline, `DelegatingHandler` của `HttpClient`, `IEndpointFilter`, `Stream` lồng nhau (`GZipStream(BufferedStream(FileStream))`) đều là Decorator.
