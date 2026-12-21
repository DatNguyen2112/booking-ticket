using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Payments.Handling;

// Decorator, outermost: nothing runs, not even an idempotency lookup, for an unsigned
// or forged request. Otherwise an attacker could probe which keys exist.
public sealed class SignatureVerificationDecorator(IPaymentCallbackHandler inner, IOptions<PaymentOptions> options)
    : IPaymentCallbackHandler
{
    public Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest req, CancellationToken ct) =>
        PaymentSignature.IsValid(options.Value.WebhookSecret, req.Body, req.Signature)
            ? inner.HandleAsync(req, ct)
            : Task.FromResult(PaymentCallbackOutcome.Of(PaymentOutcomeKind.InvalidSignature));
}
