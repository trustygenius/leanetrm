-- module: core
-- Current consumer: VolSurfaceStore.Read (the stored surface's `inputsRevised`).
--
-- security.vol_surface_inputs_revised(uuid,uuid) joins a surface's pinned
-- observations to later revisions of the same source facts. Planned for its
-- literal catalog while the statistics of market_data.observations and
-- market_data.knowledge_events predated that catalog's rows, the join was
-- estimated at one row a table and ran as nested catalog-wide scans, past the
-- request deadline. The function now runs under a generic plan, whose estimates
-- do not depend on whether the statistics have seen the catalog, as the
-- observation readers of 0037 and 0227 do.
--
-- The knowledge-visibility test also shared the join's WHERE clause, so the
-- planner could evaluate security.market_fact_visible on every observation it
-- scanned rather than on the later revisions found. Those are now found first
-- and visibility is asked once for each.
--
-- The function's answer, refusals, authority checks, ownership and grants are
-- unchanged.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';

-- Replace only the reviewed definition of 0187 as amended by 0235.
DO $guard$BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.vol_surface_inputs_revised(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='9625e78f1d4a87a8b985379b872221e39bde2377e972af9c74e7e254ee1e6f37'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.provolatile='v' AND p.proparallel='u' AND p.proconfig=ARRAY['search_path=pg_catalog']
  AND(SELECT count(*) FROM pg_proc q WHERE q.pronamespace=p.pronamespace AND q.proname=p.proname)=1
  AND(SELECT array_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
   =ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner'])
 THEN RAISE EXCEPTION 'vol_surface_inputs_revised_upgrade: unexpected function' USING ERRCODE='55000',
  HINT='Restore security.vol_surface_inputs_revised(uuid,uuid) as migrations 0187 and 0235 define it, with its owner and grants, then apply this migration again.';END IF;
END$guard$;

-- Whether any observation a visible surface revision pinned, a settlement or a discount-curve point, has a newer revision
-- of the same source fact known at the bound context: a later knowledge event, visible exactly as the context's market
-- reads are. The later revisions are found before visibility is asked, once for each, under a generic plan.
CREATE OR REPLACE FUNCTION security.vol_surface_inputs_revised(catalog uuid,revision uuid) RETURNS boolean
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET plan_cache_mode=force_generic_plan AS $$
DECLARE revised boolean;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
 THEN RAISE EXCEPTION 'No volatility surface read access' USING ERRCODE='42501';END IF;
 IF NOT EXISTS(SELECT 1 FROM security.request_contexts c WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
  AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user AND c.market_context_id IS NOT NULL AND c.trading_as_of IS NOT NULL)
 THEN RAISE EXCEPTION 'knowledge_coverage' USING ERRCODE='P0001';END IF;
 IF NOT EXISTS(SELECT 1 FROM trading.vol_surface_revisions r WHERE(r.catalog_id,r.id)=(catalog,revision)
  AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_on::timestamp AT TIME ZONE 'UTC')
  AND security.vol_surface_source_visible(r.catalog_id,r.definition_revision_id,r.reference_catalog_id,r.reference_revision_id)
  AND(r.close_id IS NULL OR security.market_close_visible(r.catalog_id,r.close_id)))
 THEN RAISE EXCEPTION 'vol_surface_input' USING ERRCODE='P0001';END IF;
 WITH later AS MATERIALIZED(SELECT DISTINCT o.catalog_id,o.definition_revision_id,o.id FROM trading.vol_surface_inputs i
  JOIN market_data.observations p ON(p.catalog_id,p.id)=(i.catalog_id,i.observation_id)
  JOIN market_data.knowledge_events pe ON(pe.catalog_id,pe.observation_id)=(p.catalog_id,p.id)
  JOIN market_data.observations o ON(o.catalog_id,o.definition_revision_id,o.series_id,o.source_code,o.source_event_id,o.role,o.observed_at)
   =(p.catalog_id,p.definition_revision_id,p.series_id,p.source_code,p.source_event_id,p.role,p.observed_at) AND o.id<>p.id
  JOIN market_data.knowledge_events oe ON(oe.catalog_id,oe.observation_id)=(o.catalog_id,o.id)
  WHERE(i.catalog_id,i.revision_id)=(catalog,revision) AND oe.event_order>pe.event_order)
 SELECT EXISTS(SELECT 1 FROM later l WHERE security.market_fact_visible(l.catalog_id,l.definition_revision_id,l.id)) INTO revised;
 IF NOT security.market_access(catalog,'ReadMarketData') OR NOT security.trading_access(catalog,'ReadTrades')
 THEN RAISE EXCEPTION 'Volatility surface read authority expired' USING ERRCODE='42501';END IF;
 RETURN revised;
END$$;
ALTER FUNCTION security.vol_surface_inputs_revised(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.vol_surface_inputs_revised(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.vol_surface_inputs_revised(uuid,uuid) TO openetrm_runtime;
COMMIT;
