# Match result integrity

## Audit and baseline (before implementation)

Starting point: main 7ce91b2, after PR #4. Release build succeeded with the existing
NU1902 JWT advisory; all 40 backend tests passed. CI already builds both applications
and runs the complete backend test project.

ReportScore currently treats one participant's claim as final, writes scores/winner,
fills the first empty downstream slot (or overwrites slot 2), and credits a final's
PrizePool without a durable settlement identity. It accepts disputed/pending matches.
Dispute resolution duplicates advancement, infers provenance from player identity,
does not guard downstream progress, and omits final settlement and SignalR.
FileDispute can reopen a completed/paid final. The frontend celebrates a final
immediately on reporting and offers controls to spectators.

## Required invariants and design

Use Match fields for a single immutable pending proposal: reporter, scores, UTC time,
and proposal UUID. Append AwaitingConfirmation to the enum to preserve stored values.
Confirmation/rejection names that UUID, preventing stale actions from accepting another
proposal. Only the opposing participant can confirm/reject. Same-reporter identical
reports are no-ops; an opponent's conflicting report creates a dispute, never a winner.
An identical opponent report asks them to explicitly confirm.

One MatchResultService owns competitive finalization, dispute resolution, downstream
assignment, final settlement and post-commit notifications. All mutations acquire the
SQLite immediate writer transaction before loading state. No write or notification
survives a rollback. Settlement has TournamentId as its primary key and references the
ledger credit, so payout and campus champion updates happen at most once.

Downstream slots carry source Match IDs and are checked against bracket topology.
Legacy provenance is backfilled only for unique structural feeders whose winner matches
the occupied slot (or whose slot is empty). Ambiguous legacy assignments fail closed.
An immediate participant may be corrected only before that downstream match has a
proposal, scores, winner, dispute, or finalization. InProgress alone means both slots
are assigned; the application has no separate gameplay-start marker. Organizers must
stop external gameplay before correcting such a match. Descendant operations also
require every feeder to remain Completed; a reopened upstream dispute freezes play.

Completed competitive matches may be disputed for organizer correction before their
first adjudication, but a settled tournament cannot be reopened through this API.
Any Resolved or Dismissed dispute permanently prevents participant reopening of that
match through filing, proposal rejection, or a conflicting report. This check shares
the writer transaction with dispute creation, so repeated and concurrent attempts
return 409 without adding audit rows. A future appeal needs a separate explicit
privileged workflow; these endpoints do not provide one.
Organizer decisions include authoritative nonnegative, unequal scores consistent with
the selected participant and required resolution text.

An accepted late dispute can be upheld with the identical authoritative winner and
scores even when the next match has a pending proposal. Recovery checks downstream
topology, unique source ownership, and the existing occupant before restoring Completed
and resolving all open/reviewing dispute records with resolver attribution. It preserves
the source result's finalization time and all downstream participants, scores, proposals,
confirmation fields, and settlement state. A missing/mismatched source or occupant
returns 409. A changed winner or changed scores still uses guarded finalization and
is rejected once downstream play has progressed. Recovery unfreezes descendants; it
does not automatically confirm their proposals or pay a prize.

## Migration and operations

Back up SQLite and stop writers before applying the EF migration. Existing Completed
tournaments receive a legacy settlement marker with unknown match/winner/amount, without
crediting money or inferring historical payments from descriptions. They cannot settle
again. Previously completed matches remain historical results; migration does not claim
they were opponent-confirmed. Review legacy in-progress brackets before resuming play.

PrizePool remains an unfunded configured prize, NOT funded escrow. Escrow and historical
payout reconciliation remain the later wallet/economy milestone. SignalR groups are
public today: notifications contain only match ID and nullable winner ID; private
dispute reasons/evidence never enter hub events or public bracket DTOs. Notifications
are best effort after commit; clients can refetch after transport failure.

Migration: `20261008230525_MatchResultIntegrity` (including designer and model snapshot).
Follow-up: `20261011000000_ActivateSafeLegacyFinals`, a data-only migration with no
model changes, handles both direct upgrades and databases already on the first migration.
It changes only Pending to InProgress for legacy finals with two distinct assigned
participants in an active, unsettled tournament. Every feeder/ancestor must be Completed,
its stored winner must belong to its participants and agree with any competitive scores,
and each occupied slot must agree with its uniquely owned feeder and binary topology.
Scoreless single-participant byes remain valid. Duplicate, missing, foreign, or incorrectly
numbered/rounded feeders, multiple brackets, inconsistent scores/provenance, and open or
reviewing disputes prevent activation. Existing target proposals, scores, confirmation,
rejection, finalization, winner, or dispute history also prevent automatic activation.
No participants, scores, winners, confirmations, audit records, or money are invented.
Ambiguous/corrupt states stay Pending for manual investigation. This migration's Down
is intentionally a no-op: it cannot distinguish migration activation from later play
and must never rewind a live match. Stop writers and back up before either migration.
Apply with `dotnet ef database update --project vault-backend` using normal configured
JWT environment/user secrets. Do not downgrade after accepting new proposals or
settlements: Down removes audit/proposal/settlement data and the previous application
does not understand AwaitingConfirmation. Restore a coordinated backup instead.

