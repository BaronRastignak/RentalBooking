using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalBooking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdminCalendarBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_working_hours_interval",
                table: "working_hours");

            migrationBuilder.CreateTable(
                name: "bookings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BusinessId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    StartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bookings", x => x.Id);
                    table.UniqueConstraint("AK_bookings_BusinessId_Id", x => new { x.BusinessId, x.Id });
                    table.ForeignKey(
                        name: "FK_bookings_rooms_BusinessId_RoomId",
                        columns: x => new { x.BusinessId, x.RoomId },
                        principalTable: "rooms",
                        principalColumns: new[] { "BusinessId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_bookings_users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_working_hours_interval",
                table: "working_hours",
                sql: "(\"OpensAt\" IS NULL AND \"ClosesAt\" IS NULL) OR (\"OpensAt\" IS NOT NULL AND \"ClosesAt\" IS NOT NULL AND (\"OpensAt\" < \"ClosesAt\" OR (\"ClosesAt\" = TIME '00:00:00' AND \"OpensAt\" > TIME '00:00:00')))");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_BusinessId_IdempotencyKey",
                table: "bookings",
                columns: new[] { "BusinessId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_BusinessId_RoomId_StartUtc_EndUtc",
                table: "bookings",
                columns: new[] { "BusinessId", "RoomId", "StartUtc", "EndUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_bookings_CreatedByUserId",
                table: "bookings",
                column: "CreatedByUserId");

            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");
            migrationBuilder.Sql(
                "ALTER TABLE \"bookings\" ADD CONSTRAINT \"ex_bookings_room_active_period\" " +
                "EXCLUDE USING gist (\"BusinessId\" WITH =, \"RoomId\" WITH =, " +
                "tstzrange(\"StartUtc\", \"EndUtc\", '[)') WITH &&) " +
                "WHERE (\"Status\" IN ('Pending', 'Confirmed'));" );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_working_hours_interval",
                table: "working_hours");

            migrationBuilder.AddCheckConstraint(
                name: "ck_working_hours_interval",
                table: "working_hours",
                sql: "(\"OpensAt\" IS NULL AND \"ClosesAt\" IS NULL) OR (\"OpensAt\" IS NOT NULL AND \"ClosesAt\" IS NOT NULL AND \"OpensAt\" < \"ClosesAt\")");
        }
    }
}
