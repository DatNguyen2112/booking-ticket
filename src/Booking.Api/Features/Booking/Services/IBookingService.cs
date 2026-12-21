using Booking.Api.Domain;

namespace Booking.Api.Features.Booking.Services;

public sealed record BookSeatCommand(Guid SeatId, string UserId)
{
    // Set by HoldAwareBookingDecorator when this user owns the live Redis hold.
    // Without that decorator a Held seat is never bookable (safe default).
    public bool HoldVerified { get; init; }
}

public enum BookingOutcomeKind { Booked, NotFound, SeatNotAvailable, SeatHeld }

public sealed record BookingOutcome(BookingOutcomeKind Kind, SeatBooking? Booking = null)
{
    public static BookingOutcome Booked(SeatBooking b) => new(BookingOutcomeKind.Booked, b);
    public static readonly BookingOutcome NotFound = new(BookingOutcomeKind.NotFound);
    public static readonly BookingOutcome SeatNotAvailable = new(BookingOutcomeKind.SeatNotAvailable);
    public static readonly BookingOutcome SeatHeld = new(BookingOutcomeKind.SeatHeld);
}

// The component interface of the Decorator pattern. The two concurrency strategies are
// concrete components; holds, logging and metrics are decorators that wrap them.
public interface IBookingService
{
    Task<BookingOutcome> BookAsync(BookSeatCommand command, CancellationToken ct);
}
