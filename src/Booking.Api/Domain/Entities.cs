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
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
