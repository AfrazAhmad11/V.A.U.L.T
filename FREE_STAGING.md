# Strictly $0 Public Portfolio Staging

Integrated 2026-10-12 with main `8b250e4ef341ad15dc345d894c9caf6f1ca8dc93` (PR #5).
This branch prepares a deployment; it does not provision accounts or prove a live site exists.

See [verification results and remaining gates](deployment/VERIFICATION.md).

## Architecture and Scope

Browser -> Vercel Hobby Services (Vite frontend + ASP.NET Core container backend)
-> Supabase Free PostgreSQL through its IPv4 session pooler. JWT authentication stays
in the backend; this does not switch the application to Supabase Auth or expose its Data API.
Vercel Services are currently Beta; the frontend and backend deploy together in one project.

There is no Render runtime, database, persistent disk, worker, cron job, external uptime
pinger, paid domain, paid database branch, IPv4 add-on, or promotional-credit dependency.
Use the included vercel.app and supabase.com addresses.

**$0 is a configuration/billing constraint, not an uptime promise.** If an account
requires payment details, a trial, an upgrade, or an unavailable Free entitlement, STOP.
Do not attach billing details or upgrade to work around a restriction. An existing
paid workspace/account is not an acceptable target for this guide.

## Audit Findings and Changes

- Main has persisted StartsAt, a registration pair unique index, a wallet Balance
  concurrency token, and transactional roster mutation. Those SQLite transactions
  alone would NOT serialize PostgreSQL joins.
- The small BeginTournamentTransactionAsync helper adds a PostgreSQL tournament row
  lock before reads for join/edit/delete/start. SQLite retains its existing writer
  transaction. Match reporting, confirmation and dispute resolution now take the same tournament lock before reading mutable state. Wallet payouts and entry fees lock shared wallets across tournaments; campus counters lock the winner user row.
- PostgreSQL uses a separate PostgresDbContext and migration history, numeric(18,2),
  timestamptz, and wallet xmin concurrency (covering VP-only changes too). Values
  that would be rounded, or timestamps without a timezone, are rejected before save.
- Tables live in the private vault_app schema. The migration owner and runtime login
  are separate. Supabase anon/authenticated roles get no access to vault_app.
- CORS allows one exact frontend origin with credentials for SignalR negotiation.
  JWT keys stay in environment configuration and survive container restarts.
- The original hardcoded API/hub/checkout frontend origins are configurable.
  SignalR rejoins the group and refetches after reconnect, with bounded initial retries.
- No automatic retry of write commands or EF execution strategy is enabled.
  An interrupted commit may have succeeded: refetch before resubmitting.
- The database is not contacted or migrated during startup. /health/live can remain
  healthy during an outage; /health/ready checks schema access and returns 503.
- Dependency updates remove the observed vulnerable JWT package and move the
  frontend off the Vite prerelease; lockfile security updates stay in supported ranges.

## Public Demo Security Boundary

Outside Development, startup requires Demo:Public=true and PostgreSQL. It refuses
configured Stripe keys or mock-payment mode. App filters permit public reads,
login/register and an explicit allowlist of authorized free tournament, bracket, match and dispute operations. Payments, wallet writes, profile writes and every unknown write endpoint remain denied with 403. Organizer/admin roles must be assigned privately by the database owner; signup cannot assign them.

A SaveChanges guard rejects money/ledger effects even if a controller is bypassed.
Signup creates a zero wallet and cannot grant an organizer/admin role or automatically
verify an institution. The demo SQL constraints add a second, database-level ban on
nonzero wallets, entry fees, prizes and ledger rows. They are mandatory before public access.
Public frontend routes replace wallet/shop/administration with an unavailable notice;
the home screen uses the real tournament list instead of fabricated marketing totals.
The frontend flag is presentation only, NEVER the enforcement mechanism.

The merged integrity implementation requires opponent confirmation, source-owned progression, durable dispute adjudication and one atomic settlement per tournament. Public settlements carry zero amount and cannot create a financial transaction. This remains a noncommercial synthetic demo; no real money or real prizes are approved. Use fictional data and do not import historical passwords or ledgers.

JWT remains in browser localStorage (existing design): XSS would compromise it.
Do not add third-party scripts. There is no refresh-token/revocation system here.
An instance-wide request budget limits auth to 12 requests/minute and other traffic
to 240/minute without trusting spoofable forwarding headers. Shared demo visitors
can hit these limits; this is not a complete abuse-prevention system.

## Verified Free-Tier Constraints

- Render: Free services sleep after 15 idle minutes, can take about a minute to wake,
  and have ephemeral filesystems. The workspace shares 750 free instance hours.
  Without a payment method, excess bandwidth suspends Free services and exhausted
  build minutes stop builds. High service-initiated traffic, including database access,
  can also cause suspension. Do not purchase capacity to recover. No free persistent
  disk, shell or one-off migration job is assumed. [Render Free](https://render.com/docs/free)
- Supabase: Free currently includes 500 MB database storage, 5 GB egress and two active
  projects; inactivity can pause a project after one week. Automatic backups/PITR
  are not included. Resume manually if paused; there is no guaranteed automatic wake.
  [Supabase pricing](https://supabase.com/pricing)
- Vercel Hobby is for personal, noncommercial use. No ads, paid events, sales or
  commercial client use in this demo. Stay on Hobby, not a Pro trial, and accept
  quota suspension instead of upgrading. [Hobby](https://vercel.com/docs/plans/hobby)
- Provider policies may change. Recheck the linked official pages and dashboard
  plan summaries before provisioning. This guide cannot guarantee future pricing.

## Connection Choice

Use **Shared pooler / Session mode**, normally port 5432, copied from Supabase's
Connect dialog. It is IPv4-compatible on Free and suits the long-lived .NET process.
Direct Free endpoints are IPv6; use them for local migrations only if your network
supports IPv6. An IPv4-only workstation can run EF migrations over the session
pooler as a single session. Do not buy the IPv4 add-on. Do not use transaction
pooling on 6543 for this application/migration procedure.
[Supabase connections](https://supabase.com/docs/guides/database/connecting-to-postgres)

Use an Npgsql key/value connection string, NOT an unconverted postgres:// URI:

```text
Host=EXACT-SESSION-POOLER-HOST;Port=5432;Database=postgres;Username=vault_demo.PROJECT_REF;Password=PRIVATE_PASSWORD;SSL Mode=VerifyFull
```

Copy the actual hostname and project reference from the dashboard, never infer them
from region. Quote/escape password delimiters using NpgsqlConnectionStringBuilder.
Use the migration owner username from Connect for migrations; the runtime username
is the custom role vault_demo followed by the project's pooler suffix.

VerifyFull validates the certificate chain AND hostname. Never fix TLS problems by
switching to Require/Disable or Trust Server Certificate. If the endpoint's CA is not
trusted by the container, obtain the appropriate CA from Supabase, install it as a Render
secret file, and add Root Certificate=/etc/secrets/supabase-ca.crt. Validate the exact
pooler certificate/CA; do not substitute an arbitrary downloaded certificate.
[Npgsql TLS](https://www.npgsql.org/doc/security.html)

The application enforces pooling with MaxPoolSize=5, MinPoolSize=0, idle lifetime 60s,
connect timeout 10s, command timeout 20s and no automatic prepared statements.
This bounds the app pool, not the Supabase-wide connection count. Keep a single Render
service and leave room for migrations/admin connections. [Pool limits](https://supabase.com/docs/guides/database/connecting-to-postgres/pooling-and-limits)

## Environment Variables

| Location | Name | Value / handling |
| --- | --- | --- |
| Render | ASPNETCORE_ENVIRONMENT | Production |
| Render | Demo__Public | true; required outside Development |
| Render | Database__Provider | Postgres |
| Render | ConnectionStrings__DefaultConnection | Private Npgsql string above; runtime role only |
| Render | Frontend__Origin | Exact https://YOUR-PROJECT.vercel.app, no path/wildcard |
| Render | Jwt__Key | New cryptographically random key, at least 32 UTF-8 bytes; suggest 48 random bytes encoded as base64 |
| Render | Jwt__Issuer | VaultBackend (default); keep stable |
| Render | Jwt__Audience | VaultFrontend (default); keep stable |
| Render | Payments__EnableMockMode | false |
| Render | Stripe__SecretKey | ABSENT/empty; do not put even test keys in public demo |
| Render | PORT | Supplied by Render; app binds 0.0.0.0:$PORT, Docker fallback 10000 |
| Vercel Production | VITE_BACKEND_URL | https://YOUR-SERVICE.onrender.com, no /api suffix |
| Vercel Production | VITE_PUBLIC_DEMO | true |
| Local migration process only | VAULT_MIGRATION_CONNECTION | Owner connection; never Render or Vercel |
| Local tests/CI only | VAULT_TEST_POSTGRES | Disposable LOCAL server with CREATEDB privileges; never Supabase/project credentials |

VITE_* values are PUBLIC in the built JavaScript. Never put JWT keys, database strings,
passwords, Stripe secrets, Supabase service-role keys or access tokens in them.
No Supabase frontend API key is needed. Keep all local env files untracked.

## Dashboard Setup: Review Before Provisioning

### 1. GitHub

1. Review this PR and the integrity integration checklist below; do not merge blindly.
2. Protect main: require PR approval and the backend/frontend CI checks; disallow force
   pushes and direct bypasses. Configure protection in GitHub Settings -> Rules/Branches.
3. Deploy only reviewed main. Do not point hosting at chore/free-staging-deployment or
   the other task's branch. Public repository Actions standard runners are the intended
   free test environment; no paid/larger runners or hosted secrets in PR CI.
4. CI starts a disposable PostgreSQL 16 service, runs both provider suites, checks both
   migration snapshots, builds Docker, tests frontend configuration and builds Vite.

### 2. Supabase Free

1. Create/use a **Free** organization with an unused Free project allowance. Decline
   Pro/trials/add-ons. Create a dedicated synthetic-demo project in a region near Render.
   Set a strong database password privately. If asked for payment details, STOP.
2. Connect -> Session pooler: record host, port, project suffix and owner login privately.
   Do not copy these values into a tracked file or this PR.
3. Apply PostgreSQL migrations locally as described below. This creates only vault_app schema
   application tables; it does not replay SQLite migrations or copy any SQLite data.
4. SQL Editor: run deployment/demo-database-guard.sql against that new project.
   If constraints fail, STOP and investigate; do not delete/zero existing financial data.
5. SQL Editor: run deployment/runtime-role.sql once. Privately set that login's password
   with ALTER ROLE vault_demo PASSWORD '...'; do not save/share the password-containing
   query as a reusable SQL snippet. Set the runtime pooler username to vault_demo.PROJECT_REF.
6. Project settings -> API/Data API: keep vault_app out of Exposed schemas. Disable Data API
   entirely if not needed. Never expose vault_app merely to make the .NET connection work.
7. Confirm anon/authenticated have no vault_app privileges and the runtime role cannot write
   money or perform DDL. Never use postgres/service_role as the Render runtime identity.
8. Do not enable PITR, paid backups, compute upgrades, paid branching, or the IPv4 add-on.
   Manual synthetic-data export/recreation is acceptable; no production data belongs here.

### 3. Render Free

1. Use an eligible free/Hobby workspace **without a payment method**. If an existing
   workspace has billing attached, do not assume zero overages; do not deploy there.
2. New -> Web Service -> connect AfrazAhmad11/V.A.U.L.T through GitHub.
3. Branch main; runtime Docker; repository root as context; Dockerfile vault-backend/Dockerfile.
   Select **Free** instance, never the default paid alternative. No disk or database.
4. Set the required environment variables above. Use the restricted database role, not
   the owner credential. Set health check /health/live.
5. Auto-deploy: **After CI Checks Pass**, linked branch main. render.yaml expresses this
   same setup; inspect the creation summary if using a Blueprint. It must list one
   Free web service and no paid resources. [Deploy controls](https://render.com/docs/deploys)
6. Supply the intended final Vercel origin before starting the service. Until Vercel exists,
   the backend can run with that reserved exact origin; do not use wildcard CORS.
7. No startup migration or paid pre-deploy command. Apply reviewed schema separately
   BEFORE a schema-dependent main deployment.
8. After deployment, verify /health/live and /health/ready using the public HTTPS URL.
   An 'alive' response alone does not prove database access. Logs must not contain secrets.

### 4. Vercel Hobby Services (full stack)

1. Use the personal **Hobby** plan only. Vercel Services are currently Beta and deploy the frontend and backend together. Do not start a Pro trial or add paid services.
2. Import the personal GitHub repository. Set Root Directory to the repository root (leave it blank) and Framework Preset to **Services**. Keep “Include files outside the root directory” enabled. The root vercel.json defines the Vite frontend service and ASP.NET Core container service.
3. Keep the project’s assigned vercel.app hostname. Set Frontend__Origin to that exact HTTPS origin; never use a wildcard CORS origin.
4. Set VITE_PUBLIC_DEMO=true for Production and for the reviewed PR Preview branch. It is embedded in the frontend at build time. Set VITE_BACKEND_URL to the exact HTTPS origin for each deployment (the primary vercel.app domain in Production and the stable branch domain in Preview). This is embedded at build time and makes API calls use the same origin as the backend rewrite; remove the old Render URL.
5. Production backend settings must include ASPNETCORE_ENVIRONMENT=Production, Demo__Public=true, Database__Provider=Postgres, Payments__EnableMockMode=false, the exact Frontend__Origin, and the verified root CA material/fingerprint. The runtime PostgreSQL connection string must use only the restricted vault_demo role. Put the connection string and JWT signing key in Vercel’s encrypted Production secrets; never in Git or a browser-facing VITE_ variable. Stripe keys and mock-payment mode must remain absent/disabled.
6. The preview can build without database credentials, but it is not a working API demo until its backend environment is configured. Do not copy production database secrets into Preview.
7. Vercel rewrites send /api/* and the tournament hub path to the backend. In the public demo the frontend polls the API for tournament updates, avoiding reliance on process-local SignalR groups across multiple instances.
8. Verify CI and Vercel checks on the final reviewed commit, then verify the public HTTPS frontend, API readiness, authentication, free tournament flow, and direct financial-write rejection. Do not call it live until these checks pass.


## PostgreSQL Migrations

### Windows staging assistant (preferred)

After this PR is reviewed and merged, use a clean checkout of the latest reviewed
`main`. Install **PowerShell 7.4+** (`pwsh`) and the .NET 8 SDK. Windows PowerShell
5.1 is not supported: the existing Npgsql 8 driver needs .NET 8 or newer.

1. In Supabase Connect, choose **Session pooler**, port **5432**, database
   **postgres**. Have the exact project reference and hostname ready. Obtain and
   review the endpoint's CA PEM from Supabase; keep it outside this checkout.
2. In `pwsh`, from the repository root, run:

   ```powershell
   git pull --ff-only origin main
   pwsh -NoProfile -File scripts/staging/staging.ps1 setup
   pwsh -NoProfile -File scripts/staging/staging.ps1 preflight
   ```

   Setup asks for the full approved main SHA, exact target, CA path and two hidden
   password prompts. Choose a distinct runtime password of at least 20 characters.
   It saves current-user Windows DPAPI credentials and the CA under
   `%LOCALAPPDATA%\VAULT\staging`, with access limited to your Windows identity.
   Repeating setup replaces the configuration; it never changes the database.
   No passwords or connection strings belong in commands, environment variables,
   screenshots, Git, Render owner settings or Vercel settings.
3. Read the PASS/FAIL report. PASS requires a real authenticated `VerifyFull`
   connection and fresh catalog checks: all three migrations must be pending,
   `vault_app` must be absent, and no old application objects/history or runtime
   role may exist. Any existing/partial state blocks this fresh installation.
4. Only when separately authorizing installation, run:

   ```powershell
   pwsh -NoProfile -File scripts/staging/staging.ps1 apply
   pwsh -NoProfile -File scripts/staging/staging.ps1 verify
   ```

   Apply requires typing `INSTALL STAGING YOUR_PROJECT_REF`. It revalidates the
   approved main and current state after confirmation, takes an installation lock,
   then applies the checked-in PostgreSQL SQL, `demo-database-guard.sql`, and
   `runtime-role.sql`, in that order, in one transaction. It sets the runtime
   password privately and checks financial guards, effective grants and managed
   `vault` metadata before commit. Post-commit verification authenticates with the
   runtime identity and checks denied operations using EXPLAIN without ANALYZE.
   Verify is repeatable and read-only. Apply deliberately refuses a second install.
5. Configure hosting manually using **only** `vault_demo.PROJECT_REF` and its
   password. The assistant does not export connection strings or configure hosting.
   Never copy the migration-owner credential into Render or Vercel.

If any action fails, provider details are suppressed to avoid leaking secrets.
Correct the indicated phase (checkout/target/certificate/authentication/state).
After an apply error, **do not retry writes**: a lost commit response can mean the
transaction committed. Run `verify` and `preflight` to read current state. All
three applied with valid guards/grants indicates an installed database; an
existing schema/role, partial history, or unknown state needs a separately reviewed
recovery plan. Never drop/reset objects, remove history or weaken TLS to proceed.

To rotate local owner credentials after changing them privately in Supabase, rerun
`setup`. To rotate the runtime password on an installed database, authorize that
change separately in Supabase, update the runtime hosting secret manually, then
rerun setup with the new password and verify. Setup never rotates server passwords.
To remove local credentials, configuration and the assistant's CA copy:

```powershell
pwsh -NoProfile -File scripts/staging/staging.ps1 clear-credentials
```

This does not revoke database passwords or remove your original CA file. DPAPI
protects at rest against other accounts; processes running as your Windows account
can decrypt it. Avoid shell transcription/debug tracing during secret operations.
Re-review and repeat setup when approved main or the CA changes. Network access to
GitHub is required to attest latest main; offline/stale checkouts fail closed. The
operator must confirm GitHub review/branch-protection approval and the intended
Free project: a Git commit or database connection cannot attest dashboard billing,
Data API exposure or the human approval policy.

See [assistant tests and security boundaries](scripts/staging/README.md).

SQLite uses AppDbContext and its existing Migrations directory. PostgreSQL uses
PostgresDbContext and Migrations/Postgres with history in vault_app.__EFMigrationsHistory.
Supabase's `vault` schema belongs to its managed secrets infrastructure. Never access,
modify, rename, drop, or change privileges on that schema to install this application.
Only `vault_app` is application-owned; a `vault` schema existing is not evidence of an
application installation.
Do NOT run an AppDbContext migration command against PostgreSQL. Do NOT use EnsureCreated
on a hosted database or copy the SQLite history table to trick EF into skipping migrations.

### Unapplied staging baseline correction (2026-10-12)

The deployment operator's October 12 Supabase deployment record reports all three
migration IDs as `(Pending)` from a successful database-connected
`dotnet ef migrations list --project vault-backend --context PostgresDbContext --no-build`.

- `20261008231309_InitialPostgres`
- `20261011220437_PostgresMatchIntegrity`
- `20261011230000_PostgresActivateSafeLegacyFinals`

The subsequent update failed with `42501` creating the old schema's migration-history
table, before the first migration applied. No successful retry was reported. This is
historical evidence for the intended staging project, not a fresh post-failure state
attestation or evidence about any other database.

The unapplied PostgreSQL baseline and its two follow-up migrations are corrected in
place to use `vault_app`, retaining their IDs, order and domain operations. There is
no schema-rename migration or data transfer from the managed schema. SQLite migration
files and history are unchanged.

Before a separately authorized deployment, obtain a final read-only check of the
intended project's application migration history and application objects. Confirm
the target project and that none of the three migration IDs has applied; do not
query managed secrets or alter the managed schema. A pending list from the new
`vault_app` history location alone does not prove an old application installation
is absent. **STOP on any evidence of an applied application migration, unexpected
application objects, or uncertain state** and plan a separate migration strategy.
Do not reuse this baseline correction for an already migrated environment. This
fix does not authorize live SQL, migration execution, or deployment.

Use the Windows assistant above for staging installation. The checked-in migration
SQL is generated from the reviewed PostgresDbContext only; do not substitute a local
EF migration listing for authenticated state checks. Use one migration operator;
migrations are not part of every cold start. The app role cannot create/alter tables.

Future domain model changes must generate **both** provider migrations:

```powershell
dotnet ef migrations add CHANGE_NAME --project vault-backend --context AppDbContext --output-dir Migrations
dotnet ef migrations add CHANGE_NAME --project vault-backend --context PostgresDbContext --output-dir Migrations/Postgres
```

Never edit a deployed initial migration to absorb later changes. The exception above
is limited to the verified unapplied staging baseline. PostgreSQL applies
InitialPostgres, PostgresMatchIntegrity, then PostgresActivateSafeLegacyFinals. The
SQLite migration files remain intact. Legacy results are retained, completed tournaments
receive settlement markers, and only safe feeder links and pending finals are backfilled.
CI must detect pending model changes for either context.

SQLite -> PostgreSQL DATA transfer is deliberately NOT included. Start a fresh synthetic
demo. Any future transfer needs a reviewed exporter, identity-sequence reset, UTC/decimal
normalization and ledger/count reconciliation; changing a connection string is not a transfer.

## Local Verification

```powershell
dotnet tool restore
# Local disposable PostgreSQL only; the tests CREATE/DROP their own vault_test_* databases.
$env:VAULT_TEST_POSTGRES = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=LOCAL_TEST_PASSWORD;SSL Mode=Disable'
# The HTTP suite uses the same disposable server with verified TLS. Generate a test-only
# certificate for localhost, enable PostgreSQL ssl, and trust that certificate explicitly.
$env:VAULT_TEST_POSTGRES_TLS = 'Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=LOCAL_TEST_PASSWORD;SSL Mode=VerifyFull;Root Certificate=C:/PRIVATE_TEST_CERT/server.crt'
dotnet test vault-backend.Tests/vault-backend.Tests.csproj --configuration Release
dotnet publish vault-backend/vault-backend.csproj --configuration Release
dotnet ef migrations has-pending-model-changes --project vault-backend --context AppDbContext
dotnet ef migrations has-pending-model-changes --project vault-backend --context PostgresDbContext
docker build -f vault-backend/Dockerfile -t vault-free-staging .
```

Frontend in vault-frontend: npm ci; npm test; set the two VITE variables; npm run build.
The complete suite requires both PostgreSQL variables; it fails without the server or
verified TLS configuration. CI provisions both. Release review requires real results.
Do not point the test server variable at Supabase: the fixture requires database-creation
privileges and intentionally drops only its randomly named test databases.

## Cold Starts, Outages and Operations

- Render wakes on user traffic; accept the wait. The frontend allows a 90-second request
  timeout. No artificial uptime pinger or scheduled anti-sleep job is installed.
- If Supabase is paused, resume it in its dashboard. Connection pooling cannot unpause
  a suspended project. Then verify readiness and refresh the frontend.
- Npgsql discards broken connections; later requests can reconnect. Operational DB
  failures return a sanitized 503, not provider errors/credentials. Schema/auth/TLS
  misconfiguration still requires operator correction, not infinite retries.
- Never automatically replay a POST after a timeout. Read the registration/result first.
- SignalR can disconnect on cold start/redeploy. Reconnect must rejoin and refresh;
  it does not replace database consistency. Missed notifications are recoverable reads.
- Review usage dashboards, retention and quota notifications manually. Stop/suspend
  rather than buy resources. Delete old synthetic accounts/data only through a separately
  approved maintenance process. Database growth has no automatic paid expansion.
- Keep schema backups/export files out of Git. Free has no production recovery/SLA promise.

## Integration and Deployment Checklist

- [ ] PR independently reviewed at its final head.
- [ ] Latest main, including the reviewed match-integrity implementation, integrated.
- [ ] Both migration snapshots match the final shared model.
- [ ] Backend/frontend tests and Docker CI succeed; no skipped PostgreSQL acceptance tests.
- [ ] Free/no-card plan summaries checked on all three providers; no paid resources/add-ons.
- [ ] Dedicated synthetic Supabase schema migrated using owner identity.
- [ ] Demo database constraints installed; runtime role tested; vault_app not Data API exposed.
- [ ] Render runtime contains no owner password, Stripe key, or enabled mock flag.
- [ ] Fresh JWT key configured; exact CORS origin and Vite backend URL agree.
- [ ] Only protected/reviewed main triggers Git-based hosting deployments.
- [ ] Public live AND ready endpoints return 200.
- [ ] Public SPA deep links/refresh work; browser shows no HTTP/mixed-content/CORS errors.
- [ ] Login and free registration verified; duplicate join cannot debit or duplicate membership.
- [ ] Payment/mock/wallet writes and paid tournaments rejected via direct HTTP.
- [ ] Authorized free tournament edits, cancellation, start, results and disputes verified.
- [ ] Signup cannot grant elevated roles or credits; failed wallet insertion leaves no account.
- [ ] SignalR negotiate/connect/reconnect verified on public URLs.
- [ ] Cold-start and manually resumed database behavior observed; outages accepted without upgrades.
- [ ] Public URLs, deployed commit SHA and verification date recorded in the PR.

Until those public checks are completed, describe this as **deployment-ready preparation**,
not a live deployment. A MERGE decision requires the PR's final evidence and integration review.
