-- D536: every existing trade table name now means official trades. The sixteen tables that carry trades move, unchanged
-- in name, to the trading_ledger schema and gain an `official` record class; a view under each former name returns the
-- official rows only. Every existing reader and writer therefore keeps reading and booking official trades without a
-- change to its text. A record that is not an official trade (a saved draft or proposal) is refused until the operation
-- that saves one is built; until then the class exists so the boundary can be proven with planted rows.
-- Current consumers: every read and write of the trade tables (through the views) and tools/check_trade_ledger.py.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE SCHEMA trading_ledger;
REVOKE ALL ON SCHEMA trading_ledger FROM PUBLIC;
-- The security owner owns five of the tables and checks deferred constraints on all of them by name at the end of an
-- operation. The runtime and risk worker roles are not granted the schema: they cannot name a ledger table and reach
-- the ledger only through the official views, which bind it by identity.
GRANT USAGE ON SCHEMA trading_ledger TO openetrm_security_owner;

CREATE FUNCTION trading_ledger.refuse_unofficial_trade() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 RAISE EXCEPTION 'unofficial_trade_unsupported' USING ERRCODE='0A000';
END$$;
REVOKE ALL ON FUNCTION trading_ledger.refuse_unofficial_trade() FROM PUBLIC;

DO $ledger$
DECLARE
 ledger constant text[]=ARRAY['trades','trade_instruments','trade_revisions','swap_trade_revisions','ppa_trade_revisions',
  'futures_option_trade_revisions','gas_trade_revisions','gas_storage_trade_revisions','crude_trade_revisions',
  'lng_trade_revisions','rec_forward_trade_revisions','heat_rate_call_trade_revisions','operating_trade_revisions',
  'gas_transport_financial_trades','gas_park_loan_trades','gas_park_custody_trades'];
 relations oid[];name text;item record;holder record;
