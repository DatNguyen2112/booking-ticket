using Booking.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Events;

public static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/events", async (BookingDbContext db, CancellationToken ct) =>
            await db.Events.AsNoTracking()
                .Select(e => new { e.Id, e.Name, e.StartsAt })
                .ToListAsync(ct))
            .WithTags("Events");

        app.MapGet("/api/v1/events/{eventId:guid}/seats", async (Guid eventId, BookingDbContext db, CancellationToken ct) =>
            await db.Seats.AsNoTracking()
                .Where(s => s.EventId == eventId)
                .OrderBy(s => s.Row).ThenBy(s => s.Number)
                .Select(s => new { s.Id, s.Row, s.Number, s.Price, Status = s.Status.ToString() })
                .ToListAsync(ct))
            .WithTags("Events");

        return app;
    }
}
