-- Current consumers: MarketCloses.Frames, MarketCloses.Frame, MarketDateInputs,
-- MarketReads and close_session_hidden_days. Bound historical close visibility
-- with covering indexes and set-based anti-joins, avoid repeating full pin
-- verification after immutable payload assembly, and add a bounded header reader
-- that reuses batch visibility while preserving exact scalar and RLS semantics.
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
  ('security.authority_until(text)',
   '1dcba370068feeea50f5211ba5dab275921c36bfe379797d22ffdd11aec607ca',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_risk_worker=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.market_close_visible(uuid,uuid)',
   'cfc9e0eb57e6bf05270456dee7e0989faf360f2730a7408cf79261b15838e509',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.market_close_batch_visible(uuid,uuid[])',
   '961198b4b7de22635e6d0cb7af8e25a19f5cffb4b5124d17768a8f5405d21247',
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.read_market_close_parts(uuid,uuid[],uuid)',
   '949174bcb3df081b35061940b23cf83ec35d007a13441af6d06e79ba31d365cb',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner"]'::jsonb,
   'v'),
  ('security.close_in_force(uuid,text,date)',
   '4693a0cd1b29c094b4de21027b94aab20e3de2b3fa48fc437309534161c52e03',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner"]'::jsonb,
   's'),
  ('security.close_session_is_listed(uuid,text)',
   '32b7b423d9aa362839ebbcc57e80caac8791a0e5afe538e0fbed4e961b0e7b4e',
   '["openetrm_security_owner=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner"]'::jsonb,
   'v')
 )reviewed(signature,hash,acl,volatility) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(h.signature)
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=h.hash
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef
   AND NOT p.proisstrict AND NOT p.proleakproof AND p.provolatile=h.volatility AND p.proparallel='u'
   AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
       = (SELECT jsonb_agg(x ORDER BY x) FROM jsonb_array_elements_text(h.acl) x)
   AND p.proconfig=ARRAY['search_path=pg_catalog'])
  THEN RAISE EXCEPTION 'close_visibility_upgrade: unexpected helper %',h.signature USING ERRCODE='55000';END IF;
 END LOOP;
 IF NOT EXISTS(SELECT 1 FROM pg_class c WHERE c.oid='market_data.market_closes'::regclass
  AND encode(sha256(convert_to(jsonb_build_object('enabled',c.relrowsecurity,'forced',c.relforcerowsecurity,
   'policies',(SELECT jsonb_agg(jsonb_build_object('name',p.polname,'command',p.polcmd::text,'permissive',p.polpermissive,
    'roles',(SELECT jsonb_agg(coalesce(r.rolname::text,'public') ORDER BY coalesce(r.rolname::text,'public'))
     FROM unnest(p.polroles)x LEFT JOIN pg_roles r ON r.oid=x),
    'using',pg_get_expr(p.polqual,p.polrelid),'check',pg_get_expr(p.polwithcheck,p.polrelid)) ORDER BY p.polname)
    FROM pg_policy p WHERE p.polrelid=c.oid AND p.polcmd IN('r','*')))::text,'UTF8')),'hex')
   ='871f310d29eec385f8f93b9f05c88217186d34ab0afdb1f0898d1cb546fe8eb3')
 THEN RAISE EXCEPTION 'close_visibility_upgrade: unexpected market_closes SELECT policies' USING ERRCODE='55000';END IF;
END $guard$;

CREATE INDEX market_close_pins_visibility
 ON market_data.market_close_pins(catalog_id,close_id) INCLUDE(definition_revision_id,observation_id);
CREATE INDEX observations_visibility
 ON market_data.observations(catalog_id,id) INCLUDE(observed_at);
CREATE INDEX knowledge_events_visibility
 ON market_data.knowledge_events(catalog_id,observation_id) INCLUDE(revision_id,event_order,publication_xid);
CREATE INDEX market_knowledge_receipts_visibility
 ON market_data.market_knowledge_receipts(catalog_id,event_order) INCLUDE(publication_xid,known_from);

