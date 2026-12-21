using System.Text.Json;
using Booking.Api.Data;
using Booking.Api.Domain;

namespace Booking.Api.Messaging;

public static class Outbox
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Adds the message to the DbContext. It is saved by the caller's SaveChanges,
    // in the same transaction as the business change. That is the whole trick.
    public static void Enqueue<T>(this BookingDbContext db, T message, string type, DateTimeOffset now) =>
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = type,
            Payload = JsonSerializer.Serialize(message, Json),
            OccurredAt = now
        });
}
