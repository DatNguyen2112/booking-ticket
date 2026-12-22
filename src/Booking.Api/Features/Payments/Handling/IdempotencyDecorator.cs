using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Payments.Handling;

// Decorator: makes any payment handler idempotent by Idempotency-Key.
//  before: key already stored -> replay the stored result (or 422 if the body differs)
//  after:  inner lost a race / saw the booking already settled -> look again; if an
//          identical retry committed meanwhile, replay it instead of answering 409.
// The "after" check is the fix for the race the k6 retry storm found.
public sealed class IdempotencyDecorator : IPaymentCallbackHandler
{
    private readonly IPaymentCallbackHandler _inner;
    private readonly BookingDbContext _db;

    public IdempotencyDecorator(IPaymentCallbackHandler inner, BookingDbContext db)
    {
        _inner = inner;
        _db = db;
    }

    public async Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest req, CancellationToken ct)
    {
        var replay = await TryReplayAsync(req, ct);
        if (replay is not null) return replay;

        var outcome = await _inner.HandleAsync(req, ct);

        if (outcome.Kind == PaymentOutcomeKind.BookingNotPending)
            return await TryReplayAsync(req, ct) ?? outcome;
        return outcome;
    }

    private async Task<PaymentCallbackOutcome?> TryReplayAsync(PaymentCallbackRequest req, CancellationToken ct)
    {
        var existing = await _db.Payments.AsNoTracking()
            .FirstOrDefaultAsync(p => p.IdempotencyKey == req.IdempotencyKey, ct);
        if (existing is null) return null;

        // Same key with a different body is a client bug, not a retry.
        return existing.RequestHash == req.BodyHash
            ? PaymentCallbackOutcome.Replayed(existing)
            : PaymentCallbackOutcome.Of(PaymentOutcomeKind.IdempotencyKeyReused);
    }
}