BEGIN
 SELECT array_agg(c.oid) INTO relations FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
 WHERE n.nspname='trading' AND c.relname=ANY(ledger) AND c.relkind='r' AND c.relrowsecurity AND c.relforcerowsecurity;
 IF coalesce(cardinality(relations),0)<>cardinality(ledger) THEN RAISE EXCEPTION 'official_trade_ledger_upgrade: unexpected trade tables' USING ERRCODE='55000';END IF;

 -- Views, policies and row-typed functions bind a table by identity and would follow it into the ledger. Their
 -- definitions are taken as written, naming trading.<table>, and restated once that name is the official view.
 CREATE TEMP TABLE ledger_columns ON COMMIT DROP AS
  SELECT c.relname AS name,c.relowner AS owner,c.relacl AS acl,
   (SELECT string_agg(quote_ident(a.attname),',' ORDER BY a.attnum) FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped) AS columns
  FROM pg_class c WHERE c.oid=ANY(relations);
 CREATE TEMP TABLE ledger_views ON COMMIT DROP AS
  SELECT c.oid::regclass::text AS name,pg_get_viewdef(c.oid) AS definition,c.reloptions AS options FROM pg_class c
  WHERE c.relkind='v' AND EXISTS(SELECT FROM pg_rewrite r JOIN pg_depend d ON d.classid='pg_rewrite'::regclass AND d.objid=r.oid
   WHERE r.ev_class=c.oid AND d.refclassid='pg_class'::regclass AND d.refobjid=ANY(relations));
 CREATE TEMP TABLE ledger_policies ON COMMIT DROP AS
  SELECT p.polrelid::regclass::text AS relation,p.polname AS name,pg_get_expr(p.polqual,p.polrelid) AS reads,pg_get_expr(p.polwithcheck,p.polrelid) AS writes
  FROM pg_policy p WHERE EXISTS(SELECT FROM pg_depend d WHERE d.classid='pg_policy'::regclass AND d.objid=p.oid
   AND d.refclassid='pg_class'::regclass AND d.refobjid=ANY(relations) AND d.refobjid<>p.polrelid);
 CREATE TEMP TABLE ledger_functions ON COMMIT DROP AS
  SELECT p.oid::regprocedure::text AS signature,pg_get_functiondef(p.oid) AS definition,p.proowner AS owner,p.proacl AS acl
  FROM pg_proc p WHERE EXISTS(SELECT FROM pg_class c WHERE c.oid=ANY(relations) AND(c.reltype=p.prorettype OR c.reltype=ANY(p.proargtypes::oid[])));
 FOR item IN SELECT * FROM ledger_functions LOOP EXECUTE 'DROP FUNCTION '||item.signature;END LOOP;

 -- The record class is fixed for the life of a trade: every row of a trade carries its trade's class.
 ALTER TABLE trading.trades ADD COLUMN official boolean NOT NULL DEFAULT true,
  ADD CONSTRAINT trades_official_class UNIQUE(catalog_id,id,official);
 FOREACH name IN ARRAY ledger LOOP
  CONTINUE WHEN name='trades';
  EXECUTE format('ALTER TABLE trading.%I ADD COLUMN official boolean NOT NULL DEFAULT true,
   ADD CONSTRAINT %I FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading.trades(catalog_id,id,official)',name,name||'_official_class');
 END LOOP;

 FOR item IN SELECT * FROM ledger_columns LOOP
  EXECUTE format('ALTER TABLE trading.%I SET SCHEMA trading_ledger',item.name);
  EXECUTE format('CREATE VIEW trading.%I WITH(security_invoker=true) AS SELECT %s FROM trading_ledger.%I WHERE official',item.name,item.columns,item.name);
  EXECUTE format('ALTER VIEW trading.%I OWNER TO %I',item.name,pg_get_userbyid(item.owner));
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC',item.name);
  FOR holder IN SELECT CASE a.grantee WHEN 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END AS role,
    string_agg(a.privilege_type,',') AS privileges FROM aclexplode(item.acl) a WHERE a.grantee<>item.owner GROUP BY a.grantee LOOP
   EXECUTE format('GRANT %s ON trading.%I TO %s',holder.privileges,item.name,holder.role);
  END LOOP;
 END LOOP;
 CREATE TRIGGER official_only BEFORE INSERT OR UPDATE ON trading_ledger.trades FOR EACH ROW WHEN(NOT NEW.official)
  EXECUTE FUNCTION trading_ledger.refuse_unofficial_trade();

 FOR item IN SELECT * FROM ledger_views LOOP
  EXECUTE format('CREATE OR REPLACE VIEW %s %s AS %s',item.name,
   CASE WHEN item.options IS NULL THEN '' ELSE 'WITH('||array_to_string(item.options,',')||')' END,item.definition);
 END LOOP;
 FOR item IN SELECT * FROM ledger_policies LOOP
  EXECUTE format('ALTER POLICY %I ON %s',item.name,item.relation)||coalesce(' USING('||item.reads||')','')||coalesce(' WITH CHECK('||item.writes||')','');
 END LOOP;
 FOR item IN SELECT * FROM ledger_functions LOOP
  EXECUTE item.definition;
  EXECUTE format('ALTER FUNCTION %s OWNER TO %I',item.signature,pg_get_userbyid(item.owner));
  -- A function with no recorded privileges keeps the default ones it is created with.
  CONTINUE WHEN item.acl IS NULL;
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',item.signature);
  FOR holder IN SELECT CASE a.grantee WHEN 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END AS role
   FROM aclexplode(item.acl) a WHERE a.grantee<>item.owner LOOP
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %s',item.signature,holder.role);
  END LOOP;
 END LOOP;
 IF EXISTS(SELECT FROM ledger_functions f JOIN pg_proc p ON p.oid=f.signature::regprocedure WHERE p.proowner<>f.owner
   OR(SELECT array_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a) IS DISTINCT FROM(SELECT array_agg(a::text ORDER BY a::text) FROM unnest(f.acl) a))
 THEN RAISE EXCEPTION 'official_trade_ledger_upgrade: a restated function changed owner or privileges' USING ERRCODE='55000';END IF;

 -- Only the sixteen official views may read the ledger tables.
 IF EXISTS(SELECT FROM pg_depend d JOIN pg_rewrite r ON d.classid='pg_rewrite'::regclass AND d.objid=r.oid
   JOIN pg_class v ON v.oid=r.ev_class JOIN pg_namespace n ON n.oid=v.relnamespace
   WHERE d.refclassid='pg_class'::regclass AND d.refobjid=ANY(relations) AND NOT(n.nspname='trading' AND v.relname=ANY(ledger)))
  OR EXISTS(SELECT FROM pg_depend d JOIN pg_policy p ON d.classid='pg_policy'::regclass AND d.objid=p.oid
   WHERE d.refclassid='pg_class'::regclass AND d.refobjid=ANY(relations) AND d.refobjid<>p.polrelid)
  OR EXISTS(SELECT FROM pg_proc p JOIN pg_class c ON c.oid=ANY(relations) AND(c.reltype=p.prorettype OR c.reltype=ANY(p.proargtypes::oid[])))
 THEN RAISE EXCEPTION 'official_trade_ledger_upgrade: a reader still binds a ledger table' USING ERRCODE='55000';END IF;
END$ledger$;

-- Six functions depended on where the tables were or on the shape of a ledger row. Each names its text, the number of
-- times it occurs and its replacement.
DO $patch$DECLARE target regprocedure;definition text;step text[];
BEGIN
 FOREACH step SLICE 1 IN ARRAY ARRAY[
  -- Trade references are assigned on the ledger table; instrument references stay where they were.
  ['security.assign_trading_reference()','1',
   $before$IF TG_TABLE_SCHEMA<>'trading' THEN$before$,
   $after$IF(TG_TABLE_SCHEMA,TG_TABLE_NAME) NOT IN(('trading_ledger','trades'),('trading','instruments')) THEN$after$],
  -- Admission compares a new revision with its predecessor as read through the official view, which has no record class.
  ['desk.admit_revision()','1',
   $before$row_data jsonb=to_jsonb(NEW);$before$,
   $after$row_data jsonb=to_jsonb(NEW)-'official';$after$],
  -- A deferred constraint is named by the schema of its table. These four operations defer and then enforce a constraint
  -- that one ledger table shares, by name, with tables that stayed; both are named so its timing does not change.
  ['security.book_gas_park_custody(uuid,jsonb,timestamptz)','2',
   'SET CONSTRAINTS trading.custody_booking','SET CONSTRAINTS trading.custody_booking,trading_ledger.custody_booking'],
  ['security.record_gas_balance_fee(uuid,uuid,uuid,jsonb,timestamptz,uuid,timestamptz)','2',
   'SET CONSTRAINTS trading.gas_balance_fee_integrity','SET CONSTRAINTS trading.gas_balance_fee_integrity,trading_ledger.gas_balance_fee_integrity'],
  ['security.book_gas_transport_financial(uuid,jsonb,timestamptz)','2',
   'trading.transport_financial_receipt,trading.transport_financial_fact','trading.transport_financial_receipt,trading.transport_financial_fact,trading_ledger.transport_financial_fact'],
  ['security.record_gas_transport_financial(uuid,uuid,jsonb,timestamptz,uuid,timestamptz)','2',
   'trading.transport_financial_receipt,trading.transport_financial_fact','trading.transport_financial_receipt,trading.transport_financial_fact,trading_ledger.transport_financial_fact']]
 LOOP
  target=step[1]::regprocedure;definition=pg_get_functiondef(target);
  IF(length(definition)-length(replace(definition,step[3],'')))/length(step[3])<>step[2]::integer
  THEN RAISE EXCEPTION 'official_trade_ledger_upgrade: unexpected text in %',target USING ERRCODE='55000';END IF;
  EXECUTE replace(definition,step[3],step[4]);
 END LOOP;
 -- No operation may set the timing of a ledger table's constraint under the name of the schema the table left.
 IF EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL regexp_matches(p.prosrc,'SET CONSTRAINTS[^;]*;','gi') s(statement)
   JOIN pg_trigger t ON t.tgdeferrable JOIN pg_class c ON c.oid=t.tgrelid AND c.relnamespace='trading_ledger'::regnamespace
   WHERE s.statement[1]~('\mtrading\.'||t.tgname||'\M') AND s.statement[1]!~('\mtrading_ledger\.'||t.tgname||'\M'))
 THEN RAISE EXCEPTION 'official_trade_ledger_upgrade: an operation sets a ledger constraint under its former schema' USING ERRCODE='55000';END IF;
END$patch$;
COMMIT;
