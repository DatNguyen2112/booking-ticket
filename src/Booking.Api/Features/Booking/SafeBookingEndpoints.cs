using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Booking.Api.Features.Booking;

public static class SafeBookingEndpoints
{
    public static IEndpointRouteBuilder MapSafeBooking(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/optimistic/seats/{seatId:guid}/book", OptimisticAsync)
            .WithTags("Booking")
            .WithSummary("Book with optimistic concurrency (xmin row version)");

        app.MapPost("/api/v1/pessimistic/seats/{seatId:guid}/book", PessimisticAsync)
            .WithTags("Booking")
            .WithSummary("Book with a row lock (SELECT ... FOR UPDATE)");
        return app;
    }

    // OPTIMISTIC: no locks. Read the seat and its xmin, then
    //   UPDATE seats SET "Status" = 2 WHERE "Id" = @id AND xmin = @originalXmin
    // If someone else updated the row first, 0 rows match and EF Core throws.
    private static async Task<IResult> OptimisticAsync(
        Guid seatId, BookSeatRequest req, BookingDbContext db, SeatHoldStore holds,
        TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId)) return UserIdRequired();

        var seat = await db.Seats.FirstOrDefaultAsync(s => s.Id == seatId, ct);
        if (seat is null) return Results.NotFound();

        var decision = await BookingRules.CanBookAsync(seat, req.UserId, holds);
        if (decision != BookingRules.Decision.Allowed) return BookingRules.ToConflict(decision);

        seat.Status = SeatStatus.Booked;
        var booking = BookingRules.NewBooking(seat, req.UserId, clock.GetUtcNow());
        db.Bookings.Add(booking);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "seat_not_available" });
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return Results.Conflict(new { error = "seat_not_available" });
        }

        await holds.ReleaseAsync(seatId, req.UserId);
        return Created(booking);
    }

    // PESSIMISTIC: take a row lock inside a transaction. Concurrent requests for the
    // same seat queue on the lock; each one re-reads the seat after the previous commit
    // and sees it is already Booked.
    private static async Task<IResult> PessimisticAsync(
        Guid seatId, BookSeatRequest req, BookingDbContext db, SeatHoldStore holds,
        TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId)) return UserIdRequired();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var seat = await db.Seats
            .FromSql($"""SELECT *, xmin FROM seats WHERE "Id" = {seatId} FOR UPDATE""")
            .FirstOrDefaultAsync(ct);
        if (seat is null) return Results.NotFound();

        var decision = await BookingRules.CanBookAsync(seat, req.UserId, holds);
        if (decision != BookingRules.Decision.Allowed) return BookingRules.ToConflict(decision);

        seat.Status = SeatStatus.Booked;
        var booking = BookingRules.NewBooking(seat, req.UserId, clock.GetUtcNow());
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await holds.ReleaseAsync(seatId, req.UserId);
        return Created(booking);
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static IResult UserIdRequired() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["userId is required"] });

    private static IResult Created(SeatBooking b) =>
        Results.Created($"/api/v1/bookings/{b.Id}", new BookSeatResponse(b.Id, b.SeatId, b.UserId));
}
