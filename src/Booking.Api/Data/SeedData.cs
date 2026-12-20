using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Data;

public static class SeedData
{
    // Fixed id so load tests can target a known event.
    public static readonly Guid DemoEventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public const int Rows = 10;
    public const int SeatsPerRow = 20;

    public static async Task EnsureSeededAsync(BookingDbContext db, CancellationToken ct = default)
    {
        if (await db.Events.AnyAsync(e => e.Id == DemoEventId, ct)) return;

        var ev = new Event
        {
            Id = DemoEventId,
            Name = "Demo Concert",
            StartsAt = DateTimeOffset.UtcNow.AddDays(30)
        };

        for (var r = 0; r < Rows; r++)
        {
            var row = ((char)('A' + r)).ToString();
            for (var n = 1; n <= SeatsPerRow; n++)
            {
                ev.Seats.Add(new Seat
                {
                    Id = SeatId(r, n),
                    Row = row,
                    Number = n,
                    Price = r < 3 ? 150m : 80m,
                    Status = SeatStatus.Available
                });
            }
        }

        db.Events.Add(ev);
        await db.SaveChangesAsync(ct);
    }

    // Deterministic seat ids: 00000000-0000-0000-00RR-0000000000NN, e.g. A1 = ...-0001-...01
    public static Guid SeatId(int rowIndex, int number) =>
        Guid.Parse($"00000000-0000-0000-{rowIndex + 1:D4}-{number:D12}");
}
