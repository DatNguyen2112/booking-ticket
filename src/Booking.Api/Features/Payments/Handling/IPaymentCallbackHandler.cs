using Booking.Api.Domain;

namespace Booking.Api.Features.Payments.Handling;

public sealed class PaymentCallbackRequest(string idempotencyKey, byte[] body, string? signature)
{
    private string? _bodyHash;

    public string IdempotencyKey { get; } = idempotencyKey;
    public byte[] Body { get; } = body;
    public string? Signature { get; } = signature;
    public string BodyHash => _bodyHash ??= PaymentSignature.BodyHash(Body);
}

public enum PaymentOutcomeKind
{
    Applied, Replayed, InvalidSignature, InvalidBody, BookingNotFound,
    BookingNotPending, AmountMismatch, IdempotencyKeyReused
}

public sealed record PaymentCallbackOutcome(PaymentOutcomeKind Kind, Payment? Payment = null, object? Details = null)
{
    public static PaymentCallbackOutcome Applied(Payment p) => new(PaymentOutcomeKind.Applied, p);
    public static PaymentCallbackOutcome Replayed(Payment p) => new(PaymentOutcomeKind.Replayed, p);
    public static PaymentCallbackOutcome Of(PaymentOutcomeKind kind, object? details = null) => new(kind, null, details);
}

// Component interface. PaymentCallbackProcessor is the concrete component;
// signature checking and idempotency are decorators around it.
public interface IPaymentCallbackHandler
{
    Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest request, CancellationToken ct);
}
