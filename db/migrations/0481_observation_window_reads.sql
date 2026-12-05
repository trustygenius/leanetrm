-- Current consumers: FuturesMarginSources, CustomCurves, ContractObservationSamples and MarketDates.
-- Scope observation-window reads to declared (series, source, role, [from, to]) intervals and exact
-- pins before delegating complete visibility and authority enforcement to security.read_observation_pins.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';

DO $guard$
DECLARE h record;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR UPDATE;
 PERFORM pg_advisory_xact_lock(730849102);
 FOR h IN SELECT * FROM(VALUES
  ('security.read_observation_pins(uuid,uuid,uuid[])',
   '5630c5d45a7f109235a942e7d454d7c8c2b46d0ccddc757d558bb01e700c690a',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_risk_worker=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.authority_until(text)',
   '1dcba370068feeea50f5211ba5dab275921c36bfe379797d22ffdd11aec607ca',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_risk_worker=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.exact_observation_policy()',
   '873b115bf14fa86dbc9087c3ff1dbf59508d49c3e11be4cac6a9480413e60c3e',
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   's')
 )reviewed(signature,hash,acl,volatility) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(h.signature)
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=h.hash
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef
   AND NOT p.proisstrict AND NOT p.proleakproof AND p.provolatile=h.volatility AND p.proparallel='u'
   AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
       = (SELECT jsonb_agg(x ORDER BY x) FROM jsonb_array_elements_text(h.acl) x)
   AND p.proconfig=ARRAY['search_path=pg_catalog'])
  THEN RAISE EXCEPTION 'observation_window_upgrade: unexpected helper %',h.signature USING ERRCODE='55000';END IF;
 END LOOP;
 IF security.exact_observation_policy() IS NOT TRUE
 THEN RAISE EXCEPTION 'observation_window_upgrade: unexpected SELECT policies' USING ERRCODE='55000';END IF;
END $guard$;

