using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Booking.Api.Features.Booking;

public sealed record BookSeatRequest(string UserId);
public sealed record BookSeatResponse(Guid BookingId, Guid SeatId, string UserId);

public static class NaiveBookingEndpoints
{
    // STEP 1 BASELINE: intentionally broken. Check-then-act with no locking, so
    // concurrent requests for the same seat can all pass the "is it available?"
    // check before any of them writes. Since step 2 the seat has an xmin row version,
    // so this endpoint updates the seat with raw SQL to bypass it on purpose.
    // The unique index on active bookings still catches the duplicates, as errors.
    public static IEndpointRouteBuilder MapNaiveBooking(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/naive/seats/{seatId:guid}/book", BookAsync)
            .WithTags("Booking (naive)")
            .WithMetadata(new SwaggerOperationAttribute("Book a seat with a check-then-act race (baseline)"));
        return app;
    }

    private static async Task<IResult> BookAsync(
        Guid seatId, BookSeatRequest req, BookingDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["userId"] = new[] { "userId is required" }
            });

        // 1. Check
        var seat = await db.Seats.FirstOrDefaultAsync(s => s.Id == seatId, ct);
        if (seat is null) return Results.NotFound();
        if (seat.Status != SeatStatus.Available)
            return Results.Conflict(new { error = "seat_not_available" });

        // 2. Act (another request may have done the same thing in between)
        await db.Database.ExecuteSqlInterpolatedAsync(
            $@"UPDATE seats SET ""Status"" = {(int)SeatStatus.Booked} WHERE ""Id"" = {seatId}", ct);
        var booking = new SeatBooking
        {
            Id = UuidV7.NewGuid(),
            SeatId = seat.Id,
            UserId = req.UserId,
            Status = BookingStatus.Confirmed,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);

        return Results.Created($"/api/v1/bookings/{booking.Id}",
            new BookSeatResponse(booking.Id, seat.Id, booking.UserId));
    }
}
