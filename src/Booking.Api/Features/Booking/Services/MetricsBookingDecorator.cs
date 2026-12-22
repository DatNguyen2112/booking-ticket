using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Booking.Api.Features.Booking.Services;

public sealed class BookingMetrics : IDisposable
{
    public const string MeterName = "Booking.Api";
    private readonly Meter _meter = new(MeterName);

    public Counter<long> Attempts { get; }
    public Histogram<double> Duration { get; }

    public BookingMetrics()
    {
        Attempts = _meter.CreateCounter<long>("booking.attempts", description: "Booking attempts by strategy and outcome");
        Duration = _meter.CreateHistogram<double>("booking.duration", unit: "ms", description: "Booking attempt duration");
    }

    public void Dispose() => _meter.Dispose();
}

// Decorator: counts attempts per strategy/outcome and records latency.
// Visible with `dotnet-counters monitor -n Booking.Api --counters Booking.Api`
// or any OpenTelemetry exporter.
public sealed class MetricsBookingDecorator : IBookingService
{
    private readonly IBookingService _inner;
    private readonly string _strategy;
    private readonly BookingMetrics _metrics;

    public MetricsBookingDecorator(IBookingService inner, string strategy, BookingMetrics metrics)
    {
        _inner = inner;
        _strategy = strategy;
        _metrics = metrics;
    }

    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var outcome = await _inner.BookAsync(cmd, ct);

        var tags = new TagList { { "strategy", _strategy }, { "outcome", outcome.Kind.ToString() } };
        _metrics.Attempts.Add(1, tags);
        _metrics.Duration.Record(stopwatch.Elapsed.TotalMilliseconds, tags);
        return outcome;
    }
}
