namespace Booking.Api.Messaging;

public sealed record BookingConfirmed(
    Guid BookingId,
    Guid SeatId,
    string UserId,
    string EventName,
    string Seat,
    decimal Amount,
    DateTimeOffset ConfirmedAt)
{
    public const string RoutingKey = "booking.confirmed";
}
