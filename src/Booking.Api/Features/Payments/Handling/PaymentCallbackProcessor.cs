using System.Text.Json;
using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Booking.Api.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Features.Payments.Handling;

public sealed record PaymentCallback(Guid BookingId, decimal Amount, string Status, string? ProviderReference);

// Concrete component: applies a payment. Knows nothing about signatures or retries.
// Payment row, booking status and outbox message are saved in ONE transaction.
public sealed class PaymentCallbackProcessor : IPaymentCallbackHandler
{
    private readonly BookingDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentCallbackProcessor> _log;

    public PaymentCallbackProcessor(BookingDbContext db, TimeProvider clock, ILogger<PaymentCallbackProcessor> log)
    {
        _db = db;
        _clock = clock;
        _log = log;
    }

    public async Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest req, CancellationToken ct)
    {
        PaymentCallback? cb;
        try { cb = JsonSerializer.Deserialize<PaymentCallback>(req.Body, Outbox.Json); }
        catch (JsonException) { cb = null; }
        if (cb is null || cb.BookingId == Guid.Empty || cb.Status is not ("succeeded" or "failed"))
            return PaymentCallbackOutcome.Of(PaymentOutcomeKind.InvalidBody);

        var booking = await _db.Bookings.Include(b => b.Seat!).ThenInclude(s => s.Event)
            .FirstOrDefaultAsync(b => b.Id == cb.BookingId, ct);
        if (booking is null) return PaymentCallbackOutcome.Of(PaymentOutcomeKind.BookingNotFound);
        if (booking.Status != BookingStatus.PendingPayment)
            return PaymentCallbackOutcome.Of(PaymentOutcomeKind.BookingNotPending, new { bookingStatus = booking.Status.ToString() });
        if (cb.Amount != booking.Seat!.Price)
            return PaymentCallbackOutcome.Of(PaymentOutcomeKind.AmountMismatch, new { expected = booking.Seat.Price });

        var now = _clock.GetUtcNow();
        var succeeded = cb.Status == "succeeded";
        var payment = new Payment
        {
            Id = UuidV7.NewGuid(),
            BookingId = booking.Id,
            IdempotencyKey = req.IdempotencyKey,
            RequestHash = req.BodyHash,
            ProviderReference = cb.ProviderReference,
            Amount = cb.Amount,
            Status = succeeded ? PaymentStatus.Succeeded : PaymentStatus.Failed,
            CreatedAt = now
        };
        _db.Payments.Add(payment);

        if (succeeded)
        {
            booking.Status = BookingStatus.Confirmed;
            // Same SaveChanges, same transaction: the email event exists if and only if
            // the booking is confirmed.
            _db.Enqueue(new BookingConfirmed(
                booking.Id, booking.SeatId, booking.UserId, booking.Seat.Event!.Name,
                $"{booking.Seat.Row}{booking.Seat.Number}", payment.Amount, now),
                nameof(BookingConfirmed), now);
        }
        else
        {
            booking.Status = BookingStatus.Cancelled;
            booking.Seat.Status = SeatStatus.Available;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Lost a race (unique key, or the booking's xmin changed). The idempotency
            // decorator decides whether this was an identical retry.
            _db.ChangeTracker.Clear();
            _log.LogInformation("Payment for booking {BookingId} lost a race: {Error}", cb.BookingId, ex.GetType().Name);
            return PaymentCallbackOutcome.Of(PaymentOutcomeKind.BookingNotPending);
        }

        return PaymentCallbackOutcome.Applied(payment);
    }
}
