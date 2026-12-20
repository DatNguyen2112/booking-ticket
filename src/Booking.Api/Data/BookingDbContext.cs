using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Data;

public sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<SeatHold> SeatHolds => Set<SeatHold>();
    public DbSet<SeatBooking> Bookings => Set<SeatBooking>();
    public DbSet<Payment> Payments => Set<Payment>();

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
            e.Property(x => x.Version).IsRowVersion();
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
            e.Property(x => x.Amount).HasPrecision(12, 2);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.BookingId);
        });
    }
}
