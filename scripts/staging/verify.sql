-- SELECT-only verification. Effective privileges include PUBLIC and inherited roles.
WITH expected(name, ins, upd, del) AS (VALUES
 ('Users',true,false,false), ('Wallets',true,false,false),
 ('Transactions',false,false,false), ('Tournaments',true,true,true),
 ('TournamentRegistrations',true,true,true), ('Brackets',true,true,true),
 ('Matches',true,true,true), ('Disputes',true,true,true),
 ('TournamentSettlements',true,false,false), ('__EFMigrationsHistory',false,false,false)
), checks AS (
 SELECT count(*)=10 AND bool_and(
   has_table_privilege('vault_demo',c.oid,'SELECT')
   AND has_table_privilege('vault_demo',c.oid,'INSERT')=e.ins
   AND has_table_privilege('vault_demo',c.oid,'UPDATE')=e.upd
   AND has_table_privilege('vault_demo',c.oid,'DELETE')=e.del
   AND NOT has_table_privilege('vault_demo',c.oid,'TRUNCATE,REFERENCES,TRIGGER')
 ) ok FROM expected e JOIN pg_namespace n ON n.nspname='vault_app'
 JOIN pg_class c ON c.relnamespace=n.oid AND c.relname=e.name AND c.relkind='r'
), guard(name, tab, expression) AS (VALUES
 ('demo_no_entry_fee_or_prize','Tournaments','CHECK ((("EntryFee" = (0)::numeric) AND ("PrizePool" = (0)::numeric)))'),
 ('demo_zero_wallet','Wallets','CHECK ((("Balance" = (0)::numeric) AND ("VaultPoints" = 0)))'),
 ('demo_no_transactions','Transactions','CHECK (false)'),
 ('demo_zero_settlement','TournamentSettlements','CHECK (((("Amount" IS NULL) OR ("Amount" = (0)::numeric)) AND ("TransactionId" IS NULL)))')
)
SELECT coalesce((SELECT ok FROM checks),false)
 AND NOT EXISTS(SELECT 1 FROM vault_app."__EFMigrationsHistory" WHERE "ProductVersion" <> '8.0.31')
 AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname='vault_app' AND c.relkind IN ('r','p','v','m','f') AND c.relname NOT IN (SELECT name FROM expected))
 AND (SELECT count(*)=4 AND bool_and(c.convalidated AND pg_get_constraintdef(c.oid)=g.expression)
      FROM guard g JOIN pg_constraint c ON c.conname=g.name
      JOIN pg_class t ON t.oid=c.conrelid AND t.relname=g.tab
      JOIN pg_namespace n ON n.oid=t.relnamespace AND n.nspname='vault_app')
 AND (SELECT count(*)=1 FROM pg_roles WHERE rolname='vault_demo' AND rolcanlogin
      AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls AND NOT rolinherit)
 AND NOT EXISTS(SELECT 1 FROM pg_auth_members m JOIN pg_roles r ON r.oid=m.member WHERE r.rolname='vault_demo')
 AND has_database_privilege('vault_demo',current_database(),'CONNECT')
 AND NOT has_database_privilege('vault_demo',current_database(),'CREATE')
 AND has_schema_privilege('vault_demo','vault_app','USAGE')
 AND NOT has_schema_privilege('vault_demo','vault_app','CREATE')
 AND NOT EXISTS(SELECT 1 FROM pg_namespace n WHERE n.nspname NOT LIKE 'pg_%' AND n.nspname <> 'information_schema'
                AND has_schema_privilege('vault_demo',n.oid,'CREATE'))
 AND NOT EXISTS(SELECT 1 FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid
     JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='vault_app' AND a.attnum>0 AND NOT a.attisdropped
     AND (has_column_privilege('vault_demo',c.oid,a.attnum,'REFERENCES')
       OR has_column_privilege('vault_demo',c.oid,a.attnum,'INSERT') <>
          coalesce((SELECT e.ins FROM expected e WHERE e.name=c.relname),false)
       OR has_column_privilege('vault_demo',c.oid,a.attnum,'UPDATE') <>
          (c.relname IN ('Tournaments','TournamentRegistrations','Brackets','Matches','Disputes') OR (c.relname='Users' AND a.attname='CampusChampionCount'))))
 AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
     WHERE n.nspname='vault_app' AND c.relkind='S'
     AND (NOT has_sequence_privilege('vault_demo',c.oid,'USAGE') OR NOT has_sequence_privilege('vault_demo',c.oid,'SELECT') OR has_sequence_privilege('vault_demo',c.oid,'UPDATE')))
 AND NOT EXISTS(SELECT 1 FROM pg_roles r WHERE r.rolname IN ('anon','authenticated') AND
     (has_schema_privilege(r.oid,'vault_app','USAGE,CREATE') OR EXISTS(
       SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='vault_app'
       AND ((c.relkind='r' AND has_table_privilege(r.oid,c.oid,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'))
         OR (c.relkind='S' AND has_sequence_privilege(r.oid,c.oid,'USAGE,SELECT,UPDATE'))))
       OR EXISTS(SELECT 1 FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid
          JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='vault_app' AND a.attnum>0 AND NOT a.attisdropped
          AND has_column_privilege(r.oid,c.oid,a.attnum,'SELECT,INSERT,UPDATE,REFERENCES'))))
 AND NOT EXISTS(SELECT 1 FROM pg_namespace n, LATERAL aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) a
                WHERE n.nspname='vault_app' AND a.grantee=0)
 AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace,
                LATERAL aclexplode(coalesce(c.relacl,acldefault(CASE WHEN c.relkind='S' THEN 'S'::"char" ELSE 'r'::"char" END,c.relowner))) a
                WHERE n.nspname='vault_app' AND c.relkind IN ('r','S') AND a.grantee=0)
 AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace,
                LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                WHERE n.nspname='vault_app' AND r.rolname='vault_demo' AND a.is_grantable)
 AND NOT EXISTS(SELECT 1 FROM pg_attribute x JOIN pg_class c ON c.oid=x.attrelid
                JOIN pg_namespace n ON n.oid=c.relnamespace, LATERAL aclexplode(x.attacl) a
                WHERE n.nspname='vault_app' AND (a.grantee=0 OR a.is_grantable))
 AND NOT EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='vault_app' AND p.prosecdef)
 AND (SELECT count(*)=1 FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid
      JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_proc p ON p.oid=t.tgfoid
      WHERE n.nspname='vault_app' AND c.relname='Users' AND t.tgname='demo_signup_guard'
        AND t.tgenabled='O' AND t.tgtype=7 AND p.proname='demo_signup_guard'
        AND trim(regexp_replace(p.prosrc, '\s+', ' ', 'g')) = trim(regexp_replace($guard$
BEGIN
  IF NEW."Role" <> 0 OR NEW."IsInstitutionVerified" OR NEW."CampusChampionCount" <> 0 THEN
    RAISE EXCEPTION 'demo signup privilege denied' USING ERRCODE = '23514';
  END IF;
  RETURN NEW;
END
$guard$, '\s+', ' ', 'g')))
 AND NOT EXISTS(SELECT 1 FROM vault_app."Wallets" WHERE "Balance"<>0 OR "VaultPoints"<>0)
 AND NOT EXISTS(SELECT 1 FROM vault_app."Tournaments" WHERE "EntryFee"<>0 OR "PrizePool"<>0)
 AND NOT EXISTS(SELECT 1 FROM vault_app."Transactions")
 AND NOT EXISTS(SELECT 1 FROM vault_app."TournamentSettlements" WHERE ("Amount" IS NOT NULL AND "Amount"<>0) OR "TransactionId" IS NOT NULL);
