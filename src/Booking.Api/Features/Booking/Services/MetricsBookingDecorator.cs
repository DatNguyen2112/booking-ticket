using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Booking.Api.Features.Booking.Services;

public sealed class BookingMetrics
{
    public const string MeterName = "Booking.Api";
    public Counter<long> Attempts { get; }
    public Histogram<double> Duration { get; }

    public BookingMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        Attempts = meter.CreateCounter<long>("booking.attempts", description: "Booking attempts by strategy and outcome");
        Duration = meter.CreateHistogram<double>("booking.duration", unit: "ms", description: "Booking attempt duration");
    }
}

// Decorator: counts attempts per strategy/outcome and records latency.
// Visible with `dotnet-counters monitor -n Booking.Api --counters Booking.Api`
// or any OpenTelemetry exporter.
public sealed class MetricsBookingDecorator(IBookingService inner, string strategy, BookingMetrics metrics) : IBookingService
{
    public async Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = await inner.BookAsync(cmd, ct);

        var tags = new TagList { { "strategy", strategy }, { "outcome", outcome.Kind.ToString() } };
        metrics.Attempts.Add(1, tags);
        metrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags);
        return outcome;
    }
}
