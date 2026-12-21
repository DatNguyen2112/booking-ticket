# Câu chuyện phỏng vấn

Một dự án bao trọn xử lý đồng thời, transaction, messaging, design pattern và testing, kèm số liệu thật.

## Bản 30 giây

> "Em xây một API đặt vé bằng .NET và viết bài test k6 bắn 500 request đặt cùng một ghế vào cùng một
> thời điểm. Bản kiểm-tra-rồi-ghi ngây thơ bị đặt trùng 10/13 lần chạy, có lần 221 booking cho một ghế.
> Em sửa theo 3 cách và đo từng cách. Optimistic với `xmin` của Postgres đạt p95 126 ms. Pessimistic
> `SELECT ... FOR UPDATE` là 462 ms, vì mọi request phải xếp hàng trên một row lock. Redis `SET NX`
> đặt phía trước chỉ mất 34 ms, vì 499 người thua không chạm vào database. Sau đó em làm callback thanh
> toán idempotent và thêm transactional outbox, để email xác nhận vẫn tới kể cả khi RabbitMQ chết.
> Cuối cùng em tách các mối quan tâm cắt ngang bằng Decorator Pattern. Load test và drill tắt broker
> mỗi cái bắt được một lỗi mà test thường bỏ sót."

## Bản STAR

**Situation (Bối cảnh).** Bán vé là bài toán "dòng nóng" kinh điển: ai cũng muốn cùng một ghế lúc mở
bán, và cổng thanh toán gửi lại webhook rất hăng.

**Task (Nhiệm vụ).** Đảm bảo một ghế chỉ bán một lần, một khoản thanh toán chỉ áp dụng một lần, và email
xác nhận không bao giờ mất. Chứng minh cả ba dưới tải thật, không chỉ trên lý thuyết.

**Action (Hành động).**
1. Làm bản ngây thơ trước, viết bài test k6 (500 VU, mỗi VU 1 request, 1 ghế), và một endpoint admin
   đếm số ghế bị đặt trùng. Đó là số liệu "trước".
2. Thêm 3 cách sửa sau các endpoint riêng để so sánh trên cùng bài test: row version `xmin`,
   `FOR UPDATE`, và Redis `SET NX EX 600`. Giữ unique partial index bên dưới làm lưới an toàn.
3. Làm webhook thanh toán idempotent: `Idempotency-Key` với unique index, lưu hash body (cùng key khác
   body thì 422), và chữ ký HMAC.
4. Tự viết transactional outbox: dòng sự kiện commit cùng booking, dispatcher dùng
   `FOR UPDATE SKIP LOCKED` và publisher confirm. Consumer có bảng inbox để message giao lại không
   gửi email lần hai.
5. Refactor bằng **Decorator Pattern**: hai chiến lược đặt chỗ dùng chung chồng
   `Metrics → Logging → HoldAware`, còn thanh toán là `Signature → Idempotency → Processor`. Mỗi
   decorator unit test được một mình, không cần container.
6. Đưa vào CI: 18 test, rồi Docker Compose + k6 + drill tắt broker, đỏ build nếu có đặt trùng, thanh
   toán thừa hoặc thiếu email.

**Result (Kết quả).**

| | Trước | Sau |
|---|---|---|
| Đặt trùng (500 đồng thời, 1 ghế) | 10/13 lần, tới 220 booking thừa | 0 trong 30/30 lần |
| Callback thanh toán trùng (500 cùng lúc) | tới 260 lỗi 409 sai | 1 payment, 1 email, 10/10 lần |
| Broker chết lúc thanh toán | mất email (consumer treo) | email tới 4–5 giây sau khi broker sống lại |

## Hai lỗi do test tìm ra (rất hợp để kể khi bị hỏi sâu)

1. **TOCTOU trong idempotency.** Code kiểm tra "key này đã thấy chưa?" rồi mới đọc booking. Một retry
   commit xen giữa hai lần đọc làm các request sau thấy `Confirmed` và trả `409`. Dữ liệu vẫn đúng nhờ
   unique index, nhưng cổng thanh toán sẽ tiếp tục gửi lại. Cách sửa: tra key lần nữa trước khi trả
   xung đột (giờ là phần "sau" của `IdempotencyDecorator`). *Bài học: database đảm bảo tính đúng,
   nhưng hợp đồng API vẫn cần cẩn thận.*
