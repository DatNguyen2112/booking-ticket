using Booking.Api.Data;
using Booking.Api.Infrastructure;

namespace Booking.Api.Features.Booking.Services;

public static class BookingServiceRegistration
{
    public const string Optimistic = "optimistic";
    public const string Pessimistic = "pessimistic";

    // Composes each strategy with the same decorator stack, outermost first:
    //   Metrics -> Logging -> HoldAware -> {Optimistic | Pessimistic}
    // The composition is written out by hand on purpose, so the pattern is visible
    // (a library such as Scrutor's Decorate<> would do the same).
    public static IServiceCollection AddBookingServices(this IServiceCollection services)
    {
        services.AddSingleton<BookingMetrics>();

        services.AddKeyedScoped<IBookingService>(Optimistic, (sp, _) =>
            Decorate(sp, Optimistic, new OptimisticBookingService(
                sp.GetRequiredService<BookingDbContext>(), sp.GetRequiredService<TimeProvider>())));

        services.AddKeyedScoped<IBookingService>(Pessimistic, (sp, _) =>
            Decorate(sp, Pessimistic, new PessimisticBookingService(
                sp.GetRequiredService<BookingDbContext>(), sp.GetRequiredService<TimeProvider>())));

        return services;
    }

    private static IBookingService Decorate(IServiceProvider sp, string strategy, IBookingService core)
    {
        IBookingService service = core;
        service = new HoldAwareBookingDecorator(service, sp.GetRequiredService<SeatHoldStore>());
        service = new LoggingBookingDecorator(service, strategy, sp.GetRequiredService<ILogger<LoggingBookingDecorator>>());
        service = new MetricsBookingDecorator(service, strategy, sp.GetRequiredService<BookingMetrics>());
        return service;
    }
}
