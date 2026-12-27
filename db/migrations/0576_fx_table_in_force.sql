-- module: core
-- The FX table revision in force in a view (D647). A view reads an FX table at
-- one valuation instant: its market snapshot's instant, or its knowledge cutoff
-- where it has no snapshot, and never later than the cutoff. Of the revisions
-- the view's cutoff knows, the one in force is the latest effective at or before
-- that instant, and of revisions effective at the same instant the higher. Every
-- other known revision is superseded there, or effective later.
-- security.read_fx_tables now takes the instant and states each revision's
-- standing; a retained risk job pins only revisions in force in its own view.
-- No row is rewritten.
-- Current consumers: FxWorkspaceStore (the FX workspace, conversion, path,
-- dated cash and default reads), FxTradeStore, FxTradePortfolio,
-- FxReportingStore, PortfolioRiskPreview and CustomCurves through
-- FxWorkspaceStore.ReadTables, and risk.retain_fx_tables.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- A locally changed function is never silently replaced.
DO $guard$
DECLARE
 p pg_proc;
BEGIN
 SELECT * INTO STRICT p FROM pg_proc WHERE oid='security.read_fx_tables(uuid,uuid)'::regprocedure;
 IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>'814646071886d710f0c0b98e17c0a0bc1125349e2d152cf2035d366513690d42'
  OR p.proowner<>'openetrm_security_owner'::regrole OR NOT p.prosecdef OR p.provolatile<>'v'
  OR p.proacl::text IS DISTINCT FROM '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'
  OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog','TimeZone=UTC']
 THEN RAISE EXCEPTION 'fx_table_in_force_upgrade: unexpected security.read_fx_tables(uuid,uuid)' USING ERRCODE='55000'; END IF;

 SELECT * INTO STRICT p FROM pg_proc WHERE oid='risk.retain_fx_tables()'::regprocedure;
 IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>'5dbef2847b71b8143970d50c4b024a2cb41085ed47a1b7f9100d16b9c52ec182'
  OR p.proowner<>'openetrm_security_owner'::regrole OR NOT p.prosecdef OR p.provolatile<>'v'
  OR p.proacl::text IS DISTINCT FROM '{openetrm_security_owner=X/openetrm_security_owner}'
  OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog','TimeZone=UTC']
 THEN RAISE EXCEPTION 'fx_table_in_force_upgrade: unexpected risk.retain_fx_tables()' USING ERRCODE='55000'; END IF;
END$guard$;

-- Each FX table revision a view's cutoff knows, with its standing at the view's
-- valuation instant: the instant given, or the cutoff where that is later. The
-- caller holds the read authority; this states only what the view sees.
CREATE FUNCTION security.fx_table_standings(catalog uuid,context uuid,as_of timestamptz)
RETURNS TABLE(id uuid,table_id uuid,standing text)
LANGUAGE plpgsql STABLE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 cut security.operation_read_coordinates;
BEGIN
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF as_of IS NULL OR NOT isfinite(as_of) THEN RAISE EXCEPTION 'fx_table_context'; END IF;
 as_of:=least(as_of,cut.known_at);
 RETURN QUERY
 SELECT t.id,t.table_id,
  CASE WHEN t.effective_at>as_of THEN 'effective_later'
   WHEN row_number() OVER(PARTITION BY t.table_id ORDER BY t.effective_at<=as_of DESC,t.effective_at DESC,t.revision DESC)=1
    THEN 'in_force'
   ELSE 'superseded' END
 FROM market_data.fx_tables t
 JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(t.catalog_id,t.publication_order)
 JOIN ref_data.revisions rr ON(rr.catalog_id,rr.id)=(t.reference_catalog_id,t.reference_revision_id)
 WHERE t.catalog_id=catalog
  AND t.publication_order<=cut.trading_prefix
  AND k.known_from<=cut.known_at
  AND rr.state='sealed'
  AND security.reference_access(t.reference_catalog_id,'ReadMarketData')
  AND EXISTS(
   SELECT 1 FROM market_data.revisions mr
   JOIN market_data.knowledge_events ke ON(ke.catalog_id,ke.revision_id)=(mr.catalog_id,mr.id) AND ke.observation_id IS NULL
   JOIN market_data.market_knowledge_receipts mk ON(mk.catalog_id,mk.event_order,mk.publication_xid)=(ke.catalog_id,ke.event_order,ke.publication_xid)
   JOIN market_data.revision_periods p ON(p.catalog_id,p.revision_id)=(mr.catalog_id,mr.id)
   WHERE mr.catalog_id=catalog AND mr.state='sealed'
    AND(mr.reference_catalog_id,mr.reference_revision_id)=(t.reference_catalog_id,t.reference_revision_id)
    AND ke.event_order<=cut.market_prefix AND mk.known_from<=cut.known_at
    AND p.effective_from<=cut.effective_on AND cut.effective_on<p.effective_to);
