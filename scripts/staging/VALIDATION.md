# Validation and security review

Base: `1f08eff6e5db0632e33589d8db763513f2adb1ad` (main after PR #7).
Development used an isolated worktree; the original dirty checkout was preserved.
No live Supabase connection, hosting provisioning, deployment or merge was performed.

## Local results — 2026-10-16

- Windows PowerShell **7.6.5**, .NET SDK **8.0.420**, disposable PostgreSQL **16.15**.
- Backend Release build: passed, zero warnings/errors.
- Assistant suite: **22/22 test groups passed**, including Windows DPAPI/ACLs,
  idempotent setup storage, wrong password, malformed/untrusted/expired CA, wrong
  TLS hostname, stale commit, wrong target fields, partial and old history,
  preexisting schema, repeated apply refusal, transactional failure injection after
  each installation script and password assignment, special-character passwords,
  missing/excess grants, weakened financial constraints, modified signup trigger,
  database CHECK denial, read-only verification, and managed-Vault sentinel retention.
- Checked-in SQL regenerated from PostgresDbContext: canonical SHA-256 matches.
- PostgreSQL and SQLite pending-model checks: passed; neither model changed.
- PowerShell parser and `git diff --check`: passed.
- Broader backend regression suite: **344 passed, then aborted** by the 90-second
  inactivity watchdog while existing PostgreSQL migration/bracket tests were active.
  An earlier unbounded run was stopped after prolonged lack of progress. No failing
  assertion was reported, but this is **not a complete backend pass**. The existing
  Linux CI suite remains a required gate. The timeout's cause has not been established;
  application logic/tests were not changed to work around it.
- Docker daemon was unavailable. A local EDB PostgreSQL binary archive was used
  outside the checkout; no paid or hosted database was needed.

## Security review (implementation self-review)

## Final P2 fixes — 2026-10-17

Reviewed starting head: `0def9fff355b77b2f77c8b2e99480a5b857e3a77`.
P2-1 replaces ignored backend binaries with a dedicated, exact-version driver
project and NuGet content lock. Approved SHA-256 DLL hashes were obtained from a
fresh nuget.org restore into a new isolated package/project/output directory.
The automatic first-use build is checked against those tracked hashes; cached
bytes are rechecked every command and loaded from memory with isolated dependency
resolution. Corrupt/partial/stale caches and preloaded Npgsql fail closed. A valid
cache is reused without an operator rebuild. Trusted local toolchain and process
integrity remain prerequisites; first use needs nuget.org connectivity.

P2-2 adds effective column INSERT checks against the existing table allowlist and
denies column REFERENCES on every application table. Table checks, forbidden role
membership, PUBLIC/API-role checks, restricted valid access and zero-money guards
remain in force. PostgreSQL effective privilege functions account for inherited
grants; tests additionally assert that injected inherited privileges are effective.

Windows PowerShell 7.6.5 / .NET SDK 8.0.420 / disposable loopback PostgreSQL 16.15:

- **24/24 assistant groups passed**, including Windows DPAPI/ACLs and the two new
  groups. Eight unauthorized table/column INSERT/REFERENCES cases, including
  Transactions, Wallets and TournamentSettlements, were each tested as direct,
  PUBLIC and inherited grants (24 injections), with valid-state verification after
  every rollback. Approved restricted column access and owner zero-money denial pass.
- **6/6 driver regression groups passed**: approved isolated bytes; all three DLLs
  modified with preserved timestamps or missing; valid assembly substitution;
  cache reuse without rebuild; adjacent DLL exclusion; preloaded driver rejection
  in a fresh PowerShell process. First-use isolated locked restore/publish succeeded.
- PowerShell parser and `git diff --check` passed. No application code, provider
  migrations, approved migration SQL, SQL manifest or financial deployment guards
  changed relative to the reviewed starting head.
- The earlier **344-pass then 90-second inactivity-watchdog abort** remains the
  Windows backend evidence. No complete Windows backend pass is claimed; no backend
  workaround or timeout-cause claim is made.
- Full Linux CI is required on the new PR head; its exact result/run is recorded
  in the PR description after completion.

Only disposable local test writes occurred. No live database writes, Supabase
connections, deployment, provisioning or merge occurred. The uncertain-COMMIT
boundary is unchanged: stop, obtain fresh verification, and require separate
recovery review before further writes; never retry/reset/drop/replay automatically.
Lost COMMIT-response injection and real Supavisor/hosting behavior remain untested.

## Security review (implementation self-review)

The entry point requires an exact operator-reviewed SHA that equals clean HEAD and
latest remote main, including PR #7. SQL hashes and migration source IDs are checked.
It accepts only the configured exact session-pooler target and the matching owner
and runtime suffixes. The operator must attest human approval and target identity;
GitHub review policy, billing, Data API exposure and dashboard configuration remain
external checks. This is documented rather than reported as automatically verified.

DPAPI credentials and certificates are stored outside Git, under a current-user ACL.
Setup/clear do not contact the database. Every connection uses VerifyFull and the
pinned reviewed CA; credentials use Npgsql's builder. Owner credentials are never
exported to hosting or to environment variables. Provider exceptions and disposal
errors cannot bypass entry-point output redaction. Secrets are transiently present
in process memory; same-user compromise and shell tracing are outside this boundary.

Preflight and verify use read-only transactions and fresh authenticated metadata.
Old history detection reads catalogs, including managed-Vault relation names, and
never reads live Vault contents. Ambiguous or existing state blocks a fresh install.
An advisory lock and serializable transaction protect immediate write revalidation.
All reviewed installation DDL and runtime password assignment share one transaction.
Verified constraints and effective privileges are required before commit; runtime
TLS, SELECT and EXPLAIN authorization checks follow commit. No write retry exists.

No application logic, provider migrations, SQLite history, or existing deployment
SQL was changed. The additional SQL file reproduces the approved PostgreSQL scripts.

Independent PR/security review is still required. Lost COMMIT-response injection,
live Supavisor behavior, and hosting/dashboard checks have not been tested. Setup
can be interrupted between private file writes; rerun it to complete local rotation.
An apply/commit error always requires fresh state verification and separate recovery
review before any further writes; the assistant never drops or resets application data.
