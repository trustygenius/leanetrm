-- module: power
-- Scheduled ISO component LMP collection (D581). The existing fenced power
-- collector also records PJM total/energy/congestion/loss components and ERCOT
-- settlement point prices into power_data.component_prices for the ISO FTR,
-- ARR and virtuals screens. Operators link each enabled collection job to
-- explicit component sources; no source, mapping or schedule is seeded.
-- Current consumers: PowerCollection, PowerComponentCollection and
-- PowerPriceClient.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
-- Collector admission takes its session fence before the publication fence.
SELECT pg_advisory_xact_lock(730849110);
SELECT pg_advisory_xact_lock(730849102);

-- Operator-provisioned membership of ISO component sources in a collection job.
CREATE TABLE power_data.component_job_sources(
 job_id uuid NOT NULL,
 catalog_id uuid NOT NULL,
 component_source_id uuid NOT NULL,
 PRIMARY KEY(job_id,component_source_id),
 FOREIGN KEY(job_id,catalog_id) REFERENCES power_data.jobs(id,catalog_id),
 FOREIGN KEY(catalog_id,component_source_id) REFERENCES power_data.component_sources(catalog_id,id)
);
ALTER TABLE power_data.component_job_sources OWNER TO openetrm_security_owner;
ALTER TABLE power_data.component_job_sources ENABLE ROW LEVEL SECURITY;
ALTER TABLE power_data.component_job_sources FORCE ROW LEVEL SECURITY;
CREATE POLICY owner_access ON power_data.component_job_sources TO openetrm_security_owner USING(true) WITH CHECK(true);
REVOKE ALL ON power_data.component_job_sources FROM PUBLIC;
GRANT ALL ON power_data.component_job_sources TO openetrm_security_owner;
CREATE TRIGGER immutable_fact BEFORE UPDATE OR DELETE ON power_data.component_job_sources
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

-- Collector-only: the exact component sources of one of this worker's enabled jobs,
-- with the node's provider identity, the sealed ISO contract and its published clock.
CREATE FUNCTION power_data.component_source_config(job uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE catalog uuid;actor power_data.collectors;members integer;result jsonb;
BEGIN
 catalog=power_data.worker_catalog();
 SELECT * INTO actor FROM power_data.collectors WHERE login=session_user;
 SELECT count(*) INTO members FROM power_data.component_job_sources m JOIN power_data.jobs j ON j.id=m.job_id
  WHERE m.job_id=job AND j.catalog_id=catalog AND j.collector_login=session_user AND j.enabled;
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'id',s.id,'provider',s.provider,'dataset',s.dataset,'market',s.market,'minutes',s.interval_minutes,
   'point',n.external_node_id,'isoMarketCode',s.iso_market_code,
   'isoReferenceCatalogId',s.iso_reference_catalog_id,'isoReferenceRevisionId',s.iso_reference_revision_id,
   'currencyCode',s.currency_code,'quantityCode',s.quantity_code,
   'contract',to_jsonb(mkt)-'lmp_sum_tolerance'||jsonb_build_object('lmp_sum_tolerance',trim_scale(mkt.lmp_sum_tolerance)::text),
   'clock',to_jsonb(c),'clockCapture',to_jsonb(capture)) ORDER BY s.id),'[]'::jsonb) INTO result
 FROM power_data.component_job_sources m
 JOIN power_data.jobs j ON j.id=m.job_id
 JOIN power_data.component_sources s ON(s.catalog_id,s.id)=(m.catalog_id,m.component_source_id)
 JOIN market_data.iso_pricing_nodes n ON(n.catalog_id,n.id)=(s.catalog_id,s.node_id)
 JOIN ref_data.iso_markets mkt ON(mkt.catalog_id,mkt.revision_id,mkt.code)=(s.iso_reference_catalog_id,s.iso_reference_revision_id,s.iso_market_code)
 JOIN ref_data.clock_rules c ON(c.catalog_id,c.revision_id,c.code)=(s.iso_reference_catalog_id,s.iso_reference_revision_id,s.clock_code)
 JOIN ref_data.clock_captures capture ON(capture.catalog_id,capture.revision_id,capture.clock_code)=(c.catalog_id,c.revision_id,c.code)
 JOIN ref_data.revisions revision ON(revision.catalog_id,revision.id,revision.state)=(c.catalog_id,c.revision_id,'sealed')
 JOIN security.reference_catalog_scopes scope ON(scope.catalog_id,scope.tenant_id,scope.workspace_id)=(s.iso_reference_catalog_id,actor.tenant_id,actor.workspace_id)
 WHERE m.job_id=job AND j.catalog_id=catalog AND j.collector_login=session_user AND j.enabled
  AND s.provider=j.provider AND s.iso_market_code=lower(j.provider)
  AND (s.provider,s.dataset,s.market,s.interval_minutes) IN(
   ('PJM','da_hrl_lmps','DA',60),('PJM','rt_hrl_lmps','RT',60),
   ('ERCOT','np4-190-cd/dam_stlmnt_pnt_prices','DA',60),('ERCOT','np6-905-cd/spp_node_zone_hub','RT',15))
  AND security.principal_has_permission(actor.principal_id,actor.tenant_id,actor.workspace_id,'ReadMarketData',clock_timestamp());
 IF jsonb_array_length(result)<>members THEN RAISE EXCEPTION 'collection_reference_scope' USING ERRCODE='42501';END IF;
 RETURN result;
