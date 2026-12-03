-- Run once in Supabase SQL Editor AFTER migrations and demo-database-guard.sql.
-- Set the password privately in the dashboard; do not save it in this file.
BEGIN;
DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'vault_demo') THEN
    -- Set least-privilege attributes at creation; Supabase does not grant permission
    -- to ALTER ROLE's LOGIN/SUPERUSER/CREATEDB/CREATEROLE/INHERIT attributes later.
    CREATE ROLE vault_demo LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
  END IF;
END $$;
REVOKE ALL ON SCHEMA vault_app FROM vault_demo;
REVOKE ALL ON ALL TABLES IN SCHEMA vault_app FROM vault_demo;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA vault_app FROM vault_demo;
GRANT CONNECT ON DATABASE postgres TO vault_demo;
GRANT USAGE ON SCHEMA vault_app TO vault_demo;
GRANT SELECT ON ALL TABLES IN SCHEMA vault_app TO vault_demo;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA vault_app TO vault_demo;
GRANT INSERT ON vault_app."Users", vault_app."Wallets" TO vault_demo;
GRANT INSERT, UPDATE, DELETE ON vault_app."Tournaments", vault_app."TournamentRegistrations",
  vault_app."Brackets", vault_app."Matches", vault_app."Disputes" TO vault_demo;
GRANT INSERT ON vault_app."TournamentSettlements" TO vault_demo;
-- Required for campus counters and SELECT FOR UPDATE, never role/profile changes.
GRANT UPDATE ("CampusChampionCount") ON vault_app."Users" TO vault_demo;
-- No wallet updates/deletes, ledger writes, settlement updates/deletes, role updates or DDL.
ALTER ROLE vault_demo SET statement_timeout = '20s';
ALTER ROLE vault_demo SET idle_in_transaction_session_timeout = '20s';
COMMIT;
