using System.Diagnostics;

namespace Booking.Api.Features.Booking.Services;

// Decorator: structured log line per attempt with outcome and duration.
public sealed class LoggingBookingDecorator : IBookingService
{
    private readonly IBookingService _inner;
    private readonly string _strategy;
    private readonly ILogger<LoggingBookingDecorator> _log;

    public LoggingBookingDecorator(IBookingService inner, string strategy, ILogger<LoggingBookingDecorator> log)
    {
        _inner = inner;
        _strategy = strategy;
        _log = log;
    }

    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var outcome = await _inner.BookAsync(cmd, ct);
        var ms = stopwatch.Elapsed.TotalMilliseconds;

        if (outcome.Kind == BookingOutcomeKind.Booked)
            _log.LogInformation("Seat {SeatId} booked by {UserId} ({Strategy}, {Elapsed:0.0} ms)",
                cmd.SeatId, cmd.UserId, _strategy, ms);
        else
            _log.LogDebug("Seat {SeatId} not booked for {UserId}: {Outcome} ({Strategy}, {Elapsed:0.0} ms)",
                cmd.SeatId, cmd.UserId, outcome.Kind, _strategy, ms);
        return outcome;
    }
}
