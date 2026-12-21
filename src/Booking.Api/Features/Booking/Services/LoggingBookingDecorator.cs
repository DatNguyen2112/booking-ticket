using System.Diagnostics;

namespace Booking.Api.Features.Booking.Services;

// Decorator: structured log line per attempt with outcome and duration.
public sealed class LoggingBookingDecorator(IBookingService inner, string strategy, ILogger<LoggingBookingDecorator> log)
    : IBookingService
{
    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = await inner.BookAsync(cmd, ct);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        if (outcome.Kind == BookingOutcomeKind.Booked)
            log.LogInformation("Seat {SeatId} booked by {UserId} ({Strategy}, {Elapsed:0.0} ms)",
                cmd.SeatId, cmd.UserId, strategy, ms);
        else
            log.LogDebug("Seat {SeatId} not booked for {UserId}: {Outcome} ({Strategy}, {Elapsed:0.0} ms)",
                cmd.SeatId, cmd.UserId, outcome.Kind, strategy, ms);
        return outcome;
    }
}
