# Decorator Pattern trên .NET 6

Nhánh này chuyển bản .NET 10 về **.NET 6 / C# 10**. Thiết kế Decorator giữ nguyên: cùng interface,
cùng decorator, cùng thứ tự bọc. Xem [decorator-pattern.md](decorator-pattern.md).

> .NET 6 đã hết hỗ trợ từ 12/11/2024 và không còn bản vá bảo mật. Chỉ nên dùng nhánh này khi bắt buộc phải chạy .NET 6.

## Decorator viết bằng C# 10

C# 10 không có primary constructor, nên mỗi decorator khai báo field và constructor rõ ràng:

```csharp
public sealed class HoldAwareBookingDecorator : IBookingService
{
    private readonly IBookingService _inner;
    private readonly ISeatHoldStore _holds;

    public HoldAwareBookingDecorator(IBookingService inner, ISeatHoldStore holds)
    {
        _inner = inner;
        _holds = holds;
    }

    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct) { /* trước → _inner → sau */ }
}
```

## Những chỗ phải thay

| Bản .NET 10 | Trên .NET 6 | Lý do |
|---|---|---|
| Keyed services, `[FromKeyedServices]` | `IBookingServiceFactory.Create(strategy)` | có từ .NET 8 |
| `ExecuteUpdateAsync` / `ExecuteDeleteAsync` | `ExecuteSqlInterpolatedAsync` (vẫn dùng tham số, không ghép chuỗi) | có từ EF Core 7 |
| `IsRowVersion()` cho `xmin` | map cột `xmin` kiểu `xid` bằng tay | có từ Npgsql 7 |
| `IMeterFactory` | `new Meter(...)` trong `BookingMetrics` | có từ .NET 8 |
| `TimeProvider` có sẵn | package `Microsoft.Bcl.TimeProvider` | có từ .NET 8 |
| `Guid.CreateVersion7()` | `UuidV7.NewGuid()` tự viết, có test | có từ .NET 9 |
| `MapGroup`, `WithSummary` | đường dẫn đầy đủ, `SwaggerOperationAttribute` | có từ .NET 7 |
| `AddOpenApi()` | Swashbuckle, Swagger UI ở `/swagger` | có từ .NET 9 |
| Primary constructor, `[]`, `"""`, `required` | cú pháp C# 10 | có từ C# 11 và 12 |
| `BookingSystem.slnx` | `BookingSystem.sln` | SDK 6 không đọc được `.slnx` |

Tên bảng, tên migration và schema không đổi. `global.json` khoá SDK ở 6.0.x.

Một số package được giữ ở phiên bản cũ hơn: MailKit 4.15.1, Testcontainers 4.12.0, RabbitMQ.Client 7.1.2.
Bản mới nhất của chúng kéo theo các thư viện không còn hỗ trợ .NET 6.
