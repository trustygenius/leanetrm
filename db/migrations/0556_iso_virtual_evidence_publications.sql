-- module: power
-- Current consumer: IsoVirtualPortfolio (real-time evidence for ISO virtual
-- valuation, through the ISO auctions page, the Blotter and risk).
--
-- security.read_iso_virtual_evidence tested knowledge visibility with
-- security.iso_ftr_visible on every candidate price row. A page load reads
-- thousands of rows that share a few publications, so the read evaluated the
-- same few visibility answers thousands of times and could take longer than a
-- browser waits for the page. The function now finds the candidate rows first
-- and asks for visibility once for each distinct publication among them.
-- iso_ftr_visible is a stable function of the catalog and the publication, so
-- the rows returned, their order and the refusals are unchanged, as are the
-- ownership, settings and grants.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';

-- Replace only the reviewed definition of 0538.
DO $guard$BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR UPDATE;
 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='892f444ef768bc90883ea5c1e6a35b5d6acee3c05df11fe1701327ea6c6de122'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.provolatile='v' AND p.proparallel='u' AND p.proconfig=ARRAY['search_path=pg_catalog','TimeZone=UTC']
  AND(SELECT count(*) FROM pg_proc q WHERE q.pronamespace=p.pronamespace AND q.proname=p.proname)=1
  AND(SELECT array_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
   =ARRAY['openetrm_risk_worker=X/openetrm_security_owner','openetrm_runtime=X/openetrm_security_owner',
    'openetrm_security_owner=X/openetrm_security_owner']
  AND(SELECT provolatile FROM pg_proc WHERE oid=to_regprocedure('security.iso_ftr_visible(uuid,integer)'))='s')
 THEN RAISE EXCEPTION 'iso_virtual_evidence_upgrade: unexpected function' USING ERRCODE='55000',
  HINT='Restore security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz) as migration 0538 defines it, with its owner and grants, and security.iso_ftr_visible(uuid,integer) as a stable function, then apply this migration again.';END IF;
END$guard$;

CREATE OR REPLACE FUNCTION security.read_iso_virtual_evidence(
 catalog uuid,
 ref_catalog uuid,
 ref_revision uuid,
 p_iso_code text,
 p_node_ids uuid[],
 p_from_utc timestamptz,
 p_to_utc timestamptz
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE obs_json jsonb;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(ref_catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_catalog,ref_revision) IS NOT TRUE
 THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 IF p_node_ids IS NULL OR cardinality(p_node_ids) NOT BETWEEN 1 AND 64 OR array_position(p_node_ids,NULL) IS NOT NULL
  OR p_from_utc IS NULL OR p_to_utc IS NULL OR NOT isfinite(p_from_utc) OR NOT isfinite(p_to_utc)
  OR p_to_utc<=p_from_utc OR p_to_utc-p_from_utc>interval '3 days'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;

 -- Reject ambiguous visible RT sources for the same (node, series_role, interval_minutes) (P1-3)
 IF EXISTS(
  SELECT 1 FROM power_data.component_sources cs
  WHERE cs.catalog_id=catalog
   AND cs.iso_reference_catalog_id=ref_catalog
   AND cs.iso_reference_revision_id=ref_revision
   AND cs.iso_market_code=p_iso_code
   AND cs.node_id=ANY(p_node_ids)
   AND ((cs.series_role IN('rt_virtual_hourly_lmp','rt_physical_interval_lmp') AND cs.market='RT')
     OR (cs.series_role='rt_fmm_lmp' AND cs.market='FMM'))
   AND security.iso_ftr_visible(cs.catalog_id,cs.publication_order)
  GROUP BY cs.node_id,cs.series_role,cs.interval_minutes
  HAVING count(*)>1
 ) THEN RAISE EXCEPTION 'iso_virtual_rt_source_ambiguous' USING ERRCODE='22023';END IF;

 WITH candidate AS MATERIALIZED (
  SELECT cs.node_id,cs.series_role,cs.interval_minutes,cs.publication_order source_order,
   cp.starts_at,cp.ends_at,cp.price_measure,cp.price,cp.provider_revision,cp.publication_order
  FROM power_data.component_sources cs
  JOIN power_data.component_prices cp ON(cp.catalog_id,cp.source_id)=(cs.catalog_id,cs.id)
  WHERE cs.catalog_id=catalog
   AND cs.iso_reference_catalog_id=ref_catalog
   AND cs.iso_reference_revision_id=ref_revision
   AND cs.iso_market_code=p_iso_code
   AND cs.node_id=ANY(p_node_ids)
   AND ((cs.series_role IN('rt_virtual_hourly_lmp','rt_physical_interval_lmp') AND cs.market='RT')
     OR (cs.series_role='rt_fmm_lmp' AND cs.market='FMM'))
   AND cp.starts_at>=p_from_utc AND cp.starts_at<p_to_utc
 ), publications AS MATERIALIZED (
  SELECT source_order ordinal FROM candidate UNION SELECT publication_order FROM candidate
 ), visible AS MATERIALIZED (
  SELECT p.ordinal FROM publications p WHERE security.iso_ftr_visible(catalog,p.ordinal)
 ), latest_obs AS (
  SELECT DISTINCT ON(c.node_id,c.series_role,c.interval_minutes,c.starts_at,c.ends_at,c.price_measure)
   c.node_id,c.series_role,c.interval_minutes,c.starts_at,c.ends_at,c.price_measure,
   c.price,c.provider_revision,c.publication_order
  FROM candidate c
  WHERE c.source_order IN(SELECT ordinal FROM visible) AND c.publication_order IN(SELECT ordinal FROM visible)
  ORDER BY c.node_id,c.series_role,c.interval_minutes,c.starts_at,c.ends_at,c.price_measure,
   c.provider_revision DESC,c.publication_order DESC
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'nodeId',o.node_id,'seriesRole',o.series_role,'intervalMinutes',o.interval_minutes,
  'startsAtUtc',to_char(o.starts_at,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
  'endsAtUtc',to_char(o.ends_at,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
  'priceMeasure',o.price_measure,'price',trim_scale(o.price)::text,
  'providerRevision',o.provider_revision)
  ORDER BY o.node_id,o.series_role,o.starts_at,o.price_measure),'[]'::jsonb)
 INTO obs_json
 FROM latest_obs o;

 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN jsonb_build_object('observations',obs_json);
END$$;
ALTER FUNCTION security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz) TO openetrm_runtime,openetrm_risk_worker;
COMMIT;
