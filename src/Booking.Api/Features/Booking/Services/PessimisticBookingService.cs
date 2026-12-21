using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Booking.Services;

// PESSIMISTIC: take a row lock inside a transaction. Concurrent requests for the same
// seat queue on the lock; each one re-reads the seat after the previous commit.
public sealed class PessimisticBookingService(BookingDbContext db, TimeProvider clock) : IBookingService
{
    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var seat = await db.Seats
            .FromSql($"""SELECT *, xmin FROM seats WHERE "Id" = {cmd.SeatId} FOR UPDATE""")
            .FirstOrDefaultAsync(ct);
        if (seat is null) return BookingOutcome.NotFound;

        var rejected = BookingRules.Check(seat, cmd);
        if (rejected is not null) return rejected;

        seat.Status = SeatStatus.Booked;
        var booking = BookingRules.NewBooking(seat, cmd.UserId, clock.GetUtcNow());
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return BookingOutcome.Booked(booking);
    }
}
