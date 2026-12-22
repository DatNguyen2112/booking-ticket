using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Booking.Api.Data;

public sealed class BookingDbContext : DbContext
{
    public BookingDbContext(DbContextOptions<BookingDbContext> options) : base(options) { }

    public DbSet<Event> Events => Set<Event>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<SeatHold> SeatHolds => Set<SeatHold>();
    public DbSet<SeatBooking> Bookings => Set<SeatBooking>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Event>(e =>
        {
            e.ToTable("events");
            e.Property(x => x.Name).HasMaxLength(200);
        });

        b.Entity<Seat>(e =>
        {
            e.ToTable("seats");
            e.Property(x => x.Row).HasMaxLength(5);
            e.Property(x => x.Price).HasPrecision(12, 2);
            e.HasIndex(x => new { x.EventId, x.Row, x.Number }).IsUnique();
            MapToXmin(e.Property(x => x.Version));
        });

        b.Entity<SeatHold>(e =>
        {
            e.ToTable("seat_holds");
            e.Property(x => x.UserId).HasMaxLength(100);
            e.HasIndex(x => x.SeatId);
            e.HasIndex(x => x.ExpiresAt);
        });

        b.Entity<SeatBooking>(e =>
        {
            e.ToTable("bookings");
            e.Property(x => x.UserId).HasMaxLength(100);
            MapToXmin(e.Property(x => x.Version));
            // Last line of defense: at most one active booking per seat, enforced by
            // the database even if application code gets the concurrency wrong.
            e.HasIndex(x => x.SeatId)
                .IsUnique()
                .HasFilter($"\"Status\" <> {(int)BookingStatus.Cancelled}")
                .HasDatabaseName("ux_bookings_seat_active");
        });

        b.Entity<Payment>(e =>
        {
            e.ToTable("payments");
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.RequestHash).HasMaxLength(64);
            e.Property(x => x.ProviderReference).HasMaxLength(100);
            e.Property(x => x.Amount).HasPrecision(12, 2);
            // The idempotency guarantee lives in the database, not in an if-statement.
            e.HasIndex(x => x.IdempotencyKey).IsUnique().HasDatabaseName("ux_payments_idempotency_key");
            // A booking can be paid successfully at most once, even with different keys.
            e.HasIndex(x => x.BookingId)
                .IsUnique()
                .HasFilter($"\"Status\" = {(int)PaymentStatus.Succeeded}")
                .HasDatabaseName("ux_payments_booking_succeeded");
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.Property(x => x.Type).HasMaxLength(200);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => x.OccurredAt)
                .HasFilter("\"ProcessedAt\" IS NULL")
                .HasDatabaseName("ix_outbox_unprocessed");
        });

        b.Entity<ProcessedMessage>(e =>
        {
            e.ToTable("processed_messages");
            e.HasKey(x => new { x.MessageId, x.Consumer });
            e.Property(x => x.Consumer).HasMaxLength(100);
        });
    }

    // Npgsql 7+ does this for IsRowVersion() on a uint. On EF Core 6 the mapping to
    // PostgreSQL's xmin system column has to be spelled out.
    private static void MapToXmin(PropertyBuilder<uint> version) =>
        version.HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();
}
