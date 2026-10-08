# Tournament registration integrity

## Invariants and transaction boundary

`FilledSlots` is retained for compatibility with existing APIs and UI. For application-managed
tournaments it must equal the number of `TournamentRegistrations` rows and be no greater than
`MaxSlots`. Registration changes and capacity edits must occur inside the same database write
transaction as the count/status update. Direct SQL/import tools must preserve this invariant.

The SQLite provider's normal EF `BeginTransactionAsync` starts a non-deferred write transaction.
Join takes that lock before reading tournament state, registrations, institution, or wallet.
It validates against the actual registration count, then saves the registration, fee ledger row,
wallet debit, count and status together before committing. Rejected requests dispose the transaction;
database exceptions propagate and the transaction rolls back. No external service runs inside it.

Only Open and FillingFast accept new members. Capacity maps to Open below 75%, FillingFast at
75% or above, and Full at capacity. Editing capacity uses the actual count, rejects shrinking below
membership, and can reopen a full tournament. InProgress and Completed reject joins and edits.
Duplicate API joins return the existing friendly 400 response, including when the tournament is full.
The unique database index also protects writes that bypass the controller.

Bracket generation takes the same write lock before reading its member snapshot and holds it through
the InProgress transition. Its seeding/bye algorithm is unchanged. Cancellation also locks before
reading members/refunding/deleting so a concurrent join cannot slip past the refund snapshot.

Wallet balance is an EF concurrency token: an older wallet operation cannot overwrite a committed
entry-fee debit. Such conflicts propagate rather than silently losing money. Broader wallet conflict
responses, retries, payment idempotency, and settlement remain separate work.

## Schedule semantics

`StartsAt` is a persisted UTC timestamp. An omitted/null create value defaults to UTC now plus
seven days. An omitted/null update retains the existing schedule. Explicit values (including the
CLR minimum date) are never replaced by a fallback. Local DateTime values are converted to UTC;
values without an offset are interpreted as UTC. SQLite reads restore UTC DateTime kind for API output.

## Migration

`20261007225451_TournamentRegistrationIntegrity` adds `StartsAt` and the unique
`(TournamentId, UserId)` index. Existing start times cannot be recovered because they were never
stored. The migration backfills them once from `CreatedAt + 7 days`; organizers should review
historical schedules. It reconciles stored counts and registration-phase statuses while preserving
InProgress and Completed.

Back up the database and stop application writes before applying migrations:

```sh
dotnet ef database update --project vault-backend
```

The application requires its usual configured JWT key during EF design-time startup.
Duplicate registrations or registration counts above capacity cause migration failure and rollback.
Resolve those records explicitly, including any payment implications, before retrying; the migration
does not delete registrations or fabricate refunds. Useful preflight queries:

```sql
SELECT TournamentId, UserId, COUNT(*)
FROM TournamentRegistrations GROUP BY TournamentId, UserId HAVING COUNT(*) > 1;

SELECT t.TournamentId, t.MaxSlots, COUNT(r.RegistrationId) AS Registrations
FROM Tournaments t LEFT JOIN TournamentRegistrations r ON r.TournamentId = t.TournamentId
GROUP BY t.TournamentId, t.MaxSlots HAVING COUNT(r.RegistrationId) > t.MaxSlots;
```

Downgrading drops stored start times and the uniqueness protection. Take a backup first.

## Verification and limits

Baseline at `93aab7d`: Release backend build passed; 7/7 bracket tests passed.
The existing CI already runs the entire test project. Tests now use SQLite, with migrations,
independent contexts, injected database failures, and separate file-backed connections for races.
The frozen seed-placement assertions remain intact.

SQLite serializes writers database-wide; a prolonged lock can still produce a surfaced busy/timeout
error. This implementation adds no distributed lock or automatic request retry. Database uniqueness
is unconditional, while count equality/capacity across arbitrary direct SQL writes is an application
invariant, not a database trigger. Successful joins and capacity edits reconcile the count; the
migration repairs existing drift.

Institution matching retains the current exact-string rule; verified affiliation is a roadmap item.
Prize escrow, two-player confirmation, payout idempotency, and refunding the historical paid fee
when an organizer later changes pricing remain follow-ups. Cancellation retains existing refund
policy. The baseline NU1902 advisory for System.IdentityModel.Tokens.Jwt 7.0.3 remains outside this change.
