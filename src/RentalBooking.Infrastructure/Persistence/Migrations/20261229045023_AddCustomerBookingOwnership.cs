using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalBooking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerBookingOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClientUserId",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_ClientUserId",
                table: "bookings",
                column: "ClientUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_users_ClientUserId",
                table: "bookings",
                column: "ClientUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bookings_users_ClientUserId",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "IX_bookings_ClientUserId",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "ClientUserId",
                table: "bookings");
        }
    }
}
