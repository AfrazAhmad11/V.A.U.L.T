-- Apply once, as migration owner, to a NEW disposable demo database only.
-- These constraints are intentionally separate from the portable domain model.
-- Failure on existing money is a STOP signal, never a reason to delete data.
ALTER TABLE vault."Tournaments"
  ADD CONSTRAINT demo_no_entry_fee_or_prize CHECK ("EntryFee" = 0 AND "PrizePool" = 0);
ALTER TABLE vault."Wallets"
  ADD CONSTRAINT demo_zero_wallet CHECK ("Balance" = 0 AND "VaultPoints" = 0);
ALTER TABLE vault."Transactions"
  ADD CONSTRAINT demo_no_transactions CHECK (false);
ALTER TABLE vault."TournamentSettlements"
  ADD CONSTRAINT demo_zero_settlement CHECK (("Amount" IS NULL OR "Amount" = 0) AND "TransactionId" IS NULL);

-- INSERT permission on Users must never let the runtime identity mint privileges.
CREATE FUNCTION vault.demo_signup_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW."Role" <> 0 OR NEW."IsInstitutionVerified" OR NEW."CampusChampionCount" <> 0 THEN
    RAISE EXCEPTION 'demo signup privilege denied' USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER demo_signup_guard BEFORE INSERT ON vault."Users"
  FOR EACH ROW EXECUTE FUNCTION vault.demo_signup_guard();

REVOKE ALL ON SCHEMA vault FROM PUBLIC;
REVOKE ALL ON ALL TABLES IN SCHEMA vault FROM PUBLIC;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA vault FROM PUBLIC;
-- Supabase creates these roles; vanilla PostgreSQL used in tests may not.
DO $$
DECLARE role_name text;
BEGIN
  FOREACH role_name IN ARRAY ARRAY['anon', 'authenticated'] LOOP
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
      EXECUTE format('REVOKE ALL ON SCHEMA vault FROM %I', role_name);
      EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA vault FROM %I', role_name);
      EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA vault FROM %I', role_name);
    END IF;
  END LOOP;
END $$;
