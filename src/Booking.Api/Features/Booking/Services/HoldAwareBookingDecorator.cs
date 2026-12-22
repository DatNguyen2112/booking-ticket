using Booking.Api.Infrastructure;

namespace Booking.Api.Features.Booking.Services;

// Decorator: adds Redis seat-hold rules around any booking strategy.
//  before: someone else holds the seat -> 409 seat_held, the database is never touched
//          you hold the seat           -> mark the command HoldVerified
//  after:  booked                      -> release your hold
public sealed class HoldAwareBookingDecorator : IBookingService
{
    private readonly IBookingService _inner;
    private readonly ISeatHoldStore _holds;

    public HoldAwareBookingDecorator(IBookingService inner, ISeatHoldStore holds)
    {
        _inner = inner;
        _holds = holds;
    }

    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var owner = await _holds.GetOwnerAsync(cmd.SeatId);
        if (owner is not null && owner != cmd.UserId) return BookingOutcome.SeatHeld;

        var outcome = await _inner.BookAsync(cmd with { HoldVerified = owner == cmd.UserId }, ct);

        if (outcome.Kind == BookingOutcomeKind.Booked && owner is not null)
            await _holds.ReleaseAsync(cmd.SeatId, cmd.UserId);
        return outcome;
    }
}
