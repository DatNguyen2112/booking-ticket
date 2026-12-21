# Bước 2: Sửa race condition

Cùng bài test với bước 1: 500 virtual user, mỗi user 1 request, tất cả cùng đặt ghế A1.
Mỗi cách chạy 10 lần. Tiêu chí đạt: **đúng 1 người thắng, 499 lần 409 sạch sẽ, 0 lỗi.**

## Kết quả (20/12/2026)

| Cách | Endpoint | Số lần đạt | Đặt trùng | Lỗi 500 | p95 (trung vị 10 lần) |
|---|---|---:|---:|---:|---:|
| Baseline bước 1 (không có unique index) | `naive` | 3/13 | tới **220 booking thừa** | 0 | ~230 ms |
| Naive + chỉ có unique index | `naive` | 3/10 | 0 | tới **152 mỗi lần** | 141 ms |
| Optimistic (row version `xmin`) | `optimistic` | **10/10** | 0 | 0 | **126 ms** |
| Pessimistic (`SELECT ... FOR UPDATE`) | `pessimistic` | **10/10** | 0 | 0 | 462 ms |
| Redis hold (`SET NX EX 600`) | `hold` | **10/10** | không áp dụng (đúng 1 hold) | 0 | **34 ms** |

p95 từng lần (ms):

- naive + index: 138, 109, 190, 380, 113, 438, 84, 144, 83, 335 (lỗi mỗi lần: 17, 6, 28, 84, 0, 152, 0, 22, 0, 150)
- optimistic: 124, 271, 100, 229, 128, 144, 185, 116, 95, 104
- pessimistic: 1460 (lần đầu sau restart), 724, 480, 479, 337, 361, 295, 469, 455, 381
- hold: 26, 27, 107, 36, 27, 55, 46, 31, 37, 21

## Mỗi lớp làm gì

1. **Unique partial index** `ux_bookings_seat_active` trên `bookings(SeatId) WHERE Status <> Cancelled`.
   Database từ chối booking active thứ hai dù code làm gì đi nữa. Nó biến dữ liệu hỏng âm thầm thành
   lỗi, nhưng người dùng vẫn thấy 500. Đây là lưới an toàn, không phải cách sửa.
2. **Optimistic concurrency.** `Seat.Version` map vào cột hệ thống `xmin` của Postgres (`IsRowVersion()`),
   nên EF Core sinh `UPDATE seats ... WHERE "Id" = @id AND xmin = @original`. Người thua cập nhật được
   0 dòng, nhận `DbUpdateConcurrencyException`, và API trả 409. Không giữ lock nào, nên thua rất nhanh.
3. **Pessimistic locking.** `SELECT *, xmin FROM seats WHERE "Id" = @id FOR UPDATE` trong transaction.
   Cả 500 request xếp hàng trên một row lock và chạy lần lượt. Luôn đúng, nhưng trên một dòng "nóng"
   thì hàng đợi hiện thẳng vào latency, nên chậm hơn khoảng 3,7 lần.
4. **Redis seat hold.** `SET hold:seat:{id} {userId} NX EX 600` là nguyên tử, nên đúng một người lấy
   được key và 499 người còn lại bị từ chối **mà không chạm vào Postgres**. Key tự hết hạn sau 10 phút,
   và `HoldExpiryService` quét Postgres mỗi 30 giây để trả các ghế `Held` đã hết hạn về `Available`.
   Việc giải phóng dùng Lua compare-and-delete, để một request chậm không xoá nhầm hold mới của người khác.

## Bài học (phiên bản phỏng vấn)

- Lỗi chỉ xuất hiện khi có đồng thời, và không phải lần nào cũng xuất hiện (10/13). Test tay sẽ không
  bao giờ bắt được. Bài test k6 bắt được, và giờ nó canh để lỗi không quay lại.
- **Optimistic thắng với kịch bản "nhiều người, một ghế"**: hầu như ai cũng thua, và thua phải rẻ.
  Pessimistic bắt mọi người thua xếp hàng chờ lock chỉ để nghe câu "hết rồi".
- Pessimistic vẫn có chỗ dùng: khi xung đột hiếm nhưng retry tốn kém, hoặc khi một transaction phải đọc
  rồi cập nhật nhiều dòng một cách nhất quán.
- **Lợi ích lớn nhất là ở kiến trúc.** Đặt Redis hold phía trước, database chỉ còn thấy đúng một người
  thực sự lấy được ghế.
- Vẫn giữ unique index. Phòng thủ nhiều lớp chỉ tốn một index.

## Integration test

`tests/Booking.Api.Tests` (xUnit + Testcontainers với Postgres 17 và Redis 7, chạy bằng `dotnet test`):

- 100 request optimistic đồng thời: đúng 1 thành công, 99 xung đột
- 100 request pessimistic đồng thời: đúng 1 thành công, 99 xung đột
- endpoint naive: unique index giữ database ở đúng 1 booking active
- 100 request giữ ghế đồng thời: đúng 1 người thắng
- ghế đang được giữ: chỉ người giữ mới đặt được
- hold hết hạn: job quét trả ghế lại và người khác giữ được
