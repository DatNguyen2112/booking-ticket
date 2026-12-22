using Booking.Api.Data;
using Booking.Api.Infrastructure;

namespace Booking.Api.Features.Booking.Services;

public static class BookingStrategies
{
    public const string Optimistic = "optimistic";
    public const string Pessimistic = "pessimistic";
}

// .NET 6 has no keyed services (they arrived in .NET 8), so a small factory picks the
// strategy by name and returns it already decorated.
public interface IBookingServiceFactory
{
    IBookingService Create(string strategy);
}

// Composes each strategy with the same decorator stack, outermost first:
//   Metrics -> Logging -> HoldAware -> {Optimistic | Pessimistic}
// The composition is written out by hand on purpose, so the pattern is visible
// (a library such as Scrutor's Decorate<> would do the same).
public sealed class BookingServiceFactory : IBookingServiceFactory
{
    private readonly BookingDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ISeatHoldStore _holds;
    private readonly BookingMetrics _metrics;
    private readonly ILogger<LoggingBookingDecorator> _log;

    public BookingServiceFactory(
        BookingDbContext db, TimeProvider clock, ISeatHoldStore holds,
        BookingMetrics metrics, ILogger<LoggingBookingDecorator> log)
    {
        _db = db;
        _clock = clock;
        _holds = holds;
        _metrics = metrics;
        _log = log;
    }

    public IBookingService Create(string strategy)
    {
        IBookingService service = strategy switch
        {
            BookingStrategies.Optimistic => new OptimisticBookingService(_db, _clock),
            BookingStrategies.Pessimistic => new PessimisticBookingService(_db, _clock),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, "Unknown booking strategy")
        };
        service = new HoldAwareBookingDecorator(service, _holds);
        service = new LoggingBookingDecorator(service, strategy, _log);
        service = new MetricsBookingDecorator(service, strategy, _metrics);
        return service;
    }
}

public static class BookingServiceRegistration
{
    public static IServiceCollection AddBookingServices(this IServiceCollection services)
    {
        services.AddSingleton<BookingMetrics>();
        services.AddScoped<IBookingServiceFactory, BookingServiceFactory>();
        return services;
    }
}
