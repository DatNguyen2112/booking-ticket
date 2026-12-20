using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Booking.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Step2_RowVersionAndUniqueActiveBooking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_bookings_SeatId",
                table: "bookings");

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "seats",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            // Databases that ran the step 1 baseline contain real double bookings.
            // Keep the earliest active booking per seat and cancel the rest, or the
            // unique index below cannot be created.
            migrationBuilder.Sql("""
                UPDATE bookings b SET "Status" = 2
                WHERE b."Status" <> 2
                  AND EXISTS (
                    SELECT 1 FROM bookings older
                    WHERE older."SeatId" = b."SeatId"
                      AND older."Status" <> 2
                      AND (older."CreatedAt", older."Id") < (b."CreatedAt", b."Id"));
                """);

            migrationBuilder.CreateIndex(
                name: "ux_bookings_seat_active",
                table: "bookings",
                column: "SeatId",
                unique: true,
                filter: "\"Status\" <> 2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_bookings_seat_active",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "seats");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_SeatId",
                table: "bookings",
                column: "SeatId");
        }
    }
}
