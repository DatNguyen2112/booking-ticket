using System.Text.Json;
using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Payments;

public sealed record PaymentCallback(Guid BookingId, decimal Amount, string Status, string? ProviderReference);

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
            .WithSummary("Payment provider webhook (signed, idempotent)")
            .Accepts<PaymentCallback>("application/json");
        return app;
    }

    private static async Task<IResult> HandleAsync(
        HttpRequest http, BookingDbContext db, IOptions<PaymentOptions> opt, TimeProvider clock,
        ILoggerFactory logs, CancellationToken ct)
    {
        // 1. Authenticate the caller on the exact bytes it sent.
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        var body = buffer.ToArray();
        if (!PaymentSignature.IsValid(opt.Value.WebhookSecret, body, http.Headers[SignatureHeader]))
            return Results.Problem(statusCode: 401, title: "invalid_signature");

        var key = http.Headers[IdempotencyHeader].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            return Results.Problem(statusCode: 400, title: $"{IdempotencyHeader} header is required (max 100 chars)");

        PaymentCallback? cb;
        try { cb = JsonSerializer.Deserialize<PaymentCallback>(body, Outbox.Json); }
        catch (JsonException) { cb = null; }
        if (cb is null || cb.BookingId == Guid.Empty || cb.Status is not ("succeeded" or "failed"))
            return Results.Problem(statusCode: 400, title: "invalid_body");

        var hash = PaymentSignature.BodyHash(body);

        // 2. Fast path for retries: this key was already processed.
        var existing = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
        if (existing is not null) return Replay(existing, hash, http);

        // 3. Apply the payment.
        var booking = await db.Bookings.Include(b => b.Seat!).ThenInclude(s => s.Event)
            .FirstOrDefaultAsync(b => b.Id == cb.BookingId, ct);
        if (booking is null) return Results.NotFound();
        if (booking.Status != BookingStatus.PendingPayment)
        {
            // An identical retry may have committed between the fast-path check and this read.
            var settled = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (settled is not null) return Replay(settled, hash, http);
            return Results.Conflict(new { error = "booking_not_pending", bookingStatus = booking.Status.ToString() });
        }
        if (cb.Amount != booking.Seat!.Price)
            return Results.UnprocessableEntity(new { error = "amount_mismatch", expected = booking.Seat.Price });

        var now = clock.GetUtcNow();
        var succeeded = cb.Status == "succeeded";
        var payment = new Payment
        {
            Id = Guid.CreateVersion7(),
            BookingId = booking.Id,
            IdempotencyKey = key,
            RequestHash = hash,
            ProviderReference = cb.ProviderReference,
            Amount = cb.Amount,
            Status = succeeded ? PaymentStatus.Succeeded : PaymentStatus.Failed,
            CreatedAt = now
        };
        db.Payments.Add(payment);

        if (succeeded)
        {
            booking.Status = BookingStatus.Confirmed;
            // Same SaveChanges, same transaction: the email event exists if and only if the
            // booking is confirmed. No "DB committed but publish failed" gap.
            db.Enqueue(new BookingConfirmed(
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
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Lost a race: an identical retry committed first (unique key or booking row
            // version), or another key settled this booking. Decide from what's committed.
            db.ChangeTracker.Clear();
            var winner = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (winner is not null) return Replay(winner, hash, http);

            logs.CreateLogger("Payments").LogInformation(
                "Payment callback for booking {BookingId} lost a race: {Error}", cb.BookingId, ex.GetType().Name);
            return Results.Conflict(new { error = "booking_not_pending" });
        }

        return Results.Ok(ToResult(payment));
    }

    private static IResult Replay(Payment existing, string hash, HttpRequest http)
    {
        // Same key with a different body is a client bug, not a retry.
        if (existing.RequestHash != hash)
            return Results.UnprocessableEntity(new { error = "idempotency_key_reused" });

        http.HttpContext.Response.Headers[ReplayedHeader] = "true";
        return Results.Ok(ToResult(existing));
    }

    private static PaymentResult ToResult(Payment p) => new(
        p.Id, p.BookingId, p.Status.ToString(),
        (p.Status == PaymentStatus.Succeeded ? BookingStatus.Confirmed : BookingStatus.Cancelled).ToString());
}