-- Definer close-header reads must not bypass later policy or RLS changes on market_closes.
CREATE FUNCTION security.exact_market_closes_policy() RETURNS boolean
 LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT encode(sha256(convert_to(jsonb_build_object('enabled',c.relrowsecurity,'forced',c.relforcerowsecurity,
  'policies',(SELECT jsonb_agg(jsonb_build_object('name',p.polname,'command',p.polcmd::text,'permissive',p.polpermissive,
   'roles',(SELECT jsonb_agg(coalesce(r.rolname::text,'public') ORDER BY coalesce(r.rolname::text,'public'))
    FROM unnest(p.polroles)x LEFT JOIN pg_roles r ON r.oid=x),
   'using',pg_get_expr(p.polqual,p.polrelid),'check',pg_get_expr(p.polwithcheck,p.polrelid)) ORDER BY p.polname)
   FROM pg_policy p WHERE p.polrelid=c.oid AND p.polcmd IN('r','*')))::text,'UTF8')),'hex')
  ='871f310d29eec385f8f93b9f05c88217186d34ab0afdb1f0898d1cb546fe8eb3'
 FROM pg_class c WHERE c.oid='market_data.market_closes'::regclass;
$$;
ALTER FUNCTION security.exact_market_closes_policy() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.exact_market_closes_policy() FROM PUBLIC;
DO $$BEGIN IF security.exact_market_closes_policy() IS NOT TRUE THEN RAISE EXCEPTION 'close_visibility_upgrade: unexpected market_closes SELECT policies' USING ERRCODE='55000';END IF;END$$;

CREATE OR REPLACE FUNCTION security.market_close_visible(catalog uuid,close_id uuid) RETURNS boolean
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE selected market_data.market_closes;request security.request_contexts;cut record;
BEGIN
 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
 AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 IF request.id IS NULL OR request.expires_at<=clock_timestamp() THEN RETURN false;END IF;
 SELECT * INTO selected FROM market_data.market_closes s WHERE(s.catalog_id,s.id)=(market_close_visible.catalog,market_close_visible.close_id);
 IF NOT FOUND THEN RETURN false;END IF;
 IF NOT EXISTS(SELECT 1 FROM market_data.market_close_sources x WHERE(x.catalog_id,x.close_id)=(market_close_visible.catalog,market_close_visible.close_id))
 OR EXISTS(SELECT 1 FROM market_data.market_close_sources x WHERE(x.catalog_id,x.close_id)=(market_close_visible.catalog,market_close_visible.close_id)
 AND(security.market_fact_visible(catalog,x.definition_revision_id,NULL) IS NOT TRUE
 OR security.reference_version_visible(x.reference_catalog_id,x.reference_revision_id) IS NOT TRUE)) THEN RETURN false;END IF;
 IF request.market_context_id IS NOT NULL THEN
  SELECT t.catalog_id,t.effective_on,t.known_at,m.known_through INTO cut FROM security.operation_knowledge t
   JOIN security.operation_markets m ON(m.catalog_id,m.context_id)=(t.catalog_id,t.id)
   WHERE(t.catalog_id,t.id)=(request.market_catalog_id,request.market_context_id);
  IF NOT FOUND OR cut.catalog_id IS DISTINCT FROM catalog OR selected.business_date>cut.effective_on THEN RETURN false;END IF;
  IF NOT EXISTS(SELECT 1 FROM market_data.market_close_receipts r
   WHERE(r.catalog_id,r.publication_order,r.publication_xid)=(selected.catalog_id,selected.publication_order,selected.publication_xid)
   AND r.known_from<=cut.known_at) THEN RETURN false;END IF;
  -- Decompose independent pin predicates so each check uses its covering index
  -- without repeating the four-way correlated join per pin.
  IF EXISTS(SELECT 1 FROM(SELECT DISTINCT p.definition_revision_id FROM market_data.market_close_pins p
   WHERE(p.catalog_id,p.close_id)=(market_close_visible.catalog,market_close_visible.close_id)) d
   WHERE NOT EXISTS(SELECT 1 FROM market_data.revision_periods v
    WHERE(v.catalog_id,v.revision_id)=(market_close_visible.catalog,d.definition_revision_id)
    AND v.effective_from<=cut.effective_on AND cut.effective_on<v.effective_to))
  OR EXISTS(SELECT 1 FROM market_data.market_close_pins p
   WHERE(p.catalog_id,p.close_id)=(market_close_visible.catalog,market_close_visible.close_id)
   AND NOT EXISTS(SELECT 1 FROM market_data.observations o
    WHERE(o.catalog_id,o.id)=(p.catalog_id,p.observation_id)
    AND o.observed_at<((cut.effective_on+1)::timestamp AT TIME ZONE 'UTC')))
  OR EXISTS(SELECT 1 FROM market_data.market_close_pins p
   WHERE(p.catalog_id,p.close_id)=(market_close_visible.catalog,market_close_visible.close_id)
   AND NOT EXISTS(SELECT 1 FROM market_data.knowledge_events e
    JOIN market_data.market_knowledge_receipts k ON(k.catalog_id,k.event_order,k.publication_xid)=(e.catalog_id,e.event_order,e.publication_xid)
    WHERE(e.catalog_id,e.observation_id)=(p.catalog_id,p.observation_id) AND e.revision_id=p.definition_revision_id
    AND e.event_order<=cut.known_through AND k.known_from<=cut.known_at))
  THEN RETURN false;END IF;
 END IF;
 -- Current mode deliberately has no historical receipt requirement. Both modes
 -- retain fresh authority and the identical request/context through completion.
 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
  AND(q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM(request.market_catalog_id,request.market_context_id))
 OR EXISTS(SELECT 1 FROM market_data.market_close_sources x WHERE(x.catalog_id,x.close_id)=(market_close_visible.catalog,market_close_visible.close_id)
 AND(security.market_fact_visible(catalog,x.definition_revision_id,NULL) IS NOT TRUE
 OR security.reference_version_visible(x.reference_catalog_id,x.reference_revision_id) IS NOT TRUE)) THEN RETURN false;END IF;
 RETURN true;
