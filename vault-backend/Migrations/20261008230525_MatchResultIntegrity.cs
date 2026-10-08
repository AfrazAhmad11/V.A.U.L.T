using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultBackend.Migrations
{
    /// <inheritdoc />
    public partial class MatchResultIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmedAt",
                table: "Matches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConfirmedByUserId",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FinalizedAt",
                table: "Matches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Player1SourceMatchId",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Player2SourceMatchId",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProposalId",
                table: "Matches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedPlayer1Score",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedPlayer2Score",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RejectedAt",
                table: "Matches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RejectedByUserId",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReportedByUserId",
                table: "Matches",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                table: "Matches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConflictingPlayer1Score",
                table: "Disputes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConflictingPlayer2Score",
                table: "Disputes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResolvedByUserId",
                table: "Disputes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TournamentSettlements",
                columns: table => new
                {
                    TournamentId = table.Column<int>(type: "INTEGER", nullable: false),
                    MatchId = table.Column<int>(type: "INTEGER", nullable: true),
                    WinnerId = table.Column<int>(type: "INTEGER", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                    SettledAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsLegacy = table.Column<bool>(type: "INTEGER", nullable: false),
                    TransactionId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentSettlements", x => x.TournamentId);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "Matches",
                        principalColumn: "MatchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "TournamentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalTable: "Transactions",
                        principalColumn: "TransactionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Users_WinnerId",
                        column: x => x.WinnerId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Matches_ConfirmedByUserId",
                table: "Matches",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_Player1SourceMatchId",
                table: "Matches",
                column: "Player1SourceMatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_Player2SourceMatchId",
                table: "Matches",
                column: "Player2SourceMatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_RejectedByUserId",
                table: "Matches",
                column: "RejectedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_ReportedByUserId",
                table: "Matches",
                column: "ReportedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_ResolvedByUserId",
                table: "Disputes",
                column: "ResolvedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_MatchId",
                table: "TournamentSettlements",
                column: "MatchId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_TransactionId",
                table: "TournamentSettlements",
                column: "TransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_WinnerId",
                table: "TournamentSettlements",
                column: "WinnerId");

            migrationBuilder.AddForeignKey(
                name: "FK_Disputes_Users_ResolvedByUserId",
                table: "Disputes",
                column: "ResolvedByUserId",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Matches_Player1SourceMatchId",
                table: "Matches",
                column: "Player1SourceMatchId",
                principalTable: "Matches",
                principalColumn: "MatchId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Matches_Player2SourceMatchId",
                table: "Matches",
                column: "Player2SourceMatchId",
                principalTable: "Matches",
                principalColumn: "MatchId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_ConfirmedByUserId",
                table: "Matches",
                column: "ConfirmedByUserId",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_RejectedByUserId",
                table: "Matches",
                column: "RejectedByUserId",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_ReportedByUserId",
                table: "Matches",
                column: "ReportedByUserId",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);
            // Preserve historical terminal state without guessing whether or how much
            // was paid. A legacy marker prevents any automatic second settlement.
            migrationBuilder.Sql("""
                INSERT INTO TournamentSettlements (TournamentId, SettledAt, IsLegacy)
                SELECT TournamentId, CURRENT_TIMESTAMP, 1 FROM Tournaments WHERE Status = 4;
                """);
            // Only infer a slot where topology has one feeder and its stored winner
            // agrees with the occupied slot. Ambiguous historical brackets fail closed.
            migrationBuilder.Sql("""
                UPDATE Matches AS target SET Player1SourceMatchId = (
                    SELECT source.MatchId FROM Matches AS source
                    WHERE source.NextMatchId = target.MatchId
                      AND source.BracketId = target.BracketId AND source.Round + 1 = target.Round
                      AND source.MatchNumber = target.MatchNumber * 2 - 1
                      AND (target.Player1Id IS NULL OR target.Player1Id = source.WinnerId))
                WHERE (SELECT COUNT(*) FROM Matches AS source
                       WHERE source.NextMatchId = target.MatchId AND source.MatchNumber % 2 = 1) = 1;
                UPDATE Matches AS target SET Player2SourceMatchId = (
                    SELECT source.MatchId FROM Matches AS source
                    WHERE source.NextMatchId = target.MatchId
                      AND source.BracketId = target.BracketId AND source.Round + 1 = target.Round
                      AND source.MatchNumber = target.MatchNumber * 2
                      AND (target.Player2Id IS NULL OR target.Player2Id = source.WinnerId))
                WHERE (SELECT COUNT(*) FROM Matches AS source
                       WHERE source.NextMatchId = target.MatchId AND source.MatchNumber % 2 = 0) = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Disputes_Users_ResolvedByUserId",
                table: "Disputes");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Matches_Player1SourceMatchId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Matches_Player2SourceMatchId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_ConfirmedByUserId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_RejectedByUserId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_ReportedByUserId",
                table: "Matches");

            migrationBuilder.DropTable(
                name: "TournamentSettlements");

            migrationBuilder.DropIndex(
                name: "IX_Matches_ConfirmedByUserId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_Player1SourceMatchId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_Player2SourceMatchId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_RejectedByUserId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_ReportedByUserId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_ResolvedByUserId",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ConfirmedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ConfirmedByUserId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "FinalizedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Player1SourceMatchId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Player2SourceMatchId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposalId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposedPlayer1Score",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposedPlayer2Score",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RejectedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RejectedByUserId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ReportedByUserId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ConflictingPlayer1Score",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ConflictingPlayer2Score",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ResolvedByUserId",
                table: "Disputes");
        }
    }
}
