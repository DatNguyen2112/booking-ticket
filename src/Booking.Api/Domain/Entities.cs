namespace Booking.Api.Domain;

public sealed class Event
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public List<Seat> Seats { get; set; } = [];
}

public enum SeatStatus
{
    Available = 0,
    Held = 1,
    Booked = 2
}

public sealed class Seat
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public Event? Event { get; set; }
    public required string Row { get; set; }
    public int Number { get; set; }
    public decimal Price { get; set; }
    public SeatStatus Status { get; set; }

    // Maps to PostgreSQL's xmin system column (no real column is created).
    // xmin changes on every UPDATE, so EF Core adds "WHERE xmin = @original" to
    // updates and throws DbUpdateConcurrencyException when another writer got there first.
    public uint Version { get; set; }
}

public sealed class SeatHold
{
    public Guid Id { get; set; }
    public Guid SeatId { get; set; }
    public required string UserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum BookingStatus
{
    PendingPayment = 0,
    Confirmed = 1,
    Cancelled = 2
}

public sealed class SeatBooking
{
    public Guid Id { get; set; }
    public Guid SeatId { get; set; }
    public Seat? Seat { get; set; }
    public required string UserId { get; set; }
    public BookingStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    // xmin row version: two callbacks settling the same booking can't both win.
    public uint Version { get; set; }
}

public enum PaymentStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2
}

public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public required string IdempotencyKey { get; set; }

    // SHA-256 of the callback body. A replay with the same key must carry the same body.
    public required string RequestHash { get; set; }
    public string? ProviderReference { get; set; }
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// Transactional outbox: written in the same transaction as the business change,
// published to RabbitMQ afterwards by OutboxDispatcher.
public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public required string Type { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

// Inbox for consumers: one row per handled message id, so a redelivered message
// (RabbitMQ is at-least-once) is acknowledged without sending the email again.
public sealed class ProcessedMessage
{
    public Guid MessageId { get; set; }
    public required string Consumer { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }
}
