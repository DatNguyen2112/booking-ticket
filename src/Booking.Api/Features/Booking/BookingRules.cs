using Booking.Api.Domain;
using Booking.Api.Features.Booking.Services;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Booking.Api.Features.Booking;

public static class BookingRules
{
    // Returns null when the seat may be booked, otherwise the rejection.
    // Available: yes. Held: only when the caller's hold was verified. Booked: no.
    public static BookingOutcome? Check(Seat seat, BookSeatCommand cmd) => seat.Status switch
    {
        SeatStatus.Available => null,
        SeatStatus.Held when cmd.HoldVerified => null,
        SeatStatus.Held => BookingOutcome.SeatHeld,
        _ => BookingOutcome.SeatNotAvailable
    };

    public static SeatBooking NewBooking(Seat seat, string userId, DateTimeOffset now) => new()
    {
        Id = UuidV7.NewGuid(),
        SeatId = seat.Id,
        UserId = userId,
        // The seat is taken now; the booking is confirmed by the payment callback.
        Status = BookingStatus.PendingPayment,
        CreatedAt = now
    };

    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
