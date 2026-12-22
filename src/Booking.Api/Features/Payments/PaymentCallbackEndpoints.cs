using Booking.Api.Domain;
using Booking.Api.Features.Payments.Handling;
using Swashbuckle.AspNetCore.Annotations;

namespace Booking.Api.Features.Payments;

public sealed record PaymentResult(Guid PaymentId, Guid BookingId, string PaymentStatus, string BookingStatus);

public static class PaymentCallbackEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string SignatureHeader = "X-Signature";
    public const string ReplayedHeader = "Idempotent-Replayed";

    public static IEndpointRouteBuilder MapPaymentCallbacks(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/payments/callback", HandleAsync)
            .WithTags("Payments")
            .WithMetadata(new SwaggerOperationAttribute("Payment provider webhook (signed, idempotent)"))
            .Accepts<PaymentCallback>("application/json");
        return app;
    }

    // HTTP only: read headers and raw body, call the decorated handler, map the outcome.
    private static async Task<IResult> HandleAsync(HttpRequest http, IPaymentCallbackHandler handler, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);

        var key = http.Headers[IdempotencyHeader].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            return Results.Problem(statusCode: 400, title: $"{IdempotencyHeader} header is required (max 100 chars)");

        var request = new PaymentCallbackRequest(key, buffer.ToArray(), http.Headers[SignatureHeader].ToString());
        return ToResult(await handler.HandleAsync(request, ct), http);
    }

    private static IResult ToResult(PaymentCallbackOutcome o, HttpRequest http)
    {
        switch (o.Kind)
        {
            case PaymentOutcomeKind.Applied:
                return Results.Ok(ToBody(o.Payment!));
            case PaymentOutcomeKind.Replayed:
                http.HttpContext.Response.Headers[ReplayedHeader] = "true";
                return Results.Ok(ToBody(o.Payment!));
            case PaymentOutcomeKind.InvalidSignature:
                return Results.Problem(statusCode: 401, title: "invalid_signature");
            case PaymentOutcomeKind.InvalidBody:
                return Results.Problem(statusCode: 400, title: "invalid_body");
            case PaymentOutcomeKind.BookingNotFound:
                return Results.NotFound();
            case PaymentOutcomeKind.BookingNotPending:
                return Results.Conflict(Merge("booking_not_pending", o.Details));
            case PaymentOutcomeKind.AmountMismatch:
                return Results.UnprocessableEntity(Merge("amount_mismatch", o.Details));
            case PaymentOutcomeKind.IdempotencyKeyReused:
                return Results.UnprocessableEntity(new { error = "idempotency_key_reused" });
            default:
                throw new InvalidOperationException($"Unhandled outcome {o.Kind}");
        }
    }

    private static object Merge(string error, object? details) =>
        details is null ? new { error } : new { error, details };

    private static PaymentResult ToBody(Payment p) => new(
        p.Id, p.BookingId, p.Status.ToString(),
        (p.Status == PaymentStatus.Succeeded ? BookingStatus.Confirmed : BookingStatus.Cancelled).ToString());
}
