-- Run once in Supabase SQL Editor AFTER migrations and demo-database-guard.sql.
-- Set the password privately in the dashboard; do not save it in this file.
CREATE ROLE vault_demo LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
GRANT CONNECT ON DATABASE postgres TO vault_demo;
GRANT USAGE ON SCHEMA vault TO vault_demo;
GRANT SELECT ON ALL TABLES IN SCHEMA vault TO vault_demo;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA vault TO vault_demo;
GRANT INSERT ON vault."Users", vault."Wallets", vault."TournamentRegistrations" TO vault_demo;
GRANT UPDATE ON vault."Tournaments" TO vault_demo;
-- No money, role-management, DDL, deletion, or match-write privileges.
ALTER ROLE vault_demo SET statement_timeout = '20s';
ALTER ROLE vault_demo SET idle_in_transaction_session_timeout = '20s';
