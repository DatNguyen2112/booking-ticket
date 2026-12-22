using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Payments.Handling;

// Decorator, outermost: nothing runs, not even an idempotency lookup, for an unsigned
// or forged request. Otherwise an attacker could probe which keys exist.
public sealed class SignatureVerificationDecorator : IPaymentCallbackHandler
{
    private readonly IPaymentCallbackHandler _inner;
    private readonly IOptions<PaymentOptions> _options;

    public SignatureVerificationDecorator(IPaymentCallbackHandler inner, IOptions<PaymentOptions> options)
    {
        _inner = inner;
        _options = options;
    }

    public Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest req, CancellationToken ct) =>
        PaymentSignature.IsValid(_options.Value.WebhookSecret, req.Body, req.Signature)
            ? _inner.HandleAsync(req, ct)
            : Task.FromResult(PaymentCallbackOutcome.Of(PaymentOutcomeKind.InvalidSignature));
}