2. **Consumer không gắn lại sau khi broker restart.** Kết nối dùng chung đã được tạo lại, nhưng consumer
   vẫn bám vào một channel đã chết. Cách sửa: chờ `ChannelShutdownAsync` rồi gắn lại, và tắt
   auto-recovery phía client để chỉ còn một đường kết nối lại. *Bài học: "nó tự kết nối lại" chẳng có
   nghĩa gì cho tới khi mình cố ý giết broker.*

## Câu hỏi thường gặp và trả lời ngắn

**Optimistic hay pessimistic, em sẽ chọn cái nào?**
Với "nhiều người mua, một ghế" thì optimistic: hầu hết request thua, và thua phải rẻ. Khi xung đột hiếm
nhưng retry đắt, hoặc khi một transaction phải đọc rồi cập nhật nhiều dòng nhất quán, thì pessimistic.
Thực tế em sẽ đặt Redis hold phía trước để database chỉ thấy người thắng.

**Sao dùng `xmin` mà không dùng cột `rowversion`?**
Postgres đã tự cập nhật `xmin` mỗi khi dòng thay đổi. Npgsql map nó bằng `IsRowVersion()`, nên không
cần thêm cột hay trigger. Đánh đổi: chỉ dùng được với Postgres, và nó đổi khi có bất kỳ update nào trên
dòng, đó cũng chính là điều mình muốn ở một concurrency token.

**Redis chết thì sao?**
Hold chỉ là đường tắt, không phải nguồn sự thật. Booking vẫn đi qua kiểm tra `xmin` và unique index, nên
tính đúng không phụ thuộc Redis, chỉ có latency phụ thuộc. Production thì em sẽ thêm circuit breaker để
vẫn đặt được chỗ khi không có hold.

**Outbox chẳng phải chỉ là "at-least-once" thêm bước à?**
Đúng, và có chủ đích. Exactly-once delivery không tồn tại giữa Postgres và RabbitMQ, nên thiết kế là
publish at-least-once cộng consumer idempotent (bảng inbox). Còn một khe thật: process chết giữa lúc gửi
SMTP thành công và lúc commit inbox có thể gửi trùng một email.

**Sao không dùng MassTransit?**
MassTransit v9 cần license thương mại, v8 hết hỗ trợ cuối 2026. Tự viết outbox mất khoảng 150 dòng và
em giải thích được mọi đảm bảo trong đó. Nếu team đã có license MassTransit thì em sẽ dùng EF Core
outbox của nó.

**Tại sao lại dùng Decorator ở đây?**
Hold, idempotency, chữ ký, log và metrics là các mối quan tâm cắt ngang. Trước đó chúng bị nhét chung
vào endpoint. Decorator cho phép mỗi thứ có một lớp riêng, xếp chồng theo thứ tự rõ ràng (chữ ký phải
ở ngoài idempotency để không lộ key), dùng chung cho cả hai chiến lược, và unit test riêng từng lớp.
Chi tiết ở [decorator-pattern.md](decorator-pattern.md).

**Decorator khác Proxy, Chain of Responsibility, Middleware thế nào?**
Proxy kiểm soát truy cập, Decorator thêm hành vi. Chain cho phép mỗi mắt xích tự dừng chuỗi, còn
Decorator thường luôn gọi `inner`. Middleware ASP.NET Core thực chất là Decorator ở tầng HTTP.

**Chạy nhiều instance API thì sao?**
Dispatcher dùng `FOR UPDATE SKIP LOCKED`, nên các instance chia nhau outbox mà không publish trùng một
dòng. Hold nằm trong Redis, và mọi bất biến đều do database đảm bảo, không phụ thuộc trạng thái trong RAM.

**Tiếp theo em sẽ làm gì?**
Cho booking chưa thanh toán tự hết hạn, tách consumer thành worker riêng, thêm OpenTelemetry trace
xuyên suốt API → outbox → RabbitMQ → consumer (metrics decorator đã có sẵn `Meter`), và thêm bài load
test phân tán (nhiều người, nhiều ghế) để so sánh throughput thay vì chỉ hành vi trên dòng nóng.
