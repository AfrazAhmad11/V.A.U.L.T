using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultBackend.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class PostgresMatchIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmedAt",
                schema: "vault_app",
                table: "Matches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FinalizedAt",
                schema: "vault_app",
                table: "Matches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProposalId",
                schema: "vault_app",
                table: "Matches",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedPlayer1Score",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedPlayer2Score",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RejectedAt",
                schema: "vault_app",
                table: "Matches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RejectedByUserId",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReportedByUserId",
                schema: "vault_app",
                table: "Matches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                schema: "vault_app",
                table: "Matches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConflictingPlayer1Score",
                schema: "vault_app",
                table: "Disputes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConflictingPlayer2Score",
                schema: "vault_app",
                table: "Disputes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TournamentSettlements",
                schema: "vault_app",
                columns: table => new
                {
                    TournamentId = table.Column<int>(type: "integer", nullable: false),
                    MatchId = table.Column<int>(type: "integer", nullable: true),
                    WinnerId = table.Column<int>(type: "integer", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    SettledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsLegacy = table.Column<bool>(type: "boolean", nullable: false),
                    TransactionId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentSettlements", x => x.TournamentId);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Matches_MatchId",
                        column: x => x.MatchId,
                        principalSchema: "vault_app",
                        principalTable: "Matches",
                        principalColumn: "MatchId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalSchema: "vault_app",
                        principalTable: "Tournaments",
                        principalColumn: "TournamentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalSchema: "vault_app",
                        principalTable: "Transactions",
                        principalColumn: "TransactionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentSettlements_Users_WinnerId",
                        column: x => x.WinnerId,
                        principalSchema: "vault_app",
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Matches_ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                column: "Player1SourceMatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                column: "Player2SourceMatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_RejectedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "RejectedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_ReportedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "ReportedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes",
                column: "ResolvedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_MatchId",
                schema: "vault_app",
                table: "TournamentSettlements",
                column: "MatchId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_TransactionId",
                schema: "vault_app",
                table: "TournamentSettlements",
                column: "TransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentSettlements_WinnerId",
                schema: "vault_app",
                table: "TournamentSettlements",
                column: "WinnerId");

            migrationBuilder.AddForeignKey(
                name: "FK_Disputes_Users_ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes",
                column: "ResolvedByUserId",
                principalSchema: "vault_app",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Matches_Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                column: "Player1SourceMatchId",
                principalSchema: "vault_app",
                principalTable: "Matches",
                principalColumn: "MatchId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Matches_Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches",
                column: "Player2SourceMatchId",
                principalSchema: "vault_app",
                principalTable: "Matches",
                principalColumn: "MatchId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "ConfirmedByUserId",
                principalSchema: "vault_app",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_RejectedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "RejectedByUserId",
                principalSchema: "vault_app",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_Users_ReportedByUserId",
                schema: "vault_app",
                table: "Matches",
                column: "ReportedByUserId",
                principalSchema: "vault_app",
                principalTable: "Users",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""

                INSERT INTO vault_app."TournamentSettlements" ("TournamentId", "SettledAt", "IsLegacy")
                SELECT "TournamentId", CURRENT_TIMESTAMP, true FROM vault_app."Tournaments" WHERE "Status" = 4;
                

                UPDATE vault_app."Matches" AS target SET "Player1SourceMatchId" = (
                    SELECT source."MatchId" FROM vault_app."Matches" AS source
                    WHERE source."NextMatchId" = target."MatchId"
                      AND source."BracketId" = target."BracketId" AND source."Round" + 1 = target."Round"
                      AND source."MatchNumber" = target."MatchNumber" * 2 - 1
                      AND (target."Player1Id" IS NULL OR target."Player1Id" = source."WinnerId"))
                WHERE (SELECT COUNT(*) FROM vault_app."Matches" AS source
                       WHERE source."NextMatchId" = target."MatchId" AND source."MatchNumber" % 2 = 1) = 1;
                UPDATE vault_app."Matches" AS target SET "Player2SourceMatchId" = (
                    SELECT source."MatchId" FROM vault_app."Matches" AS source
                    WHERE source."NextMatchId" = target."MatchId"
                      AND source."BracketId" = target."BracketId" AND source."Round" + 1 = target."Round"
                      AND source."MatchNumber" = target."MatchNumber" * 2
                      AND (target."Player2Id" IS NULL OR target."Player2Id" = source."WinnerId"))
                WHERE (SELECT COUNT(*) FROM vault_app."Matches" AS source
                       WHERE source."NextMatchId" = target."MatchId" AND source."MatchNumber" % 2 = 0) = 1;
                

            """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Disputes_Users_ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Matches_Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Matches_Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_RejectedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_Matches_Users_ReportedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropTable(
                name: "TournamentSettlements",
                schema: "vault_app");

            migrationBuilder.DropIndex(
                name: "IX_Matches_ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_RejectedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_ReportedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ConfirmedAt",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ConfirmedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "FinalizedAt",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Player1SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Player2SourceMatchId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposalId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposedPlayer1Score",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ProposedPlayer2Score",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RejectedAt",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RejectedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ReportedByUserId",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                schema: "vault_app",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ConflictingPlayer1Score",
                schema: "vault_app",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ConflictingPlayer2Score",
                schema: "vault_app",
                table: "Disputes");

            migrationBuilder.DropColumn(
                name: "ResolvedByUserId",
                schema: "vault_app",
                table: "Disputes");
        }
    }
}
