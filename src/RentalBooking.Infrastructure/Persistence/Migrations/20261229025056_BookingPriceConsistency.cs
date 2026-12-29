using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalBooking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BookingPriceConsistency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_booking_price_snapshot",
                table: "bookings",
                sql: "(\"TotalPrice\" IS NULL AND \"PriceCurrency\" IS NULL AND \"TariffVersion\" IS NULL) OR (\"TotalPrice\" >= 0 AND \"PriceCurrency\" = 'RUB' AND \"TariffVersion\" > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_booking_price_snapshot",
                table: "bookings");
        }
    }
}