## API contract

All mutations require authentication; participant identity always comes from JWT claims.

| Endpoint | Request / behavior |
| --- | --- |
| POST /api/matches/{id}/report | Player1Score, Player2Score; creates proposal, never advances or pays |
| POST /api/matches/{id}/confirm | ProposalId; only opponent, completes and advances/settles atomically |
| POST /api/matches/{id}/reject | ProposalId, Reason, optional EvidenceUrl; only opponent, opens dispute |
| POST /api/disputes | MatchId, Reason, optional EvidenceUrl; participant dispute, no reopening settled tournaments |
| PUT /api/disputes/{id}/resolve | WinnerId, Player1Score, Player2Score, Resolution; owning Organizer or any Admin |

Match mutations return MatchId, Status, WinnerId, ProposalId, and nullable DisputeId
(JSON uses camelCase). Report no longer returns isFinal or claims the tournament is
complete. Match/bracket reads expose pending scores/reporter/UUID/time separately from
authoritative scores and winner. Organizer dispute reads include participant choices and
resolver identity. Reasons/evidence remain restricted to the existing organizer/admin
dispute endpoint. HTTP 400 means invalid scores/text; 403 unauthorized actor; 404 missing
match/dispute; 409 lifecycle, stale proposal, unsafe correction, or settlement conflict.
Database errors propagate, with the whole transaction rolled back.

Identical pending reporter retries and repeated successful confirmations return the
current outcome without further writes or notifications. Repeated rejects are no-ops
while that same proposal remains disputed. Conflicting-report retries, duplicate dispute
filing and repeated resolution safely return 409. An opponent's matching report returns
409 directing them to the explicit confirmation endpoint.

## Test coverage and review

The original bracket, registration and registration-migration test files are unchanged.
MatchResultTests uses migrated SQLite databases and independent file-backed connections
for concurrent confirmations, resolutions, and confirm-versus-reject races. Tests cover
both reporters, score/identity validation, explicit confirmation, conflicting reports,
rejection retries, organizer/admin ownership, corrected slot provenance, unsafe downstream
progress, stale tracked contexts, invalid final topology, zero/positive prizes, missing
wallets, and notification transport failure. Seeded brackets for 3/5/6/7/8 participants
play through all competitive matches to one settlement without altering seed assertions.

SQLite triggers inject failures on Matches, Wallets, Transactions, TournamentSettlements,
Tournaments, Users, and Disputes. Assertions verify fresh database state and absence of
success notifications, including bracket assignment, dispute status, scores, completion,
wallet, campus count, and settlement rollback. MatchResultMigrationTests upgrades legacy
data, preserves numeric statuses/results, refuses ambiguous slot inference, validates
foreign keys/model snapshot, checks settlement key uniqueness, and exercises downgrade/
upgrade before new lifecycle data is accepted.

Self-review: no P0 or new blocking P1 findings. Remaining P1 economy work is funded escrow
and historical payment reconciliation. P2 limits: SQLite writer lock timeouts propagate;
SignalR is best effort; external gameplay has no independent start marker; unsafe legacy
brackets and corrections require manual operational review. Existing dependency
advisories and frontend bundle-size warning are outside this focused change.

## Final verification

Original PR: 68 test cases added; 108 total passed. The review-blocker follow-up adds
43 cases: 151 total passed, 0 failed, 0 skipped. All original 108 cases, including
PR #4's registration and bracket integrity protections, remain unchanged and passing.
The three independent review reproductions are permanent tests. Coverage includes both
semifinals and either winner, owner/Admin recovery, byte-equivalent downstream proposal
snapshots, resuming confirmation after recovery, unsafe overturn/score-change rejection,
invalid provenance, resolved/dismissed audit preservation, concurrent reopening with
independent SQLite writers, equivalent dispute endpoints, and valid/invalid legacy upgrades.
Against reviewed commit `55b8dbf` without the fixes, 11 reproduction cases fail as
expected (all three blockers); the other 23 selected cases pass. The fixes were then
restored and the complete suite rerun successfully. A separate migration-only run
passes all 31 cases.

