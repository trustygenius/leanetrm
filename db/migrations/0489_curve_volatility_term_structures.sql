-- D512 Increment 8 — Slice 8A (D537): dated curve volatility shock defaults, certified curve-to-surface ATM (k = 0)
-- bindings, immutable retained risk-job curve binding pinning (risk.job_curve_vol_bindings) with attempt-fenced worker
-- replay, portfolio curve_vol term-structure & monthly-bucket shocks, and joint derivatives volatility axes & named
-- surfaceVolatility scenario shifts. Adds zero xid8 columns (reuses trading.publications / trading.knowledge_receipts)
-- and fabricates zero synthetic defaults or bindings.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Guard every existing function replaced by this migration.
DO $guard$ DECLARE spec record; p pg_proc; BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('risk.axis_commands_pre_economic_lifecycle(jsonb)'::regprocedure,
   'f54282609b13736d32c891279e2775add7384f94f0080e508390b98da6bd7ff1',
   false, 'v', '{openetrm_security_owner=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog']::text[]),
  ('risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure,
   '778bba30dd42d243952f71275c05d51f52c591bb8c92019e1d5282243391f1fb',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('risk.retain_vol_surfaces()'::regprocedure,
   '0686e9cbfbb67f44961374bcf19f50a5a63e638b058f49a164f4a3a5b5531c58',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[])
 ) v(signature, expected_sha, expected_secdef, expected_volatile, expected_acl, expected_config) LOOP
  SELECT * INTO STRICT p FROM pg_proc WHERE oid=spec.signature;
  IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>spec.expected_sha
   OR p.proowner<>'openetrm_security_owner'::regrole
   OR p.prosecdef IS DISTINCT FROM spec.expected_secdef
   OR p.provolatile::text IS DISTINCT FROM spec.expected_volatile
   OR p.proacl::text IS DISTINCT FROM spec.expected_acl
   OR p.proconfig IS DISTINCT FROM spec.expected_config
   OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u'
  THEN RAISE EXCEPTION 'curve_vol_term_structures_upgrade: unexpected helper %', p.oid::regprocedure; END IF;
 END LOOP;
END$guard$;

-- 1. Dated curve volatility shock defaults (market_data).
CREATE TABLE market_data.curve_vol_shock_defaults(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 definition_revision_id uuid NOT NULL,
 curve_code ref_data.code NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 previous_id uuid,
 basis text NOT NULL CHECK(basis IN('absolute','relative')),
 amount ref_data.exact_number NOT NULL CHECK(
  amount>0 AND mod(amount*1000000000000000000,2)=0
  AND(basis='absolute' AND amount<1 OR basis='relative' AND amount<0.5)),
 effective_at ref_data.instant,
 publication_order integer NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,definition_revision_id,curve_code,revision),
 UNIQUE(catalog_id,id,definition_revision_id,curve_code),
 UNIQUE(catalog_id,publication_order),
 FOREIGN KEY(catalog_id,definition_revision_id,curve_code) REFERENCES market_data.curves(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,previous_id) REFERENCES market_data.curve_vol_shock_defaults(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order),
 CHECK((revision=1)=(previous_id IS NULL))
);

CREATE TABLE market_data.curve_vol_shock_default_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 command jsonb NOT NULL,
 default_id uuid NOT NULL,
 outcome jsonb NOT NULL,
 source_inputs jsonb NOT NULL,
 source_as_of ref_data.instant NOT NULL,
 authority_until timestamptz NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES market_data.curve_vol_shock_defaults(catalog_id,id)
);

-- 2. Certified curve-to-surface ATM (k = 0) bindings (market_data).
CREATE TABLE market_data.curve_vol_surface_bindings(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 definition_revision_id uuid NOT NULL,
 curve_code ref_data.code NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 previous_id uuid,
 source_mode text NOT NULL CHECK(source_mode IN('direct_curve_marks_v1','listed_surface_atm_v1')),
 reference_catalog_id uuid,
 reference_revision_id uuid,
 product_code ref_data.code,
 coordinate_rule text,
 slice_matching_rule text,
 effective_at ref_data.instant,
 publication_order integer NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,definition_revision_id,curve_code,revision),
 UNIQUE(catalog_id,id,definition_revision_id,curve_code),
 UNIQUE(catalog_id,publication_order),
 FOREIGN KEY(catalog_id,definition_revision_id,curve_code) REFERENCES market_data.curves(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,product_code) REFERENCES ref_data.futures_option_products(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,previous_id) REFERENCES market_data.curve_vol_surface_bindings(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order),
 CHECK((revision=1)=(previous_id IS NULL)),
 CHECK((source_mode='direct_curve_marks_v1'
    AND reference_catalog_id IS NULL AND reference_revision_id IS NULL AND product_code IS NULL
    AND coordinate_rule IS NULL AND slice_matching_rule IS NULL)
   OR (source_mode='listed_surface_atm_v1'
    AND reference_catalog_id IS NOT NULL AND reference_revision_id IS NOT NULL AND product_code IS NOT NULL
    AND coordinate_rule='atm_forward_k0_v1' AND slice_matching_rule='exact_delivery_month_v1'))
);

CREATE TABLE market_data.curve_vol_surface_binding_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 command jsonb NOT NULL,
 binding_id uuid NOT NULL,
 outcome jsonb NOT NULL,
 source_inputs jsonb NOT NULL,
 source_as_of ref_data.instant NOT NULL,
 authority_until timestamptz NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,binding_id) REFERENCES market_data.curve_vol_surface_bindings(catalog_id,id)
);

CREATE FUNCTION market_data.guard_curve_vol_surface_bindings() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE c market_data.curves; q ref_data.quote_specifications;
 p ref_data.futures_option_products; fp ref_data.futures_products; prev market_data.curve_vol_surface_bindings;
BEGIN
 IF TG_OP IN('UPDATE','DELETE') THEN RAISE EXCEPTION 'curve_vol_surface_binding_immutable' USING ERRCODE='55000'; END IF;
 SELECT * INTO c FROM market_data.curves x
  WHERE(x.catalog_id,x.revision_id,x.code)=(NEW.catalog_id,NEW.definition_revision_id,NEW.curve_code);
 SELECT * INTO q FROM ref_data.quote_specifications x
  WHERE(x.catalog_id,x.revision_id,x.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code);
 IF c.code IS NULL OR q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS DISTINCT FROM 1 THEN
  RAISE EXCEPTION 'curve_vol_surface_binding_source' USING ERRCODE='42501';
 END IF;
 IF NEW.source_mode='listed_surface_atm_v1' THEN
  IF(NEW.reference_catalog_id,NEW.reference_revision_id) IS DISTINCT FROM(c.reference_catalog_id,c.reference_revision_id) THEN
   RAISE EXCEPTION 'curve_vol_surface_binding_source' USING ERRCODE='42501';
  END IF;
  SELECT * INTO p FROM ref_data.futures_option_products x
   WHERE(x.catalog_id,x.revision_id,x.code)=(NEW.reference_catalog_id,NEW.reference_revision_id,NEW.product_code);
  SELECT * INTO fp FROM ref_data.futures_products x
   WHERE(x.catalog_id,x.revision_id,x.code)=(p.catalog_id,p.revision_id,p.underlying_product_code);
  IF p.code IS NULL OR fp.code IS NULL OR fp.quote_currency_code IS DISTINCT FROM q.currency_code THEN
   RAISE EXCEPTION 'curve_vol_surface_binding_incompatible';
  END IF;
 END IF;
 IF NEW.previous_id IS NOT NULL THEN
  SELECT * INTO prev FROM market_data.curve_vol_surface_bindings b WHERE(b.catalog_id,b.id)=(NEW.catalog_id,NEW.previous_id);
  IF NOT FOUND OR(prev.definition_revision_id,prev.curve_code) IS DISTINCT FROM(NEW.definition_revision_id,NEW.curve_code)
   OR prev.revision<>NEW.revision-1
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_stale'; END IF;
  IF prev.effective_at IS NOT NULL AND(NEW.effective_at IS NULL OR NEW.effective_at<prev.effective_at)
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_time'; END IF;
 END IF;
 RETURN NEW;
END$$;

CREATE TRIGGER guard_curve_vol_surface_bindings BEFORE INSERT OR UPDATE OR DELETE
 ON market_data.curve_vol_surface_bindings FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_vol_surface_bindings();
CREATE TRIGGER immutable_curve_vol_surface_binding_commands BEFORE UPDATE OR DELETE
 ON market_data.curve_vol_surface_binding_commands FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_curve_vol_shock_defaults BEFORE UPDATE OR DELETE
 ON market_data.curve_vol_shock_defaults FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_curve_vol_shock_default_commands BEFORE UPDATE OR DELETE
 ON market_data.curve_vol_shock_default_commands FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