END$$;

-- Owner-only: record one running attempt's component intervals. Reached only through
-- power_data.finish_component_attempt, so components publish with the attempt's success.
-- Payload: [{componentSourceId, rows:[{startsAtUtc, endsAtUtc, totalLmp, energyComponent,
-- congestionComponent, lossComponent, settlementPointPrice, providerRevision}]}], one item per
-- linked source. Every operating-day interval of the attempt window is required. Unchanged
-- measures publish nothing (D238). ERCOT carries no provider revision: a changed settlement
-- point price becomes the next local revision. A PJM revision that repeats with another price,
-- or is older than the latest recorded revision, is refused.
CREATE FUNCTION power_data.record_components(token uuid,payload jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 catalog uuid;worker power_data.collectors;attempt power_data.attempts;job power_data.jobs;
 src power_data.component_sources;mkt ref_data.iso_markets;
 item jsonb;rows_arr jsonb;r jsonb;
 window_start timestamptz;window_end timestamptz;expected integer;
 s_at timestamptz;e_at timestamptz;p_rev integer;
 p_total numeric;p_energy numeric;p_cong numeric;p_loss numeric;p_spp numeric;
 m_name text;m_val numeric;existing_price numeric;latest_rev integer;
 seen timestamptz[];ordinal integer;b_id uuid;doc_sha text;request uuid;
 inserted integer;duplicates integer;summary jsonb='[]'::jsonb;
BEGIN
 catalog=power_data.worker_catalog();PERFORM power_data.require_lock();
 SELECT * INTO worker FROM power_data.collectors WHERE login=session_user;
 SELECT * INTO attempt FROM power_data.attempts WHERE id=token AND state='running' AND worker_pid=pg_backend_pid()
  AND security_generation=(SELECT generation FROM security.epoch) FOR UPDATE;
 SELECT * INTO job FROM power_data.jobs WHERE id=attempt.job_id AND catalog_id=catalog AND collector_login=session_user
  AND enabled AND generation=attempt.generation FOR SHARE;
 IF job.id IS NULL THEN RAISE EXCEPTION 'collection_fence' USING ERRCODE='42501';END IF;
 PERFORM power_data.validate_sources(job.id);
 -- Re-admit the exact component scope under the current grants.
 PERFORM power_data.component_source_config(job.id);
 IF payload IS NULL OR jsonb_typeof(payload)<>'array'
  OR jsonb_array_length(payload)<>(SELECT count(*) FROM power_data.component_job_sources WHERE job_id=job.id)
  OR jsonb_array_length(payload)=0 OR pg_column_size(payload)>32000000 THEN RAISE EXCEPTION 'collection_input';END IF;
 IF (SELECT count(DISTINCT value->>'componentSourceId') FROM jsonb_array_elements(payload))<>jsonb_array_length(payload)
  THEN RAISE EXCEPTION 'collection_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 FOR item IN SELECT value FROM jsonb_array_elements(payload) LOOP
  IF jsonb_typeof(item)<>'object' OR item-ARRAY['componentSourceId','rows']<>'{}'::jsonb THEN RAISE EXCEPTION 'collection_input';END IF;
  SELECT s.* INTO src FROM power_data.component_sources s JOIN power_data.component_job_sources m
   ON(m.catalog_id,m.component_source_id)=(s.catalog_id,s.id)
   WHERE m.job_id=job.id AND s.catalog_id=catalog AND s.id=(item->>'componentSourceId')::uuid AND s.provider=job.provider;
  rows_arr=item->'rows';
  IF src.id IS NULL OR jsonb_typeof(rows_arr)<>'array' OR jsonb_array_length(rows_arr) NOT BETWEEN 1 AND 5000 THEN RAISE EXCEPTION 'collection_input';END IF;
  SELECT * INTO STRICT mkt FROM ref_data.iso_markets
   WHERE(catalog_id,revision_id,code)=(src.iso_reference_catalog_id,src.iso_reference_revision_id,src.iso_market_code);
  window_start=ref_data.clock_boundary(src.iso_reference_catalog_id,src.iso_reference_revision_id,src.clock_code,attempt.from_date);
  window_end=ref_data.clock_boundary(src.iso_reference_catalog_id,src.iso_reference_revision_id,src.clock_code,attempt.through_date+1);
  expected=(extract(epoch FROM(window_end-window_start))/60/src.interval_minutes)::integer;
  IF jsonb_array_length(rows_arr)<>expected THEN RAISE EXCEPTION 'collection_coverage';END IF;
  seen=ARRAY[]::timestamptz[];
  -- Pass 1: validate every interval before anything is published.
  FOR r IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
   IF jsonb_typeof(r)<>'object' OR (r->>'startsAtUtc') IS NULL OR (r->>'endsAtUtc') IS NULL
    OR (r->>'startsAtUtc') !~ 'Z$' OR (r->>'endsAtUtc') !~ 'Z$'
    OR r-ARRAY['startsAtUtc','endsAtUtc','totalLmp','energyComponent','congestionComponent','lossComponent','settlementPointPrice','providerRevision']<>'{}'::jsonb
    THEN RAISE EXCEPTION 'collection_input';END IF;
   s_at=(r->>'startsAtUtc')::timestamptz;e_at=(r->>'endsAtUtc')::timestamptz;
   IF NOT isfinite(s_at) OR e_at-s_at<>make_interval(mins=>src.interval_minutes) OR extract(second FROM s_at)<>0
    OR (extract(minute FROM s_at)::integer % src.interval_minutes)<>0 OR s_at<window_start OR e_at>window_end
    THEN RAISE EXCEPTION 'collection_coverage';END IF;
   IF s_at=ANY(seen) THEN RAISE EXCEPTION 'collection_input';END IF;
   seen=array_append(seen,s_at);
   p_total=trim_scale(NULLIF(r->>'totalLmp','')::numeric);
   p_energy=trim_scale(NULLIF(r->>'energyComponent','')::numeric);
   p_cong=trim_scale(NULLIF(r->>'congestionComponent','')::numeric);
   p_loss=trim_scale(NULLIF(r->>'lossComponent','')::numeric);
   p_spp=trim_scale(NULLIF(r->>'settlementPointPrice','')::numeric);
   IF mkt.lmp_structure='single_spp' THEN
    IF p_spp IS NULL OR p_total IS NOT NULL OR p_energy IS NOT NULL OR p_cong IS NOT NULL OR p_loss IS NOT NULL
     OR (r->>'providerRevision') IS NOT NULL THEN RAISE EXCEPTION 'iso_lmp_structure_mismatch' USING ERRCODE='22023';END IF;
   ELSE
    IF p_spp IS NOT NULL OR p_total IS NULL OR p_energy IS NULL OR p_cong IS NULL OR p_loss IS NULL
     OR (r->>'providerRevision') IS NULL OR (r->>'providerRevision')::integer<1 THEN RAISE EXCEPTION 'iso_lmp_structure_mismatch' USING ERRCODE='22023';END IF;
    IF abs(p_total-(p_energy+mkt.congestion_payoff_sign::numeric*p_cong+p_loss))>mkt.lmp_sum_tolerance THEN
     RAISE EXCEPTION 'iso_lmp_component_mismatch' USING ERRCODE='22023';END IF;
   END IF;
   IF greatest(abs(coalesce(p_total,0)),abs(coalesce(p_energy,0)),abs(coalesce(p_cong,0)),abs(coalesce(p_loss,0)),abs(coalesce(p_spp,0)))>=1e9
    THEN RAISE EXCEPTION 'collection_input';END IF;
  END LOOP;
  -- Pass 2: publish only measures whose latest recorded value differs.
  ordinal=NULL;b_id=NULL;inserted=0;duplicates=0;
  doc_sha=encode(sha256(convert_to(rows_arr::text,'UTF8')),'hex');
  request=(md5(token::text||':'||src.id::text))::uuid;
  FOR r IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
   s_at=(r->>'startsAtUtc')::timestamptz;e_at=(r->>'endsAtUtc')::timestamptz;
   p_rev=(r->>'providerRevision')::integer;
   FOR m_name,m_val IN SELECT k,trim_scale(v) FROM(VALUES
     ('total_lmp',NULLIF(r->>'totalLmp','')::numeric),('energy_component',NULLIF(r->>'energyComponent','')::numeric),
     ('congestion_component',NULLIF(r->>'congestionComponent','')::numeric),('loss_component',NULLIF(r->>'lossComponent','')::numeric),
     ('settlement_point_price',NULLIF(r->>'settlementPointPrice','')::numeric))pairs(k,v) WHERE v IS NOT NULL LOOP
    IF mkt.lmp_structure='single_spp' THEN
     -- No provider revision: reuse the latest one when the price is unchanged, otherwise advance it.
     existing_price=NULL;latest_rev=NULL;
     SELECT trim_scale(cp.price),cp.provider_revision INTO existing_price,latest_rev FROM power_data.component_prices cp
      WHERE(cp.catalog_id,cp.source_id,cp.starts_at,cp.price_measure)=(catalog,src.id,s_at,m_name)
      ORDER BY cp.provider_revision DESC,cp.publication_order DESC LIMIT 1;
     IF latest_rev IS NOT NULL AND existing_price=m_val THEN duplicates=duplicates+1;CONTINUE;END IF;
     p_rev=coalesce(latest_rev,0)+1;
    ELSE
     IF p_rev<(SELECT max(cp.provider_revision) FROM power_data.component_prices cp
      WHERE(cp.catalog_id,cp.source_id,cp.starts_at,cp.price_measure)=(catalog,src.id,s_at,m_name)) THEN
      RAISE EXCEPTION 'iso_lmp_revision_conflict' USING ERRCODE='40001';
     END IF;
     existing_price=NULL;
     SELECT trim_scale(cp.price) INTO existing_price FROM power_data.component_prices cp
      WHERE(cp.catalog_id,cp.source_id,cp.starts_at,cp.price_measure,cp.provider_revision)=(catalog,src.id,s_at,m_name,p_rev)
      ORDER BY cp.publication_order DESC LIMIT 1;
     IF FOUND THEN
      IF existing_price=m_val THEN duplicates=duplicates+1;CONTINUE;END IF;
      RAISE EXCEPTION 'iso_lmp_revision_conflict' USING ERRCODE='40001';
     END IF;
    END IF;
    IF ordinal IS NULL THEN
     SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
     INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
     b_id=gen_random_uuid();
     INSERT INTO power_data.component_batches VALUES(
      catalog,b_id,src.id,'OfficialIsoApi',doc_sha,request,jsonb_array_length(rows_arr),worker.principal_id,ordinal);
    END IF;
    INSERT INTO power_data.component_prices VALUES(catalog,b_id,src.id,s_at,e_at,m_name,m_val,p_rev,ordinal);
    inserted=inserted+1;
   END LOOP;
  END LOOP;
  summary=summary||jsonb_build_array(jsonb_build_object('componentSourceId',src.id,'batchId',b_id,
   'intervalCount',jsonb_array_length(rows_arr),'insertedMeasures',inserted,'duplicateMeasures',duplicates,'publicationOrder',ordinal));
 END LOOP;
 -- Grant expiry is a clock boundary as well as a control-plane mutation.
 PERFORM power_data.validate_sources(job.id);
 RETURN summary;
END$$;

-- Collector-only: record the attempt's component intervals and finish it as succeeded in one
-- statement, so components never publish for an attempt that fails or is left running.
CREATE FUNCTION power_data.finish_component_attempt(token uuid,payload jsonb,components jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE summary jsonb;
BEGIN
 IF components IS NULL THEN RAISE EXCEPTION 'collection_input';END IF;
 summary=power_data.record_components(token,components);
 PERFORM power_data.finish_attempt(token,payload,NULL);
 RETURN summary;
END$$;

ALTER FUNCTION power_data.component_source_config(uuid) OWNER TO openetrm_security_owner;
ALTER FUNCTION power_data.record_components(uuid,jsonb) OWNER TO openetrm_security_owner;
ALTER FUNCTION power_data.finish_component_attempt(uuid,jsonb,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION power_data.component_source_config(uuid),power_data.record_components(uuid,jsonb),
 power_data.finish_component_attempt(uuid,jsonb,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION power_data.component_source_config(uuid),power_data.finish_component_attempt(uuid,jsonb,jsonb) TO openetrm_collector;
COMMIT;
