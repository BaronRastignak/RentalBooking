using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalBooking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TariffPricingBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "TariffVersion",
                table: "rooms",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "PriceCurrency",
                table: "bookings",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TariffVersion",
                table: "bookings",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalPrice",
                table: "bookings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "booking_price_segments",
                columns: table => new
                {
                    BusinessId = table.Column<Guid>(type: "uuid", nullable: false),
                    BookingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    StartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Day = table.Column<int>(type: "integer", nullable: false),
                    HourlyRate = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(24,12)", precision: 24, scale: 12, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_booking_price_segments", x => new { x.BusinessId, x.BookingId, x.Sequence });
                    table.CheckConstraint("ck_booking_price_segments_interval_and_amount", "\"EndUtc\" > \"StartUtc\" AND \"HourlyRate\" >= 0 AND \"Amount\" >= 0");
                    table.ForeignKey(
                        name: "FK_booking_price_segments_bookings_BusinessId_BookingId",
                        columns: x => new { x.BusinessId, x.BookingId },
                        principalTable: "bookings",
                        principalColumns: new[] { "BusinessId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tariff_categories",
                columns: table => new
                {
                    BusinessId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    MinimumDurationMinutes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tariff_categories", x => new { x.BusinessId, x.RoomId, x.Id });
                    table.CheckConstraint("ck_tariff_categories_minimum_duration", "\"MinimumDurationMinutes\" >= 0");
                    table.ForeignKey(
                        name: "FK_tariff_categories_rooms_BusinessId_RoomId",
                        columns: x => new { x.BusinessId, x.RoomId },
                        principalTable: "rooms",
                        principalColumns: new[] { "BusinessId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tariff_rules",
                columns: table => new
                {
                    BusinessId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<int>(type: "integer", nullable: false),
                    StartMinute = table.Column<int>(type: "integer", nullable: false),
                    EndMinute = table.Column<int>(type: "integer", nullable: false),
                    HourlyRate = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tariff_rules", x => new { x.BusinessId, x.RoomId, x.CategoryId, x.Day, x.StartMinute });
                    table.CheckConstraint("ck_tariff_rules_interval_and_rate", "\"StartMinute\" >= 0 AND \"StartMinute\" < 1440 AND \"EndMinute\" > \"StartMinute\" AND \"EndMinute\" <= 1440 AND \"HourlyRate\" >= 0");
                    table.ForeignKey(
                        name: "FK_tariff_rules_tariff_categories_BusinessId_RoomId_CategoryId",
                        columns: x => new { x.BusinessId, x.RoomId, x.CategoryId },
                        principalTable: "tariff_categories",
                        principalColumns: new[] { "BusinessId", "RoomId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tariff_categories_BusinessId_RoomId_MinimumDurationMinutes",
                table: "tariff_categories",
                columns: new[] { "BusinessId", "RoomId", "MinimumDurationMinutes" },
                unique: true);

            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");
            migrationBuilder.Sql(
                "ALTER TABLE \"tariff_rules\" ADD CONSTRAINT \"ex_tariff_rules_category_period\" EXCLUDE USING gist (\"BusinessId\" WITH =, \"RoomId\" WITH =, \"CategoryId\" WITH =, \"Day\" WITH =, int4range(\"StartMinute\", \"EndMinute\", '[)') WITH &&);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "booking_price_segments");

            migrationBuilder.DropTable(
                name: "tariff_rules");

            migrationBuilder.DropTable(
                name: "tariff_categories");

            migrationBuilder.DropColumn(
                name: "TariffVersion",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "PriceCurrency",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "TariffVersion",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "TotalPrice",
                table: "bookings");
        }
    }
}