| Command | Result |
| --- | --- |
| dotnet build vault-backend/vault-backend.csproj --configuration Release --no-restore | Passed, 0 errors, 1 existing NU1902 warning |
| dotnet test vault-backend.Tests/vault-backend.Tests.csproj --configuration Release --no-restore | Passed: 151 / 151 |
| npm ci (vault-frontend) | Passed; existing dependency audit reports 18 vulnerabilities (1 low, 4 moderate, 13 high) |
| npm run build (vault-frontend) | Passed; existing large-chunk warning |
| git diff --check | Passed |

Dependency versions and lockfile were not changed. Full diff self-reviewed, including
migration/snapshot, participant and organizer authorization, rollback/notification
ordering, bracket provenance and settlement identity. No browser automation was run.

Follow-up self-review: no remaining P0/P1/P2 findings introduced by these fixes.
Reviewed recovery authorization, distinct participants, source ownership/topology,
unchanged proposal/audit/settlement state, guarded unsafe changes, all participant
dispute paths, SQLite writer serialization, migration predicates and SQL null handling,
fresh/already-upgraded databases, data preservation, and migration reapplication.
The existing dependency advisories, bundle warning, best-effort notifications, external
gameplay-start limitation, and unfunded prize configuration remain documented limits.
PR #4 registration code and its tests are unchanged. Independent re-review is required;
do not merge or deploy real-money functionality as part of this task.

## Missing-feeder review blocker (reviewed head 70286a9)

The additional P1 review found that discovering ancestors only through existing
NextMatchId links omitted a missing feeder even when its winner already occupied
the destination. Playable now discovers the expected tree from BracketId, previous
Round and match numbers `2*n-1` / `2*n`, independently of those links. Each coordinate
must identify exactly one distinct match. Both feeders must point to the destination;
the incoming link count must be exactly two, including links from other brackets.
Player1SourceMatchId and Player2SourceMatchId must identify the odd/even feeder
respectively, and each occupied slot must contain that feeder's authoritative winner.

Every ancestor is checked, including opening byes. Competitive feeders require
Completed status, distinct participants and nonnegative, unequal authoritative scores
agreeing with their winner. Existing scoreless one-participant opening byes remain
valid; intermediate byes, unexpected opening sources/incoming links, duplicate
coordinates and invalid round/number coordinates fail with MatchResultException 409.
Legacy competitive results do not require newly introduced confirmation timestamps.

All existing report, confirmation, rejection, conflicting-report, dispute filing and
owner/Admin resolution paths call this guard inside Mutate's SQLite writer transaction.
Both competitive finalization callers validate before reaching Finalize/Settle. There
is no separate result/settlement controller path. Seeding, adjudication, advancement
and accounting code are unchanged; no schema or migration change is needed.

Permanent regression tests in MatchFeederTests.cs cover 24 corruption variants across
seven controller paths (168 cases), both missing links on a populated proposed final
(2 cases), and corrupt opening/intermediate ancestors in generated eight-player and
five-player bye-containing trees (4 cases). The generated-bracket playthrough adds
two- and four-player fields to the existing 3/5/6/7/8-player cases. Snapshot assertions
compare every persisted column in matches, brackets, tournaments, disputes, wallets,
transactions, settlements and users, including an unrelated existing payout. Rejection
must preserve all state and emit no success notification.

Against the reviewed service, all six explicit exploit/ancestor reproductions fail:
removing either final feeder link commits a 50-unit TournamentSettlement; missing
deeper links also bypass the guard, including a bye. Restore the fixed service and
force a fresh build after this comparison (restoring file timestamps can otherwise
reuse the vulnerable incremental-build DLL). The baseline was 151/151 passing.

Final local verification for this follow-up:

| Command | Result |
| --- | --- |
| dotnet build vault-backend.Tests/vault-backend.Tests.csproj --configuration Release --no-restore --no-incremental | Passed, 0 errors |
| dotnet test vault-backend.Tests/vault-backend.Tests.csproj --configuration Release --no-restore | 327 passed, 0 failed/skipped; all 151 existing cases preserved, 176 added |
| dotnet test vault-backend.Tests/vault-backend.Tests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~Migration | 31 passed, 0 failed/skipped |
| npm ci; npm run build (vault-frontend) | Passed; existing audit (18 vulnerabilities) and bundle-size warning unchanged |
| git diff --check | Passed |

The pushed head must also pass GitHub CI and receive independent re-review. Leave
the P1 review thread unresolved until reviewer verification; do not merge or deploy.