EXCEPTION WHEN no_data_found THEN
 RAISE EXCEPTION 'fx_table_context';
END$$;
ALTER FUNCTION security.fx_table_standings(uuid,uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.fx_table_standings(uuid,uuid,timestamptz) FROM PUBLIC;

DROP FUNCTION security.read_fx_tables(uuid,uuid);
CREATE FUNCTION security.read_fx_tables(catalog uuid,context uuid,as_of timestamptz) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData'],false);
 result jsonb;
BEGIN
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'tableId',t.table_id,
  'id',t.id,
  'code',t.code,
  'name',t.name,
  'revision',t.revision,
  'previousId',t.previous_id,
  'referenceCatalogId',t.reference_catalog_id,
  'referenceRevisionId',t.reference_revision_id,
  'spotDate',to_char(t.spot_date,'YYYY-MM-DD'),
  'interpolationPolicy',t.interpolation_policy,
  'extrapolationPolicy',t.extrapolation_policy,
  'effectiveAt',t.effective_at,
  'knownAt',k.known_from,
  'standing',s.standing,
  'reason',t.reason,
  'entries',market_data.fx_table_entries_json(catalog,t.id)
 ) ORDER BY t.code,t.revision DESC),'[]'::jsonb)
 INTO result
 FROM security.fx_table_standings(catalog,context,as_of) s
 JOIN market_data.fx_tables t ON(t.catalog_id,t.id)=(catalog,s.id)
 JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(t.catalog_id,t.publication_order);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
