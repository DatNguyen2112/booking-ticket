using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Holds;

public sealed record HoldSeatRequest(string UserId);
public sealed record HoldSeatResponse(Guid SeatId, string UserId, DateTimeOffset ExpiresAt);

public static class HoldEndpoints
{
    public static IEndpointRouteBuilder MapHolds(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/seats/{seatId:guid}/hold").WithTags("Holds");
        g.MapPost("/", HoldAsync).WithSummary("Hold a seat for 10 minutes");
        g.MapDelete("/", ReleaseAsync).WithSummary("Release your hold");
        return app;
    }

    private static async Task<IResult> HoldAsync(
        Guid seatId, HoldSeatRequest req, BookingDbContext db, SeatHoldStore holds,
        IOptions<HoldOptions> opt, TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["userId is required"] });

        // 1. Redis decides the winner atomically. Losers never touch the database.
        if (!await holds.TryAcquireAsync(seatId, req.UserId, opt.Value.Ttl))
            return Results.Conflict(new { error = "seat_held" });

        // 2. Mirror the hold in Postgres with a conditional UPDATE (atomic in the DB),
        //    so the seat map shows it and the expiry job can clean it up.
        var now = clock.GetUtcNow();
        var expiresAt = now + opt.Value.Ttl;
        var updated = await db.Seats
            .Where(s => s.Id == seatId && s.Status == SeatStatus.Available)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Held), ct);

        if (updated == 0)
        {
            // Seat is booked, or doesn't exist. Give the Redis key back.
            await holds.ReleaseAsync(seatId, req.UserId);
            return await db.Seats.AnyAsync(s => s.Id == seatId, ct)
                ? Results.Conflict(new { error = "seat_not_available" })
                : Results.NotFound();
        }

        db.SeatHolds.Add(new SeatHold
        {
            Id = Guid.CreateVersion7(),
            SeatId = seatId,
            UserId = req.UserId,
            CreatedAt = now,
            ExpiresAt = expiresAt
        });
        await db.SaveChangesAsync(ct);

        return Results.Ok(new HoldSeatResponse(seatId, req.UserId, expiresAt));
    }

    private static async Task<IResult> ReleaseAsync(
        Guid seatId, string userId, BookingDbContext db, SeatHoldStore holds, CancellationToken ct)
    {
        if (!await holds.ReleaseAsync(seatId, userId))
            return Results.NotFound();

        await db.Seats
            .Where(s => s.Id == seatId && s.Status == SeatStatus.Held)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Available), ct);
        await db.SeatHolds.Where(h => h.SeatId == seatId && h.UserId == userId).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }
}