END;$$;
ALTER FUNCTION security.market_close_visible(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.market_close_visible(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.market_close_visible(uuid,uuid) TO openetrm_runtime;

CREATE OR REPLACE FUNCTION security.market_close_batch_visible(catalog uuid,close_ids uuid[]) RETURNS boolean
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE request security.request_contexts;cut record;source record;until_at timestamptz;
BEGIN
 IF catalog IS NULL OR close_ids IS NULL OR array_ndims(close_ids) IS DISTINCT FROM 1 OR cardinality(close_ids)=0
  OR array_position(close_ids,NULL) IS NOT NULL
  OR(SELECT count(DISTINCT u.id) FROM unnest(close_ids) u(id))<>cardinality(close_ids)
 THEN RETURN false;END IF;
 -- A changed scalar contract remains authoritative. This fallback executes
 -- under the same definer authority as the original close-parts predicate.
 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.market_close_visible(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  AND p.provolatile='v' AND p.proparallel='u' AND p.prokind='f' AND NOT p.proretset AND p.prorettype='boolean'::regtype
  AND p.prosupport=0 AND p.proconfig=ARRAY['search_path=pg_catalog','jit=off']
  AND(SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
      ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb)
 THEN RETURN NOT EXISTS(SELECT 1 FROM unnest(close_ids)requested(id) WHERE security.market_close_visible(catalog,requested.id) IS NOT TRUE);END IF;
 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 until_at=security.authority_until('ReadMarketData');
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp()
 THEN RETURN false;END IF;
 IF(SELECT count(*) FROM market_data.market_closes s WHERE s.catalog_id=$1 AND s.id=ANY($2))<>cardinality(close_ids)
  OR EXISTS(SELECT 1 FROM unnest(close_ids)requested(id) WHERE NOT EXISTS(
   SELECT 1 FROM market_data.market_close_sources x WHERE x.catalog_id=$1 AND x.close_id=requested.id))
 THEN RETURN false;END IF;
 FOR source IN SELECT DISTINCT x.definition_revision_id,x.reference_catalog_id,x.reference_revision_id
  FROM market_data.market_close_sources x WHERE x.catalog_id=$1 AND x.close_id=ANY($2) LOOP
  IF security.market_fact_visible(catalog,source.definition_revision_id,NULL) IS NOT TRUE
   OR security.reference_version_visible(source.reference_catalog_id,source.reference_revision_id) IS NOT TRUE
  THEN RETURN false;END IF;
 END LOOP;
 IF request.market_context_id IS NOT NULL THEN
  SELECT t.catalog_id,t.effective_on,t.known_at,m.known_through INTO cut FROM security.operation_knowledge t
   JOIN security.operation_markets m ON(m.catalog_id,m.context_id)=(t.catalog_id,t.id)
   WHERE(t.catalog_id,t.id)=(request.market_catalog_id,request.market_context_id);
  IF NOT FOUND OR cut.catalog_id IS DISTINCT FROM catalog THEN RETURN false;END IF;
  IF EXISTS(SELECT 1 FROM market_data.market_closes s WHERE s.catalog_id=$1 AND s.id=ANY($2)
   AND(s.business_date>cut.effective_on OR NOT EXISTS(SELECT 1 FROM market_data.market_close_receipts r
    WHERE(r.catalog_id,r.publication_order,r.publication_xid)=(s.catalog_id,s.publication_order,s.publication_xid)
    AND r.known_from<=cut.known_at)))
  THEN RETURN false;END IF;
  -- Preserve every pin, including supplemental sources and unrelated retained
  -- pins, strictly scoped to deduplicated pins of the requested closes so
  -- unrelated catalog history is never scanned.
  IF EXISTS(SELECT 1 FROM(SELECT DISTINCT p.definition_revision_id FROM market_data.market_close_pins p
   WHERE p.catalog_id=$1 AND p.close_id=ANY($2)) d
   WHERE NOT EXISTS(SELECT 1 FROM market_data.revision_periods v
    WHERE(v.catalog_id,v.revision_id)=($1,d.definition_revision_id)
    AND v.effective_from<=cut.effective_on AND cut.effective_on<v.effective_to))
  THEN RETURN false;END IF;
  IF EXISTS(
   WITH pins AS MATERIALIZED(
    SELECT DISTINCT p.observation_id,p.definition_revision_id
    FROM market_data.market_close_pins p
    WHERE p.catalog_id=$1 AND p.close_id=ANY($2)
   )
   SELECT 1 FROM pins p
   WHERE NOT EXISTS(SELECT 1 FROM market_data.observations o
    WHERE(o.catalog_id,o.id)=($1,p.observation_id)
     AND o.observed_at<((cut.effective_on+1)::timestamp AT TIME ZONE 'UTC'))
   OR NOT EXISTS(SELECT 1 FROM market_data.knowledge_events e
    JOIN market_data.market_knowledge_receipts k ON(k.catalog_id,k.event_order,k.publication_xid)=(e.catalog_id,e.event_order,e.publication_xid)
    WHERE(e.catalog_id,e.observation_id)=($1,p.observation_id) AND e.revision_id=p.definition_revision_id
     AND e.event_order<=cut.known_through AND k.known_from<=cut.known_at)
  ) THEN RETURN false;END IF;
 END IF;
 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
  AND(q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM(request.market_catalog_id,request.market_context_id))
 THEN RETURN false;END IF;
 FOR source IN SELECT DISTINCT x.definition_revision_id,x.reference_catalog_id,x.reference_revision_id
  FROM market_data.market_close_sources x WHERE x.catalog_id=$1 AND x.close_id=ANY($2) LOOP
  IF security.market_fact_visible(catalog,source.definition_revision_id,NULL) IS NOT TRUE
   OR security.reference_version_visible(source.reference_catalog_id,source.reference_revision_id) IS NOT TRUE
  THEN RETURN false;END IF;
 END LOOP;
 RETURN clock_timestamp()<until_at AND security.market_access(catalog,'ReadMarketData') IS TRUE;
END;$$;
ALTER FUNCTION security.market_close_batch_visible(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.market_close_batch_visible(uuid,uuid[]) FROM PUBLIC;

-- Post-read authority check for immutable closes already admitted by
-- market_close_batch_visible in the same call. Falls back to the full scalar
-- predicate if market_close_visible has drifted from its reviewed definition.
CREATE FUNCTION security.market_close_batch_authority(catalog uuid,close_ids uuid[],until_at timestamptz) RETURNS boolean
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE request security.request_contexts;source record;
BEGIN
 IF catalog IS NULL OR close_ids IS NULL OR array_ndims(close_ids) IS DISTINCT FROM 1 OR cardinality(close_ids)=0
  OR array_position(close_ids,NULL) IS NOT NULL
  OR(SELECT count(DISTINCT u.id) FROM unnest(close_ids) u(id))<>cardinality(close_ids)
 THEN RETURN false;END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.market_close_visible(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  AND p.provolatile='v' AND p.proparallel='u' AND p.prokind='f' AND NOT p.proretset AND p.prorettype='boolean'::regtype
  AND p.prosupport=0 AND p.proconfig=ARRAY['search_path=pg_catalog','jit=off']
  AND(SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
      ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb)
 THEN RETURN security.market_close_batch_visible(catalog,close_ids);END IF;
 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp()
 THEN RETURN false;END IF;
 FOR source IN SELECT DISTINCT x.definition_revision_id,x.reference_catalog_id,x.reference_revision_id
  FROM market_data.market_close_sources x WHERE x.catalog_id=$1 AND x.close_id=ANY($2) LOOP
  IF security.market_fact_visible(catalog,source.definition_revision_id,NULL) IS NOT TRUE
   OR security.reference_version_visible(source.reference_catalog_id,source.reference_revision_id) IS NOT TRUE
  THEN RETURN false;END IF;
 END LOOP;
 RETURN clock_timestamp()<until_at AND security.market_access(catalog,'ReadMarketData') IS TRUE;
END;$$;
ALTER FUNCTION security.market_close_batch_authority(uuid,uuid[],timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.market_close_batch_authority(uuid,uuid[],timestamptz) FROM PUBLIC;

CREATE OR REPLACE FUNCTION security.read_market_close_parts(catalog uuid,close_ids uuid[],expected_context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE request security.request_contexts;payload jsonb;until_at timestamptz;
BEGIN
 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
 AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 until_at=security.authority_until('ReadMarketData');
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp() OR request.market_context_id IS DISTINCT FROM expected_context
 OR(expected_context IS NOT NULL AND request.market_catalog_id IS DISTINCT FROM catalog) OR catalog IS NULL OR close_ids IS NULL
 OR cardinality(close_ids) NOT BETWEEN 1 AND 128 OR array_position(close_ids,NULL) IS NOT NULL
 OR(SELECT count(DISTINCT requested.id) FROM unnest(close_ids)requested(id))<>cardinality(close_ids)
 OR EXISTS(SELECT 1 FROM unnest(close_ids)requested(id) LEFT JOIN market_data.market_closes s ON(s.catalog_id,s.id)=(catalog,requested.id)
 WHERE s.id IS NULL) OR security.market_close_batch_visible(catalog,close_ids) IS NOT TRUE
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;
 SELECT jsonb_agg(jsonb_build_object('close_id',c.id,'primary_definition_revision_id',c.definition_revision_id,
  'sources',(SELECT jsonb_agg(jsonb_build_object('definition_revision_id',s.definition_revision_id,
   'reference_catalog_id',s.reference_catalog_id,'reference_revision_id',s.reference_revision_id,
   'pins',coalesce((SELECT jsonb_agg(jsonb_build_object('observation_id',p.observation_id,'input_use',p.input_use) ORDER BY p.series_id,p.input_use COLLATE "C")
    FROM market_data.market_close_pins p WHERE(p.catalog_id,p.close_id,p.definition_revision_id)=(s.catalog_id,s.close_id,s.definition_revision_id)),'[]'::jsonb),
   'members',coalesce((SELECT jsonb_agg(jsonb_build_object('curve_code',m.curve_code,'contract_id',m.contract_id,'scope',CASE WHEN EXISTS(SELECT 1 FROM market_data.close_session_curves k WHERE(k.catalog_id,k.code,k.version,k.definition_revision_id,k.curve_code)=(c.catalog_id,c.session_code,c.session_version,m.definition_revision_id,m.curve_code)) THEN 'root' ELSE 'retained' END) ORDER BY m.curve_code COLLATE "C",m.ordinal)
    FROM market_data.market_close_members m WHERE(m.catalog_id,m.close_id,m.definition_revision_id)=(s.catalog_id,s.close_id,s.definition_revision_id)),'[]'::jsonb)) ORDER BY s.definition_revision_id)
   FROM market_data.market_close_sources s WHERE(s.catalog_id,s.close_id)=(c.catalog_id,c.id))) ORDER BY c.id)
 INTO payload FROM market_data.market_closes c WHERE c.catalog_id=catalog AND c.id=ANY(close_ids);
 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
 AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
 AND(q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM(request.market_catalog_id,request.market_context_id))
 OR until_at IS NULL OR clock_timestamp()>=until_at
 OR security.market_close_batch_authority(catalog,close_ids,until_at) IS NOT TRUE
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;
 RETURN payload;
END;$$;
ALTER FUNCTION security.read_market_close_parts(uuid,uuid[],uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_market_close_parts(uuid,uuid[],uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_market_close_parts(uuid,uuid[],uuid) TO openetrm_runtime;

CREATE FUNCTION security.read_market_close_headers(
 requested_catalog uuid,
 expected_context uuid,
 max_count integer
) RETURNS TABLE(
 id uuid,
 name text,
 at timestamptz,
 session_code text,
 session_version integer,
 business_date date,
 in_force uuid
)
LANGUAGE plpgsql VOLATILE SECURITY DEFINER
SET search_path=pg_catalog
SET jit=off
AS $$
DECLARE
 request security.request_contexts;
 cut record;
 until_at timestamptz;
 scalar_exact boolean;
 candidates uuid[];
 candidate_sessions text[];
 selected uuid[];
 resolved boolean:=false;
BEGIN
 IF requested_catalog IS NULL OR max_count IS NULL OR max_count NOT BETWEEN 0 AND 128
 THEN RAISE EXCEPTION 'A close-header read requires a catalog and a limit from 0 to 128' USING ERRCODE='22023';END IF;

 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 until_at=security.authority_until('ReadMarketData');
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp()
  OR request.market_context_id IS DISTINCT FROM expected_context
  OR(expected_context IS NOT NULL AND request.market_catalog_id IS DISTINCT FROM requested_catalog)
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;

 scalar_exact=EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.market_close_visible(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  AND p.provolatile='v' AND p.proparallel='u' AND p.prokind='f' AND NOT p.proretset AND p.prorettype='boolean'::regtype
  AND p.prosupport=0 AND p.proconfig=ARRAY['search_path=pg_catalog','jit=off']
  AND(SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
      ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb);

 IF scalar_exact THEN
  IF request.market_context_id IS NOT NULL THEN
   SELECT t.catalog_id,t.effective_on,t.known_at,m.known_through INTO cut FROM security.operation_knowledge t
    JOIN security.operation_markets m ON(m.catalog_id,m.context_id)=(t.catalog_id,t.id)
    WHERE(t.catalog_id,t.id)=(request.market_catalog_id,request.market_context_id);
   IF FOUND AND cut.catalog_id=requested_catalog THEN
    SELECT coalesce(array_agg(q.id ORDER BY q.at DESC,q.id DESC),ARRAY[]::uuid[]),
           coalesce(array_agg(DISTINCT q.session_code),ARRAY[]::text[])
      INTO candidates,candidate_sessions
    FROM(
     SELECT c.id,c.at,c.session_code::text AS session_code FROM market_data.market_closes c
     WHERE c.catalog_id=requested_catalog
      AND c.business_date<=cut.effective_on
      AND EXISTS(SELECT 1 FROM market_data.market_close_receipts r
       WHERE(r.catalog_id,r.publication_order,r.publication_xid)=(c.catalog_id,c.publication_order,c.publication_xid)
       AND r.known_from<=cut.known_at)
     ORDER BY c.at DESC,c.id DESC LIMIT max_count+1
    ) q;
   ELSE
    candidates=ARRAY[]::uuid[];candidate_sessions=ARRAY[]::text[];
   END IF;
  ELSE
   SELECT coalesce(array_agg(q.id ORDER BY q.at DESC,q.id DESC),ARRAY[]::uuid[]),
          coalesce(array_agg(DISTINCT q.session_code),ARRAY[]::text[])
     INTO candidates,candidate_sessions
   FROM(
    SELECT c.id,c.at,c.session_code::text AS session_code FROM market_data.market_closes c
    WHERE c.catalog_id=requested_catalog
    ORDER BY c.at DESC,c.id DESC LIMIT max_count+1
   ) q;
  END IF;
  IF cardinality(candidates)=0 THEN
   selected=ARRAY[]::uuid[];resolved=true;
  ELSIF security.market_close_batch_visible(requested_catalog,candidates) IS TRUE THEN
   -- Evaluate close_session_is_listed only on sessions proven to have at least
   -- one visible candidate close, preserving RLS security-barrier ordering.
   IF NOT EXISTS(SELECT 1 FROM unnest(candidate_sessions) AS s(session_code)
    WHERE security.close_session_is_listed(requested_catalog,s.session_code) IS NOT TRUE) THEN
    selected=candidates;resolved=true;
   END IF;
  END IF;
 END IF;

 IF NOT resolved THEN
  selected=ARRAY(
   SELECT c.id FROM market_data.market_closes c
   WHERE c.catalog_id=requested_catalog
    AND CASE WHEN security.market_close_visible(c.catalog_id,c.id) IS TRUE
             THEN security.close_session_is_listed(c.catalog_id,c.session_code) IS TRUE
             ELSE false END
   ORDER BY c.at DESC,c.id DESC LIMIT max_count+1
  );
 END IF;

 IF cardinality(selected)>0 THEN
  RETURN QUERY
  SELECT c.id::uuid,c.name::text,c.at::timestamptz,c.session_code::text,c.session_version::integer,c.business_date::date,
   security.close_in_force(c.catalog_id,c.session_code,c.business_date)::uuid
  FROM market_data.market_closes c
  WHERE c.catalog_id=requested_catalog AND c.id=ANY(selected)
  ORDER BY c.at DESC,c.id DESC;
 END IF;

 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
  AND(q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM(request.market_catalog_id,request.market_context_id))
  OR until_at IS NULL OR clock_timestamp()>=until_at
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
  OR(cardinality(selected)>0 AND security.market_close_batch_authority(requested_catalog,selected,until_at) IS NOT TRUE)
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;
END;
$$;
ALTER FUNCTION security.read_market_close_headers(uuid,uuid,integer) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_market_close_headers(uuid,uuid,integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_market_close_headers(uuid,uuid,integer) TO openetrm_runtime;

DO $verify$
DECLARE actual text;
BEGIN
 SELECT encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex') INTO actual
 FROM pg_proc p WHERE p.oid='security.market_close_visible(uuid,uuid)'::regprocedure;
 IF actual IS DISTINCT FROM '1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
 THEN RAISE EXCEPTION 'close_visibility_upgrade: scalar digest mismatch (actual=%)', actual USING ERRCODE='55000';END IF;
END $verify$;
COMMIT;
