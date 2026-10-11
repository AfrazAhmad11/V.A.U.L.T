-- Run once in Supabase SQL Editor AFTER migrations and demo-database-guard.sql.
-- Set the password privately in the dashboard; do not save it in this file.
BEGIN;
DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'vault_demo') THEN
    CREATE ROLE vault_demo LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
  END IF;
END $$;
ALTER ROLE vault_demo LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
REVOKE ALL ON SCHEMA vault FROM vault_demo;
REVOKE ALL ON ALL TABLES IN SCHEMA vault FROM vault_demo;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA vault FROM vault_demo;
GRANT CONNECT ON DATABASE postgres TO vault_demo;
GRANT USAGE ON SCHEMA vault TO vault_demo;
GRANT SELECT ON ALL TABLES IN SCHEMA vault TO vault_demo;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA vault TO vault_demo;
GRANT INSERT ON vault."Users", vault."Wallets" TO vault_demo;
GRANT INSERT, UPDATE, DELETE ON vault."Tournaments", vault."TournamentRegistrations",
  vault."Brackets", vault."Matches", vault."Disputes" TO vault_demo;
GRANT INSERT ON vault."TournamentSettlements" TO vault_demo;
-- Required for campus counters and SELECT FOR UPDATE, never role/profile changes.
GRANT UPDATE ("CampusChampionCount") ON vault."Users" TO vault_demo;
-- No wallet updates/deletes, ledger writes, settlement updates/deletes, role updates or DDL.
ALTER ROLE vault_demo SET statement_timeout = '20s';
ALTER ROLE vault_demo SET idle_in_transaction_session_timeout = '20s';
COMMIT;
