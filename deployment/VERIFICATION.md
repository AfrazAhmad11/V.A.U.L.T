# PostgreSQL Staging Verification

Integration date: 2026-10-12 (Asia/Karachi). Main integrated:
`8b250e4ef341ad15dc345d894c9caf6f1ca8dc93`. Existing deployment branch retained:
`chore/free-staging-deployment`. Nothing merged or deployed.

The original PR #6 integration record below is supplemented by the October 12 schema
collision correction based on merged main `c00a3859e81b27a4071d27c51a2c2cec71c1c576`.
Historical hosting statements describe that original integration, not the current
project state. This correction runs no live Supabase SQL and performs no deployment.

## Changes

- Tournament, registration, edit, cancellation, bracket and match mutations share a
  PostgreSQL tournament-row lock acquired before reading mutable state. Scoped
  tracking is cleared after acquisition so pre-lock reads cannot survive validation.
- Cross-tournament debits, refunds and payouts lock wallets. Multi-wallet refunds
  acquire locks by ascending user ID. Wallet xmin rejects unrelated stale writers.
  Campus champion updates lock the user row, including zero-prize settlements.
- Signup inserts the user/zero-wallet graph in one EF transaction. An insertion
  failure cannot strand a user. Signup roles are always Player; demo verification
  cannot be self-granted. The restricted database identity cannot update roles.
- Public writes use an explicit free-operation allowlist with existing controller
  authorization. Wallet/payment/profile/unknown writes remain denied. SaveChanges
  and PostgreSQL constraints reject nonzero wallets, fees, prizes, settlements and
  financial ledger entries. Runtime privileges prohibit wallet and ledger mutation.
- SignalR retries group invocation on a connected transport instead of repeatedly
  calling start(). Reconnect failures are handled; retries are bounded and cancelled
  on cleanup. Success rejoins and refreshes.
- Readiness checks pending migrations and schema access. Startup does not migrate.

## Migrations and Supabase Procedure

SQLite migration files are unchanged. PostgreSQL applies these migrations in order:

