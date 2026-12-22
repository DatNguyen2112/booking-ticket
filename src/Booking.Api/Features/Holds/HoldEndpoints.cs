using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Swashbuckle.AspNetCore.Annotations;

namespace Booking.Api.Features.Holds;

public sealed record HoldSeatRequest(string UserId);
public sealed record HoldSeatResponse(Guid SeatId, string UserId, DateTimeOffset ExpiresAt);

public static class HoldEndpoints
{
    public static IEndpointRouteBuilder MapHolds(this IEndpointRouteBuilder app)
    {
        const string route = "/api/v1/seats/{seatId:guid}/hold";
        app.MapPost(route, HoldAsync).WithTags("Holds")
            .WithMetadata(new SwaggerOperationAttribute("Hold a seat for 10 minutes"));
        app.MapDelete(route, ReleaseAsync).WithTags("Holds")
            .WithMetadata(new SwaggerOperationAttribute("Release your hold"));
        return app;
    }

    private static async Task<IResult> HoldAsync(
        Guid seatId, HoldSeatRequest req, BookingDbContext db, SeatHoldStore holds,
        IOptions<HoldOptions> opt, TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = new[] { "userId is required" } });

        // 1. Redis decides the winner atomically. Losers never touch the database.
        if (!await holds.TryAcquireAsync(seatId, req.UserId, opt.Value.Ttl))
            return Results.Conflict(new { error = "seat_held" });

        // 2. Mirror the hold in Postgres with a conditional UPDATE (atomic in the DB),
        //    so the seat map shows it and the expiry job can clean it up.
        var now = clock.GetUtcNow();
        var expiresAt = now + opt.Value.Ttl;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE seats SET ""Status"" = {(int)SeatStatus.Held}
            WHERE ""Id"" = {seatId} AND ""Status"" = {(int)SeatStatus.Available}", ct);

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
            Id = UuidV7.NewGuid(),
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

        await db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE seats SET ""Status"" = {(int)SeatStatus.Available}
            WHERE ""Id"" = {seatId} AND ""Status"" = {(int)SeatStatus.Held}", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $@"DELETE FROM seat_holds WHERE ""SeatId"" = {seatId} AND ""UserId"" = {userId}", ct);
        return Results.NoContent();
    }
}