DO $$DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY[
  'curve_vol_shock_defaults','curve_vol_shock_default_commands',
  'curve_vol_surface_bindings','curve_vol_surface_binding_commands'
 ] LOOP
  EXECUTE format('ALTER TABLE market_data.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('REVOKE ALL ON TABLE market_data.%I FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
  EXECUTE format('GRANT SELECT,INSERT ON TABLE market_data.%I TO openetrm_security_owner',t);
  EXECUTE format('CREATE POLICY internal_content ON market_data.%I FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
 END LOOP;
END$$;

-- 3. Shared pure identity & curve-visibility helpers for curve volatility governance.
CREATE FUNCTION market_data.curve_vol_owner_json(catalog uuid,definition_revision uuid,code text) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('catalogId',catalog,'definitionRevisionId',definition_revision,'curveCode',code);
$$;

CREATE FUNCTION market_data.curve_vol_owner_identity(catalog uuid,owner jsonb,err_code text)
RETURNS TABLE(definition_revision_id uuid,curve_code text)
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE cat uuid; def_rev uuid; ccode text;
BEGIN
 IF trading.rec_keys(owner,ARRAY['catalogId','definitionRevisionId','curveCode']) IS NOT TRUE
  OR jsonb_typeof(owner->'catalogId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(owner->'definitionRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(owner->'curveCode') IS DISTINCT FROM 'string'
 THEN RAISE EXCEPTION '%', err_code; END IF;
 cat=(owner->>'catalogId')::uuid;
 def_rev=(owner->>'definitionRevisionId')::uuid;
 ccode=owner->>'curveCode';
 IF cat IS DISTINCT FROM catalog OR def_rev IS NULL OR def_rev='00000000-0000-0000-0000-000000000000'::uuid
  OR length(btrim(ccode)) NOT BETWEEN 1 AND 64 OR ccode<>btrim(ccode)
  OR market_data.curve_vol_owner_json(cat,def_rev,ccode) IS DISTINCT FROM owner
 THEN RAISE EXCEPTION '%', err_code; END IF;
 RETURN QUERY SELECT def_rev,ccode;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION '%', err_code;
END$$;

CREATE FUNCTION market_data.curve_vol_curve(catalog uuid,owner jsonb,context uuid,owner_err text,source_err text)
RETURNS market_data.curves
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE def_rev uuid; ccode text; c market_data.curves; q ref_data.quote_specifications; known_at timestamptz;
BEGIN
 SELECT x.definition_revision_id,x.curve_code INTO STRICT def_rev,ccode
  FROM market_data.curve_vol_owner_identity(catalog,owner,owner_err) x;
 SELECT i.known_at INTO STRICT known_at FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 SELECT * INTO c FROM market_data.curves x WHERE(x.catalog_id,x.revision_id,x.code)=(catalog,def_rev,ccode);
 IF c.code IS NULL THEN RAISE EXCEPTION '%', source_err USING ERRCODE='42501'; END IF;
 SELECT * INTO q FROM ref_data.quote_specifications x
  WHERE(x.catalog_id,x.revision_id,x.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code);
 IF q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS DISTINCT FROM 1
  OR security.custom_curve_source_visible(catalog,def_rev) IS NOT TRUE
  OR market_data.point_trader_mark_known(catalog,def_rev,NULL,context) IS NOT TRUE
  OR security.reference_access(c.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(c.reference_catalog_id,c.reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION '%', source_err USING ERRCODE='42501'; END IF;
 RETURN c;
EXCEPTION WHEN no_data_found THEN
 IF owner_err='curve_vol_shock_owner' THEN RAISE EXCEPTION 'curve_vol_shock_default_context';
 ELSE RAISE EXCEPTION 'curve_vol_surface_binding_context'; END IF;
END$$;

-- 4. Curve volatility shock default helpers & security RPCs (ReadMarketData / SealMarketDefinitions; zero ReadTrades).
CREATE FUNCTION market_data.curve_vol_shock_policy(d market_data.curve_vol_shock_defaults) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('basis',d.basis,'amount',trim_scale(d.amount)::text);
$$;

CREATE FUNCTION market_data.curve_vol_shock_document(d market_data.curve_vol_shock_defaults,known_at timestamptz) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
 SELECT jsonb_build_object(
  'id',d.id,
  'owner',market_data.curve_vol_owner_json(d.catalog_id,d.definition_revision_id,d.curve_code),
  'revision',d.revision,'previousId',d.previous_id,
  'default',market_data.curve_vol_shock_policy(d),
  'effectiveAt',d.effective_at,'knownAt',known_at,'reason',d.reason);
$$;

CREATE FUNCTION market_data.curve_vol_shock_stated(d market_data.curve_vol_shock_defaults,policy jsonb)
RETURNS market_data.curve_vol_shock_defaults
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF trading.rec_keys(policy,ARRAY['basis','amount']) IS NOT TRUE
  OR jsonb_typeof(policy->'basis') IS DISTINCT FROM 'string'
  OR jsonb_typeof(policy->'amount') IS DISTINCT FROM 'string'
  OR policy->>'amount' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 d.basis=policy->>'basis';
 d.amount=(policy->>'amount')::numeric;
 IF ((d.basis='absolute' AND d.amount>0 AND d.amount<1 OR d.basis='relative' AND d.amount>0 AND d.amount<0.5)
  AND mod(d.amount*1000000000000000000,2)=0) IS NOT TRUE
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 RETURN d;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION 'curve_vol_shock_default_input';
END$$;

CREATE FUNCTION market_data.known_curve_vol_shock_defaults(catalog uuid,context uuid,def_rev uuid,ccode text)
RETURNS TABLE(d market_data.curve_vol_shock_defaults,known_from timestamptz)
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT v,k.known_from FROM market_data.curve_vol_shock_defaults v
 JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(v.catalog_id,v.publication_order)
 JOIN security.operation_read_inputs i ON(i.catalog_id,i.id)=(catalog,context)
 WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(catalog,def_rev,ccode)
  AND v.publication_order<=i.trading_prefix AND k.known_from<=i.known_at;
$$;

CREATE FUNCTION security.curve_vol_shock_default_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz; deadline timestamptz; permission text;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
  OR writing AND EXISTS(SELECT 1 FROM security.request_contexts c JOIN security.principals p ON p.id=c.actor_id
    WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
      AND c.runtime_login=session_user AND c.expires_at>clock_timestamp() AND p.kind='agent')
 THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 FOREACH permission IN ARRAY CASE WHEN writing THEN ARRAY['ReadMarketData','SealMarketDefinitions'] ELSE ARRAY['ReadMarketData'] END LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate
   OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;

CREATE FUNCTION market_data.guard_curve_vol_shock_default_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE d market_data.curve_vol_shock_defaults;
BEGIN
 PERFORM security.curve_vol_shock_default_authority(NEW.catalog_id,true);
 IF NEW.authority_until IS NULL OR clock_timestamp()>=NEW.authority_until
 THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 SELECT * INTO STRICT d FROM market_data.curve_vol_shock_defaults v WHERE(v.catalog_id,v.id)=(NEW.catalog_id,NEW.default_id);
 IF d.previous_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM market_data.curve_vol_shock_defaults p
   WHERE(p.catalog_id,p.id)=(d.catalog_id,d.previous_id)
     AND p.revision=d.revision-1
     AND(p.definition_revision_id,p.curve_code)=(d.definition_revision_id,d.curve_code))
 THEN RAISE EXCEPTION 'curve_vol_shock_default_stale'; END IF;
 RETURN NULL;
END$$;
CREATE CONSTRAINT TRIGGER curve_vol_shock_default_commit AFTER INSERT ON market_data.curve_vol_shock_default_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_vol_shock_default_commit();

CREATE FUNCTION security.require_curve_vol_shock_default_commit(catalog uuid,context uuid,as_of timestamptz,owner jsonb,writing boolean,until_at timestamptz)
RETURNS void LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE known_at timestamptz;
BEGIN
 IF until_at IS NULL OR clock_timestamp()>=until_at THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 PERFORM security.curve_vol_shock_default_authority(catalog,writing);
 SELECT i.known_at INTO STRICT known_at FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF as_of IS NULL OR NOT isfinite(as_of) OR as_of>known_at THEN RAISE EXCEPTION 'curve_vol_shock_default_context'; END IF;
 PERFORM market_data.curve_vol_curve(catalog,owner,context,'curve_vol_shock_owner','curve_vol_shock_default_source');
 IF clock_timestamp()>=until_at THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'curve_vol_shock_default_context';
END$$;

CREATE FUNCTION security.read_curve_vol_shock_defaults(catalog uuid,context uuid,as_of timestamptz,owners jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,false);
 owner jsonb; c market_data.curves; result jsonb='[]'; selected jsonb; head integer; known_at timestamptz;
BEGIN
 IF jsonb_typeof(owners) IS DISTINCT FROM 'array' OR jsonb_array_length(owners) NOT BETWEEN 1 AND 4096
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 SELECT i.known_at INTO known_at FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF known_at IS NULL OR as_of IS NULL OR NOT isfinite(as_of) OR as_of>known_at THEN RAISE EXCEPTION 'curve_vol_shock_default_context'; END IF;
 FOR owner IN SELECT value FROM jsonb_array_elements(owners) LOOP
  c=market_data.curve_vol_curve(catalog,owner,context,'curve_vol_shock_owner','curve_vol_shock_default_source');
  SELECT (array_agg(market_data.curve_vol_shock_document(k.d,k.known_from) ORDER BY (k.d).revision DESC)
    FILTER(WHERE (k.d).effective_at IS NULL OR (k.d).effective_at<=as_of))[1], coalesce(max((k.d).revision),0)
   INTO selected,head FROM market_data.known_curve_vol_shock_defaults(catalog,context,c.revision_id,c.code) k;
  result=result||jsonb_build_array(jsonb_build_object(
   'stated',owner,
   'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
   'status',CASE WHEN selected IS NULL THEN 'missing' ELSE 'configured' END,
   'selected',selected,
   'headRevision',head));
 END LOOP;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
END$$;

CREATE FUNCTION security.curve_vol_shock_default_history(catalog uuid,context uuid,as_of timestamptz,owner jsonb,page_offset integer,page_limit integer) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,false);
 c market_data.curves; result jsonb;
BEGIN
 IF page_offset IS NULL OR page_offset<0 OR page_limit IS NULL OR page_limit NOT BETWEEN 1 AND 100
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 PERFORM security.require_curve_vol_shock_default_commit(catalog,context,as_of,owner,false,deadline);
 c=market_data.curve_vol_curve(catalog,owner,context,'curve_vol_shock_owner','curve_vol_shock_default_source');
 WITH page AS(
  SELECT market_data.curve_vol_shock_document(k.d,k.known_from) document,(k.d).revision revision
  FROM market_data.known_curve_vol_shock_defaults(catalog,context,c.revision_id,c.code) k
  ORDER BY (k.d).revision DESC OFFSET page_offset LIMIT page_limit+1
 ), numbered AS(SELECT *,row_number() OVER(ORDER BY revision DESC) n FROM page)
 SELECT jsonb_build_object(
  'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
  'revisions',coalesce(jsonb_agg(document ORDER BY n) FILTER(WHERE n<=page_limit),'[]'),
  'hasMore',count(*)>page_limit)
 INTO result FROM numbered;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
END$$;

CREATE FUNCTION market_data.append_curve_vol_shock_default(d market_data.curve_vol_shock_defaults,expected integer,actor uuid,request uuid,reason text)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE head market_data.curve_vol_shock_defaults; matched market_data.curve_vol_shock_defaults;
BEGIN
 -- A repeated fact returns its original revision even when a later correction is the head.
 SELECT * INTO matched FROM market_data.curve_vol_shock_defaults v
  WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(d.catalog_id,d.definition_revision_id,d.curve_code)
   AND v.effective_at IS NOT DISTINCT FROM d.effective_at
   AND market_data.curve_vol_shock_policy(v)=market_data.curve_vol_shock_policy(d)
  ORDER BY v.revision LIMIT 1;
 IF matched.id IS NOT NULL THEN
  RETURN jsonb_build_object(
   'id',matched.id,
   'owner',market_data.curve_vol_owner_json(matched.catalog_id,matched.definition_revision_id,matched.curve_code),
   'revision',matched.revision,'effectiveAt',matched.effective_at,
   'default',market_data.curve_vol_shock_policy(matched),'changed',false);
 END IF;
 SELECT * INTO head FROM market_data.curve_vol_shock_defaults v
  WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(d.catalog_id,d.definition_revision_id,d.curve_code)
  ORDER BY v.revision DESC LIMIT 1;
 IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'curve_vol_shock_default_stale'; END IF;
 IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(d.effective_at IS NULL OR d.effective_at<head.effective_at)
 THEN RAISE EXCEPTION 'curve_vol_shock_default_time'; END IF;
 d.id=gen_random_uuid();d.revision=coalesce(head.revision,0)+1;d.previous_id=head.id;
 d.actor_id=actor;d.request_id=request;d.reason=btrim(reason);
 SELECT coalesce(max(publication_order),0)+1 INTO d.publication_order FROM trading.publications WHERE catalog_id=d.catalog_id;
 INSERT INTO trading.publications VALUES(d.catalog_id,d.publication_order,pg_current_xact_id());
 INSERT INTO market_data.curve_vol_shock_defaults(
  catalog_id,id,definition_revision_id,curve_code,revision,previous_id,basis,amount,effective_at,publication_order,actor_id,request_id,reason)
 VALUES(d.catalog_id,d.id,d.definition_revision_id,d.curve_code,d.revision,d.previous_id,d.basis,d.amount,d.effective_at,
  d.publication_order,d.actor_id,d.request_id,d.reason);
 RETURN jsonb_build_object(
  'id',d.id,
  'owner',market_data.curve_vol_owner_json(d.catalog_id,d.definition_revision_id,d.curve_code),
  'revision',d.revision,'effectiveAt',d.effective_at,
  'default',market_data.curve_vol_shock_policy(d),'changed',true);
END$$;

CREATE FUNCTION security.record_curve_vol_shock_default(catalog uuid,context uuid,as_of timestamptz,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 c market_data.curves; d market_data.curve_vol_shock_defaults; prior market_data.curve_vol_shock_default_commands;
 cut security.operation_read_coordinates; operation uuid; expected integer; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','owner','expectedRevision','default','effectiveAt','reason']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveAt') NOT IN('string','null')
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string' OR length(btrim(body->>'reason')) NOT BETWEEN 1 AND 500
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR pg_column_size(body)>16384 OR actor IS NULL
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 operation=(body->>'requestId')::uuid;
 expected=(body->>'expectedRevision')::integer;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_curve_vol_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 c=market_data.curve_vol_curve(catalog,body->'owner',context,'curve_vol_shock_owner','curve_vol_shock_default_source');
 d.catalog_id=catalog; d.definition_revision_id=c.revision_id; d.curve_code=c.code;
 d=market_data.curve_vol_shock_stated(d,body->'default');
 d.effective_at=(body->>'effectiveAt')::timestamptz;
 IF d.effective_at IS NOT NULL AND(NOT isfinite(d.effective_at) OR d.effective_at<TIMESTAMPTZ '1901-01-01Z' OR d.effective_at>=TIMESTAMPTZ '2200-01-01Z')
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 body=body||jsonb_build_object(
  'requestId',operation,'expectedRevision',expected,
  'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
  'default',market_data.curve_vol_shock_policy(d),
  'effectiveAt',d.effective_at,'reason',btrim(body->>'reason'));
 SELECT * INTO prior FROM market_data.curve_vol_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command<>body THEN RAISE EXCEPTION 'curve_vol_shock_default_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;
 outcome=market_data.append_curve_vol_shock_default(d,expected,actor,operation,body->>'reason')||jsonb_build_object('requestId',operation);
 INSERT INTO market_data.curve_vol_shock_default_commands VALUES(catalog,actor,operation,body,(outcome->>'id')::uuid,outcome,
  jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 PERFORM security.require_curve_vol_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'curve_vol_shock_default_input';
END$$;

CREATE FUNCTION security.curve_vol_shock_default_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 command market_data.curve_vol_shock_default_commands;
BEGIN
 SELECT * INTO command FROM market_data.curve_vol_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded','outcome',NULL); END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 RETURN jsonb_build_object('state','recorded','outcome',command.outcome,'command',command.command,'sourceInputs',command.source_inputs,'asOf',command.source_as_of);
END$$;

-- 5. Curve-to-surface ATM (k = 0) binding helpers & security RPCs (ReadMarketData / SealMarketDefinitions; zero ReadTrades).
CREATE FUNCTION market_data.curve_vol_surface_binding_document(b market_data.curve_vol_surface_bindings,known_from timestamptz) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
 SELECT jsonb_build_object(
  'id',b.id,
  'owner',market_data.curve_vol_owner_json(b.catalog_id,b.definition_revision_id,b.curve_code),
  'revision',b.revision,
  'previousId',b.previous_id,
  'sourceMode',b.source_mode,
  'product',CASE WHEN b.source_mode='listed_surface_atm_v1'
   THEN jsonb_build_object('referenceCatalogId',b.reference_catalog_id,'referenceRevisionId',b.reference_revision_id,'code',b.product_code)
   ELSE NULL END,
  'coordinateRule',b.coordinate_rule,
  'sliceMatchingRule',b.slice_matching_rule,
  'effectiveAt',b.effective_at,
  'knownAt',known_from,
  'reason',b.reason);
$$;

CREATE FUNCTION market_data.known_curve_vol_surface_bindings(catalog uuid,context uuid,def_rev uuid,ccode text)
RETURNS TABLE(b market_data.curve_vol_surface_bindings,known_from timestamptz)
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT v,k.known_from FROM market_data.curve_vol_surface_bindings v
 JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(v.catalog_id,v.publication_order)
 JOIN security.operation_read_inputs i ON(i.catalog_id,i.id)=(catalog,context)
 WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(catalog,def_rev,ccode)
  AND v.publication_order<=i.trading_prefix AND k.known_from<=i.known_at;
$$;

CREATE FUNCTION security.curve_vol_surface_binding_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz; deadline timestamptz; permission text;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
  OR writing AND EXISTS(SELECT 1 FROM security.request_contexts c JOIN security.principals p ON p.id=c.actor_id
    WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
      AND c.runtime_login=session_user AND c.expires_at>clock_timestamp() AND p.kind='agent')
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 FOREACH permission IN ARRAY CASE WHEN writing THEN ARRAY['ReadMarketData','SealMarketDefinitions'] ELSE ARRAY['ReadMarketData'] END LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate
   OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;

CREATE FUNCTION market_data.guard_curve_vol_surface_binding_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE b market_data.curve_vol_surface_bindings;
BEGIN
 PERFORM security.curve_vol_surface_binding_authority(NEW.catalog_id,true);
 IF NEW.authority_until IS NULL OR clock_timestamp()>=NEW.authority_until
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 SELECT * INTO STRICT b FROM market_data.curve_vol_surface_bindings v WHERE(v.catalog_id,v.id)=(NEW.catalog_id,NEW.binding_id);
 IF b.previous_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM market_data.curve_vol_surface_bindings p
   WHERE(p.catalog_id,p.id)=(b.catalog_id,b.previous_id)
     AND p.revision=b.revision-1
     AND(p.definition_revision_id,p.curve_code)=(b.definition_revision_id,b.curve_code))
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_stale'; END IF;
 RETURN NULL;
END$$;
CREATE CONSTRAINT TRIGGER curve_vol_surface_binding_commit AFTER INSERT ON market_data.curve_vol_surface_binding_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_vol_surface_binding_commit();

CREATE FUNCTION security.require_curve_vol_surface_binding_commit(catalog uuid,context uuid,as_of timestamptz,owner jsonb,writing boolean,until_at timestamptz)
RETURNS void LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE known_at timestamptz;
BEGIN
 IF until_at IS NULL OR clock_timestamp()>=until_at THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 PERFORM security.curve_vol_surface_binding_authority(catalog,writing);
 SELECT i.known_at INTO STRICT known_at FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF as_of IS NULL OR NOT isfinite(as_of) OR as_of>known_at THEN RAISE EXCEPTION 'curve_vol_surface_binding_context'; END IF;
 PERFORM market_data.curve_vol_curve(catalog,owner,context,'curve_vol_binding_owner','curve_vol_surface_binding_source');
 IF clock_timestamp()>=until_at THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'curve_vol_surface_binding_context';
END$$;

CREATE FUNCTION security.read_curve_vol_surface_bindings(catalog uuid,context uuid,as_of timestamptz,owners jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_surface_binding_authority(catalog,false);
 owner jsonb; c market_data.curves; result jsonb='[]'; selected jsonb; head integer; known_at timestamptz;
 active_mode text; status text;
BEGIN
 IF jsonb_typeof(owners) IS DISTINCT FROM 'array' OR jsonb_array_length(owners) NOT BETWEEN 1 AND 4096
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
 SELECT i.known_at INTO known_at FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF known_at IS NULL OR as_of IS NULL OR NOT isfinite(as_of) OR as_of>known_at THEN RAISE EXCEPTION 'curve_vol_surface_binding_context'; END IF;
 FOR owner IN SELECT value FROM jsonb_array_elements(owners) LOOP
  c=market_data.curve_vol_curve(catalog,owner,context,'curve_vol_binding_owner','curve_vol_surface_binding_source');
  SELECT (array_agg(market_data.curve_vol_surface_binding_document(k.b,k.known_from) ORDER BY (k.b).revision DESC)
    FILTER(WHERE (k.b).effective_at IS NULL OR (k.b).effective_at<=as_of))[1], coalesce(max((k.b).revision),0)
   INTO selected,head FROM market_data.known_curve_vol_surface_bindings(catalog,context,c.revision_id,c.code) k;
  IF selected IS NULL THEN
   status='unbound'; active_mode='direct_curve_marks_v1';
  ELSIF selected->>'sourceMode'='listed_surface_atm_v1' THEN
   status='bound'; active_mode='listed_surface_atm_v1';
  ELSE
   status='direct'; active_mode='direct_curve_marks_v1';
  END IF;
  result=result||jsonb_build_array(jsonb_build_object(
   'stated',owner,
   'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
   'status',status,
   'sourceMode',active_mode,
   'selected',selected,
   'headRevision',head));
 END LOOP;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
END$$;

CREATE FUNCTION security.curve_vol_surface_binding_history(catalog uuid,context uuid,as_of timestamptz,owner jsonb,page_offset integer,page_limit integer) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_surface_binding_authority(catalog,false);
 c market_data.curves; result jsonb;
BEGIN
 IF page_offset IS NULL OR page_offset<0 OR page_limit IS NULL OR page_limit NOT BETWEEN 1 AND 100
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
 PERFORM security.require_curve_vol_surface_binding_commit(catalog,context,as_of,owner,false,deadline);
 c=market_data.curve_vol_curve(catalog,owner,context,'curve_vol_binding_owner','curve_vol_surface_binding_source');
 WITH page AS(
  SELECT market_data.curve_vol_surface_binding_document(k.b,k.known_from) document,(k.b).revision revision
  FROM market_data.known_curve_vol_surface_bindings(catalog,context,c.revision_id,c.code) k
  ORDER BY (k.b).revision DESC OFFSET page_offset LIMIT page_limit+1
 ), numbered AS(SELECT *,row_number() OVER(ORDER BY revision DESC) n FROM page)
 SELECT jsonb_build_object(
  'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
  'revisions',coalesce(jsonb_agg(document ORDER BY n) FILTER(WHERE n<=page_limit),'[]'),
  'hasMore',count(*)>page_limit)
 INTO result FROM numbered;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
END$$;

CREATE FUNCTION security.record_curve_vol_surface_binding(catalog uuid,context uuid,as_of timestamptz,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_surface_binding_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 c market_data.curves; q ref_data.quote_specifications; p ref_data.futures_option_products; fp ref_data.futures_products;
 prior market_data.curve_vol_surface_binding_commands; head market_data.curve_vol_surface_bindings; matched market_data.curve_vol_surface_bindings;
 cut security.operation_read_coordinates; operation uuid; expected integer; eff_at timestamptz;
 mode text; coord_rule text; slice_rule text; prod_doc jsonb;
 ref_cat uuid; ref_rev uuid; prod_code text;
 next_id uuid=gen_random_uuid(); ordinal integer; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','owner','expectedRevision','sourceMode','product','coordinateRule','sliceMatchingRule','effectiveAt','reason']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'sourceMode') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'effectiveAt') NOT IN('string','null')
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string' OR length(btrim(body->>'reason')) NOT BETWEEN 1 AND 500
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR pg_column_size(body)>16384 OR actor IS NULL
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
 operation=(body->>'requestId')::uuid;
 expected=(body->>'expectedRevision')::integer;
 eff_at=(body->>'effectiveAt')::timestamptz;
 mode=body->>'sourceMode';
 IF operation='00000000-0000-0000-0000-000000000000'::uuid
  OR mode NOT IN('direct_curve_marks_v1','listed_surface_atm_v1')
  OR eff_at IS NOT NULL AND(NOT isfinite(eff_at) OR eff_at<TIMESTAMPTZ '1901-01-01Z' OR eff_at>=TIMESTAMPTZ '2200-01-01Z')
 THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_curve_vol_surface_binding_commit(catalog,context,as_of,body->'owner',true,deadline);
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 c=market_data.curve_vol_curve(catalog,body->'owner',context,'curve_vol_binding_owner','curve_vol_surface_binding_source');
 SELECT * INTO STRICT q FROM ref_data.quote_specifications x
  WHERE(x.catalog_id,x.revision_id,x.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code);
 IF mode='direct_curve_marks_v1' THEN
  IF NULLIF(body->'product','null'::jsonb) IS NOT NULL
   OR NULLIF(body->'coordinateRule','null'::jsonb) IS NOT NULL
   OR NULLIF(body->'sliceMatchingRule','null'::jsonb) IS NOT NULL
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
  ref_cat=NULL; ref_rev=NULL; prod_code=NULL; coord_rule=NULL; slice_rule=NULL; prod_doc=NULL;
 ELSE
  IF jsonb_typeof(body->'product') IS DISTINCT FROM 'object'
   OR jsonb_typeof(body->'coordinateRule') IS DISTINCT FROM 'string'
   OR jsonb_typeof(body->'sliceMatchingRule') IS DISTINCT FROM 'string'
   OR body->>'coordinateRule' IS DISTINCT FROM 'atm_forward_k0_v1'
   OR body->>'sliceMatchingRule' IS DISTINCT FROM 'exact_delivery_month_v1'
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_input'; END IF;
  p=market_data.vol_surface_binding_product(catalog,body->'product');
  IF(p.catalog_id,p.revision_id) IS DISTINCT FROM(c.reference_catalog_id,c.reference_revision_id) THEN
   RAISE EXCEPTION 'curve_vol_surface_binding_source' USING ERRCODE='42501';
  END IF;
  SELECT * INTO fp FROM ref_data.futures_products x
   WHERE(x.catalog_id,x.revision_id,x.code)=(p.catalog_id,p.revision_id,p.underlying_product_code);
  IF fp.code IS NULL OR fp.quote_currency_code IS DISTINCT FROM q.currency_code THEN
   RAISE EXCEPTION 'curve_vol_surface_binding_incompatible';
  END IF;
  ref_cat=p.catalog_id; ref_rev=p.revision_id; prod_code=p.code;
  coord_rule='atm_forward_k0_v1'; slice_rule='exact_delivery_month_v1';
  prod_doc=market_data.vol_surface_binding_product_json(p);
 END IF;
 body=body||jsonb_build_object(
  'requestId',operation,'expectedRevision',expected,
  'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
  'sourceMode',mode,'product',prod_doc,'coordinateRule',coord_rule,'sliceMatchingRule',slice_rule,
  'effectiveAt',eff_at,'reason',btrim(body->>'reason'));
 SELECT * INTO prior FROM market_data.curve_vol_surface_binding_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command<>body THEN RAISE EXCEPTION 'curve_vol_surface_binding_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;
 SELECT * INTO head FROM market_data.curve_vol_surface_bindings b
  WHERE(b.catalog_id,b.definition_revision_id,b.curve_code)=(catalog,c.revision_id,c.code)
  ORDER BY b.revision DESC LIMIT 1;
 SELECT * INTO matched FROM market_data.curve_vol_surface_bindings b
  WHERE(b.catalog_id,b.definition_revision_id,b.curve_code)=(catalog,c.revision_id,c.code)
   AND b.effective_at IS NOT DISTINCT FROM eff_at
   AND b.source_mode=mode
   AND b.reference_catalog_id IS NOT DISTINCT FROM ref_cat
   AND b.reference_revision_id IS NOT DISTINCT FROM ref_rev
   AND b.product_code IS NOT DISTINCT FROM prod_code
   AND b.coordinate_rule IS NOT DISTINCT FROM coord_rule
   AND b.slice_matching_rule IS NOT DISTINCT FROM slice_rule
  ORDER BY b.revision LIMIT 1;
 IF matched.id IS NOT NULL THEN
  outcome=jsonb_build_object(
   'requestId',operation,'id',matched.id,
   'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
   'revision',matched.revision,'sourceMode',matched.source_mode,'product',prod_doc,
   'coordinateRule',matched.coordinate_rule,'sliceMatchingRule',matched.slice_matching_rule,
   'effectiveAt',matched.effective_at,'changed',false);
  INSERT INTO market_data.curve_vol_surface_binding_commands VALUES(catalog,actor,operation,body,matched.id,outcome,
   jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 ELSE
  IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'curve_vol_surface_binding_stale'; END IF;
  IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(eff_at IS NULL OR eff_at<head.effective_at)
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_time'; END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  INSERT INTO market_data.curve_vol_surface_bindings VALUES(
   catalog,next_id,c.revision_id,c.code,coalesce(head.revision,0)+1,head.id,mode,ref_cat,ref_rev,prod_code,
   coord_rule,slice_rule,eff_at,ordinal,actor,operation,body->>'reason');
  outcome=jsonb_build_object(
   'requestId',operation,'id',next_id,
   'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
   'revision',coalesce(head.revision,0)+1,'sourceMode',mode,'product',prod_doc,
   'coordinateRule',coord_rule,'sliceMatchingRule',slice_rule,
   'effectiveAt',eff_at,'changed',true);
  INSERT INTO market_data.curve_vol_surface_binding_commands VALUES(catalog,actor,operation,body,next_id,outcome,
   jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 END IF;
 PERFORM security.require_curve_vol_surface_binding_commit(catalog,context,as_of,body->'owner',true,deadline);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'curve_vol_surface_binding_input';
END$$;

CREATE FUNCTION security.curve_vol_surface_binding_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_surface_binding_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 command market_data.curve_vol_surface_binding_commands;
BEGIN
 SELECT * INTO command FROM market_data.curve_vol_surface_binding_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded','outcome',NULL); END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_surface_binding_denied' USING ERRCODE='42501'; END IF;
 RETURN jsonb_build_object('state','recorded','outcome',command.outcome,'command',command.command,'sourceInputs',command.source_inputs,'asOf',command.source_as_of);
END$$;

-- 6. Immutable retained risk-job curve binding pinning (risk.job_curve_vol_bindings) & attempt-fenced worker reader.
CREATE TABLE risk.job_curve_vol_bindings(
 catalog_id uuid NOT NULL,
 job_id uuid NOT NULL,
 ordinal integer NOT NULL CHECK(ordinal>0),
 definition_revision_id uuid NOT NULL,
 curve_code ref_data.code NOT NULL,
 binding_id uuid NOT NULL,
 binding_revision integer NOT NULL CHECK(binding_revision>0),
 source_mode text NOT NULL CHECK(source_mode IN('direct_curve_marks_v1','listed_surface_atm_v1')),
 reference_catalog_id uuid,
 reference_revision_id uuid,
 product_code ref_data.code,
 coordinate_rule text,
 slice_matching_rule text,
 PRIMARY KEY(catalog_id,job_id,ordinal),
 UNIQUE(catalog_id,job_id,definition_revision_id,curve_code),
 FOREIGN KEY(catalog_id,job_id) REFERENCES risk.jobs(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id,curve_code) REFERENCES market_data.curves(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,binding_id,definition_revision_id,curve_code) REFERENCES market_data.curve_vol_surface_bindings(catalog_id,id,definition_revision_id,curve_code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,product_code) REFERENCES ref_data.futures_option_products(catalog_id,revision_id,code),
 CHECK((source_mode='direct_curve_marks_v1'
    AND reference_catalog_id IS NULL AND reference_revision_id IS NULL AND product_code IS NULL
    AND coordinate_rule IS NULL AND slice_matching_rule IS NULL)
   OR (source_mode='listed_surface_atm_v1'
    AND reference_catalog_id IS NOT NULL AND reference_revision_id IS NOT NULL AND product_code IS NOT NULL
    AND coordinate_rule='atm_forward_k0_v1' AND slice_matching_rule='exact_delivery_month_v1'))
);

ALTER TABLE risk.job_curve_vol_bindings OWNER TO openetrm_security_owner;
ALTER TABLE risk.job_curve_vol_bindings ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.job_curve_vol_bindings FORCE ROW LEVEL SECURITY;
REVOKE ALL ON TABLE risk.job_curve_vol_bindings FROM PUBLIC,openetrm_runtime,openetrm_risk_worker;
GRANT SELECT,INSERT ON TABLE risk.job_curve_vol_bindings TO openetrm_security_owner;
CREATE POLICY internal_content ON risk.job_curve_vol_bindings FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true);
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.job_curve_vol_bindings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION risk.read_job_curve_vol_bindings(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE job risk.jobs; cut security.operation_read_coordinates; rec record; result jsonb='[]';
 b market_data.curve_vol_surface_bindings; kb timestamptz; source_frame jsonb;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 IF job.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1' THEN
  RAISE EXCEPTION 'risk_job_input';
 END IF;
 IF NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'RunScenario',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadMarketData',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadTrades',clock_timestamp())
 THEN RAISE EXCEPTION 'risk_job_authority_changed' USING ERRCODE='42501'; END IF;
 cut=security.coordinates_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
 FOR rec IN SELECT * FROM risk.job_curve_vol_bindings x WHERE(x.catalog_id,x.job_id)=(job.catalog_id,job.id) ORDER BY x.ordinal LOOP
  SELECT * INTO b FROM market_data.curve_vol_surface_bindings x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.binding_id);
  source_frame=CASE WHEN rec.definition_revision_id=job.revision_id THEN job.frame ELSE job.frame->'supplementalMarkets'->rec.definition_revision_id::text END;
  IF b.id IS NULL OR source_frame IS NULL
   OR(b.definition_revision_id,b.curve_code,b.revision,b.source_mode)
     IS DISTINCT FROM(rec.definition_revision_id,rec.curve_code,rec.binding_revision,rec.source_mode)
   OR b.reference_catalog_id IS DISTINCT FROM rec.reference_catalog_id
   OR b.reference_revision_id IS DISTINCT FROM rec.reference_revision_id
   OR b.product_code IS DISTINCT FROM rec.product_code
   OR b.coordinate_rule IS DISTINCT FROM rec.coordinate_rule
   OR b.slice_matching_rule IS DISTINCT FROM rec.slice_matching_rule
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  SELECT k.known_from INTO kb FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,b.publication_order);
  IF kb IS NULL OR b.publication_order>cut.trading_prefix OR kb>cut.known_at
   OR b.effective_at IS NOT NULL AND b.effective_at>job.valuation_at
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_context'; END IF;
  IF EXISTS(SELECT 1 FROM market_data.curve_vol_surface_bindings newer
    JOIN trading.knowledge_receipts kn ON(kn.catalog_id,kn.publication_order)=(newer.catalog_id,newer.publication_order)
    WHERE(newer.catalog_id,newer.definition_revision_id,newer.curve_code)=(job.catalog_id,b.definition_revision_id,b.curve_code)
     AND newer.publication_order<=cut.trading_prefix AND kn.known_from<=cut.known_at
     AND(newer.effective_at IS NULL OR newer.effective_at<=job.valuation_at)
     AND newer.revision>b.revision)
  THEN RAISE EXCEPTION 'curve_vol_surface_binding_stale'; END IF;
  IF rec.source_mode='listed_surface_atm_v1' AND NOT EXISTS(
    SELECT 1 FROM risk.job_vol_surfaces jvs
    WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
     =(job.catalog_id,job.id,rec.definition_revision_id,rec.reference_catalog_id,rec.reference_revision_id,rec.product_code))
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  result=result||jsonb_build_array(jsonb_build_object(
   'definitionRevisionId',rec.definition_revision_id,
   'curveCode',rec.curve_code,
   'bindingId',rec.binding_id,
   'bindingRevision',rec.binding_revision,
   'sourceMode',rec.source_mode,
   'product',CASE WHEN rec.source_mode='listed_surface_atm_v1'
    THEN jsonb_build_object('referenceCatalogId',rec.reference_catalog_id,'referenceRevisionId',rec.reference_revision_id,'code',rec.product_code)
    ELSE NULL END,
   'coordinateRule',rec.coordinate_rule,
   'sliceMatchingRule',rec.slice_matching_rule));
 END LOOP;
 RETURN result;
END$$;

-- Before a worker reads direct marks for a required curve absent from the retained
-- binding list, prove that no binding was known in force at that job's own cut.
CREATE FUNCTION risk.require_unbound_curve_volatility(catalog uuid,definition_revision uuid,curves text[]) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE job risk.jobs; cut security.operation_read_coordinates; source_frame jsonb;
BEGIN
 job=risk.bound_lifecycle_reader();
 IF job.catalog_id IS DISTINCT FROM catalog OR job.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1'
  OR definition_revision IS NULL OR curves IS NULL OR cardinality(curves) NOT BETWEEN 1 AND 4096
  OR EXISTS(SELECT 1 FROM unnest(curves) c WHERE c IS NULL OR c='')
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 source_frame=CASE WHEN definition_revision=job.revision_id THEN job.frame ELSE job.frame->'supplementalMarkets'->definition_revision::text END;
 IF jsonb_typeof(source_frame) IS DISTINCT FROM 'object' THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 cut=security.coordinates_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
 IF EXISTS(SELECT 1 FROM market_data.curve_vol_surface_bindings b
  JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(b.catalog_id,b.publication_order)
  WHERE(b.catalog_id,b.definition_revision_id)=(catalog,definition_revision) AND b.curve_code=ANY(curves)
   AND b.publication_order<=cut.trading_prefix AND k.known_from<=cut.known_at
   AND(b.effective_at IS NULL OR b.effective_at<=job.valuation_at))
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 PERFORM risk.bound_lifecycle_reader();
END$$;

-- 7. Shared volatility shock item shape validator (listed surface or curve_vol; bump, stress, or joint derivative).
CREATE FUNCTION risk.validate_vol_shock_item(vitem jsonb,is_bump boolean,is_joint_deriv boolean,err_code text) RETURNS void
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE vtarget jsonb; vkind jsonb; vprod jsonb; vslice jsonb; vparam jsonb; vmonth jsonb;
 amount numeric; vslice_ts timestamptz; bmonth date; is_curve boolean; is_model_param boolean;
BEGIN
 IF jsonb_typeof(vitem) IS DISTINCT FROM 'object' OR jsonb_typeof(vitem->'target') IS DISTINCT FROM 'object'
  OR jsonb_typeof(vitem->'size') IS DISTINCT FROM 'string' OR jsonb_typeof(vitem->'convention') IS DISTINCT FROM 'string'
 THEN RAISE EXCEPTION '%', err_code; END IF;
 vtarget=vitem->'target';
 vkind=NULLIF(vtarget->'kind','null'::jsonb);
 IF vkind IS NULL THEN
  is_curve=false;
  vprod=vtarget->'product';
  vslice=NULLIF(vtarget->'slice','null'::jsonb);
  IF vtarget-ARRAY['definitionRevisionId','product','slice']<>'{}'::jsonb
   OR jsonb_typeof(vtarget->'definitionRevisionId') IS DISTINCT FROM 'string'
   OR vtarget->>'definitionRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR (vtarget->>'definitionRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
   OR jsonb_typeof(vprod) IS DISTINCT FROM 'object' OR vprod-ARRAY['referenceCatalogId','referenceRevisionId','code']<>'{}'::jsonb
   OR jsonb_typeof(vprod->'referenceCatalogId') IS DISTINCT FROM 'string' OR vprod->>'referenceCatalogId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR (vprod->>'referenceCatalogId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
   OR jsonb_typeof(vprod->'referenceRevisionId') IS DISTINCT FROM 'string' OR vprod->>'referenceRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR (vprod->>'referenceRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
   OR jsonb_typeof(vprod->'code') IS DISTINCT FROM 'string' OR length(btrim(vprod->>'code')) NOT BETWEEN 1 AND 64 OR vprod->>'code'<>btrim(vprod->>'code')
  THEN RAISE EXCEPTION '%', err_code; END IF;
  IF vslice IS NOT NULL THEN
   IF jsonb_typeof(vslice) IS DISTINCT FROM 'object' OR vslice-ARRAY['expiryAt','underlyingCode']<>'{}'::jsonb
    OR jsonb_typeof(vslice->'expiryAt') IS DISTINCT FROM 'string'
    OR vslice->>'expiryAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?(Z|[+-](0[0-9]|1[0-4]):[0-5][0-9])$'
    OR jsonb_typeof(vslice->'underlyingCode') IS DISTINCT FROM 'string'
    OR length(btrim(vslice->>'underlyingCode')) NOT BETWEEN 1 AND 64
    OR vslice->>'underlyingCode'<>btrim(vslice->>'underlyingCode')
   THEN RAISE EXCEPTION '%', err_code; END IF;
   vslice_ts=(vslice->>'expiryAt')::timestamptz;
  END IF;
 ELSIF jsonb_typeof(vkind)='string' AND vtarget->>'kind'='curve_vol' THEN
  is_curve=true;
  vmonth=NULLIF(vtarget->'bucketMonth','null'::jsonb);
  IF vtarget-ARRAY['kind','definitionRevisionId','curve','bucketMonth']<>'{}'::jsonb
   OR jsonb_typeof(vtarget->'definitionRevisionId') IS DISTINCT FROM 'string'
   OR vtarget->>'definitionRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
   OR (vtarget->>'definitionRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
   OR jsonb_typeof(vtarget->'curve') IS DISTINCT FROM 'string'
   OR length(btrim(vtarget->>'curve')) NOT BETWEEN 1 AND 64 OR vtarget->>'curve'<>btrim(vtarget->>'curve')
  THEN RAISE EXCEPTION '%', err_code; END IF;
  IF vmonth IS NOT NULL THEN
   IF jsonb_typeof(vmonth) IS DISTINCT FROM 'string' OR vtarget->>'bucketMonth' !~ '^[0-9]{4}-(0[1-9]|1[0-2])$'
   THEN RAISE EXCEPTION '%', err_code; END IF;
   bmonth=((vtarget->>'bucketMonth')||'-01')::date;
   IF bmonth<DATE '1901-01-01' OR bmonth>=DATE '2200-01-01' THEN RAISE EXCEPTION '%', err_code; END IF;
  END IF;
 ELSE
  RAISE EXCEPTION '%', err_code;
 END IF;
 vparam=NULLIF(vitem->'parameter','null'::jsonb);
 IF is_bump THEN
  IF vitem-ARRAY['target','basis','size','convention','parameter']<>'{}'::jsonb
   OR jsonb_typeof(vitem->'basis') IS DISTINCT FROM 'string'
   OR NOT(vitem->>'basis'='absolute' AND vitem->>'convention'='absolute_annualized_volatility_symmetric_v1'
       OR vitem->>'basis'='relative' AND vitem->>'convention'='relative_annualized_volatility_symmetric_v1'
       OR vitem->>'basis'='model_parameter' AND vitem->>'convention'='model_parameter_volatility_symmetric_v1')
   OR vitem->>'size' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  THEN RAISE EXCEPTION '%', err_code; END IF;
  amount=(vitem->>'size')::numeric;
  is_model_param=(vitem->>'basis'='model_parameter');
  IF is_model_param THEN
   IF is_curve OR vparam IS NULL OR jsonb_typeof(vparam) IS DISTINCT FROM 'string'
    OR vitem->>'parameter' !~ '^[a-z][a-z0-9_]{0,31}$'
    OR amount<=0 OR amount>=10
   THEN RAISE EXCEPTION '%', err_code; END IF;
   IF is_joint_deriv AND(amount*2>=10 OR amount*1e18<>trunc(amount*1e18) OR mod(amount*1e18,2)<>0)
   THEN RAISE EXCEPTION '%', err_code; END IF;
  ELSE
   IF vparam IS NOT NULL OR amount<=0 OR amount>=1 THEN RAISE EXCEPTION '%', err_code; END IF;
   IF is_joint_deriv AND(amount*2>=1 OR amount*1e18<>trunc(amount*1e18) OR mod(amount*1e18,2)<>0)
   THEN RAISE EXCEPTION '%', err_code; END IF;
  END IF;
 ELSE
  IF vitem-ARRAY['target','size','convention','parameter']<>'{}'::jsonb
   OR vitem->>'convention' NOT IN(
    'absolute_annualized_volatility_parent_additive_v1',
    'relative_annualized_volatility_parent_multiplicative_v1',
    'model_parameter_volatility_parent_additive_v1')
   OR vitem->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  THEN RAISE EXCEPTION '%', err_code; END IF;
  amount=(vitem->>'size')::numeric;
  is_model_param=(vitem->>'convention'='model_parameter_volatility_parent_additive_v1');
  IF is_model_param THEN
   IF is_curve OR vparam IS NULL OR jsonb_typeof(vparam) IS DISTINCT FROM 'string'
    OR vitem->>'parameter' !~ '^[a-z][a-z0-9_]{0,31}$'
   THEN RAISE EXCEPTION '%', err_code; END IF;
  ELSIF vparam IS NOT NULL THEN
   RAISE EXCEPTION '%', err_code;
  END IF;
  IF amount=0 OR abs(amount)>=1e24
   OR(vitem->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND amount<=-1)
  THEN RAISE EXCEPTION '%', err_code; END IF;
 END IF;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
 RAISE EXCEPTION '%', err_code;
END$$;

-- 8. Updated risk.axis_commands_pre_economic_lifecycle: admits curve_vol targets, joint derivative volatilityBump axes,
--    and joint named scenario surfaceVolatility shifts while preserving pre-0489 behavior verbatim.
CREATE OR REPLACE FUNCTION risk.axis_commands_pre_economic_lifecycle(request jsonb)
RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $function$
DECLARE joint jsonb=NULLIF(request->'joint','null'::jsonb);named jsonb;derivatives jsonb;sample jsonb;axis jsonb;pair jsonb;tolerance jsonb;field text;amount numeric;bumps jsonb;shifts jsonb;
 vol_bumps jsonb=coalesce(NULLIF(request->'volatilityBumps','null'::jsonb),'[]'::jsonb);
 vol_stress jsonb=coalesce(NULLIF(request->'volatilityStress','null'::jsonb),'[]'::jsonb);
 vol_dynamics jsonb=NULLIF(request->'volatilityDynamics','null'::jsonb);
 vitem jsonb; joint_vol_bumps jsonb; ax_bump jsonb; ax_vol_bump jsonb; sv jsonb;
BEGIN
 IF jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array' OR jsonb_typeof(vol_stress) IS DISTINCT FROM 'array' THEN
  RAISE EXCEPTION 'risk_axis_input';
 END IF;
 IF vol_dynamics IS NOT NULL THEN
  IF jsonb_typeof(vol_dynamics) IS DISTINCT FROM 'string'
   OR request->>'volatilityDynamics' NOT IN('sticky_strike_v1','sticky_moneyness_model_v1')
  THEN RAISE EXCEPTION 'vol_dynamics'; END IF;
  IF NULLIF(request->'monteCarlo','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL
  THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
 END IF;
 IF NULLIF(request->'monteCarlo','null'::jsonb) IS NOT NULL THEN
  IF jsonb_typeof(request->'monteCarlo') IS DISTINCT FROM 'object' OR NULLIF(request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL OR joint IS NOT NULL
   OR request->'bumps' IS DISTINCT FROM '[]'::jsonb OR request->'stress' IS DISTINCT FROM '[]'::jsonb
   OR vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb
   OR jsonb_typeof(request#>'{monteCarlo,factors}') IS DISTINCT FROM 'array'
   OR jsonb_array_length(request#>'{monteCarlo,factors}') NOT BETWEEN 1 AND 128
   OR EXISTS(SELECT 1 FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f WHERE jsonb_typeof(f) IS DISTINCT FROM 'object'
    OR f->>'coordinate' IS DISTINCT FROM 'market_quote' OR f#>>'{target,kind}' IS NULL OR f#>>'{target,kind}' NOT IN('contract','points'))
   OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(f)) FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f)
  THEN RAISE EXCEPTION 'risk_monte_carlo_input';END IF;
  SELECT jsonb_agg(jsonb_build_object('factor',f)) INTO shifts FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress','[]'::jsonb,'factors',shifts,'volatilityBumps','[]'::jsonb,'volatilityStress','[]'::jsonb);
 END IF;
 IF NULLIF(request->'historical','null'::jsonb) IS NOT NULL THEN
  IF jsonb_typeof(request->'historical') IS DISTINCT FROM 'object' OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL OR joint IS NOT NULL
   OR request->'bumps' IS DISTINCT FROM '[]'::jsonb OR request->'stress' IS DISTINCT FROM '[]'::jsonb
   OR vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb
   OR jsonb_typeof(request#>'{historical,factors}') IS DISTINCT FROM 'array'
   OR jsonb_array_length(request#>'{historical,factors}') NOT BETWEEN 1 AND 128
   OR EXISTS(SELECT 1 FROM jsonb_array_elements(request#>'{historical,factors}')f WHERE jsonb_typeof(f) IS DISTINCT FROM 'object'
    OR f->>'coordinate' IS DISTINCT FROM 'market_quote' OR f#>>'{target,kind}' IS NULL OR f#>>'{target,kind}' NOT IN('contract','points'))
   OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(f)) FROM jsonb_array_elements(request#>'{historical,factors}')f)
  THEN RAISE EXCEPTION 'risk_historical_input';END IF;
  SELECT jsonb_agg(jsonb_build_object('factor',f)) INTO shifts FROM jsonb_array_elements(request#>'{historical,factors}')f;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress','[]'::jsonb,'factors',shifts,'volatilityBumps','[]'::jsonb,'volatilityStress','[]'::jsonb);
 END IF;
 IF NULLIF(request->'parametric','null'::jsonb) IS NOT NULL AND(vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb) THEN
  RAISE EXCEPTION 'risk_axis_input';
 END IF;
 -- Validate volatilityStress entries (allowed on sensitivity and joint runs, combined stress layers <= 16).
 IF vol_stress<>'[]'::jsonb THEN
  IF jsonb_typeof(request->'stress') IS DISTINCT FROM 'array' OR jsonb_array_length(request->'stress')+jsonb_array_length(vol_stress)>16 THEN
   RAISE EXCEPTION 'risk_axis_input';
  END IF;
  FOR vitem IN SELECT value FROM jsonb_array_elements(vol_stress) LOOP
   PERFORM risk.validate_vol_shock_item(vitem,false,false,'risk_axis_input');
  END LOOP;
 END IF;
 IF joint IS NULL THEN
  -- Validate volatilityBumps on sensitivity runs.
  IF vol_bumps<>'[]'::jsonb THEN
   IF jsonb_array_length(vol_bumps)>4096 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   FOR vitem IN SELECT value FROM jsonb_array_elements(vol_bumps) LOOP
    PERFORM risk.validate_vol_shock_item(vitem,true,false,'risk_axis_input');
   END LOOP;
   IF (SELECT count(*)<>count(DISTINCT (
       coalesce(NULLIF(v#>>'{target,kind}',''),'listed_surface'),
       (v#>>'{target,definitionRevisionId}')::uuid,
       coalesce((v#>>'{target,product,referenceCatalogId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
       coalesce((v#>>'{target,product,referenceRevisionId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
       coalesce(v#>>'{target,product,code}',''),
       coalesce((NULLIF(v#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
       coalesce(NULLIF(v#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
       coalesce(v#>>'{target,curve}',''),
       coalesce(NULLIF(v#>>'{target,bucketMonth}',''),''),
       v->>'basis',
       coalesce(NULLIF(v->>'parameter',''),'')))
      FROM jsonb_array_elements(vol_bumps) v)
   THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
  END IF;
  RETURN jsonb_build_object('bumps',request->'bumps','stress',request->'stress','volatilityBumps',vol_bumps,'volatilityStress',vol_stress);
 END IF;
 IF vol_bumps<>'[]'::jsonb THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
 IF jsonb_typeof(joint) IS DISTINCT FROM 'object' OR joint-ARRAY['convention','scenarios','derivatives']<>'{}'::jsonb
  OR joint->>'convention' IS DISTINCT FROM 'portfolio_joint_risk_v1' OR request->'bumps' IS DISTINCT FROM '[]'::jsonb
  OR jsonb_typeof(request->'stress') IS DISTINCT FROM 'array' OR jsonb_array_length(request->'stress')>16
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 named=NULLIF(joint->'scenarios','null'::jsonb);derivatives=NULLIF(joint->'derivatives','null'::jsonb);
 IF(named IS NULL)=(derivatives IS NULL) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 IF named IS NOT NULL THEN
  IF jsonb_typeof(named) IS DISTINCT FROM 'object' OR named-ARRAY['id','version','convention','scenarios']<>'{}'::jsonb
   OR jsonb_typeof(named->'id') IS DISTINCT FROM 'string' OR length(btrim(named->>'id')) NOT BETWEEN 1 AND 128
   OR jsonb_typeof(named->'version') IS DISTINCT FROM 'string' OR length(btrim(named->>'version')) NOT BETWEEN 1 AND 128
   OR named->>'convention' IS DISTINCT FROM 'independent_joint_absolute_curve_scenarios_v1'
   OR jsonb_typeof(named->'scenarios') IS DISTINCT FROM 'array' OR jsonb_array_length(named->'scenarios') NOT BETWEEN 1 AND 32
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  FOR sample IN SELECT value FROM jsonb_array_elements(named->'scenarios') LOOP
   IF sample ? 'volatility' AND sample->'volatility'<>'null'::jsonb THEN
    IF jsonb_typeof(sample->'volatility') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_joint_input';END IF;
    IF jsonb_array_length(sample->'volatility')>16
     OR EXISTS(SELECT 1 FROM jsonb_array_elements(sample->'volatility') v WHERE jsonb_typeof(v)<>'object')
    THEN RAISE EXCEPTION 'risk_joint_input';END IF;
    IF EXISTS(SELECT 1 FROM jsonb_array_elements(sample->'volatility') v WHERE v-ARRAY['inputId','size','convention']<>'{}'::jsonb
      OR jsonb_typeof(v->'inputId') IS DISTINCT FROM 'string'
      OR v->>'inputId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
      OR (v->>'inputId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
      OR jsonb_typeof(v->'convention') IS DISTINCT FROM 'string'
      OR v->>'convention' NOT IN('absolute_annualized_volatility_parent_additive_v1','relative_annualized_volatility_parent_multiplicative_v1')
      OR jsonb_typeof(v->'size') IS DISTINCT FROM 'string'
      OR v->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$' OR (v->>'size')::numeric=0
      OR v->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND (v->>'size')::numeric<=-1)
     OR (SELECT count(*)<>count(DISTINCT (v->>'inputId')::uuid) FROM jsonb_array_elements(sample->'volatility') v)
    THEN RAISE EXCEPTION 'risk_joint_input';END IF;
   END IF;
   sv=NULLIF(sample->'surfaceVolatility','null'::jsonb);
   IF sv IS NOT NULL THEN
    IF jsonb_typeof(sv) IS DISTINCT FROM 'array' OR jsonb_array_length(sv)>16 THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
    FOR vitem IN SELECT value FROM jsonb_array_elements(sv) LOOP
     PERFORM risk.validate_vol_shock_item(vitem,false,false,'risk_joint_input');
    END LOOP;
    IF (SELECT count(*)<>count(DISTINCT (
        coalesce(NULLIF(v#>>'{target,kind}',''),'listed_surface'),
        (v#>>'{target,definitionRevisionId}')::uuid,
        coalesce((v#>>'{target,product,referenceCatalogId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
        coalesce((v#>>'{target,product,referenceRevisionId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
        coalesce(v#>>'{target,product,code}',''),
        coalesce((NULLIF(v#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
        coalesce(NULLIF(v#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
        coalesce(v#>>'{target,curve}',''),
        coalesce(NULLIF(v#>>'{target,bucketMonth}',''),''),
        v->>'convention',
        coalesce(NULLIF(v->>'parameter',''),'')))
       FROM jsonb_array_elements(sv) v)
    THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
   END IF;
   IF jsonb_typeof(sample) IS DISTINCT FROM 'object' OR sample-ARRAY['id','label','shifts','volatility','surfaceVolatility']<>'{}'::jsonb
    OR jsonb_typeof(sample->'id') IS DISTINCT FROM 'string' OR length(btrim(sample->>'id')) NOT BETWEEN 1 AND 128
    OR jsonb_typeof(sample->'label') IS DISTINCT FROM 'string' OR length(btrim(sample->>'label')) NOT BETWEEN 1 AND 160
    OR jsonb_typeof(sample->'shifts') IS DISTINCT FROM 'array'
    OR jsonb_array_length(sample->'shifts')
       +coalesce(jsonb_array_length(NULLIF(sample->'volatility','null'::jsonb)),0)
       +coalesce(jsonb_array_length(sv),0) NOT BETWEEN 1 AND 16
    OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(value->'factor')) FROM jsonb_array_elements(sample->'shifts'))
   THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  END LOOP;
  IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(named->'scenarios')) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  SELECT coalesce(jsonb_agg(shift),'[]'::jsonb) INTO shifts FROM jsonb_array_elements(named->'scenarios') s CROSS JOIN LATERAL jsonb_array_elements(s->'shifts') shift;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress',shifts||(request->'stress'),'volatilityBumps','[]'::jsonb,'volatilityStress',vol_stress);
 END IF;
 IF jsonb_typeof(derivatives) IS DISTINCT FROM 'object' OR derivatives-ARRAY['convention','axes','mixed']<>'{}'::jsonb
  OR derivatives->>'convention' IS DISTINCT FROM 'exact_central_half_nominal_double_v1'
  OR jsonb_typeof(derivatives->'axes') IS DISTINCT FROM 'array' OR jsonb_array_length(derivatives->'axes') NOT BETWEEN 1 AND 16
  OR jsonb_typeof(derivatives->'mixed') IS DISTINCT FROM 'array' OR jsonb_array_length(derivatives->'mixed')>16
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 FOR axis IN SELECT value FROM jsonb_array_elements(derivatives->'axes') LOOP
  IF jsonb_typeof(axis) IS DISTINCT FROM 'object'
   OR axis-ARRAY['id','bump','volatilityBump','deltaTolerance','gammaTolerance']<>'{}'::jsonb
   OR jsonb_typeof(axis->'id') IS DISTINCT FROM 'string' OR length(btrim(axis->>'id')) NOT BETWEEN 1 AND 128
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  ax_bump=NULLIF(axis->'bump','null'::jsonb);
  ax_vol_bump=NULLIF(axis->'volatilityBump','null'::jsonb);
  IF(ax_bump IS NULL)=(ax_vol_bump IS NULL) THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
  IF ax_bump IS NOT NULL THEN
   IF jsonb_typeof(ax_bump) IS DISTINCT FROM 'object' OR jsonb_typeof(ax_bump->'size') IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
   amount=(ax_bump->>'size')::numeric;
   IF amount IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric) OR amount<=0 OR amount*2>=1e24
    OR amount*1e18<>trunc(amount*1e18) OR mod(amount*1e18,2)<>0 THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
  ELSE
   PERFORM risk.validate_vol_shock_item(ax_vol_bump,true,true,'risk_joint_input');
  END IF;
 END LOOP;
 IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(derivatives->'axes')) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 SELECT coalesce(jsonb_agg(NULLIF(a->'volatilityBump','null'::jsonb)) FILTER(WHERE NULLIF(a->'volatilityBump','null'::jsonb) IS NOT NULL),'[]'::jsonb)
  INTO joint_vol_bumps FROM jsonb_array_elements(derivatives->'axes') a;
 IF jsonb_array_length(joint_vol_bumps)>1 AND (SELECT count(*)<>count(DISTINCT (
     coalesce(NULLIF(v#>>'{target,kind}',''),'listed_surface'),
     (v#>>'{target,definitionRevisionId}')::uuid,
     coalesce((v#>>'{target,product,referenceCatalogId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
     coalesce((v#>>'{target,product,referenceRevisionId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
     coalesce(v#>>'{target,product,code}',''),
     coalesce((NULLIF(v#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
     coalesce(NULLIF(v#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
     coalesce(v#>>'{target,curve}',''),
     coalesce(NULLIF(v#>>'{target,bucketMonth}',''),''),
     v->>'basis',
     coalesce(NULLIF(v->>'parameter',''),'')))
    FROM jsonb_array_elements(joint_vol_bumps) v)
 THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
 FOR pair IN SELECT value FROM jsonb_array_elements(derivatives->'mixed') LOOP
  IF jsonb_typeof(pair) IS DISTINCT FROM 'object' OR pair-ARRAY['id','firstAxis','secondAxis','tolerance']<>'{}'::jsonb
   OR jsonb_typeof(pair->'id') IS DISTINCT FROM 'string' OR length(btrim(pair->>'id')) NOT BETWEEN 1 AND 128
   OR pair->>'firstAxis' IS NOT DISTINCT FROM pair->>'secondAxis'
   OR(SELECT count(*) FROM jsonb_array_elements(derivatives->'axes') a WHERE a->>'id'=pair->>'firstAxis')<>1
   OR(SELECT count(*) FROM jsonb_array_elements(derivatives->'axes') a WHERE a->>'id'=pair->>'secondAxis')<>1
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 END LOOP;
 IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(derivatives->'mixed')) OR EXISTS(
  SELECT 1 FROM jsonb_array_elements(derivatives->'mixed') p GROUP BY least(p->>'firstAxis',p->>'secondAxis'),greatest(p->>'firstAxis',p->>'secondAxis') HAVING count(*)>1)
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 FOR tolerance IN
  SELECT a->'deltaTolerance' FROM jsonb_array_elements(derivatives->'axes') a
  UNION ALL SELECT a->'gammaTolerance' FROM jsonb_array_elements(derivatives->'axes') a
  UNION ALL SELECT p->'tolerance' FROM jsonb_array_elements(derivatives->'mixed') p
 LOOP
  IF jsonb_typeof(tolerance) IS DISTINCT FROM 'object' OR tolerance-ARRAY['absolute','relative']<>'{}'::jsonb THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  FOREACH field IN ARRAY ARRAY['absolute','relative'] LOOP
   IF jsonb_typeof(tolerance->field) IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'risk_joint_input';END IF;
   amount=(tolerance->>field)::numeric;
   IF amount IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric) OR amount<0 OR amount>=1e24 OR scale(amount)>18 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  END LOOP;
 END LOOP;
 SELECT coalesce(jsonb_agg(NULLIF(a->'bump','null'::jsonb)) FILTER(WHERE NULLIF(a->'bump','null'::jsonb) IS NOT NULL),'[]'::jsonb)
  INTO bumps FROM jsonb_array_elements(derivatives->'axes') a;
 RETURN jsonb_build_object('bumps',bumps,'stress',request->'stress','volatilityBumps',joint_vol_bumps,'volatilityStress',vol_stress);
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
 RAISE EXCEPTION 'risk_axis_input';
END$function$;

-- 9. Updated risk.retain_vol_surfaces() trigger: pins curve_vol_surface_bindings into risk.job_curve_vol_bindings,
--    pins listed surfaces sourced from EITHER vol_surface_bound_v1 OR listed_surface_atm_v1 curve bindings,
--    admits curve_vol term-structure & monthly-bucket shocks, and enforces slice/model-parameter/collinearity rules
--    across sensitivity bumps, stress layers, joint derivative volatilityBump axes, and joint surfaceVolatility shifts.
CREATE OR REPLACE FUNCTION risk.retain_vol_surfaces() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE policy text; entries jsonb; curve_entries jsonb; entry jsonb; ordinal integer; req_solver text;
 def_rev uuid; p ref_data.futures_option_products; bind_id uuid; bind_rev integer; def_id uuid; def_ver integer; surf_id uuid;
 active_bind market_data.vol_surface_bindings; sdef market_data.vol_surface_definition_versions; surf trading.vol_surface_revisions;
 active_cbind market_data.curve_vol_surface_bindings; c_row market_data.curves; q_row ref_data.quote_specifications;
 source_frame jsonb; cut security.operation_read_coordinates;
 vol_bumps jsonb; vol_stress jsonb; joint_vol_bumps jsonb; joint_sv jsonb;
 has_listed_shocks boolean; has_any_vol_shocks boolean; has_atm_curve_bindings boolean=false;
 shock_item jsonb; is_bump boolean; is_joint_deriv boolean; shock_err text;
 vol_dynamics_raw jsonb; vol_dynamics text;
 pin_jvs risk.job_vol_surfaces; pin_surf trading.vol_surface_revisions; pin_def market_data.vol_surface_definition_versions;
 vslice jsonb; slice_expiry timestamptz; slice_underlying text; slice_status text;
 vparam_raw jsonb; vparam text; is_model_param boolean; vamount numeric;
 ccode text; cmode text; cprod jsonb; ccoord text; cslice text; c_ref_cat uuid; c_ref_rev uuid; c_prod_code text;
 has_opt_cals boolean;
BEGIN
 IF NEW.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1' THEN RETURN NEW; END IF;
 vol_bumps=NULLIF(NEW.request->'volatilityBumps','null'::jsonb);
 vol_stress=NULLIF(NEW.request->'volatilityStress','null'::jsonb);
 vol_dynamics_raw=NULLIF(NEW.request->'volatilityDynamics','null'::jsonb);
 IF vol_bumps IS NOT NULL AND jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array'
  OR vol_stress IS NOT NULL AND jsonb_typeof(vol_stress) IS DISTINCT FROM 'array'
 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
 IF vol_dynamics_raw IS NOT NULL THEN
  IF jsonb_typeof(vol_dynamics_raw) IS DISTINCT FROM 'string'
   OR NEW.request->>'volatilityDynamics' NOT IN('sticky_strike_v1','sticky_moneyness_model_v1')
  THEN RAISE EXCEPTION 'vol_dynamics'; END IF;
  vol_dynamics=NEW.request->>'volatilityDynamics';
 END IF;
 SELECT coalesce(jsonb_agg(NULLIF(a->'volatilityBump','null'::jsonb)) FILTER(WHERE NULLIF(a->'volatilityBump','null'::jsonb) IS NOT NULL),'[]'::jsonb)
  INTO joint_vol_bumps
  FROM jsonb_array_elements(CASE WHEN jsonb_typeof(NEW.request#>'{joint,derivatives,axes}')='array' THEN NEW.request#>'{joint,derivatives,axes}' ELSE '[]'::jsonb END) a;
 SELECT coalesce(jsonb_agg(sv_item),'[]'::jsonb)
  INTO joint_sv
  FROM jsonb_array_elements(CASE WHEN jsonb_typeof(NEW.request#>'{joint,scenarios,scenarios}')='array' THEN NEW.request#>'{joint,scenarios,scenarios}' ELSE '[]'::jsonb END) sc
  CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(sc->'surfaceVolatility')='array' THEN sc->'surfaceVolatility' ELSE '[]'::jsonb END) sv_item;

 has_any_vol_shocks=coalesce(jsonb_array_length(vol_bumps),0)>0
  OR coalesce(jsonb_array_length(vol_stress),0)>0
  OR jsonb_array_length(joint_vol_bumps)>0
  OR jsonb_array_length(joint_sv)>0;
 has_listed_shocks=EXISTS(
  SELECT 1 FROM (
   SELECT value FROM jsonb_array_elements(coalesce(vol_bumps,'[]'::jsonb))
   UNION ALL SELECT value FROM jsonb_array_elements(coalesce(vol_stress,'[]'::jsonb))
   UNION ALL SELECT value FROM jsonb_array_elements(joint_vol_bumps)
   UNION ALL SELECT value FROM jsonb_array_elements(joint_sv)
  ) s WHERE NULLIF(s.value#>>'{target,kind}','') IS NULL);
 has_opt_cals=(jsonb_typeof(NEW.frame->'optionCalibrations')='array' AND jsonb_array_length(NEW.frame->'optionCalibrations')>0);
 policy=NEW.request#>>'{pricingPolicy,futuresOptions,scenarioPolicy}';

 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(NEW.catalog_id,NEW.context_id);

 -- Pin active curve volatility surface bindings if present on the job frame.
 curve_entries=NULLIF(NEW.frame->'curveVolSurfaceBindings','null'::jsonb);
 IF curve_entries IS NOT NULL THEN
  IF jsonb_typeof(curve_entries) IS DISTINCT FROM 'array' OR jsonb_array_length(curve_entries)>4096 THEN
   RAISE EXCEPTION 'risk_job_input';
  END IF;
  FOR entry,ordinal IN SELECT value,position::integer FROM jsonb_array_elements(curve_entries) WITH ORDINALITY e(value,position) LOOP
   IF trading.rec_keys(entry,ARRAY['definitionRevisionId','curveCode','bindingId','bindingRevision','sourceMode','product','coordinateRule','sliceMatchingRule']) IS NOT TRUE
    OR jsonb_typeof(entry->'definitionRevisionId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'curveCode') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'bindingId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'bindingRevision') IS DISTINCT FROM 'number'
    OR jsonb_typeof(entry->'sourceMode') IS DISTINCT FROM 'string'
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   def_rev=(entry->>'definitionRevisionId')::uuid;
   ccode=entry->>'curveCode';
   bind_id=(entry->>'bindingId')::uuid;
   bind_rev=(entry->>'bindingRevision')::integer;
   cmode=entry->>'sourceMode';
   cprod=NULLIF(entry->'product','null'::jsonb);
   ccoord=NULLIF(entry->>'coordinateRule','');
   cslice=NULLIF(entry->>'sliceMatchingRule','');
   source_frame=CASE WHEN def_rev=NEW.revision_id THEN NEW.frame ELSE NEW.frame->'supplementalMarkets'->def_rev::text END;
   IF source_frame IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   SELECT (k.b).* INTO active_cbind FROM market_data.known_curve_vol_surface_bindings(NEW.catalog_id,NEW.context_id,def_rev,ccode) k
    WHERE (k.b).effective_at IS NULL OR (k.b).effective_at<=NEW.valuation_at
    ORDER BY (k.b).revision DESC LIMIT 1;
   IF active_cbind.id IS NULL THEN RAISE EXCEPTION 'curve_vol_surface_binding_missing'; END IF;
   IF cmode='listed_surface_atm_v1' THEN
    IF cprod IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    p=market_data.vol_surface_binding_product(NEW.catalog_id,cprod);
    c_ref_cat=p.catalog_id; c_ref_rev=p.revision_id; c_prod_code=p.code;
   ELSE
    IF cprod IS NOT NULL OR ccoord IS NOT NULL OR cslice IS NOT NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    c_ref_cat=NULL; c_ref_rev=NULL; c_prod_code=NULL;
   END IF;
   IF active_cbind.id IS DISTINCT FROM bind_id OR active_cbind.revision IS DISTINCT FROM bind_rev
    OR active_cbind.source_mode IS DISTINCT FROM cmode
    OR active_cbind.reference_catalog_id IS DISTINCT FROM c_ref_cat
    OR active_cbind.reference_revision_id IS DISTINCT FROM c_ref_rev
    OR active_cbind.product_code IS DISTINCT FROM c_prod_code
    OR active_cbind.coordinate_rule IS DISTINCT FROM ccoord
    OR active_cbind.slice_matching_rule IS DISTINCT FROM cslice
   THEN RAISE EXCEPTION 'curve_vol_surface_binding_stale'; END IF;
   INSERT INTO risk.job_curve_vol_bindings VALUES(
    NEW.catalog_id,NEW.id,ordinal,def_rev,ccode,bind_id,bind_rev,cmode,c_ref_cat,c_ref_rev,c_prod_code,ccoord,cslice);
   IF cmode='listed_surface_atm_v1' THEN has_atm_curve_bindings=true; END IF;
  END LOOP;
 END IF;

 -- Validate policy gates for listed surfaces & volatilityDynamics.
 IF policy IS DISTINCT FROM 'vol_surface_bound_v1' AND NOT has_atm_curve_bindings THEN
  IF vol_dynamics IS NOT NULL THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
  IF has_listed_shocks THEN RAISE EXCEPTION 'vol_surface_shock_policy'; END IF;
  IF NEW.frame ? 'volSurfaceBindings' AND NEW.frame->'volSurfaceBindings'<>'null'::jsonb
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 ELSE
  IF vol_dynamics IS NOT NULL THEN
   IF policy IS DISTINCT FROM 'vol_surface_bound_v1' AND has_opt_cals THEN
    RAISE EXCEPTION 'vol_dynamics_policy';
   END IF;
   IF NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL
    OR NULLIF(NEW.request->'parametric','null'::jsonb) IS NOT NULL
    OR NULLIF(NEW.request->'historical','null'::jsonb) IS NOT NULL
    OR NULLIF(NEW.request->'monteCarlo','null'::jsonb) IS NOT NULL
   THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
  END IF;
  IF policy='vol_surface_bound_v1' AND (
    NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL
    OR NULLIF(NEW.request#>'{pricingPolicy,futuresOptions,physical}','null'::jsonb) IS NOT NULL
    OR NULLIF(NEW.request#>'{pricingPolicy,futuresOptions,cashFunding}','null'::jsonb) IS NOT NULL)
  THEN RAISE EXCEPTION 'option_policy'; END IF;
  entries=NEW.frame->'volSurfaceBindings';
  IF jsonb_typeof(entries) IS DISTINCT FROM 'array' OR jsonb_array_length(entries)>4096
   OR policy='vol_surface_bound_v1' AND has_opt_cals AND jsonb_array_length(entries)=0
   OR has_atm_curve_bindings AND jsonb_array_length(entries)=0
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  IF jsonb_array_length(entries)=0 AND has_listed_shocks THEN
   RAISE EXCEPTION 'risk_job_input';
  END IF;
  FOR entry,ordinal IN SELECT value,position::integer FROM jsonb_array_elements(entries) WITH ORDINALITY e(value,position) LOOP
   IF trading.rec_keys(entry,ARRAY['definitionRevisionId','product','bindingId','bindingRevision','definitionId','definitionVersion','surfaceRevisionId','model','solverPolicy']) IS NOT TRUE
    OR jsonb_typeof(entry->'definitionRevisionId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'bindingId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'bindingRevision') IS DISTINCT FROM 'number'
    OR jsonb_typeof(entry->'definitionId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'definitionVersion') IS DISTINCT FROM 'number'
    OR jsonb_typeof(entry->'surfaceRevisionId') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'model') IS DISTINCT FROM 'string'
    OR jsonb_typeof(entry->'solverPolicy') IS DISTINCT FROM 'string'
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   def_rev=(entry->>'definitionRevisionId')::uuid;
   bind_id=(entry->>'bindingId')::uuid;
   bind_rev=(entry->>'bindingRevision')::integer;
   def_id=(entry->>'definitionId')::uuid;
   def_ver=(entry->>'definitionVersion')::integer;
   surf_id=(entry->>'surfaceRevisionId')::uuid;
   p=market_data.vol_surface_binding_product(NEW.catalog_id,entry->'product');
   source_frame=CASE WHEN def_rev=NEW.revision_id THEN NEW.frame ELSE NEW.frame->'supplementalMarkets'->def_rev::text END;
   IF source_frame IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   SELECT (k.b).* INTO active_bind FROM market_data.known_vol_surface_bindings(NEW.catalog_id,NEW.context_id,p) k
    WHERE (k.b).effective_at IS NULL OR (k.b).effective_at<=NEW.valuation_at
    ORDER BY (k.b).revision DESC LIMIT 1;
   IF active_bind.id IS NULL THEN RAISE EXCEPTION 'vol_surface_binding_missing'; END IF;
   IF active_bind.id IS DISTINCT FROM bind_id OR active_bind.revision IS DISTINCT FROM bind_rev
    OR active_bind.definition_id IS DISTINCT FROM def_id OR active_bind.definition_version IS DISTINCT FROM def_ver
   THEN RAISE EXCEPTION 'vol_surface_binding_stale'; END IF;
   SELECT * INTO sdef FROM market_data.vol_surface_definition_versions v
    WHERE(v.catalog_id,v.definition_id,v.version)=(NEW.catalog_id,def_id,def_ver) AND v.state='published';
   IF NOT FOUND OR(sdef.reference_catalog_id,sdef.reference_revision_id,sdef.product_code) IS DISTINCT FROM(p.catalog_id,p.revision_id,p.code)
    OR sdef.model_id IS DISTINCT FROM(entry->>'model') OR sdef.solver_policy IS DISTINCT FROM(entry->>'solverPolicy')
    OR security.vol_surface_definition_visible(NEW.catalog_id,def_id,def_ver) IS NOT TRUE
    OR NOT EXISTS(SELECT 1 FROM trading.knowledge_receipts kv WHERE(kv.catalog_id,kv.publication_order)=(NEW.catalog_id,sdef.publication_order)
      AND sdef.publication_order<=cut.trading_prefix AND kv.known_from<=cut.known_at)
   THEN RAISE EXCEPTION 'vol_surface_definition_source' USING ERRCODE='42501'; END IF;
   req_solver=CASE WHEN p.exercise_style='european' THEN NEW.request#>>'{pricingPolicy,futuresOptions,european,numericalPolicy}'
    ELSE NEW.request#>>'{pricingPolicy,futuresOptions,numericalPolicy}' END;
   IF (policy='vol_surface_bound_v1' OR req_solver IS NOT NULL) AND req_solver IS DISTINCT FROM sdef.solver_policy THEN
    RAISE EXCEPTION 'vol_surface_solver_policy';
   END IF;
   IF vol_dynamics='sticky_moneyness_model_v1' AND sdef.transport_wing_rule IS NULL THEN
    RAISE EXCEPTION 'vol_dynamics_wing_rule_missing';
   END IF;
   SELECT * INTO surf FROM trading.vol_surface_revisions r
    WHERE(r.catalog_id,r.id)=(NEW.catalog_id,surf_id)
     AND(r.definition_revision_id,r.reference_catalog_id,r.reference_revision_id,r.product_code,r.effective_on,r.model_id,r.solver_policy,r.valuation_at)
      =(def_rev,p.catalog_id,p.revision_id,p.code,cut.effective_on,sdef.model_id,sdef.solver_policy,NEW.valuation_at)
     AND r.close_id IS NOT DISTINCT FROM (source_frame->>'originCloseId')::uuid
     AND(r.surface_definition_id,r.surface_definition_version)=(def_id,def_ver)
     AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_on::timestamp AT TIME ZONE 'UTC');
   IF NOT FOUND THEN RAISE EXCEPTION 'vol_surface_missing'; END IF;
   IF vol_dynamics='sticky_moneyness_model_v1' AND policy='vol_surface_bound_v1' THEN
    IF jsonb_typeof(NEW.frame->'optionCalibrations') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    IF EXISTS(
      SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
      WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved' AND (cal#>>'{surface,surfaceRevisionId}')::uuid=surf.id
       AND NOT EXISTS(
        SELECT 1 FROM jsonb_array_elements(surf.content->'series') ss
        JOIN jsonb_array_elements(surf.content->'expiries') se
         ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
          AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
        WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
    THEN RAISE EXCEPTION 'vol_dynamics_unfitted'; END IF;
   END IF;
   IF EXISTS(SELECT 1 FROM trading.vol_surface_inputs i WHERE(i.catalog_id,i.revision_id)=(NEW.catalog_id,surf.id)
      AND NOT(source_frame->'observationIds' @> jsonb_build_array(i.observation_id::text)))
    OR EXISTS(
      WITH pinned AS MATERIALIZED (
       SELECT obs_p.catalog_id,obs_p.id,obs_p.definition_revision_id,obs_p.series_id,obs_p.source_code,obs_p.source_event_id,obs_p.role,obs_p.observed_at,pe.event_order
       FROM trading.vol_surface_inputs i
       JOIN market_data.observations obs_p ON obs_p.catalog_id=i.catalog_id AND obs_p.id=i.observation_id
       JOIN market_data.knowledge_events pe ON pe.catalog_id=obs_p.catalog_id AND pe.observation_id=obs_p.id
       WHERE i.catalog_id=NEW.catalog_id AND i.revision_id=surf.id
      ), candidates AS MATERIALIZED (
       SELECT obs_o.catalog_id,obs_o.id,obs_o.definition_revision_id,pin.event_order AS pinned_order
       FROM pinned pin
       JOIN market_data.observations obs_o ON obs_o.catalog_id=pin.catalog_id
        AND obs_o.series_id=pin.series_id AND obs_o.role=pin.role AND obs_o.observed_at=pin.observed_at
        AND obs_o.definition_revision_id=pin.definition_revision_id
        AND obs_o.source_code=pin.source_code AND obs_o.source_event_id=pin.source_event_id AND obs_o.id<>pin.id
      )
      SELECT 1 FROM candidates cand
      JOIN market_data.knowledge_events oe ON oe.catalog_id=cand.catalog_id AND oe.observation_id=cand.id
      WHERE oe.event_order>cand.pinned_order
       AND security.market_fact_visible(cand.catalog_id,cand.definition_revision_id,cand.id))
   THEN RAISE EXCEPTION 'vol_surface_stale'; END IF;
   INSERT INTO risk.job_vol_surfaces VALUES(
    NEW.catalog_id,NEW.id,ordinal,def_rev,p.catalog_id,p.revision_id,p.code,bind_id,def_id,def_ver,surf_id);
  END LOOP;
  IF has_atm_curve_bindings AND EXISTS(
    SELECT 1 FROM risk.job_curve_vol_bindings jcb
    WHERE(jcb.catalog_id,jcb.job_id)=(NEW.catalog_id,NEW.id) AND jcb.source_mode='listed_surface_atm_v1'
     AND NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
      WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
       =(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.reference_catalog_id,jcb.reference_revision_id,jcb.product_code)))
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  IF policy='vol_surface_bound_v1' AND jsonb_array_length(entries)>0 THEN
   IF jsonb_typeof(NEW.frame->'optionCalibrations') IS DISTINCT FROM 'array'
    OR EXISTS(
     SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
     WHERE cal->>'mode'='solved'
      AND (jsonb_typeof(cal) IS DISTINCT FROM 'object'
       OR NULLIF(cal#>>'{surface,surfaceRevisionId}','') IS NULL
       OR NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
        WHERE(jvs.catalog_id,jvs.job_id,jvs.surface_revision_id)=(NEW.catalog_id,NEW.id,(cal#>>'{surface,surfaceRevisionId}')::uuid))))
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  END IF;
 END IF;

 -- Validate every volatility shock across sensitivity bumps/stress and joint derivative/scenario requests.
 IF has_any_vol_shocks THEN
  FOR shock_item,is_bump,is_joint_deriv,shock_err IN
   SELECT value,true,false,'risk_axis_input' FROM jsonb_array_elements(coalesce(vol_bumps,'[]'::jsonb))
   UNION ALL
   SELECT value,false,false,'risk_axis_input' FROM jsonb_array_elements(coalesce(vol_stress,'[]'::jsonb))
   UNION ALL
   SELECT value,true,true,'risk_joint_input' FROM jsonb_array_elements(joint_vol_bumps)
   UNION ALL
   SELECT value,false,false,'risk_joint_input' FROM jsonb_array_elements(joint_sv)
  LOOP
   PERFORM risk.validate_vol_shock_item(shock_item,is_bump,is_joint_deriv,shock_err);
   IF shock_item#>>'{target,kind}'='curve_vol' THEN
    def_rev=(shock_item#>>'{target,definitionRevisionId}')::uuid;
    ccode=shock_item#>>'{target,curve}';
    source_frame=CASE WHEN def_rev=NEW.revision_id THEN NEW.frame ELSE NEW.frame->'supplementalMarkets'->def_rev::text END;
    IF source_frame IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    SELECT * INTO c_row FROM market_data.curves x WHERE(x.catalog_id,x.revision_id,x.code)=(NEW.catalog_id,def_rev,ccode);
    IF c_row.code IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    SELECT * INTO q_row FROM ref_data.quote_specifications x
     WHERE(x.catalog_id,x.revision_id,x.code)=(c_row.reference_catalog_id,c_row.reference_revision_id,c_row.quote_code);
    IF q_row.code IS NULL OR q_row.kind IS DISTINCT FROM 'outright' OR q_row.multiplier IS DISTINCT FROM 1 THEN
     RAISE EXCEPTION 'risk_job_input';
    END IF;
    IF EXISTS(SELECT 1 FROM risk.job_curve_vol_bindings jcb
      WHERE(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.curve_code)=(NEW.catalog_id,NEW.id,def_rev,ccode)
       AND jcb.source_mode='listed_surface_atm_v1')
     OR (SELECT (k.b).source_mode FROM market_data.known_curve_vol_surface_bindings(NEW.catalog_id,NEW.context_id,def_rev,ccode) k
         WHERE (k.b).effective_at IS NULL OR (k.b).effective_at<=NEW.valuation_at
         ORDER BY (k.b).revision DESC LIMIT 1)='listed_surface_atm_v1'
    THEN RAISE EXCEPTION 'curve_vol_surface_bound_target'; END IF;
   ELSE
    SELECT jvs.* INTO pin_jvs FROM risk.job_vol_surfaces jvs
     WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
      =(NEW.catalog_id,NEW.id,(shock_item#>>'{target,definitionRevisionId}')::uuid,
        (shock_item#>>'{target,product,referenceCatalogId}')::uuid,(shock_item#>>'{target,product,referenceRevisionId}')::uuid,
        shock_item#>>'{target,product,code}');
    IF NOT FOUND THEN
     IF policy IS DISTINCT FROM 'vol_surface_bound_v1' THEN RAISE EXCEPTION 'vol_surface_shock_policy';
     ELSE RAISE EXCEPTION 'risk_job_input'; END IF;
    END IF;
    IF policy IS DISTINCT FROM 'vol_surface_bound_v1' AND has_opt_cals AND EXISTS(
      SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
      JOIN ref_data.futures_option_series fos
       ON (fos.catalog_id,fos.revision_id,fos.code)=(pin_jvs.reference_catalog_id,pin_jvs.reference_revision_id,cal#>>'{series,code}')
      WHERE jsonb_typeof(cal)='object' AND fos.product_code=pin_jvs.product_code)
    THEN RAISE EXCEPTION 'vol_surface_shock_policy'; END IF;
    SELECT * INTO STRICT pin_surf FROM trading.vol_surface_revisions r
     WHERE(r.catalog_id,r.id)=(NEW.catalog_id,pin_jvs.surface_revision_id);
    SELECT * INTO STRICT pin_def FROM market_data.vol_surface_definition_versions v
     WHERE(v.catalog_id,v.definition_id,v.version)=(NEW.catalog_id,pin_jvs.definition_id,pin_jvs.definition_version);
    vslice=NULLIF(shock_item#>'{target,slice}','null'::jsonb);
    slice_expiry=NULL; slice_underlying=NULL; slice_status=NULL;
    IF vslice IS NOT NULL THEN
     slice_expiry=(vslice->>'expiryAt')::timestamptz;
     slice_underlying=vslice->>'underlyingCode';
     SELECT se->>'status' INTO slice_status
      FROM jsonb_array_elements(pin_surf.content->'expiries') se
      WHERE (se->>'expiryAt')::timestamptz=slice_expiry AND se->>'underlyingCode'=slice_underlying
      LIMIT 1;
     IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
     IF NOT (
       (has_opt_cals AND EXISTS(
         SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
         JOIN jsonb_array_elements(pin_surf.content->'series') ss
          ON ss#>>'{series,code}'=cal#>>'{series,code}'
         WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
          AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
          AND ss#>>'{series,outcome}'='solved'
          AND (ss#>>'{series,expiryAt}')::timestamptz=slice_expiry
          AND ss#>>'{series,underlyingCode}'=slice_underlying))
       OR (slice_status='fitted' AND EXISTS(
         SELECT 1 FROM risk.job_curve_vol_bindings jcb
         WHERE(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.reference_catalog_id,jcb.reference_revision_id,jcb.product_code)
          =(NEW.catalog_id,NEW.id,pin_jvs.definition_revision_id,pin_jvs.reference_catalog_id,pin_jvs.reference_revision_id,pin_jvs.product_code)
          AND jcb.source_mode='listed_surface_atm_v1')))
     THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    END IF;
    vparam_raw=NULLIF(shock_item->'parameter','null'::jsonb);
    is_model_param=(CASE WHEN is_bump THEN shock_item->>'basis'='model_parameter'
      ELSE shock_item->>'convention'='model_parameter_volatility_parent_additive_v1' END);
    vamount=(shock_item->>'size')::numeric;
    IF is_model_param THEN
     vparam=shock_item->>'parameter';
     IF pin_def.model_id='smile_quadratic_log_moneyness_v1' THEN
      IF vparam NOT IN('a','b','c') THEN RAISE EXCEPTION 'vol_model_param'; END IF;
      IF is_bump THEN
       IF is_joint_deriv THEN
        IF vamount<=0 OR(vparam='a' AND vamount*2>=1) OR(vparam IN('b','c') AND vamount*2>=10) THEN
         RAISE EXCEPTION 'risk_joint_input';
        END IF;
       ELSE
        IF vamount<=0 OR(vparam='a' AND vamount>=1) OR(vparam IN('b','c') AND vamount>=10) THEN
         RAISE EXCEPTION 'risk_axis_input';
        END IF;
       END IF;
      END IF;
     ELSE
      RAISE EXCEPTION 'vol_model_param';
     END IF;
     IF vslice IS NOT NULL THEN
      IF slice_status IS DISTINCT FROM 'fitted' THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
     ELSE
      IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(pin_surf.content->'expiries') se WHERE se->>'status'='fitted')
       OR (policy='vol_surface_bound_v1' AND has_opt_cals AND EXISTS(
        SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
        WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
         AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
         AND NOT EXISTS(
          SELECT 1 FROM jsonb_array_elements(pin_surf.content->'series') ss
          JOIN jsonb_array_elements(pin_surf.content->'expiries') se
           ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
            AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
          WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted')))
      THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
     END IF;
    END IF;
   END IF;
  END LOOP;
  -- Model-aware collinearity refusal across sensitivity volatilityBumps and joint derivative volatilityBump axes.
  FOR entry IN
   SELECT coalesce(vol_bumps,'[]'::jsonb)
   UNION ALL
   SELECT joint_vol_bumps
  LOOP
   IF jsonb_array_length(entry)>1 THEN
    IF EXISTS(
      SELECT 1
      FROM jsonb_array_elements(entry) b_abs
      JOIN jsonb_array_elements(entry) b_mod
       ON NULLIF(b_abs#>>'{target,kind}','') IS NULL
       AND NULLIF(b_mod#>>'{target,kind}','') IS NULL
       AND (b_abs#>>'{target,definitionRevisionId}')::uuid=(b_mod#>>'{target,definitionRevisionId}')::uuid
       AND (b_abs#>>'{target,product,referenceCatalogId}')::uuid=(b_mod#>>'{target,product,referenceCatalogId}')::uuid
       AND (b_abs#>>'{target,product,referenceRevisionId}')::uuid=(b_mod#>>'{target,product,referenceRevisionId}')::uuid
       AND b_abs#>>'{target,product,code}'=b_mod#>>'{target,product,code}'
       AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
           IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
       AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'underlyingCode')
           IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'underlyingCode')
      JOIN risk.job_vol_surfaces jvs
       ON (jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
        =(NEW.catalog_id,NEW.id,(b_abs#>>'{target,definitionRevisionId}')::uuid,
          (b_abs#>>'{target,product,referenceCatalogId}')::uuid,(b_abs#>>'{target,product,referenceRevisionId}')::uuid,
          b_abs#>>'{target,product,code}')
      JOIN market_data.vol_surface_definition_versions sdef2
       ON (sdef2.catalog_id,sdef2.definition_id,sdef2.version)=(NEW.catalog_id,jvs.definition_id,jvs.definition_version)
      WHERE b_abs->>'basis'='absolute'
       AND b_mod->>'basis'='model_parameter'
       AND sdef2.model_id='smile_quadratic_log_moneyness_v1'
       AND b_mod->>'parameter'='a')
    THEN RAISE EXCEPTION 'vol_surface_shock_collinear'; END IF;
   END IF;
  END LOOP;
 END IF;
 RETURN NEW;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR unique_violation OR not_null_violation OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
 RAISE EXCEPTION 'risk_job_input';
END$$;

-- 10. Updated risk.read_job_vol_surfaces(uuid,uuid): replays listed surfaces pinned for either vol_surface_bound_v1
--     or listed_surface_atm_v1 curve bindings, and re-enforces all shock, slice, model-parameter, and collinearity rules.
CREATE OR REPLACE FUNCTION risk.read_job_vol_surfaces(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE job risk.jobs; cut security.operation_read_coordinates; rec record; result jsonb='[]'; source_frame jsonb;
 p ref_data.futures_option_products; req_solver text; policy text;
 b market_data.vol_surface_bindings; v market_data.vol_surface_definition_versions; d market_data.vol_surface_definitions;
 r trading.vol_surface_revisions; kb timestamptz; kv timestamptz; kr timestamptz; revised boolean;
 vol_bumps jsonb; vol_stress jsonb; joint_vol_bumps jsonb; joint_sv jsonb;
 has_any_vol_shocks boolean; has_atm_curve_bindings boolean; has_opt_cals boolean;
 shock_item jsonb; is_bump boolean; is_joint_deriv boolean; shock_err text;
 pin_jvs risk.job_vol_surfaces; pin_surf trading.vol_surface_revisions; pin_def market_data.vol_surface_definition_versions;
 vslice jsonb; slice_expiry timestamptz; slice_underlying text; slice_status text;
 vparam text; is_model_param boolean; vamount numeric; entry jsonb;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 policy=job.request#>>'{pricingPolicy,futuresOptions,scenarioPolicy}';
 has_atm_curve_bindings=EXISTS(SELECT 1 FROM risk.job_curve_vol_bindings jcb
  WHERE(jcb.catalog_id,jcb.job_id)=(job.catalog_id,job.id) AND jcb.source_mode='listed_surface_atm_v1');
 IF job.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1'
  OR (policy IS DISTINCT FROM 'vol_surface_bound_v1' AND NOT has_atm_curve_bindings)
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 IF NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'RunScenario',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadMarketData',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadTrades',clock_timestamp())
 THEN RAISE EXCEPTION 'risk_job_authority_changed' USING ERRCODE='42501'; END IF;
 cut=security.coordinates_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
 has_opt_cals=(jsonb_typeof(job.frame->'optionCalibrations')='array' AND jsonb_array_length(job.frame->'optionCalibrations')>0);
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces s WHERE(s.catalog_id,s.job_id)=(job.catalog_id,job.id)) THEN
   IF has_atm_curve_bindings
    OR (policy='vol_surface_bound_v1' AND NULLIF(job.frame->'optionCalibrations','null'::jsonb) IS NOT NULL
     AND (jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array'
      OR jsonb_array_length(job.frame->'optionCalibrations')>0))
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  ELSE
   IF has_atm_curve_bindings AND EXISTS(
     SELECT 1 FROM risk.job_curve_vol_bindings jcb
     WHERE(jcb.catalog_id,jcb.job_id)=(job.catalog_id,job.id) AND jcb.source_mode='listed_surface_atm_v1'
      AND NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
       WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
        =(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.reference_catalog_id,jcb.reference_revision_id,jcb.product_code)))
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   IF policy='vol_surface_bound_v1' THEN
    IF jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array'
     OR EXISTS(
      SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
      WHERE cal->>'mode'='solved'
       AND (jsonb_typeof(cal) IS DISTINCT FROM 'object'
        OR NULLIF(cal#>>'{surface,surfaceRevisionId}','') IS NULL
        OR NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
         WHERE(jvs.catalog_id,jvs.job_id,jvs.surface_revision_id)=(job.catalog_id,job.id,(cal#>>'{surface,surfaceRevisionId}')::uuid))))
    THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   END IF;
  END IF;
 EXCEPTION WHEN invalid_text_representation THEN
  RAISE EXCEPTION 'risk_job_input';
 END;
 FOR rec IN SELECT * FROM risk.job_vol_surfaces s WHERE(s.catalog_id,s.job_id)=(job.catalog_id,job.id) ORDER BY s.ordinal LOOP
  SELECT * INTO p FROM ref_data.futures_option_products x
   WHERE(x.catalog_id,x.revision_id,x.code)=(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code);
  SELECT * INTO b FROM market_data.vol_surface_bindings x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.binding_id);
  SELECT * INTO v FROM market_data.vol_surface_definition_versions x
   WHERE(x.catalog_id,x.definition_id,x.version)=(job.catalog_id,rec.definition_id,rec.definition_version) AND x.state='published';
  SELECT * INTO d FROM market_data.vol_surface_definitions x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.definition_id);
  SELECT * INTO r FROM trading.vol_surface_revisions x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.surface_revision_id);
  source_frame=CASE WHEN rec.definition_revision_id=job.revision_id THEN job.frame ELSE job.frame->'supplementalMarkets'->rec.definition_revision_id::text END;
  IF p.code IS NULL OR b.id IS NULL OR v.definition_id IS NULL OR d.id IS NULL OR r.id IS NULL OR source_frame IS NULL
   OR(b.reference_catalog_id,b.reference_revision_id,b.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(v.reference_catalog_id,v.reference_revision_id,v.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(r.reference_catalog_id,r.reference_revision_id,r.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(b.definition_id,b.definition_version) IS DISTINCT FROM(rec.definition_id,rec.definition_version)
   OR(r.surface_definition_id,r.surface_definition_version) IS DISTINCT FROM(rec.definition_id,rec.definition_version)
   OR r.definition_revision_id IS DISTINCT FROM rec.definition_revision_id
   OR r.effective_on IS DISTINCT FROM cut.effective_on
   OR r.model_id IS DISTINCT FROM v.model_id OR r.solver_policy IS DISTINCT FROM v.solver_policy
   OR r.valuation_at IS DISTINCT FROM job.valuation_at OR r.close_id IS DISTINCT FROM (source_frame->>'originCloseId')::uuid
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  req_solver=CASE WHEN p.exercise_style='european' THEN job.request#>>'{pricingPolicy,futuresOptions,european,numericalPolicy}'
   ELSE job.request#>>'{pricingPolicy,futuresOptions,numericalPolicy}' END;
  IF (policy='vol_surface_bound_v1' OR req_solver IS NOT NULL) AND req_solver IS DISTINCT FROM v.solver_policy THEN
   RAISE EXCEPTION 'vol_surface_solver_policy';
  END IF;
  IF job.request->>'volatilityDynamics'='sticky_moneyness_model_v1' THEN
   IF v.transport_wing_rule IS NULL THEN RAISE EXCEPTION 'vol_dynamics_wing_rule_missing'; END IF;
   IF policy='vol_surface_bound_v1' THEN
    IF jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    IF EXISTS(
      SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
      WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved' AND (cal#>>'{surface,surfaceRevisionId}')::uuid=r.id
       AND NOT EXISTS(
        SELECT 1 FROM jsonb_array_elements(r.content->'series') ss
        JOIN jsonb_array_elements(r.content->'expiries') se
         ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
          AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
        WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
    THEN RAISE EXCEPTION 'vol_dynamics_unfitted'; END IF;
   END IF;
  END IF;
  SELECT k.known_from INTO kb FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,b.publication_order);
  SELECT k.known_from INTO kv FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,v.publication_order);
  SELECT k.known_from INTO kr FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,r.publication_order);
  IF kb IS NULL OR b.publication_order>cut.trading_prefix OR kb>cut.known_at
   OR kv IS NULL OR v.publication_order>cut.trading_prefix OR kv>cut.known_at
   OR kr IS NULL OR r.publication_order>cut.trading_prefix OR kr>cut.known_at
   OR b.effective_at IS NOT NULL AND b.effective_at>job.valuation_at
  THEN RAISE EXCEPTION 'vol_surface_binding_context'; END IF;
  IF EXISTS(SELECT 1 FROM market_data.vol_surface_bindings newer
    JOIN trading.knowledge_receipts kn ON(kn.catalog_id,kn.publication_order)=(newer.catalog_id,newer.publication_order)
    WHERE(newer.catalog_id,newer.reference_catalog_id,newer.reference_revision_id,newer.product_code)
     =(job.catalog_id,b.reference_catalog_id,b.reference_revision_id,b.product_code)
     AND newer.publication_order<=cut.trading_prefix AND kn.known_from<=cut.known_at
     AND(newer.effective_at IS NULL OR newer.effective_at<=job.valuation_at)
     AND newer.revision>b.revision)
  THEN RAISE EXCEPTION 'vol_surface_binding_stale'; END IF;
  SELECT EXISTS(
   WITH pinned AS MATERIALIZED (
    SELECT obs_p.catalog_id,obs_p.id,obs_p.definition_revision_id,obs_p.series_id,obs_p.source_code,obs_p.source_event_id,obs_p.role,obs_p.observed_at,pe.event_order
    FROM trading.vol_surface_inputs i
    JOIN market_data.observations obs_p ON obs_p.catalog_id=i.catalog_id AND obs_p.id=i.observation_id
    JOIN market_data.knowledge_events pe ON pe.catalog_id=obs_p.catalog_id AND pe.observation_id=obs_p.id
    WHERE i.catalog_id=job.catalog_id AND i.revision_id=r.id
   ), candidates AS MATERIALIZED (
    SELECT obs_o.catalog_id,obs_o.id,obs_o.definition_revision_id,obs_o.observed_at,pin.event_order AS pinned_order
    FROM pinned pin
    JOIN market_data.observations obs_o ON obs_o.catalog_id=pin.catalog_id
     AND obs_o.series_id=pin.series_id AND obs_o.role=pin.role AND obs_o.observed_at=pin.observed_at
     AND obs_o.definition_revision_id=pin.definition_revision_id
     AND obs_o.source_code=pin.source_code AND obs_o.source_event_id=pin.source_event_id AND obs_o.id<>pin.id
   )
   SELECT 1 FROM candidates cand
   JOIN market_data.knowledge_events oe ON oe.catalog_id=cand.catalog_id AND oe.observation_id=cand.id
   JOIN market_data.market_knowledge_receipts ok ON ok.catalog_id=oe.catalog_id AND ok.event_order=oe.event_order AND ok.publication_xid=oe.publication_xid
   JOIN market_data.revision_periods rp ON rp.catalog_id=cand.catalog_id AND rp.revision_id=cand.definition_revision_id
   WHERE oe.event_order>cand.pinned_order
    AND oe.event_order<=cut.market_prefix AND ok.known_from<=cut.known_at
    AND rp.effective_from<=cut.effective_on AND cut.effective_on<rp.effective_to
    AND cand.observed_at<((cut.effective_on+1)::timestamp AT TIME ZONE 'UTC')) INTO revised;
  result=result||jsonb_build_array(jsonb_build_object(
   'definitionRevisionId',r.definition_revision_id,
   'product',jsonb_build_object('referenceCatalogId',r.reference_catalog_id,'referenceRevisionId',r.reference_revision_id,'code',r.product_code),
   'bindingId',b.id,'bindingRevision',b.revision,
   'definitionId',v.definition_id,'definitionVersion',v.version,'definitionCode',d.code,'definitionName',v.name,
   'model',v.model_id,'solverPolicy',r.solver_policy,'transportWingRule',v.transport_wing_rule,
   'surfaceRevisionId',r.id,'valuationAt',r.valuation_at,'closeId',r.close_id,
   'inputsRevised',revised,
   'inputs',(SELECT jsonb_agg(i.observation_id ORDER BY i.observation_id) FROM trading.vol_surface_inputs i WHERE(i.catalog_id,i.revision_id)=(job.catalog_id,r.id)),
   'content',r.content));
 END LOOP;

 vol_bumps=NULLIF(job.request->'volatilityBumps','null'::jsonb);
 vol_stress=NULLIF(job.request->'volatilityStress','null'::jsonb);
 IF vol_bumps IS NOT NULL AND jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array'
  OR vol_stress IS NOT NULL AND jsonb_typeof(vol_stress) IS DISTINCT FROM 'array'
 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
 SELECT coalesce(jsonb_agg(NULLIF(a->'volatilityBump','null'::jsonb)) FILTER(WHERE NULLIF(a->'volatilityBump','null'::jsonb) IS NOT NULL),'[]'::jsonb)
  INTO joint_vol_bumps
  FROM jsonb_array_elements(CASE WHEN jsonb_typeof(job.request#>'{joint,derivatives,axes}')='array' THEN job.request#>'{joint,derivatives,axes}' ELSE '[]'::jsonb END) a;
 SELECT coalesce(jsonb_agg(sv_item),'[]'::jsonb)
  INTO joint_sv
  FROM jsonb_array_elements(CASE WHEN jsonb_typeof(job.request#>'{joint,scenarios,scenarios}')='array' THEN job.request#>'{joint,scenarios,scenarios}' ELSE '[]'::jsonb END) sc
  CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(sc->'surfaceVolatility')='array' THEN sc->'surfaceVolatility' ELSE '[]'::jsonb END) sv_item;

 has_any_vol_shocks=coalesce(jsonb_array_length(vol_bumps),0)>0
  OR coalesce(jsonb_array_length(vol_stress),0)>0
  OR jsonb_array_length(joint_vol_bumps)>0
  OR jsonb_array_length(joint_sv)>0;
 IF has_any_vol_shocks THEN
  BEGIN
   FOR shock_item,is_bump,is_joint_deriv,shock_err IN
    SELECT value,true,false,'risk_axis_input' FROM jsonb_array_elements(coalesce(vol_bumps,'[]'::jsonb))
    UNION ALL
    SELECT value,false,false,'risk_axis_input' FROM jsonb_array_elements(coalesce(vol_stress,'[]'::jsonb))
    UNION ALL
    SELECT value,true,true,'risk_joint_input' FROM jsonb_array_elements(joint_vol_bumps)
    UNION ALL
    SELECT value,false,false,'risk_joint_input' FROM jsonb_array_elements(joint_sv)
   LOOP
    PERFORM risk.validate_vol_shock_item(shock_item,is_bump,is_joint_deriv,shock_err);
    IF shock_item#>>'{target,kind}'='curve_vol' THEN
     IF EXISTS(SELECT 1 FROM risk.job_curve_vol_bindings jcb
       WHERE(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.curve_code)
        =(job.catalog_id,job.id,(shock_item#>>'{target,definitionRevisionId}')::uuid,shock_item#>>'{target,curve}')
        AND jcb.source_mode='listed_surface_atm_v1')
      OR (SELECT cb.source_mode FROM market_data.curve_vol_surface_bindings cb
          JOIN trading.knowledge_receipts kr ON(kr.catalog_id,kr.publication_order)=(cb.catalog_id,cb.publication_order)
          WHERE(cb.catalog_id,cb.definition_revision_id,cb.curve_code)
           =(job.catalog_id,(shock_item#>>'{target,definitionRevisionId}')::uuid,shock_item#>>'{target,curve}')
           AND cb.publication_order<=cut.trading_prefix AND kr.known_from<=cut.known_at
           AND(cb.effective_at IS NULL OR cb.effective_at<=job.valuation_at)
          ORDER BY cb.revision DESC LIMIT 1)='listed_surface_atm_v1'
     THEN RAISE EXCEPTION 'curve_vol_surface_bound_target'; END IF;
    ELSE
     SELECT jvs.* INTO pin_jvs FROM risk.job_vol_surfaces jvs
      WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
       =(job.catalog_id,job.id,(shock_item#>>'{target,definitionRevisionId}')::uuid,
         (shock_item#>>'{target,product,referenceCatalogId}')::uuid,(shock_item#>>'{target,product,referenceRevisionId}')::uuid,
         shock_item#>>'{target,product,code}');
     IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
     SELECT * INTO STRICT pin_surf FROM trading.vol_surface_revisions sr
      WHERE(sr.catalog_id,sr.id)=(job.catalog_id,pin_jvs.surface_revision_id);
     SELECT * INTO STRICT pin_def FROM market_data.vol_surface_definition_versions sd
      WHERE(sd.catalog_id,sd.definition_id,sd.version)=(job.catalog_id,pin_jvs.definition_id,pin_jvs.definition_version);
     vslice=NULLIF(shock_item#>'{target,slice}','null'::jsonb);
     slice_expiry=NULL; slice_underlying=NULL; slice_status=NULL;
     IF vslice IS NOT NULL THEN
      slice_expiry=(vslice->>'expiryAt')::timestamptz;
      slice_underlying=vslice->>'underlyingCode';
      SELECT se->>'status' INTO slice_status
       FROM jsonb_array_elements(pin_surf.content->'expiries') se
       WHERE (se->>'expiryAt')::timestamptz=slice_expiry AND se->>'underlyingCode'=slice_underlying
       LIMIT 1;
      IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
      IF NOT (
        (has_opt_cals AND EXISTS(
          SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
          JOIN jsonb_array_elements(pin_surf.content->'series') ss
           ON ss#>>'{series,code}'=cal#>>'{series,code}'
          WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
           AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
           AND ss#>>'{series,outcome}'='solved'
           AND (ss#>>'{series,expiryAt}')::timestamptz=slice_expiry
           AND ss#>>'{series,underlyingCode}'=slice_underlying))
        OR (slice_status='fitted' AND EXISTS(
          SELECT 1 FROM risk.job_curve_vol_bindings jcb
          WHERE(jcb.catalog_id,jcb.job_id,jcb.definition_revision_id,jcb.reference_catalog_id,jcb.reference_revision_id,jcb.product_code)
           =(job.catalog_id,job.id,pin_jvs.definition_revision_id,pin_jvs.reference_catalog_id,pin_jvs.reference_revision_id,pin_jvs.product_code)
           AND jcb.source_mode='listed_surface_atm_v1')))
      THEN RAISE EXCEPTION 'risk_job_input'; END IF;
     END IF;
     is_model_param=(CASE WHEN is_bump THEN shock_item->>'basis'='model_parameter'
       ELSE shock_item->>'convention'='model_parameter_volatility_parent_additive_v1' END);
     vamount=(shock_item->>'size')::numeric;
     IF is_model_param THEN
      vparam=shock_item->>'parameter';
      IF pin_def.model_id='smile_quadratic_log_moneyness_v1' THEN
       IF vparam NOT IN('a','b','c') THEN RAISE EXCEPTION 'vol_model_param'; END IF;
       IF is_bump THEN
        IF is_joint_deriv THEN
         IF vamount<=0 OR(vparam='a' AND vamount*2>=1) OR(vparam IN('b','c') AND vamount*2>=10) THEN
          RAISE EXCEPTION 'risk_joint_input';
         END IF;
        ELSE
         IF vamount<=0 OR(vparam='a' AND vamount>=1) OR(vparam IN('b','c') AND vamount>=10) THEN
          RAISE EXCEPTION 'risk_axis_input';
         END IF;
        END IF;
       END IF;
      ELSE
       RAISE EXCEPTION 'vol_model_param';
      END IF;
      IF vslice IS NOT NULL THEN
       IF slice_status IS DISTINCT FROM 'fitted' THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
      ELSE
       IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(pin_surf.content->'expiries') se WHERE se->>'status'='fitted')
        OR (policy='vol_surface_bound_v1' AND has_opt_cals AND EXISTS(
         SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
         WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
          AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
          AND NOT EXISTS(
           SELECT 1 FROM jsonb_array_elements(pin_surf.content->'series') ss
           JOIN jsonb_array_elements(pin_surf.content->'expiries') se
            ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
             AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
           WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted')))
       THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
      END IF;
     END IF;
    END IF;
   END LOOP;
   FOR entry,shock_err IN
    SELECT coalesce(vol_bumps,'[]'::jsonb),'risk_axis_input'
    UNION ALL
    SELECT joint_vol_bumps,'risk_joint_input'
   LOOP
    IF jsonb_array_length(entry)>1 THEN
     IF (SELECT count(*)<>count(DISTINCT (
          coalesce(NULLIF(vb#>>'{target,kind}',''),'listed_surface'),
          (vb#>>'{target,definitionRevisionId}')::uuid,
          coalesce((vb#>>'{target,product,referenceCatalogId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
          coalesce((vb#>>'{target,product,referenceRevisionId}')::uuid,'00000000-0000-0000-0000-000000000000'::uuid),
          coalesce(vb#>>'{target,product,code}',''),
          coalesce((NULLIF(vb#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
          coalesce(NULLIF(vb#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
          coalesce(vb#>>'{target,curve}',''),
          coalesce(NULLIF(vb#>>'{target,bucketMonth}',''),''),
          vb->>'basis',
          coalesce(NULLIF(vb->>'parameter',''),'')))
         FROM jsonb_array_elements(entry) vb)
     THEN RAISE EXCEPTION '%', shock_err; END IF;
     IF EXISTS(
       SELECT 1
       FROM jsonb_array_elements(entry) b_abs
       JOIN jsonb_array_elements(entry) b_mod
        ON NULLIF(b_abs#>>'{target,kind}','') IS NULL
        AND NULLIF(b_mod#>>'{target,kind}','') IS NULL
        AND (b_abs#>>'{target,definitionRevisionId}')::uuid=(b_mod#>>'{target,definitionRevisionId}')::uuid
        AND (b_abs#>>'{target,product,referenceCatalogId}')::uuid=(b_mod#>>'{target,product,referenceCatalogId}')::uuid
        AND (b_abs#>>'{target,product,referenceRevisionId}')::uuid=(b_mod#>>'{target,product,referenceRevisionId}')::uuid
        AND b_abs#>>'{target,product,code}'=b_mod#>>'{target,product,code}'
        AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
            IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
        AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'underlyingCode')
            IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'underlyingCode')
       JOIN risk.job_vol_surfaces jvs
        ON (jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
         =(job.catalog_id,job.id,(b_abs#>>'{target,definitionRevisionId}')::uuid,
           (b_abs#>>'{target,product,referenceCatalogId}')::uuid,(b_abs#>>'{target,product,referenceRevisionId}')::uuid,
           b_abs#>>'{target,product,code}')
       JOIN market_data.vol_surface_definition_versions sdef2
        ON (sdef2.catalog_id,sdef2.definition_id,sdef2.version)=(job.catalog_id,jvs.definition_id,jvs.definition_version)
       WHERE b_abs->>'basis'='absolute'
        AND b_mod->>'basis'='model_parameter'
        AND sdef2.model_id='smile_quadratic_log_moneyness_v1'
        AND b_mod->>'parameter'='a')
     THEN RAISE EXCEPTION 'vol_surface_shock_collinear'; END IF;
    END IF;
   END LOOP;
  EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
   RAISE EXCEPTION 'risk_job_input';
  END;
 END IF;
 RETURN result;
END$$;

-- 11. Ownership and minimal EXECUTE grants.
DO $$DECLARE f regprocedure; BEGIN
 FOREACH f IN ARRAY ARRAY[
  'market_data.guard_curve_vol_surface_bindings()'::regprocedure,
  'market_data.curve_vol_owner_json(uuid,uuid,text)'::regprocedure,
  'market_data.curve_vol_owner_identity(uuid,jsonb,text)'::regprocedure,
  'market_data.curve_vol_curve(uuid,jsonb,uuid,text,text)'::regprocedure,
  'market_data.curve_vol_shock_policy(market_data.curve_vol_shock_defaults)'::regprocedure,
  'market_data.curve_vol_shock_document(market_data.curve_vol_shock_defaults,timestamp with time zone)'::regprocedure,
  'market_data.curve_vol_shock_stated(market_data.curve_vol_shock_defaults,jsonb)'::regprocedure,
  'market_data.known_curve_vol_shock_defaults(uuid,uuid,uuid,text)'::regprocedure,
  'market_data.append_curve_vol_shock_default(market_data.curve_vol_shock_defaults,integer,uuid,uuid,text)'::regprocedure,
  'market_data.guard_curve_vol_shock_default_commit()'::regprocedure,
  'security.curve_vol_shock_default_authority(uuid,boolean)'::regprocedure,
  'security.require_curve_vol_shock_default_commit(uuid,uuid,timestamp with time zone,jsonb,boolean,timestamp with time zone)'::regprocedure,
  'security.read_curve_vol_shock_defaults(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
  'security.curve_vol_shock_default_history(uuid,uuid,timestamp with time zone,jsonb,integer,integer)'::regprocedure,
  'security.record_curve_vol_shock_default(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
  'security.curve_vol_shock_default_status(uuid,uuid)'::regprocedure,
  'market_data.curve_vol_surface_binding_document(market_data.curve_vol_surface_bindings,timestamp with time zone)'::regprocedure,
  'market_data.known_curve_vol_surface_bindings(uuid,uuid,uuid,text)'::regprocedure,
  'market_data.guard_curve_vol_surface_binding_commit()'::regprocedure,
  'security.curve_vol_surface_binding_authority(uuid,boolean)'::regprocedure,
  'security.require_curve_vol_surface_binding_commit(uuid,uuid,timestamp with time zone,jsonb,boolean,timestamp with time zone)'::regprocedure,
  'security.read_curve_vol_surface_bindings(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
  'security.curve_vol_surface_binding_history(uuid,uuid,timestamp with time zone,jsonb,integer,integer)'::regprocedure,
  'security.record_curve_vol_surface_binding(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
  'security.curve_vol_surface_binding_status(uuid,uuid)'::regprocedure,
  'risk.validate_vol_shock_item(jsonb,boolean,boolean,text)'::regprocedure,
  'risk.read_job_curve_vol_bindings(uuid,uuid)'::regprocedure,
  'risk.require_unbound_curve_volatility(uuid,uuid,text[])'::regprocedure
 ] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;

GRANT EXECUTE ON FUNCTION
 security.curve_vol_shock_default_authority(uuid,boolean),
 security.require_curve_vol_shock_default_commit(uuid,uuid,timestamp with time zone,jsonb,boolean,timestamp with time zone),
 security.read_curve_vol_shock_defaults(uuid,uuid,timestamp with time zone,jsonb),
 security.curve_vol_shock_default_history(uuid,uuid,timestamp with time zone,jsonb,integer,integer),
 security.record_curve_vol_shock_default(uuid,uuid,timestamp with time zone,jsonb),
 security.curve_vol_shock_default_status(uuid,uuid),
 security.curve_vol_surface_binding_authority(uuid,boolean),
 security.require_curve_vol_surface_binding_commit(uuid,uuid,timestamp with time zone,jsonb,boolean,timestamp with time zone),
 security.read_curve_vol_surface_bindings(uuid,uuid,timestamp with time zone,jsonb),
 security.curve_vol_surface_binding_history(uuid,uuid,timestamp with time zone,jsonb,integer,integer),
 security.record_curve_vol_surface_binding(uuid,uuid,timestamp with time zone,jsonb),
 security.curve_vol_surface_binding_status(uuid,uuid)
 TO openetrm_runtime;

GRANT EXECUTE ON FUNCTION
 risk.read_job_curve_vol_bindings(uuid,uuid),
 risk.require_unbound_curve_volatility(uuid,uuid,text[])
 TO openetrm_risk_worker;

COMMIT;