1. `20261008231309_InitialPostgres` (PR #6 baseline; schema corrected to `vault_app`).
2. `20261011220437_PostgresMatchIntegrity` (proposal/reporter/confirmation/rejection
   audit, dispute attribution, source-owned links, settlement table/key/FKs/indexes).
   Existing completed tournaments receive legacy markers without invented amounts;
   unambiguous historical source ownership is backfilled without rewriting results.
3. `20261011230000_PostgresActivateSafeLegacyFinals` (conservative data repair;
   unresolved, contradictory, ambiguous or already settled finals remain blocked).

All three PostgreSQL migration IDs and their ordering are preserved. Their schema
references and history location now use `vault_app`; no rename migration is added.
The October 12 deployment operator record lists all three as Pending and records
`42501` on history-table creation before the first migration applied. This historical
record is not a fresh database-state attestation. See the baseline correction section
in `FREE_STAGING.md`: a final read-only check is required before deployment, and any
evidence of applied application migrations is a STOP condition requiring a separate
strategy. Never inspect secrets, alter permissions, rename, or drop Supabase's managed
`vault` schema. No live SQL or deployment is part of this schema-collision fix.

For a separately authorized deployment, use the dedicated synthetic Supabase Free
project only. As the migration owner,
from repository root with `VAULT_MIGRATION_CONNECTION` set privately to the exact
session-pooler owner connection using `SSL Mode=VerifyFull`:

```powershell
dotnet tool restore
dotnet ef migrations script --idempotent --project vault-backend --context PostgresDbContext --output "$env:TEMP/vault-postgres-review.sql"
# Review that SQL and verify the intended project, then:
dotnet ef database update --project vault-backend --context PostgresDbContext
Remove-Item Env:VAULT_MIGRATION_CONNECTION
```

Only after the final read-only check confirms none of the three migrations was
previously applied, install the corrected baseline in `vault_app`. Then, in that
project's SQL Editor, run `deployment/demo-database-guard.sql`, followed by
`deployment/runtime-role.sql`. These scripts are repeatable for that corrected
`vault_app` installation; grants are reset and the existing role password is preserved.
They do not upgrade an existing PR #6 installation in another schema. If any original
application migration was already applied, STOP before running the update command
or either script and require a separate migration strategy.
Set/change the role password privately. Guard validation failures are a stop signal;
never erase or zero financial history to make the constraints pass. Keep `vault_app`
out of exposed Data API schemas. Never use the owner credential at runtime.
Privately promote a fictional organizer using the owner identity, never signup.
See `FREE_STAGING.md` for exact Render/Vercel environment variables and plan settings.

## Test Evidence

All 672 PR #6 backend cases remain included (including the 327 cases inherited by
PR #6). The schema correction adds three regressions, so the current suite contains:

| Suite | Cases |
| --- | ---: |
| SQLite bracket | 7 |
| SQLite match/result/feeder contract | 260 |
| SQLite registration contract | 32 |
| SQLite migrations | 31 |
| Staging configuration/security | 10 |
| PostgreSQL match/result/feeder contract | 260 |
| PostgreSQL registration contract | 32 |
| PostgreSQL upgrade/legacy migration matrix | 28 |
| PostgreSQL deployment/concurrency/provider tests | 11 |
| PostgreSQL restricted-role HTTP/TLS/SignalR scenario | 1 |
| PostgreSQL protected-schema fresh-install regression | 1 |
| PostgreSQL migration SQL and deployment-script isolation (no database needed) | 2 |
| **Total** | **675** |

PostgreSQL integration total: **333**, using real PostgreSQL, not SQLite or an EF fake;
the two SQL-generation/script checks are additional database-free tests. The original
PR #6 local integration runtime was PostgreSQL 16.15.
Fresh scoped connections participate in races. The PostgreSQL contracts reuse the
same assertions as SQLite, with PostgreSQL triggers, identifiers and exception codes.
No PostgreSQL acceptance cases may be skipped in CI. Fixtures create randomly named
disposable local databases and reset their private schema between cases, cleaning
up databases after the collection. Never supply hosted project credentials to tests.

Concurrency assertions cover last slots, duplicates, shared-wallet overspending,
shared-wallet payouts/campus counters across tournaments, joins against capacity
edits/cancellation/start, concurrent confirmation/rejection/disputes, source-owned
advancement, invalid/missing/foreign/duplicate feeders, late recovery and adjudication
finality, one settlement, and injected failures at each settlement write boundary.
Each asserts persisted membership/counters/balance/ledger/dispute/result state; failures
must roll back and must not emit a committed notification.

The restricted-role scenario starts the actual Production HTTP application against
PostgreSQL with `SSL Mode=VerifyFull` and a trusted test certificate. It exercises:
failed wallet insertion then successful signup retry; ignored role/credit injection;
login with Player role; rejected player administration and direct wallet/payment/profile
requests; paid-tournament rejection; authorized free create/edit/cancel/join/start;
result reporting, confirmation, rejection and organizer adjudication; final appeals;
zero settlements and zero balances; SQL attempts at roles, wallets, ledger and DDL.
A real SignalR client negotiates, joins the group and receives MatchUpdated over the
TestServer long-poll transport. This does not claim public browser WebSocket validation.

Frontend: **7/7** configuration and executable subscription behavior tests; production
build passes. npm audit reports zero vulnerabilities. Both EF model checks pass.
CI builds the non-root Docker image and checks PORT=18081, live=200 and outage ready=503.
The full CI result, head SHA and downloadable `backend-test-evidence/ci.trx` are linked
in PR #6. A prior complete suite run is
https://github.com/AfrazAhmad11/V.A.U.L.T/actions/runs/38180870512 .
Always require a successful CI run for the final PR head, plus independent review.

Schema-collision regression evidence: all **675 passed, 0 failed, 0 skipped** in
[CI run 38287931051](https://github.com/AfrazAhmad11/V.A.U.L.T/actions/runs/38287931051)
at `fc2e1545db7f10cf37c78d44d3084a6799e46fc6`. This verifies the code/test changes;
subsequent documentation review corrections require their own successful final-head
CI. Current head/results and review discussion are maintained on
[PR #7](https://github.com/AfrazAhmad11/V.A.U.L.T/pull/7).
The new local-only fixture verifies unchanged synthetic managed-schema objects,
ownership/ACLs and sentinel data after migration and repeatable application setup,
history only in `vault_app`, and restricted-role queries. It is not a hosted Supabase
test or authorization to inspect managed secrets.

## Outstanding Findings and Deployment Gates

- P0: no known code finding after the covered tests; independent review remains required.
- P1 gate: independent Work Chat review and public-host verification remain pending.
  No Supabase/Render/Vercel resource was provisioned or deployed. Exact provider TLS,
  public browser WebSockets/CORS, Vercel deep-link refresh, Render cold starts and
  manually resumed Supabase projects must be checked after a separately authorized
  deployment. Local/CI PostgreSQL TLS is not proof of a specific Supabase certificate.
- P2: existing frontend lint debt (11 errors, 3 warnings across existing files); lint
  is not currently a CI gate. Production bundle is about 620 KB minified (189 KB gzip).
  Existing localStorage JWT persistence and best-effort notifications remain limitations.
- Local Docker Desktop cannot start (inference socket runtime error); Docker evidence
  comes from Linux CI. The local disposable PostgreSQL runtime was used independently.

Strict $0/month, personal noncommercial demo only: Supabase Free, Render Free with no
payment method, Vercel Hobby, no add-ons/trials/disks/pingers, no financial functionality.
Free-tier docs rechecked 2026-10-12: https://render.com/docs/free ,
https://supabase.com/pricing , https://vercel.com/docs/plans/hobby . Accept quota suspension
instead of purchasing capacity. No uptime or future pricing guarantee is asserted.
