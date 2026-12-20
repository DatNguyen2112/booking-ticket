using Booking.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Events;

public static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/events").WithTags("Events");

        g.MapGet("/", async (BookingDbContext db, CancellationToken ct) =>
            await db.Events.AsNoTracking()
                .Select(e => new { e.Id, e.Name, e.StartsAt })
                .ToListAsync(ct));

        g.MapGet("/{eventId:guid}/seats", async (Guid eventId, BookingDbContext db, CancellationToken ct) =>
            await db.Seats.AsNoTracking()
                .Where(s => s.EventId == eventId)
                .OrderBy(s => s.Row).ThenBy(s => s.Number)
                .Select(s => new { s.Id, s.Row, s.Number, s.Price, Status = s.Status.ToString() })
                .ToListAsync(ct));

        return app;
    }
}
