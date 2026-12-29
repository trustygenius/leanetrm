-- module: core
-- A save holds up its own workspace only (D649). Publications took one advisory
-- lock for the whole database, so an open save in one workspace delayed every
-- other workspace's saves and every read that resolves current knowledge. What
-- the lock protects is numbered, certified and read per catalog, and a catalog
-- belongs to one workspace (security.market_catalog_scopes), so each workspace
-- now has its own lock.
--
-- security.lock_workspace takes it. Work on the whole database keeps taking the
-- number alone, as migrations, the server upgrade and operators' scripts do;
-- each workspace's lock shares that number, so the two still wait for each other.
--
-- Every routine that took the publication lock (730849102) or the TOU
-- publication lock (730849104) calls it instead. The volatility surface lock
-- (730849154) was only ever taken inside the publication lock and goes. The two
-- server-upgrade routines keep the database-wide lock. No row is rewritten.
-- Current consumers: the rewritten routines, ScheduleStore, ScheduleImports,
-- TouProductStore, ContractDateStore, ContractDateMaterialization,
-- ContractCurveAdmission, CurveDefinitionStore, CustomCurvesStore,
-- RateCurveAdmission and SwapBookingOperations.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- The workspace is the bound request's, whatever catalog the caller names, so a
-- request can neither take nor wait for another workspace's lock. A worker
-- without a request locks its catalog's workspace. With neither, the lock covers
-- the whole database: it can delay others but never lets a save pass unordered.
-- A transaction that needs both takes the whole database first.
-- An expired request still counts, or its transaction would ask for the whole
-- database while it holds its workspace.
CREATE FUNCTION security.lock_workspace(lock integer,catalog uuid DEFAULT NULL) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE scope text;
BEGIN
 SELECT c.tenant_id::text||c.workspace_id::text INTO scope FROM security.request_contexts c
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF NOT FOUND THEN
  SELECT s.tenant_id::text||s.workspace_id::text INTO scope FROM security.market_catalog_scopes s WHERE s.catalog_id=catalog;
 END IF;
 IF scope IS NULL THEN
  PERFORM pg_advisory_xact_lock(lock);
 ELSE
  PERFORM pg_advisory_xact_lock_shared(lock);
  PERFORM pg_advisory_xact_lock(lock,hashtext(scope));
 END IF;
END$$;
ALTER FUNCTION security.lock_workspace(integer,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.lock_workspace(integer,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.lock_workspace(integer,uuid) TO openetrm_runtime;

DO $rewrite$
DECLARE
 p record;
 definition text;
 catalog text;
BEGIN
 FOR p IN SELECT f.oid,f.oid::regprocedure::text AS name,f.prosrc,f.proargnames,
   EXISTS(SELECT 1 FROM pg_trigger t WHERE t.tgfoid=f.oid AND (t.tgtype::integer & 1)=1) AS fires_per_row
  FROM pg_proc f WHERE f.prosrc ~ 'pg_advisory_xact_lock\((730849102|730849104|730849154)\)'
   AND f.oid NOT IN('security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure,
    'security.admit_postgresql_upgrade(uuid,text,text)'::regprocedure)
  ORDER BY f.oid
 LOOP
  -- Where the routine finds its catalog when it runs without a request.
  catalog=CASE
   WHEN 'catalog'=ANY(p.proargnames) OR p.prosrc ~ '\mcatalog uuid\M' THEN 'catalog'
   WHEN 'p_catalog'=ANY(p.proargnames) THEN 'p_catalog'
   WHEN p.fires_per_row THEN 'NEW.catalog_id'
   WHEN p.name='security.record_market_observation_batch()'
    THEN '(SELECT (array_agg(DISTINCT n.catalog_id))[1] FROM new_rows n HAVING count(DISTINCT n.catalog_id)=1)'
  END;
  definition=pg_get_functiondef(p.oid);
  definition=regexp_replace(definition,'\n *PERFORM pg_advisory_xact_lock\(730849154\);','','g');
  definition=regexp_replace(definition,'pg_advisory_xact_lock\((730849102|730849104)\)',
   'security.lock_workspace(\1'||coalesce(','||catalog,'')||')','g');
  EXECUTE definition;
 END LOOP;
 IF EXISTS(SELECT 1 FROM pg_proc f WHERE f.prosrc ~ 'pg_advisory_xact_lock\(\s*(730849102|730849104|730849154)\s*\)'
   AND f.oid NOT IN('security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure,
    'security.admit_postgresql_upgrade(uuid,text,text)'::regprocedure))
 THEN RAISE EXCEPTION 'workspace_save_lock_upgrade: a routine still takes a database-wide lock' USING ERRCODE='55000'; END IF;
END$rewrite$;
COMMIT;
