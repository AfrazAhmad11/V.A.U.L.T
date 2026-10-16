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
