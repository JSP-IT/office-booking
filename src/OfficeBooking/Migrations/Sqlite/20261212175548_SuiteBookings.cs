using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OfficeBooking.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class SuiteBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceApp",
                table: "Bookings",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceTitle",
                table: "Bookings",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceUrl",
                table: "Bookings",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuiteFingerprint",
                table: "Bookings",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuiteKey",
                table: "Bookings",
                type: "TEXT",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SuiteKeyOwnerId",
                table: "Bookings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_SuiteKeyOwnerId_SuiteKey",
                table: "Bookings",
                columns: new[] { "SuiteKeyOwnerId", "SuiteKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Bookings_SuiteKeyOwnerId_SuiteKey",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SourceApp",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SourceTitle",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SourceUrl",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SuiteFingerprint",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SuiteKey",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "SuiteKeyOwnerId",
                table: "Bookings");
        }
    }
}
