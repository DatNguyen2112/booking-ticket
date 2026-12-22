using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Features.Holds;
using Booking.Api.Features.Payments;
using Booking.Api.Messaging;
using Microsoft.Extensions.Options;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Admin;

// Test-support endpoints for load tests. Only mapped when Admin:Enabled is true.
public static class AdminEndpoints
{
    private const string Tag = "Admin (test support)";

    public static IEndpointRouteBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/admin/reset", async (BookingDbContext db, SeatHoldStore holds, CancellationToken ct) =>
        {
            await holds.FlushAllHoldsAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($@"
                DELETE FROM outbox_messages;
                DELETE FROM processed_messages;
                DELETE FROM payments;
                DELETE FROM bookings;
                DELETE FROM seat_holds;
                UPDATE seats SET ""Status"" = {(int)SeatStatus.Available};", ct);
            return Results.NoContent();
        }).WithTags(Tag);

        // The number the whole project is about: seats with more than one active booking.
        app.MapGet("/api/v1/admin/stats", async (BookingDbContext db, CancellationToken ct) =>
        {
            var active = db.Bookings.Where(b => b.Status != BookingStatus.Cancelled);
            var totalBookings = await active.CountAsync(ct);
            var perSeat = await active
                .GroupBy(b => b.SeatId)
                .Select(g => new { SeatId = g.Key, Count = g.Count() })
                .Where(x => x.Count > 1)
                .ToListAsync(ct);

            return Results.Ok(new
            {
                totalBookings,
                confirmedBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Confirmed, ct),
                payments = await db.Payments.CountAsync(ct),
                outboxPending = await db.OutboxMessages.CountAsync(m => m.ProcessedAt == null, ct),
                outboxPublished = await db.OutboxMessages.CountAsync(m => m.ProcessedAt != null, ct),
                emailsSent = await db.ProcessedMessages.CountAsync(ct),
                doubleBookedSeats = perSeat.Count,
                extraBookings = perSeat.Sum(x => x.Count - 1),
                worstSeat = perSeat.OrderByDescending(x => x.Count).FirstOrDefault()
            });
        }).WithTags(Tag);

        // Signs a callback body the way the payment provider would, for Swagger/curl demos.
        app.MapPost("/api/v1/admin/sign-callback", async (HttpRequest http, IOptions<PaymentOptions> opt) =>
        {
            using var ms = new MemoryStream();
            await http.Body.CopyToAsync(ms);
            return Results.Ok(new { signature = PaymentSignature.Compute(opt.Value.WebhookSecret, ms.ToArray()) });
        }).WithTags(Tag);

        app.MapPost("/api/v1/admin/expire-holds", async (HoldExpiryService svc, CancellationToken ct) =>
            Results.Ok(new { released = await svc.SweepAsync(ct) })).WithTags(Tag);

        return app;
    }
}
