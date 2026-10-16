# Local staging assistant

Entry point: `pwsh -NoProfile -File scripts/staging/staging.ps1 ACTION`.
Actions: `setup`, `preflight`, `apply`, `verify`, `clear-credentials`.
See [the operator runbook](../../FREE_STAGING.md#windows-staging-assistant-preferred).
Requires Windows, PowerShell 7.4+ and the .NET 8 SDK.
No new database driver, secret service, hosting service or paid dependency is added.
The hostname/identity rules follow [Supabase's session-pooler endpoints](https://supabase.com/docs/guides/database/connecting-to-postgres#endpoints-and-ip-versions);
TLS uses [Npgsql VerifyFull](https://www.npgsql.org/doc/security.html).

`Staging.psm1` contains testable database primitives, not an alternative operator
entry point. It has no production test switches. Only staging.ps1 enforces target,
latest-main approval pin, DPAPI, certificate pin, and typed authorization together.
Do not dot-source primitives to bypass those gates.

## Driver provenance

The assistant never loads ignored backend `bin`/`obj` output. Its small dedicated
`driver/Driver.csproj` pins the same Npgsql 8.0.6 and dependencies as the approved
backend. The checked-in NuGet lockfile pins package content; `approved-dlls.json`
pins SHA-256 of the three net8.0 runtime DLLs, established by a fresh isolated
restore/publish from nuget.org. The operator's approved clean checkout is the
authority for both manifests.

On first database command (or an approved dependency change), the assistant
automatically restores in locked mode into a fresh temporary package/project/output
directory, without global package cache or Directory.Build imports. It validates
output bytes before caching under LocalApplicationData/VAULT/driver. Each command
rehashes every DLL; a partial, stale or altered cache fails closed. Stop and review
a mismatch; removing that cache after review permits a fresh automatic build.
No timestamps or locally generated hash manifests are trusted. Setup and credential
clearing need no driver build. A valid cache needs no network restore or rebuild.

Verified bytes load from memory into an isolated assembly context, including package
dependencies; arbitrary adjacent DLLs and backend output cannot participate. A
preloaded Npgsql outside that context is rejected: run each command in a fresh
`pwsh -NoProfile -File` process. Trusted .NET/PowerShell/toolchain and same-user
process integrity remain prerequisites. Changes to dependencies require a fresh
isolated restore/publish, review of lockfile and DLL hashes, and Linux/Windows tests;
never regenerate approved hashes from ignored backend output or an existing cache.

## SQL provenance

`migrations.sql` was generated without a database connection from main after PR #7:

```powershell
dotnet tool restore
dotnet ef migrations script 0 20261011230000_PostgresActivateSafeLegacyFinals --project vault-backend --context PostgresDbContext --configuration Release --output scripts/staging/migrations.sql
```

Review changes to SQL and update `approved-sql.json` using `Get-SqlHash` only after
review. Hashes canonicalize CRLF to LF for Git platform compatibility. The whole
checkout must equal the operator's reviewed SHA and latest remote main; the manifest
alone is not an approval authority. Transaction wrappers in the three approved
scripts are removed in memory to use one outer transaction, including role/password
creation. No automatic EF updates, destructive recovery or write retries exist.

## Tests

Use a disposable local PostgreSQL cluster (16+), with no existing `vault_demo` role.
Enable TLS with a short-lived local test CA/server certificate for **DNS localhost
only**. Do not add 127.0.0.1 to its SAN: the hostname failure test must reject it.
The suite is hardcoded to localhost and creates/drops only a random `vault_test_*`
database and the suite's runtime role. It never reads operator configuration or
contacts Supabase. Never share this cluster with unrelated work.

```powershell
pwsh -NoProfile -File ./scripts/staging/driver-tests.ps1
$password = Read-Host 'Disposable local PostgreSQL password' -AsSecureString
./scripts/staging/tests.ps1 -Certificate C:/PRIVATE_TEST/localhost.crt -Port 55439 -Password $password
```

The tests cover authentication, TLS hostname/CA failure, stale checkout, empty and
partial schema/history, old history, repeated installation refusal, all installation
phase failures and rollback, special-character passwords, effective grants, financial
constraints, managed-Vault preservation, and repeatable read-only verification.
Windows runs also test idempotent private storage, file ACLs and DPAPI round trips.
CI runs the same suite against its disposable TLS-enabled PostgreSQL service.
The separate driver suite checks every dependency for modified/missing bytes,
timestamp-preserving tampering, substituted valid assemblies, preloaded Npgsql,
adjacent DLL exclusion and verified cache reuse. Run suites in separate processes.

## Security review and limitations

- Owner and runtime identities are distinct, passwords use SecureString/DPAPI, and
  NpgsqlConnectionStringBuilder quotes passwords. Secrets/CA stay outside Git.
- Reports contain fixed phase/status text and nonsecret endpoint/migration IDs.
  Provider exceptions and SQL are suppressed. Do not enable PowerShell tracing or
  transcription; same-user processes and debuggers can read process memory.
- Preflight/verify use read-only transactions. Vault access is catalog metadata only.
  Runtime denial checks use EXPLAIN without execution. Constraint definitions and
  validation are checked, and local tests execute denied financial writes.
- Owner database state is rechecked under a serializable transaction and advisory
  lock immediately before writing. Other clients that ignore the advisory lock can
  cause a transaction failure; the assistant stops. One operator is required.
- Existing application schema, role or any old matching application table/history
  fails closed, including unrelated same-name objects. This assistant supports only
  a fresh synthetic staging installation, not upgrades or recovery.
- GitHub main equality is a freshness check. Human review and protected-main policy
  are external prerequisites; dashboard billing and Data API exposure are manual.
- An interrupted commit is uncertain. There is no retry, automatic reset/drop, or
  inferred success from historical evidence. Use fresh verification and review.
  Failure injection covers each installation phase, not a lost COMMIT response or
  a real Supavisor session. These remain operator recovery/integration limitations.
- Setup is idempotent but not a multi-file atomic credential rotation: an interrupted
  setup must be repeated. Local credentials are tied to the current Windows user
  and machine; clear them before transferring/discarding the machine.
- No live Supabase connection or hosting deployment is part of development/tests.