END$$;
ALTER FUNCTION security.read_fx_tables(uuid,uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_fx_tables(uuid,uuid,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_fx_tables(uuid,uuid,timestamptz) TO openetrm_security_owner,openetrm_runtime;

-- A retained job pins each FX table revision in force in its own view; an
-- unversioned curve source resolves to that revision.
CREATE OR REPLACE FUNCTION risk.retain_fx_tables() RETURNS trigger
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 reporting_fx jsonb:=NULLIF(NEW.request->'reportingFx','null'::jsonb);
 fx_val jsonb:=NULLIF(NEW.request->'fxValuation','null'::jsonb);
 fx_bumps jsonb:=NULLIF(NEW.request->'fxBumps','null'::jsonb);
 pins jsonb:=NULLIF(NEW.frame->'fxTablePins','null'::jsonb);
 has_fx_bumps boolean:=false;
 pin_rec record;
 pin jsonb;
 tbl market_data.fx_tables;
 bump jsonb;
 bump_size numeric;
 bump_vd date;
 path_el jsonb;
 leg_el jsonb;
 tbl_sel jsonb;
 reporting_ccy_cat uuid;
 reporting_ccy_rev uuid;
 reporting_ccy_code text;
 val_tbl_id uuid;
 val_tbl_rev integer;
 bump_ref_cat uuid;
 bump_ref_rev uuid;
 reporting_pin_count integer:=0;
 custom_pin_count integer:=0;
 instrument_pin_count integer:=0;
 req_src record;
 src_code text;
 src_rev integer;
 matched_count integer;
 pin_standing text;
 pin_keys constant text[]:=ARRAY['code','purpose','referenceCatalogId','referenceRevisionId','revision','tableId','tableRevisionId'];
BEGIN
 IF NEW.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1' THEN
  IF reporting_fx IS NOT NULL OR fx_val IS NOT NULL OR fx_bumps IS NOT NULL OR pins IS NOT NULL THEN
   RAISE EXCEPTION 'risk_job_input';
  END IF;
  RETURN NULL;
 END IF;

 IF fx_bumps IS NOT NULL THEN
  IF jsonb_typeof(fx_bumps)<>'array' OR jsonb_array_length(fx_bumps)>64 THEN
   RAISE EXCEPTION 'fx_bump';
  END IF;
  has_fx_bumps:=jsonb_array_length(fx_bumps)>0;
 END IF;

 IF reporting_fx IS NOT NULL OR fx_val IS NOT NULL OR has_fx_bumps THEN
  IF NULLIF(NEW.request->'joint','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'parametric','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'monteCarlo','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL
  THEN RAISE EXCEPTION 'fx_risk_mode_unsupported'; END IF;
 END IF;

 IF reporting_fx IS NOT NULL THEN
  IF jsonb_typeof(reporting_fx)<>'object'
   OR reporting_fx->>'valuePolicy' IS DISTINCT FROM 'fx_declared_current_pv_v1'
   OR reporting_fx->>'numericalPolicy' IS DISTINCT FROM 'fx_reporting_leaf_half_even_18_v1'
   OR jsonb_typeof(reporting_fx->'currency')<>'object'
   OR jsonb_typeof(reporting_fx#>'{currency,revision}')<>'object'
   OR jsonb_typeof(reporting_fx->'paths')<>'array' OR jsonb_array_length(reporting_fx->'paths')<>0
   OR jsonb_typeof(reporting_fx->'table')<>'object'
  THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
  BEGIN
   reporting_ccy_cat:=(reporting_fx#>>'{currency,revision,catalogId}')::uuid;
   reporting_ccy_rev:=(reporting_fx#>>'{currency,revision,revisionId}')::uuid;
  EXCEPTION WHEN invalid_text_representation THEN
   RAISE EXCEPTION 'fx_reporting_selection';
  END;
  reporting_ccy_code:=reporting_fx#>>'{currency,code}';
  IF reporting_ccy_cat IS NULL OR reporting_ccy_rev IS NULL OR coalesce(trim(reporting_ccy_code),'')='' THEN
   RAISE EXCEPTION 'fx_reporting_selection';
  END IF;
  tbl_sel:=reporting_fx->'table';
  IF jsonb_typeof(tbl_sel->'paths')<>'array' OR jsonb_array_length(tbl_sel->'paths')>32
   OR coalesce(tbl_sel->>'tableId','') !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR coalesce(tbl_sel->>'revision','') !~ '^[1-9][0-9]{0,8}$'
  THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
  IF (SELECT count(DISTINCT (p->'currency')::text) FROM jsonb_array_elements(tbl_sel->'paths') p)<>jsonb_array_length(tbl_sel->'paths') THEN
   RAISE EXCEPTION 'fx_reporting_selection';
  END IF;
  FOR path_el IN SELECT value FROM jsonb_array_elements(tbl_sel->'paths') LOOP
   IF jsonb_typeof(path_el)<>'object' OR jsonb_typeof(path_el->'currency')<>'object'
    OR jsonb_typeof(path_el->'legs')<>'array' OR jsonb_array_length(path_el->'legs') NOT BETWEEN 1 AND 2
    OR coalesce(path_el#>>'{currency,revision,catalogId}','') !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    OR coalesce(path_el#>>'{currency,revision,revisionId}','') !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    OR (path_el#>>'{currency,revision,catalogId}')::uuid IS DISTINCT FROM reporting_ccy_cat
    OR (path_el#>>'{currency,revision,revisionId}')::uuid IS DISTINCT FROM reporting_ccy_rev
    OR coalesce(trim(path_el#>>'{currency,code}'),'')=''
    OR (path_el#>>'{currency,code}')=reporting_ccy_code
   THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
   FOR leg_el IN SELECT value FROM jsonb_array_elements(path_el->'legs') LOOP
    IF jsonb_typeof(leg_el)<>'object'
     OR coalesce(trim(leg_el->>'baseCurrency'),'')='' OR coalesce(trim(leg_el->>'quoteCurrency'),'')=''
     OR leg_el->>'baseCurrency'=leg_el->>'quoteCurrency'
     OR jsonb_typeof(leg_el->'inverse')<>'boolean'
    THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
   END LOOP;
  END LOOP;
 END IF;

 IF fx_val IS NOT NULL THEN
  IF jsonb_typeof(fx_val)<>'object'
   OR coalesce(fx_val->>'tableId','') !~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR coalesce(fx_val->>'revision','') !~ '^[1-9][0-9]{0,8}$'
   OR jsonb_typeof(fx_val->'paths')<>'array' OR jsonb_array_length(fx_val->'paths')>64
  THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
  val_tbl_id:=(fx_val->>'tableId')::uuid;
  val_tbl_rev:=(fx_val->>'revision')::integer;
  IF (SELECT count(DISTINCT (coalesce(p->>'fromCurrency',''), coalesce(p->>'toCurrency','')))
      FROM jsonb_array_elements(fx_val->'paths') p)<>jsonb_array_length(fx_val->'paths') THEN
   RAISE EXCEPTION 'fx_reporting_selection';
  END IF;
  FOR path_el IN SELECT value FROM jsonb_array_elements(fx_val->'paths') LOOP
   IF jsonb_typeof(path_el)<>'object'
    OR coalesce(trim(path_el->>'fromCurrency'),'')='' OR coalesce(trim(path_el->>'toCurrency'),'')=''
    OR path_el->>'fromCurrency'=path_el->>'toCurrency'
    OR jsonb_typeof(path_el->'legs')<>'array' OR jsonb_array_length(path_el->'legs') NOT BETWEEN 1 AND 2
   THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
   FOR leg_el IN SELECT value FROM jsonb_array_elements(path_el->'legs') LOOP
    IF jsonb_typeof(leg_el)<>'object'
     OR coalesce(trim(leg_el->>'baseCurrency'),'')='' OR coalesce(trim(leg_el->>'quoteCurrency'),'')=''
     OR leg_el->>'baseCurrency'=leg_el->>'quoteCurrency'
     OR jsonb_typeof(leg_el->'inverse')<>'boolean'
    THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
   END LOOP;
  END LOOP;
 END IF;

 IF has_fx_bumps THEN
  FOR bump IN SELECT value FROM jsonb_array_elements(fx_bumps) LOOP
   IF jsonb_typeof(bump)<>'object'
    OR coalesce(trim(bump->>'baseCurrency'),'')='' OR coalesce(trim(bump->>'quoteCurrency'),'')=''
    OR bump->>'baseCurrency'=bump->>'quoteCurrency'
    OR bump->>'convention' NOT IN('symmetric_absolute_fx_rate_bump_v1','symmetric_relative_fx_rate_bump_v1')
    OR coalesce(trim(bump->>'size'),'')=''
   THEN RAISE EXCEPTION 'fx_bump'; END IF;
   BEGIN
    bump_size:=(bump->>'size')::numeric;
   EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
    RAISE EXCEPTION 'fx_bump';
   END;
   IF bump_size IS NULL OR bump_size IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric)
    OR bump_size<=0 OR bump_size>=1e24 OR scale(bump_size)>18
    OR (bump->>'convention'='symmetric_relative_fx_rate_bump_v1' AND bump_size>=1)
   THEN RAISE EXCEPTION 'fx_bump'; END IF;
   IF NULLIF(bump->'valueDate','null'::jsonb) IS NOT NULL THEN
    IF jsonb_typeof(bump->'valueDate')<>'string' OR bump->>'valueDate' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' THEN
     RAISE EXCEPTION 'fx_bump';
    END IF;
    BEGIN
     bump_vd:=(bump->>'valueDate')::date;
    EXCEPTION WHEN datetime_field_overflow OR invalid_datetime_format THEN
     RAISE EXCEPTION 'fx_bump';
    END;
   END IF;
  END LOOP;
 END IF;

 IF pins IS NOT NULL THEN
  IF jsonb_typeof(pins)<>'array' OR jsonb_array_length(pins) NOT BETWEEN 1 AND 64 THEN
   RAISE EXCEPTION 'risk_job_input';
  END IF;
  FOR pin_rec IN SELECT value, ordinality::integer AS ord FROM jsonb_array_elements(pins) WITH ORDINALITY LOOP
   pin:=pin_rec.value;
   IF jsonb_typeof(pin)<>'object'
    OR (SELECT array_agg(k ORDER BY k COLLATE "C") FROM jsonb_object_keys(pin) k) IS DISTINCT FROM pin_keys
    OR pin->>'purpose' NOT IN('reporting_fx_v1','custom_curve_fx_v1','instrument_fx_v1')
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   BEGIN
    SELECT * INTO tbl FROM market_data.fx_tables t
    WHERE (t.catalog_id,t.id)=(NEW.catalog_id,(pin->>'tableRevisionId')::uuid);
   EXCEPTION WHEN invalid_text_representation THEN
    RAISE EXCEPTION 'risk_job_input';
   END;
   IF tbl.id IS NULL
    OR tbl.table_id IS DISTINCT FROM (pin->>'tableId')::uuid
    OR tbl.revision IS DISTINCT FROM (pin->>'revision')::integer
    OR tbl.code IS DISTINCT FROM (pin->>'code')
    OR tbl.reference_catalog_id IS DISTINCT FROM (pin->>'referenceCatalogId')::uuid
    OR tbl.reference_revision_id IS DISTINCT FROM (pin->>'referenceRevisionId')::uuid
   THEN RAISE EXCEPTION 'fx_bundle_missing'; END IF;
   -- A pinned revision is the one in force in the job's own view (D647). A job without read inputs is refused with
   -- fx_table_context.
   SELECT s.standing INTO pin_standing FROM security.fx_table_standings(NEW.catalog_id,NEW.context_id,NEW.valuation_at) s WHERE s.id=tbl.id;
   IF pin_standing IS NULL THEN RAISE EXCEPTION 'fx_bundle_missing'; END IF;
   IF pin_standing<>'in_force' THEN RAISE EXCEPTION 'fx_table_revision'; END IF;

   INSERT INTO risk.job_fx_tables(
    catalog_id,job_id,ordinal,purpose,table_id,table_revision_id,revision,code,reference_catalog_id,reference_revision_id
   ) VALUES (
    NEW.catalog_id,NEW.id,pin_rec.ord,pin->>'purpose',tbl.table_id,tbl.id,tbl.revision,tbl.code,tbl.reference_catalog_id,tbl.reference_revision_id
   );
   IF pin->>'purpose'='reporting_fx_v1' THEN
    reporting_pin_count:=reporting_pin_count+1;
   ELSIF pin->>'purpose'='instrument_fx_v1' THEN
    instrument_pin_count:=instrument_pin_count+1;
   ELSE
    custom_pin_count:=custom_pin_count+1;
   END IF;
  END LOOP;
 END IF;

 IF has_fx_bumps AND reporting_fx IS NULL AND fx_val IS NULL AND custom_pin_count=0 THEN
  RAISE EXCEPTION 'fx_risk_input';
 END IF;

 IF reporting_fx IS NOT NULL THEN
  IF reporting_pin_count<>1
   OR NOT EXISTS(
    SELECT 1 FROM risk.job_fx_tables x
    WHERE (x.catalog_id,x.job_id,x.purpose)=(NEW.catalog_id,NEW.id,'reporting_fx_v1')
     AND x.table_id=(reporting_fx#>>'{table,tableId}')::uuid
     AND x.revision=(reporting_fx#>>'{table,revision}')::integer
     AND x.reference_catalog_id=reporting_ccy_cat
     AND x.reference_revision_id=reporting_ccy_rev)
  THEN RAISE EXCEPTION 'fx_bundle'; END IF;
  IF NOT EXISTS(
   SELECT 1 FROM ref_data.currencies c
   WHERE (c.catalog_id,c.revision_id,c.code)=(reporting_ccy_cat,reporting_ccy_rev,reporting_ccy_code)
  ) THEN RAISE EXCEPTION 'fx_reporting_selection'; END IF;
 ELSIF reporting_pin_count<>0 THEN
  RAISE EXCEPTION 'risk_job_input';
 END IF;

 IF fx_val IS NOT NULL THEN
  IF instrument_pin_count<>1
   OR NOT EXISTS(
    SELECT 1 FROM risk.job_fx_tables x
    WHERE (x.catalog_id,x.job_id,x.purpose)=(NEW.catalog_id,NEW.id,'instrument_fx_v1')
     AND x.table_id=val_tbl_id AND x.revision=val_tbl_rev)
  THEN RAISE EXCEPTION 'fx_bundle'; END IF;
 ELSIF instrument_pin_count<>0 THEN
  RAISE EXCEPTION 'risk_job_input';
 END IF;

 IF has_fx_bumps THEN
  IF reporting_fx IS NOT NULL THEN
   bump_ref_cat:=reporting_ccy_cat; bump_ref_rev:=reporting_ccy_rev;
  ELSE
   SELECT x.reference_catalog_id, x.reference_revision_id INTO bump_ref_cat, bump_ref_rev
    FROM risk.job_fx_tables x
    WHERE (x.catalog_id,x.job_id)=(NEW.catalog_id,NEW.id)
    ORDER BY CASE x.purpose WHEN 'instrument_fx_v1' THEN 0 ELSE 1 END, x.ordinal ASC
    LIMIT 1;
  END IF;
  IF bump_ref_cat IS NULL OR bump_ref_rev IS NULL THEN
   RAISE EXCEPTION 'fx_risk_input';
  END IF;
  FOR bump IN SELECT value FROM jsonb_array_elements(fx_bumps) LOOP
   IF NOT EXISTS(SELECT 1 FROM ref_data.currencies c WHERE (c.catalog_id,c.revision_id,c.code)=(bump_ref_cat,bump_ref_rev,bump->>'baseCurrency'))
    OR NOT EXISTS(SELECT 1 FROM ref_data.currencies c WHERE (c.catalog_id,c.revision_id,c.code)=(bump_ref_cat,bump_ref_rev,bump->>'quoteCurrency'))
   THEN RAISE EXCEPTION 'fx_bump'; END IF;
  END LOOP;
 END IF;

 matched_count:=0;
 FOR req_src IN
  WITH RECURSIVE curves(curve_id, version, depth) AS (
   SELECT DISTINCT jc.curve_id, jc.version, 0
   FROM risk.job_custom_curves jc
   WHERE (jc.catalog_id,jc.job_id)=(NEW.catalog_id,NEW.id)
   UNION
   SELECT ps.source_curve_id, ps.source_version, c.depth+1
   FROM curves c
   JOIN market_data.custom_curve_node_published_sources ps
     ON (ps.catalog_id,ps.curve_id,ps.version)=(NEW.catalog_id,c.curve_id,c.version)
   WHERE c.depth<32
  )
  SELECT DISTINCT n.parameters->>'fxSource' AS fx_source
  FROM curves c
  JOIN market_data.custom_curve_nodes n
    ON (n.catalog_id,n.curve_id,n.version)=(NEW.catalog_id,c.curve_id,c.version)
  WHERE n.kind='fx_convert' AND coalesce(n.parameters->>'fxSource','')<>''
 LOOP
  matched_count:=matched_count+1;
  IF strpos(req_src.fx_source,'@')>0 THEN
   src_code:=split_part(req_src.fx_source,'@',1);
   src_rev:=split_part(req_src.fx_source,'@',2)::integer;
   IF NOT EXISTS(
    SELECT 1 FROM risk.job_fx_tables x
    WHERE (x.catalog_id,x.job_id,x.purpose,x.code,x.revision)=(NEW.catalog_id,NEW.id,'custom_curve_fx_v1',src_code,src_rev)
   ) THEN RAISE EXCEPTION 'fx_bundle_missing'; END IF;
  ELSE
   src_code:=req_src.fx_source;
   IF (SELECT count(*) FROM risk.job_fx_tables x
       WHERE (x.catalog_id,x.job_id,x.purpose,x.code)=(NEW.catalog_id,NEW.id,'custom_curve_fx_v1',src_code))<>1
   THEN RAISE EXCEPTION 'fx_bundle_missing'; END IF;
  END IF;
 END LOOP;

 IF matched_count=0 AND custom_pin_count<>0 THEN
  RAISE EXCEPTION 'risk_job_input';
 END IF;
 IF custom_pin_count>0 AND EXISTS(
  SELECT 1 FROM risk.job_fx_tables x
  WHERE (x.catalog_id,x.job_id,x.purpose)=(NEW.catalog_id,NEW.id,'custom_curve_fx_v1')
   AND NOT EXISTS(
    WITH RECURSIVE curves(curve_id, version, depth) AS (
     SELECT DISTINCT jc.curve_id, jc.version, 0
     FROM risk.job_custom_curves jc
     WHERE (jc.catalog_id,jc.job_id)=(NEW.catalog_id,NEW.id)
     UNION
     SELECT ps.source_curve_id, ps.source_version, c.depth+1
     FROM curves c
     JOIN market_data.custom_curve_node_published_sources ps
       ON (ps.catalog_id,ps.curve_id,ps.version)=(NEW.catalog_id,c.curve_id,c.version)
     WHERE c.depth<32
    )
    SELECT 1
    FROM curves c
    JOIN market_data.custom_curve_nodes n
      ON (n.catalog_id,n.curve_id,n.version)=(NEW.catalog_id,c.curve_id,c.version)
    WHERE n.kind='fx_convert'
     AND (n.parameters->>'fxSource'=x.code || '@' || x.revision::text OR n.parameters->>'fxSource'=x.code))
 ) THEN RAISE EXCEPTION 'risk_job_input'; END IF;

 RETURN NULL;
END$$;
ALTER FUNCTION risk.retain_fx_tables() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.retain_fx_tables() FROM PUBLIC;

COMMIT;
