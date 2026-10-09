# Staging Preparation Verification

Local verification date: 2026-10-09. Base: main 7ce91b2.

## Passed

- Release backend test suite: 63 passed, zero failed, zero skipped.
- Eleven PostgreSQL integration cases ran against disposable PostgreSQL 16 databases:
  provider-specific migrations, UTC/decimal round trips, duplicate registrations,
  concurrent last-slot joins, insufficient funds, rollback, wallet xmin conflicts,
  join/start serialization, bye/seeding preservation, failed bracket creation,
  database-level demo money restrictions, invalid precision/timestamps, and reconnect
  after terminating a database connection. Some cases contain several assertions/scenarios.
- Twelve hosted configuration/security cases cover demo write restrictions, CORS,
  unavailable database responses, health endpoints, wallet guards and TLS/pool settings.
- Existing SQLite registration and bracket tests remain passing.
- Release backend publish passed; NuGet vulnerability scan found no known vulnerabilities.
- Both EF contexts reported no pending model changes. The design-time factory handles
  absent runtime JWT configuration; the initial host warning is expected for local EF commands.
- Frontend configuration tests: two passed. Production Vite build passed.
- npm audit found zero known vulnerabilities after compatible dependency updates.
- Git whitespace validation passed.

The frontend emits a bundle-size warning (approximately 619 KB minified main chunk).
This is a performance follow-up, not evidence of a failed build.

## Not Yet Verified

- Local Docker engine is unavailable. CI builds the multi-stage image and checks
  non-root execution, a nondefault PORT, live=200 and ready=503 with no database.
  Require successful CI evidence before approving the image.
- The reconnect test uses fresh, nonpooled test connections; it does not simulate
  Supabase pooler failover or prove recovery of every interrupted transaction.
- No cloud resources were provisioned, paid plans selected, or payment details supplied.
- No public URL, provider-specific certificate, Supabase restricted-role connection,
  browser CORS/SignalR interaction, Render cold start or paused-project recovery has
  been exercised against a live deployment. Follow FREE_STAGING.md's checklist.
- Frontend tests check configuration, not full browser end-to-end behavior.

## Review Boundary

Do not merge until independent review and CI pass. This branch is not approval for
real money or competitive match reporting. Those public write paths are disabled.
The separate match-integrity workstream must reconcile model migrations and the small
shared transaction helper changes before its features are enabled in hosted staging.
No match result, dispute resolution or payout algorithm was rewritten here.

Files most likely to overlap with that workstream: Program.cs, AppDbContext.cs,
TournamentsController.cs, BracketService.cs, BracketPage.jsx and both EF snapshots.
The PostgreSQL migration is a fresh-provider baseline, not a SQLite data migration.
