using Booking.Api.Features.Booking.Services;

namespace Booking.Api.Features.Booking;

public static class SafeBookingEndpoints
{
    public static IEndpointRouteBuilder MapSafeBooking(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/optimistic/seats/{seatId:guid}/book",
                (Guid seatId, BookSeatRequest req,
                 [FromKeyedServices(BookingServiceRegistration.Optimistic)] IBookingService svc,
                 CancellationToken ct) => BookAsync(seatId, req, svc, ct))
            .WithTags("Booking")
            .WithSummary("Book with optimistic concurrency (xmin row version)");

        app.MapPost("/api/v1/pessimistic/seats/{seatId:guid}/book",
                (Guid seatId, BookSeatRequest req,
                 [FromKeyedServices(BookingServiceRegistration.Pessimistic)] IBookingService svc,
                 CancellationToken ct) => BookAsync(seatId, req, svc, ct))
            .WithTags("Booking")
            .WithSummary("Book with a row lock (SELECT ... FOR UPDATE)");
        return app;
    }

    private static async Task<IResult> BookAsync(Guid seatId, BookSeatRequest req, IBookingService svc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["userId is required"] });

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