CREATE FUNCTION security.read_observation_windows(
 requested_catalog uuid,
 requested_revision uuid,
 requested_windows jsonb,
 requested_pins uuid[]
) RETURNS SETOF market_data.observations
LANGUAGE plpgsql VOLATILE SECURITY DEFINER
SET search_path=pg_catalog
SET jit=off
SET plan_cache_mode=force_generic_plan
AS $$
DECLARE until_at timestamptz;
BEGIN
 IF requested_catalog IS NULL OR requested_revision IS NULL OR requested_windows IS NULL OR requested_pins IS NULL
  OR coalesce(array_ndims(requested_pins),1)<>1 OR array_position(requested_pins,NULL) IS NOT NULL
  OR jsonb_typeof(requested_windows)<>'array' OR jsonb_array_length(requested_windows)>16384
 THEN RAISE EXCEPTION 'An observation window read requires catalog, revision, at most 16,384 windows and a one-dimensional array of non-null ids' USING ERRCODE='22023';END IF;

 IF EXISTS(
  SELECT 1 FROM jsonb_array_elements(requested_windows) w
  WHERE jsonb_typeof(w)<>'object'
   OR (SELECT count(*) FROM jsonb_object_keys(w))<>5
   OR NOT (w ?& ARRAY['series','source','role','from','to'])
   OR jsonb_typeof(w->'series')<>'string'
   OR jsonb_typeof(w->'source')<>'string'
   OR jsonb_typeof(w->'role')<>'string'
   OR jsonb_typeof(w->'from')<>'string'
   OR jsonb_typeof(w->'to')<>'string'
   OR (w->>'series') !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
   OR btrim(w->>'source')='' OR btrim(w->>'role')=''
   OR (w->>'from') !~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-](?:[01]\d|2[0-3]):[0-5]\d)$'
   OR (w->>'to') !~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-](?:[01]\d|2[0-3]):[0-5]\d)$'
 ) THEN RAISE EXCEPTION 'Observation windows require exact series, source, role and explicit offset bounds' USING ERRCODE='22023';END IF;

 BEGIN
  IF EXISTS(
   SELECT 1 FROM jsonb_array_elements(requested_windows) w
   WHERE NOT isfinite((w->>'from')::timestamptz)
    OR NOT isfinite((w->>'to')::timestamptz)
    OR (w->>'from')::timestamptz > (w->>'to')::timestamptz
  ) THEN RAISE EXCEPTION 'Observation windows require finite ordered bounds' USING ERRCODE='22023';END IF;
 EXCEPTION WHEN invalid_datetime_format OR datetime_field_overflow THEN
  RAISE EXCEPTION 'Observation window bounds must be valid calendar timestamps' USING ERRCODE='22023';
 END;

 until_at=security.authority_until('ReadMarketData');
 -- Reuse the complete point-reader policy, SELECT, scope and worker checks before
 -- probing private observation indexes, including for empty requests.
 PERFORM * FROM security.read_observation_pins(requested_catalog,requested_revision,ARRAY[]::uuid[]);
 IF until_at IS NULL OR clock_timestamp()>=until_at
 THEN RAISE EXCEPTION 'Observation window access denied' USING ERRCODE='42501';END IF;

 RETURN QUERY
 WITH parsed AS MATERIALIZED(
  SELECT DISTINCT (w->>'series')::uuid AS series_id,w->>'source' AS source_code,w->>'role' AS role,
   (w->>'from')::timestamptz AS from_at,(w->>'to')::timestamptz AS to_at
  FROM jsonb_array_elements(requested_windows) w
 ),
 ordered AS(
  SELECT p.series_id,p.source_code,p.role,p.from_at,p.to_at,
   max(p.to_at) OVER(PARTITION BY p.series_id,p.source_code,p.role ORDER BY p.from_at,p.to_at
    ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev_max_to
  FROM parsed p
 ),
 grouped AS(
  SELECT o.series_id,o.source_code,o.role,o.from_at,o.to_at,
   sum(CASE WHEN o.prev_max_to IS NULL OR o.from_at>o.prev_max_to THEN 1 ELSE 0 END)
    OVER(PARTITION BY o.series_id,o.source_code,o.role ORDER BY o.from_at,o.to_at
     ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS grp
  FROM ordered o
 ),
 merged AS MATERIALIZED(
  SELECT g.series_id,g.source_code,g.role,min(g.from_at) AS from_at,max(g.to_at) AS to_at
  FROM grouped g GROUP BY g.series_id,g.source_code,g.role,g.grp
 ),
 candidates AS MATERIALIZED(
  SELECT DISTINCT u.id FROM(
   SELECT matched.id FROM merged m CROSS JOIN LATERAL(
    SELECT v.id FROM market_data.observations v
    WHERE v.catalog_id=requested_catalog AND v.series_id=m.series_id AND v.role=m.role
     AND v.observed_at>=m.from_at AND v.observed_at<=m.to_at
     AND v.definition_revision_id=requested_revision AND v.source_code=m.source_code
    OFFSET 0
   ) matched
   UNION
   SELECT unnest(requested_pins)
  ) u
 )
 SELECT o.* FROM security.read_observation_pins(requested_catalog,requested_revision,ARRAY(SELECT c.id FROM candidates c)) o
 WHERE clock_timestamp()<until_at
 ORDER BY o.observed_at,o.received_at,o.id;

 -- Results stay buffered in the tuplestore until the point reader's final checks
 -- and this invocation's original authority deadline have both passed.
 PERFORM * FROM security.read_observation_pins(requested_catalog,requested_revision,ARRAY[]::uuid[]);
 IF until_at IS NULL OR clock_timestamp()>=until_at
 THEN RAISE EXCEPTION 'Observation window access expired' USING ERRCODE='42501';END IF;
END;
$$;
ALTER FUNCTION security.read_observation_windows(uuid,uuid,jsonb,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_observation_windows(uuid,uuid,jsonb,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_observation_windows(uuid,uuid,jsonb,uuid[]) TO openetrm_runtime,openetrm_risk_worker;
COMMIT;
