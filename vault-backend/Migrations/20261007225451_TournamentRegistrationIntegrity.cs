using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultBackend.Migrations
{
    /// <inheritdoc />
    public partial class TournamentRegistrationIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Fail atomically on legacy overbooking. Never discard paid registrations.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE RegistrationIntegrityGuard (
                    Valid INTEGER CONSTRAINT LegacyTournamentOverCapacity CHECK (Valid = 1)
                );
                INSERT INTO RegistrationIntegrityGuard (Valid)
                SELECT 0 FROM Tournaments t
                WHERE (SELECT COUNT(*) FROM TournamentRegistrations r
                       WHERE r.TournamentId = t.TournamentId) > t.MaxSlots;
                DROP TABLE RegistrationIntegrityGuard;
                """);

            migrationBuilder.DropIndex(
                name: "IX_TournamentRegistrations_TournamentId",
                table: "TournamentRegistrations");

            migrationBuilder.AddColumn<DateTime>(
                name: "StartsAt",
                table: "Tournaments",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateIndex(
                name: "IX_TournamentRegistrations_TournamentId_UserId",
                table: "TournamentRegistrations",
                columns: new[] { "TournamentId", "UserId" },
                unique: true);

            // StartsAt was never stored. Use a stable historical fallback, not migration time.
            migrationBuilder.Sql("""
                UPDATE Tournaments SET StartsAt = datetime(CreatedAt, '+7 days'),
                    FilledSlots = (SELECT COUNT(*) FROM TournamentRegistrations r
                                   WHERE r.TournamentId = Tournaments.TournamentId);
                UPDATE Tournaments SET Status = CASE
                    WHEN FilledSlots >= MaxSlots THEN 2
                    WHEN FilledSlots >= MaxSlots * 0.75 THEN 1
                    ELSE 0 END
                WHERE Status IN (0, 1, 2);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TournamentRegistrations_TournamentId_UserId",
                table: "TournamentRegistrations");

            migrationBuilder.DropColumn(
                name: "StartsAt",
                table: "Tournaments");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentRegistrations_TournamentId",
                table: "TournamentRegistrations",
                column: "TournamentId");
        }
    }
}
