using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Booking;

public sealed record BookSeatRequest(string UserId);
public sealed record BookSeatResponse(Guid BookingId, Guid SeatId, string UserId);

public static class NaiveBookingEndpoints
{
    // STEP 1 BASELINE: intentionally broken. Check-then-act with no locking, so
    // concurrent requests for the same seat can all pass the "is it available?"
    // check before any of them writes. Since step 2 the seat has an xmin row version,
    // so this endpoint updates the seat with ExecuteUpdate to bypass it on purpose.
    // The unique index on active bookings still catches the duplicates, as errors.
    public static IEndpointRouteBuilder MapNaiveBooking(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/naive/seats/{seatId:guid}/book", BookAsync)
            .WithTags("Booking (naive)")
            .WithSummary("Book a seat with a check-then-act race (baseline)");
        return app;
    }

    private static async Task<IResult> BookAsync(
        Guid seatId, BookSeatRequest req, BookingDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["userId"] = ["userId is required"]
            });

        // 1. Check
        var seat = await db.Seats.FirstOrDefaultAsync(s => s.Id == seatId, ct);
        if (seat is null) return Results.NotFound();
        if (seat.Status != SeatStatus.Available)
            return Results.Conflict(new { error = "seat_not_available" });

        // 2. Act (another request may have done the same thing in between)
        await db.Seats.Where(s => s.Id == seatId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Booked), ct);
        var booking = new SeatBooking
        {
            Id = Guid.CreateVersion7(),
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
