using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VaultBackend.Data;
namespace VaultBackend.Migrations.Postgres;
public partial class PostgresActivateSafeLegacyFinals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE vault_app."Matches" AS target SET "Status" = 1
            WHERE target."Status" = 0
              AND target."Player1Id" IS NOT NULL AND target."Player2Id" IS NOT NULL
              AND target."Player1Id" <> target."Player2Id"
              AND target."Player1Score" IS NULL AND target."Player2Score" IS NULL
              AND target."WinnerId" IS NULL AND target."FinalizedAt" IS NULL
              AND target."ProposalId" IS NULL AND target."ReportedByUserId" IS NULL
              AND target."ProposedPlayer1Score" IS NULL AND target."ProposedPlayer2Score" IS NULL
              AND target."SubmittedAt" IS NULL AND target."ConfirmedAt" IS NULL
              AND target."ConfirmedByUserId" IS NULL AND target."RejectedAt" IS NULL
              AND target."RejectedByUserId" IS NULL
              AND target."MatchNumber" = 1 AND target."NextMatchId" IS NULL
              AND EXISTS (
                  SELECT 1 FROM vault_app."Brackets" b JOIN vault_app."Tournaments" t ON t."TournamentId" = b."TournamentId"
                  WHERE b."BracketId" = target."BracketId" AND b."TotalRounds" = target."Round"
                    AND b."TotalRounds" > 1 AND t."Status" = 3
                    AND (SELECT COUNT(*) FROM vault_app."Brackets" other WHERE other."TournamentId" = t."TournamentId") = 1
                    AND NOT EXISTS (SELECT 1 FROM vault_app."TournamentSettlements" s WHERE s."TournamentId" = t."TournamentId"))
              AND NOT EXISTS (
                  SELECT 1 FROM vault_app."Disputes" d JOIN vault_app."Matches" m ON m."MatchId" = d."MatchId"
                  WHERE m."BracketId" = target."BracketId" AND (d."Status" IN (0, 1) OR m."MatchId" = target."MatchId"))
              -- "Every" node belongs to one complete, unambiguous binary topology.
              -- "Requiring" all ancestors completed also catches unresolved deeper rounds.
              AND NOT EXISTS (
                  SELECT 1 FROM vault_app."Matches" m WHERE m."BracketId" = target."BracketId" AND (
                      m."Round" < 1 OR m."Round" > target."Round" OR m."MatchNumber" < 1
                      OR (SELECT COUNT(*) FROM vault_app."Matches" duplicate
                          WHERE duplicate."BracketId" = m."BracketId" AND duplicate."Round" = m."Round"
                            AND duplicate."MatchNumber" = m."MatchNumber") <> 1
                      OR (m."MatchId" <> target."MatchId" AND (
                          m."Status" <> 2 OR m."WinnerId" IS NULL
                          OR (m."WinnerId" IS DISTINCT FROM m."Player1Id" AND m."WinnerId" IS DISTINCT FROM m."Player2Id")
                          OR m."Player1Id" = m."Player2Id"
                          OR (m."Player1Id" IS NOT NULL AND m."Player2Id" IS NOT NULL AND (
                              m."Player1Score" IS NULL OR m."Player2Score" IS NULL
                              OR m."Player1Score" < 0 OR m."Player2Score" < 0 OR m."Player1Score" = m."Player2Score"
                              OR m."WinnerId" <> CASE WHEN m."Player1Score" > m."Player2Score"
                                  THEN m."Player1Id" ELSE m."Player2Id" END))
                          OR ((m."Player1Id" IS NULL OR m."Player2Id" IS NULL)
                              AND (m."Player1Score" IS NOT NULL OR m."Player2Score" IS NOT NULL))
                          OR NOT EXISTS (SELECT 1 FROM vault_app."Matches" next WHERE next."MatchId" = m."NextMatchId"
                              AND next."BracketId" = m."BracketId" AND next."Round" = m."Round" + 1
                              AND next."MatchNumber" = (m."MatchNumber" + 1) / 2)))
                      OR (m."Round" = 1 AND (m."Player1SourceMatchId" IS NOT NULL OR m."Player2SourceMatchId" IS NOT NULL))
                      OR (m."Round" > 1 AND (
                          (SELECT COUNT(*) FROM vault_app."Matches" feeder WHERE feeder."NextMatchId" = m."MatchId") <> 2
                          OR NOT EXISTS (SELECT 1 FROM vault_app."Matches" f WHERE f."MatchId" = m."Player1SourceMatchId"
                              AND f."NextMatchId" = m."MatchId" AND f."BracketId" = m."BracketId"
                              AND f."Round" = m."Round" - 1 AND f."MatchNumber" = m."MatchNumber" * 2 - 1
                              AND f."Status" = 2 AND f."WinnerId" = m."Player1Id")
                          OR NOT EXISTS (SELECT 1 FROM vault_app."Matches" f WHERE f."MatchId" = m."Player2SourceMatchId"
                              AND f."NextMatchId" = m."MatchId" AND f."BracketId" = m."BracketId"
                              AND f."Round" = m."Round" - 1 AND f."MatchNumber" = m."MatchNumber" * 2
                              AND f."Status" = 2 AND f."WinnerId" = m."Player2Id")))
                  ))
              AND NOT EXISTS (SELECT 1 FROM vault_app."Matches" foreignFeeder JOIN vault_app."Matches" destination
                  ON destination."MatchId" = foreignFeeder."NextMatchId"
                  WHERE destination."BracketId" = target."BracketId" AND foreignFeeder."BracketId" <> target."BracketId");
            

            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) { }
}