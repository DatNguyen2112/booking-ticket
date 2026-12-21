using Booking.Api.Domain;
using Booking.Api.Infrastructure;

namespace Booking.Api.Features.Booking;

public static class BookingRules
{
    public enum Decision { Allowed, NotAvailable, HeldByOther }

    // A seat can be booked if it is Available, or Held by the same user.
    public static async Task<Decision> CanBookAsync(Seat seat, string userId, SeatHoldStore holds)
    {
        switch (seat.Status)
        {
            case SeatStatus.Available:
                // Respect a live Redis hold even if Postgres hasn't caught up yet.
                var owner = await holds.GetOwnerAsync(seat.Id);
                return owner is null || owner == userId ? Decision.Allowed : Decision.HeldByOther;
            case SeatStatus.Held:
                return await holds.GetOwnerAsync(seat.Id) == userId ? Decision.Allowed : Decision.HeldByOther;
            default:
                return Decision.NotAvailable;
        }
    }

    public static IResult ToConflict(Decision d) => Results.Conflict(new
    {
        error = d == Decision.HeldByOther ? "seat_held" : "seat_not_available"
    });

    public static SeatBooking NewBooking(Seat seat, string userId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        SeatId = seat.Id,
        UserId = userId,
        // The seat is taken now; the booking is confirmed by the payment callback.
        Status = BookingStatus.PendingPayment,
        CreatedAt = now
    };
}
