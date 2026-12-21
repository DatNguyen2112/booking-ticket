# Bước 1: Baseline (kiểm tra rồi mới ghi, kiểu ngây thơ)

**Endpoint:** `POST /api/v1/naive/seats/{seatId}/book`
**Test:** `loadtests/double-booking.js`: 500 virtual user, mỗi user 1 request, tất cả cùng đặt ghế A1, bắn cùng lúc.
**Hệ thống đúng:** đúng 1 booking (201) và 499 lần từ chối (409).

## Kết quả (20/12/2026, 13 lần chạy)

| Lần | Số booking cho 1 ghế | Booking thừa (đặt trùng) | Lỗi | p95 |
|----:|---:|---:|---:|---:|
| 1 | 221 | 220 | 0 | 1155 ms* |
| 2 | 67 | 66 | 0 | 430 ms |
| 3 | 1 | 0 | 0 | 227 ms |
| 4 | 22 | 21 | 0 | 213 ms |
| 5 | 49 | 48 | 0 | 261 ms |
| 6 | 103 | 102 | 0 | 356 ms |
| 7 | 1 | 0 | 0 | 138 ms |
| 8 | 107 | 106 | 0 | 329 ms |
| 9 | 1 | 0 | 0 | 121 ms |
| 10 | 102 | 101 | 0 | 354 ms |
| 11 | 2 | 1 | 0 | 122 ms |
| 12 | 155 | 154 | 0 | 484 ms |
| 13 | 1 | 0 | 0 | 142 ms |

\* lần chạy đầu sau khi khởi động (JIT và connection pool còn lạnh).

**10/13 lần chạy bị đặt trùng ghế, nhiều nhất 221 booking cho một ghế.**
3 lần "sạch" cũng quan trọng không kém: lỗi phụ thuộc vào thời điểm, nên test tay sẽ không thấy.
Nó chỉ lộ ra khi có tải đồng thời thật.

Môi trường: API chạy bằng `dotnet` (Release) trên host, PostgreSQL 17 trong Docker, k6 trong Docker
dùng host network, tất cả trên một VM Linux. Latency tuyệt đối trên máy bạn sẽ khác. Điều cần nhìn là
số lần đặt trùng.

## Vì sao bị lỗi

```
Request A: SELECT ghế -> Available
Request B: SELECT ghế -> Available      <- cả hai đều qua bước kiểm tra
Request A: UPDATE ghế = Booked; INSERT booking
Request B: UPDATE ghế = Booked; INSERT booking   <- booking thứ hai, không có lỗi nào
```

Không có gì chặn lần ghi thứ hai: không lock, không row version, không unique constraint trên
`bookings.seat_id`. Bước 2 sửa lỗi này theo 3 cách và chạy lại đúng bài test này.
