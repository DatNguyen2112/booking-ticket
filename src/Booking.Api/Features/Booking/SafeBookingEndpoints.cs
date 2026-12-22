using Booking.Api.Features.Booking.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace Booking.Api.Features.Booking;

public static class SafeBookingEndpoints
{
    public static IEndpointRouteBuilder MapSafeBooking(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/optimistic/seats/{seatId:guid}/book",
                (Guid seatId, BookSeatRequest req,
                 IBookingServiceFactory services, CancellationToken ct) =>
                    BookAsync(seatId, req, services.Create(BookingStrategies.Optimistic), ct))
            .WithTags("Booking")
            .WithMetadata(new SwaggerOperationAttribute("Book with optimistic concurrency (xmin row version)"));

        app.MapPost("/api/v1/pessimistic/seats/{seatId:guid}/book",
                (Guid seatId, BookSeatRequest req,
                 IBookingServiceFactory services, CancellationToken ct) =>
                    BookAsync(seatId, req, services.Create(BookingStrategies.Pessimistic), ct))
            .WithTags("Booking")
            .WithMetadata(new SwaggerOperationAttribute("Book with a row lock (SELECT ... FOR UPDATE)"));
        return app;
    }

    private static async Task<IResult> BookAsync(Guid seatId, BookSeatRequest req, IBookingService svc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = new[] { "userId is required" } });

        var outcome = await svc.BookAsync(new BookSeatCommand(seatId, req.UserId), ct);
        return outcome.Kind switch
        {
            BookingOutcomeKind.Booked => Results.Created($"/api/v1/bookings/{outcome.Booking!.Id}",
                new BookSeatResponse(outcome.Booking.Id, outcome.Booking.SeatId, outcome.Booking.UserId)),
            BookingOutcomeKind.NotFound => Results.NotFound(),
            BookingOutcomeKind.SeatHeld => Results.Conflict(new { error = "seat_held" }),
            _ => Results.Conflict(new { error = "seat_not_available" })
        };
    }
}
