using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Booking.Services;

// OPTIMISTIC: no locks. EF Core writes
//   UPDATE seats SET "Status" = 2 WHERE "Id" = @id AND xmin = @originalXmin
// and throws DbUpdateConcurrencyException when another writer got there first.
public sealed class OptimisticBookingService : IBookingService
{
    private readonly BookingDbContext _db;
    private readonly TimeProvider _clock;

    public OptimisticBookingService(BookingDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var seat = await _db.Seats.FirstOrDefaultAsync(s => s.Id == cmd.SeatId, ct);
        if (seat is null) return BookingOutcome.NotFound;

        var rejected = BookingRules.Check(seat, cmd);
        if (rejected is not null) return rejected;

        seat.Status = SeatStatus.Booked;
        var booking = BookingRules.NewBooking(seat, cmd.UserId, _clock.GetUtcNow());
        _db.Bookings.Add(booking);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return BookingOutcome.SeatNotAvailable;
        }
        catch (DbUpdateException ex) when (BookingRules.IsUniqueViolation(ex))
        {
            return BookingOutcome.SeatNotAvailable;
        }

        return BookingOutcome.Booked(booking);
    }
}
