# V.A.U.L.T Engineering Roadmap

This roadmap prioritizes **correctness, security, testability, and operational readiness before feature expansion**.

## Status

- ✅ **Foundation hardening completed**
  - Repository structure cleaned.
  - Generated binaries and the tracked SQLite database removed from the active tree.
  - JWT/Stripe secrets removed from source-controlled configuration.
  - Development mock payments are server-bound and Development-only.
  - Shop pricing is server-authoritative.
  - Organizer ownership checks added for bracket/dispute operations.
  - Server-side DTO validation added.
  - GitHub Actions CI added.
- ✅ **Bracket integrity completed**
  - Deterministic competitive seeding.
  - Safe non-power-of-two bye placement.
  - Automated xUnit coverage for 3, 5, 6, 7, and 8-player fields.
  - Duplicate bracket generation rejected.

## P1 — Data Integrity

These changes should happen before adding new tournament formats.

- ✅ Persist `Tournament.StartsAt` and preserve supplied schedules.
- ✅ Add a composite unique constraint for `TournamentRegistration(TournamentId, UserId)`.
- ✅ Make joins and cancellation refunds transactional; match settlement is now transactional as well.
- ✅ Protect capacity from concurrent joins and capacity edits using SQLite write transactions.
- ✅ Enforce registration states and serialize bracket start against joins; broader lifecycle/settlement invariants remain.
- ✅ Add SQLite integration coverage for schedules, duplicate joins, capacity, entry fees, rollback, cancellation refunds, and concurrent registration/bracket start. Broader ownership/refund/payout coverage remains.

See [registration integrity notes](docs/tournament-registration-integrity.md) for the persisted count invariant, migration prerequisites, and remaining limits.

**Exit criteria:** simultaneous requests cannot overbook a tournament, duplicate a registration, or partially modify wallet/tournament state.

## P1 — Match Result Integrity

- ✅ Persist a participant proposal and require explicit opponent confirmation.
- ✅ Freeze conflicting/rejected reports and require owning organizer/admin resolution.
- ✅ Centralize finalization, provenance-checked advancement and downstream activation.
- ✅ Reject corrections after a downstream result/proposal/dispute exists.
- ✅ Settle confirmed/resolved finals atomically with a unique durable tournament marker.
- ✅ Cover retries, ownership, bracket corrections, write failures and concurrent settlement on SQLite.

See [match result integrity notes](docs/match-result-integrity.md) for API changes,
legacy migration policy and the boundary for automatic correction. Funded escrow remains
an economy milestone.

**Exit criteria:** one participant cannot unilaterally decide a match or trigger a prize payout.

## P1 — Wallet and Prize Economy

Treat any PKR/VP path as financial state, not ordinary CRUD.

- Introduce a funded tournament prize escrow instead of creating prize money at finalization.
- Move reward catalog data to a server-side domain/data source.
- Use Stripe webhooks as the authoritative live-payment confirmation path.
- Add explicit transaction identifiers/idempotency keys instead of relying on description text.
- Make the wallet ledger append-oriented and auditable.
- Add automated tests for deposits, conversion, purchases, refunds, entry fees, and payouts.

**Exit criteria:** every balance change can be traced to exactly one validated business event.

## P1 — Institution and Organizer Trust

- Stop treating an email suffix alone as verified institutional identity.
- Model verification as Pending / Verified / Rejected.
- Require verified affiliation for institution-locked tournaments.
- Define an organizer approval/role-grant workflow instead of relying on manually seeded roles.
- Add audit records for admin/organizer actions.

## P2 — Backend Architecture

Reduce controller responsibilities as the domain grows.

Target direction:

```
API Controllers
      ↓
Application Services
      ↓
Domain Rules
      ↓
EF Core / External Providers
```

Recommended services:

- `TournamentService`
- `MatchService`
- `DisputeService`
- `WalletService`
- `PaymentService`
- `InstitutionVerificationService`

Also add centralized exception handling, structured logging, cancellation tokens, and consistent API error responses.

## P2 — Production Infrastructure

After domain integrity is covered by tests:

- PostgreSQL for hosted environments.
- Dockerfiles and local Docker Compose.
- Environment-specific CORS/origin configuration.
- HTTPS-only production configuration.
- Rate limiting for authentication/payment/reporting endpoints.
- Health/readiness endpoints.
- Structured logs and request correlation IDs.
- Database backup/restore procedure.
- Staging environment before production.

## P3 — Product Expansion

Only after the P1/P2 foundations are stable:

- Team/squad tournaments.
- Round-robin and double-elimination formats.
- Invitations and waitlists.
- Organizer dashboards and analytics.
- Email/in-app notifications.
- Rankings, seasons, achievements, and player history.
- Moderation and audit tooling.
- Real reward fulfillment instead of client-generated presentation codes.

## Portfolio / Release Target

A strong public release should demonstrate:

- Green CI on every PR.
- Meaningful automated backend coverage for brackets, registration, authorization, disputes, and wallet flows.
- No secrets or user databases in the active repository tree.
- One-command documented local setup.
- Deployed demo environment.
- Architecture diagram and API documentation that match the implementation.
- Screenshots/demo video in the README.

## Repository History Note

The old JWT value and previously tracked database/build artifacts remain accessible in historical commits even though they are removed from the current tree. **Never reuse the old JWT key.** If the historical SQLite database ever contained real or sensitive user data, scrub those paths from Git history with a coordinated history rewrite before treating the repository as production-safe.
