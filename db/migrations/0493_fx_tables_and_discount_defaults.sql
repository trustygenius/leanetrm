-- User-supplied FX spot/forward tables, atomic FX fixing release entry and
-- currency discount default governance RPCs.
-- Zero xid8 columns added (reuses trading.publications / trading.knowledge_receipts).
-- Every write is idempotent with first-outcome command receipts (D238) and
-- commit-certified knowledge cutoffs (D375).
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

GRANT SELECT ON market_data.fx_curves TO openetrm_security_owner;
GRANT INSERT ON market_data.fx_fixing_releases TO openetrm_security_owner;

-- 1. User-supplied FX table identities, immutable revisions, typed rate rows and command receipts.
CREATE TABLE market_data.fx_table_identities(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 code ref_data.code NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,code),
 UNIQUE(catalog_id,id,code)
);

CREATE TABLE market_data.fx_tables(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 table_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 previous_id uuid,
 code ref_data.code NOT NULL,
 name text NOT NULL CHECK(length(btrim(name)) BETWEEN 1 AND 120),
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 spot_date date NOT NULL,
 interpolation_policy text NOT NULL CHECK(interpolation_policy IN(
  'fx_table_linear_days_v1','fx_table_exact_pillar_only_v1','fx_table_spot_only_v1')),
 extrapolation_policy text NOT NULL CHECK(extrapolation_policy IN(
  'none','flat_nearest_pillar_v1')),
 effective_at ref_data.instant NOT NULL,
 publication_order integer NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,table_id,revision),
 UNIQUE(catalog_id,id,reference_catalog_id,reference_revision_id),
 UNIQUE(catalog_id,publication_order),
 FOREIGN KEY(catalog_id,table_id,code) REFERENCES market_data.fx_table_identities(catalog_id,id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id) REFERENCES ref_data.revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,previous_id) REFERENCES market_data.fx_tables(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order),
 CHECK((revision=1)=(previous_id IS NULL))
);

CREATE TABLE market_data.fx_table_rates(
 catalog_id uuid NOT NULL,
 table_revision_id uuid NOT NULL,
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 base_currency_code ref_data.code NOT NULL,
 quote_currency_code ref_data.code NOT NULL,
 value_date date NOT NULL,
 rate ref_data.exact_number NOT NULL CHECK(rate>0),
 is_spot boolean NOT NULL,
 PRIMARY KEY(catalog_id,table_revision_id,base_currency_code,quote_currency_code,value_date),
 CHECK(base_currency_code<>quote_currency_code),
 FOREIGN KEY(catalog_id,table_revision_id,reference_catalog_id,reference_revision_id)
  REFERENCES market_data.fx_tables(catalog_id,id,reference_catalog_id,reference_revision_id),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,base_currency_code)
  REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,quote_currency_code)
  REFERENCES ref_data.currencies(catalog_id,revision_id,code)
);
CREATE UNIQUE INDEX fx_table_rates_one_spot_idx
 ON market_data.fx_table_rates(catalog_id,table_revision_id,base_currency_code,quote_currency_code)
 WHERE is_spot;

CREATE TABLE market_data.fx_table_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 command jsonb NOT NULL,
 table_revision_id uuid NOT NULL,
 outcome jsonb NOT NULL,
 authority_until timestamptz NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,table_revision_id) REFERENCES market_data.fx_tables(catalog_id,id)
);

CREATE TABLE market_data.fx_fixing_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 command jsonb NOT NULL,
 observation_id uuid NOT NULL,
 outcome jsonb NOT NULL,
 authority_until timestamptz NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,observation_id) REFERENCES market_data.observations(catalog_id,id)
);

CREATE TABLE trading.currency_discount_default_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 command jsonb NOT NULL,
 default_id uuid NOT NULL,
 outcome jsonb NOT NULL,
 authority_until timestamptz NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES trading.currency_discount_defaults(catalog_id,id)
);

-- Guard FX table rate integrity: immutable and never both (A,B) and (B,A) in one revision.
CREATE FUNCTION market_data.guard_fx_table_rates() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 IF TG_OP IN('UPDATE','DELETE') THEN RAISE EXCEPTION 'fx_table_immutable' USING ERRCODE='55000'; END IF;
 IF EXISTS(SELECT 1 FROM market_data.fx_table_rates r
   WHERE(r.catalog_id,r.table_revision_id)=(NEW.catalog_id,NEW.table_revision_id)
    AND(r.base_currency_code,r.quote_currency_code)=(NEW.quote_currency_code,NEW.base_currency_code))
 THEN RAISE EXCEPTION 'fx_table_duplicate_pair' USING ERRCODE='23514'; END IF;
 RETURN NEW;
END$$;
REVOKE ALL ON FUNCTION market_data.guard_fx_table_rates() FROM PUBLIC;

CREATE TRIGGER immutable_fx_table_identities BEFORE UPDATE OR DELETE
 ON market_data.fx_table_identities FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_fx_tables BEFORE UPDATE OR DELETE
 ON market_data.fx_tables FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER guard_fx_table_rates BEFORE INSERT OR UPDATE OR DELETE
 ON market_data.fx_table_rates FOR EACH ROW EXECUTE FUNCTION market_data.guard_fx_table_rates();
CREATE TRIGGER immutable_fx_table_commands BEFORE UPDATE OR DELETE
 ON market_data.fx_table_commands FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_fx_fixing_commands BEFORE UPDATE OR DELETE
 ON market_data.fx_fixing_commands FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_currency_discount_default_commands BEFORE UPDATE OR DELETE
 ON trading.currency_discount_default_commands FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

DO $$DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY[
  'fx_table_identities','fx_tables','fx_table_rates','fx_table_commands','fx_fixing_commands'
 ] LOOP
  EXECUTE format('ALTER TABLE market_data.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('REVOKE ALL ON TABLE market_data.%I FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
  EXECUTE format('GRANT SELECT,INSERT ON TABLE market_data.%I TO openetrm_security_owner',t);
  EXECUTE format('CREATE POLICY internal_content ON market_data.%I FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
 END LOOP;
 ALTER TABLE trading.currency_discount_default_commands OWNER TO openetrm_security_owner;
 ALTER TABLE trading.currency_discount_default_commands ENABLE ROW LEVEL SECURITY;
 ALTER TABLE trading.currency_discount_default_commands FORCE ROW LEVEL SECURITY;
 REVOKE ALL ON TABLE trading.currency_discount_default_commands FROM PUBLIC,openetrm_runtime,openetrm_risk_worker;
 GRANT SELECT,INSERT ON TABLE trading.currency_discount_default_commands TO openetrm_security_owner;
 CREATE POLICY internal_content ON trading.currency_discount_default_commands FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true);
END$$;

-- 2. Shared FX authority & commit-deadline verification helper (internal to openetrm_security_owner).
CREATE FUNCTION security.fx_authority(catalog uuid,permissions text[],writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz; deadline timestamptz; permission text;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
 THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 FOREACH permission IN ARRAY permissions LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate
   OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;
ALTER FUNCTION security.fx_authority(uuid,text[],boolean) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.fx_authority(uuid,text[],boolean) FROM PUBLIC;

CREATE FUNCTION market_data.guard_fx_table_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.fx_authority(NEW.catalog_id,ARRAY['ReadMarketData','WriteMarketDefinitions'],true);
 IF NEW.authority_until IS NULL OR clock_timestamp()>=NEW.authority_until
 THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN NULL;
END$$;
ALTER FUNCTION market_data.guard_fx_table_commit() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.guard_fx_table_commit() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER fx_table_commit AFTER INSERT ON market_data.fx_table_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION market_data.guard_fx_table_commit();

CREATE FUNCTION market_data.guard_fx_fixing_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.fx_authority(NEW.catalog_id,ARRAY['ReadMarketData','ImportObservations'],true);
 IF NEW.authority_until IS NULL OR clock_timestamp()>=NEW.authority_until
 THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN NULL;
END$$;
ALTER FUNCTION market_data.guard_fx_fixing_commit() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.guard_fx_fixing_commit() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER fx_fixing_commit AFTER INSERT ON market_data.fx_fixing_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION market_data.guard_fx_fixing_commit();

CREATE FUNCTION trading.guard_currency_discount_default_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.fx_authority(NEW.catalog_id,ARRAY['ReadMarketData','SealMarketDefinitions'],true);
 IF NEW.authority_until IS NULL OR clock_timestamp()>=NEW.authority_until
 THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN NULL;
END$$;
ALTER FUNCTION trading.guard_currency_discount_default_commit() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.guard_currency_discount_default_commit() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER currency_discount_default_commit AFTER INSERT ON trading.currency_discount_default_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION trading.guard_currency_discount_default_commit();

-- 3. FX table read & save RPCs.
CREATE FUNCTION market_data.fx_table_entries_json(catalog uuid,rev_id uuid) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'baseCurrency',r.base_currency_code,
  'quoteCurrency',r.quote_currency_code,
  'valueDate',to_char(r.value_date,'YYYY-MM-DD'),
  'rate',trim_scale(r.rate)::text,
  'isSpot',r.is_spot
 ) ORDER BY r.base_currency_code,r.quote_currency_code,r.value_date),'[]'::jsonb)
 FROM market_data.fx_table_rates r
 WHERE(r.catalog_id,r.table_revision_id)=(catalog,rev_id);
$$;
ALTER FUNCTION market_data.fx_table_entries_json(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.fx_table_entries_json(uuid,uuid) FROM PUBLIC;

CREATE FUNCTION security.save_fx_table(catalog uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData','WriteMarketDefinitions'],true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 operation uuid; expected integer; code_val text; name_val text; reason_val text;
 ref_cat uuid; ref_rev uuid; spot_d date; interp text; extrap text; eff_at timestamptz;
 entries_raw jsonb; entries_norm jsonb; item jsonb;
 base_c text; quote_c text; val_d date; rate_num numeric; spot_flag boolean;
 canonical jsonb; prior market_data.fx_table_commands;
 ident market_data.fx_table_identities; head market_data.fx_tables;
 new_table_id uuid; prev_id uuid:=NULL; new_rev_id uuid; new_rev integer; pub_ord integer; outcome jsonb;
 seen_keys text[]:=ARRAY[]::text[]; seen_pairs text[]:=ARRAY[]::text[]; seen_spots text[]:=ARRAY[]::text[];
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','code','name','expectedRevision','referenceCatalogId','referenceRevisionId',
   'spotDate','interpolationPolicy','extrapolationPolicy','effectiveAt','reason','entries']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'code') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'name') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number'
  OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR jsonb_typeof(body->'referenceCatalogId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'referenceRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'spotDate') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'interpolationPolicy') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'extrapolationPolicy') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'effectiveAt') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'entries') IS DISTINCT FROM 'array'
  OR jsonb_array_length(body->'entries') NOT BETWEEN 1 AND 2048
  OR pg_column_size(body)>262144
  OR actor IS NULL
 THEN RAISE EXCEPTION 'fx_table_input'; END IF;

 operation=(body->>'requestId')::uuid;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'fx_table_input'; END IF;
 expected=(body->>'expectedRevision')::integer;
 code_val=btrim(body->>'code');
 name_val=btrim(body->>'name');
 reason_val=btrim(body->>'reason');
 ref_cat=(body->>'referenceCatalogId')::uuid;
 ref_rev=(body->>'referenceRevisionId')::uuid;
 spot_d=(body->>'spotDate')::date;
 interp=body->>'interpolationPolicy';
 extrap=body->>'extrapolationPolicy';
 eff_at=(body->>'effectiveAt')::timestamptz;
 IF code_val !~ '^[a-z][a-z0-9_]{0,63}$' OR length(name_val) NOT BETWEEN 1 AND 120 OR length(reason_val) NOT BETWEEN 1 AND 500
  OR interp NOT IN('fx_table_linear_days_v1','fx_table_exact_pillar_only_v1','fx_table_spot_only_v1')
  OR extrap NOT IN('none','flat_nearest_pillar_v1')
  OR NOT isfinite(eff_at) OR eff_at<TIMESTAMPTZ '1901-01-01Z' OR eff_at>=TIMESTAMPTZ '2200-01-01Z'
 THEN RAISE EXCEPTION 'fx_table_input'; END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_cat,ref_rev) IS NOT TRUE
  OR NOT EXISTS(SELECT 1 FROM ref_data.revisions rr WHERE(rr.catalog_id,rr.id)=(ref_cat,ref_rev) AND rr.state='sealed')
 THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;

 entries_raw='[]'::jsonb;
 FOR item IN SELECT value FROM jsonb_array_elements(body->'entries') LOOP
  IF trading.rec_keys(item,ARRAY['baseCurrency','quoteCurrency','valueDate','rate','isSpot']) IS NOT TRUE
   OR jsonb_typeof(item->'baseCurrency') IS DISTINCT FROM 'string'
   OR jsonb_typeof(item->'quoteCurrency') IS DISTINCT FROM 'string'
   OR jsonb_typeof(item->'valueDate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(item->'rate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(item->'isSpot') IS DISTINCT FROM 'boolean'
   OR item->>'rate' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  THEN RAISE EXCEPTION 'fx_table_input'; END IF;
  base_c=item->>'baseCurrency'; quote_c=item->>'quoteCurrency';
  val_d=(item->>'valueDate')::date; rate_num=(item->>'rate')::numeric; spot_flag=(item->>'isSpot')::boolean;
  IF base_c=quote_c OR rate_num<=0 THEN RAISE EXCEPTION 'fx_table_input'; END IF;
  IF interp='fx_table_spot_only_v1' AND NOT spot_flag THEN RAISE EXCEPTION 'fx_table_input'; END IF;
  IF NOT EXISTS(SELECT 1 FROM ref_data.currencies c WHERE(c.catalog_id,c.revision_id,c.code)=(ref_cat,ref_rev,base_c))
   OR NOT EXISTS(SELECT 1 FROM ref_data.currencies c WHERE(c.catalog_id,c.revision_id,c.code)=(ref_cat,ref_rev,quote_c))
  THEN RAISE EXCEPTION 'fx_table_currency'; END IF;
  IF (base_c||'|'||quote_c||'|'||to_char(val_d,'YYYY-MM-DD'))=ANY(seen_keys) THEN RAISE EXCEPTION 'fx_table_duplicate'; END IF;
  IF (quote_c||'|'||base_c)=ANY(seen_pairs) THEN RAISE EXCEPTION 'fx_table_duplicate_pair'; END IF;
  IF spot_flag THEN
   IF (base_c||'|'||quote_c)=ANY(seen_spots) THEN RAISE EXCEPTION 'fx_table_duplicate'; END IF;
   seen_spots=array_append(seen_spots,base_c||'|'||quote_c);
  END IF;
  seen_keys=array_append(seen_keys,base_c||'|'||quote_c||'|'||to_char(val_d,'YYYY-MM-DD'));
  IF NOT((base_c||'|'||quote_c)=ANY(seen_pairs)) THEN seen_pairs=array_append(seen_pairs,base_c||'|'||quote_c); END IF;
  entries_raw=entries_raw||jsonb_build_array(jsonb_build_object(
   'baseCurrency',base_c,'quoteCurrency',quote_c,'valueDate',to_char(val_d,'YYYY-MM-DD'),
   'rate',trim_scale(rate_num)::text,'isSpot',spot_flag));
 END LOOP;

 SELECT jsonb_agg(e ORDER BY e->>'baseCurrency',e->>'quoteCurrency',e->>'valueDate') INTO entries_norm
  FROM jsonb_array_elements(entries_raw) e;

 canonical=jsonb_build_object(
  'requestId',operation,'code',code_val,'name',name_val,'expectedRevision',expected,
  'referenceCatalogId',ref_cat,'referenceRevisionId',ref_rev,
  'spotDate',to_char(spot_d,'YYYY-MM-DD'),
  'interpolationPolicy',interp,'extrapolationPolicy',extrap,
  'effectiveAt',eff_at,'reason',reason_val,'entries',entries_norm);

 PERFORM pg_advisory_xact_lock(730849102);

 SELECT * INTO prior FROM market_data.fx_table_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  IF prior.command<>canonical THEN RAISE EXCEPTION 'fx_table_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;

 SELECT * INTO ident FROM market_data.fx_table_identities i WHERE(i.catalog_id,i.code)=(catalog,code_val);
 IF FOUND THEN
  SELECT * INTO head FROM market_data.fx_tables t WHERE(t.catalog_id,t.table_id)=(catalog,ident.id) ORDER BY t.revision DESC LIMIT 1;
  -- Duplicate-fact idempotency (D238): retrying the current head (with expected = head.revision or head.revision - 1)
  -- is a no-op returning head; reverting to an earlier revision's values with expected = head.revision writes head + 1.
  IF head.id IS NOT NULL
   AND expected IN(head.revision,head.revision-1)
   AND head.name=name_val AND(head.reference_catalog_id,head.reference_revision_id)=(ref_cat,ref_rev)
   AND head.spot_date=spot_d AND head.interpolation_policy=interp AND head.extrapolation_policy=extrap
   AND head.effective_at=eff_at
   AND market_data.fx_table_entries_json(catalog,head.id)=entries_norm
  THEN
   outcome=jsonb_build_object(
    'tableId',head.table_id,'id',head.id,'code',head.code,'name',head.name,
    'revision',head.revision,'referenceCatalogId',head.reference_catalog_id,'referenceRevisionId',head.reference_revision_id,
    'spotDate',to_char(head.spot_date,'YYYY-MM-DD'),'interpolationPolicy',head.interpolation_policy,
    'extrapolationPolicy',head.extrapolation_policy,'effectiveAt',head.effective_at,
    'reason',head.reason,'entries',entries_norm,'changed',false,'requestId',operation);
   INSERT INTO market_data.fx_table_commands VALUES(catalog,actor,operation,canonical,head.id,outcome,deadline);
   IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
   RETURN outcome;
  END IF;
  IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'fx_table_stale'; END IF;
  new_table_id=ident.id;
  prev_id=head.id;
  new_rev=head.revision+1;
 ELSE
  IF expected<>0 THEN RAISE EXCEPTION 'fx_table_stale'; END IF;
  new_table_id=gen_random_uuid();
  prev_id=NULL;
  new_rev=1;
  INSERT INTO market_data.fx_table_identities VALUES(catalog,new_table_id,code_val);
 END IF;

 new_rev_id=gen_random_uuid();
 SELECT coalesce(max(publication_order),0)+1 INTO pub_ord FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub_ord,pg_current_xact_id());
 INSERT INTO market_data.fx_tables(
  catalog_id,id,table_id,revision,previous_id,code,name,reference_catalog_id,reference_revision_id,
  spot_date,interpolation_policy,extrapolation_policy,effective_at,publication_order,actor_id,request_id,reason)
 VALUES(
  catalog,new_rev_id,new_table_id,new_rev,prev_id,code_val,name_val,ref_cat,ref_rev,
  spot_d,interp,extrap,eff_at,pub_ord,actor,operation,reason_val);

 FOR item IN SELECT value FROM jsonb_array_elements(entries_norm) LOOP
  INSERT INTO market_data.fx_table_rates(
   catalog_id,table_revision_id,reference_catalog_id,reference_revision_id,
   base_currency_code,quote_currency_code,value_date,rate,is_spot)
  VALUES(
   catalog,new_rev_id,ref_cat,ref_rev,
   item->>'baseCurrency',item->>'quoteCurrency',(item->>'valueDate')::date,
   (item->>'rate')::numeric,(item->>'isSpot')::boolean);
 END LOOP;

 outcome=jsonb_build_object(
  'tableId',new_table_id,'id',new_rev_id,'code',code_val,'name',name_val,
  'revision',new_rev,'referenceCatalogId',ref_cat,'referenceRevisionId',ref_rev,
  'spotDate',to_char(spot_d,'YYYY-MM-DD'),'interpolationPolicy',interp,
  'extrapolationPolicy',extrap,'effectiveAt',eff_at,
  'reason',reason_val,'entries',entries_norm,'changed',true,'requestId',operation);
 INSERT INTO market_data.fx_table_commands VALUES(catalog,actor,operation,canonical,new_rev_id,outcome,deadline);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'fx_table_input';
END$$;
ALTER FUNCTION security.save_fx_table(uuid,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.save_fx_table(uuid,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.save_fx_table(uuid,jsonb) TO openetrm_security_owner,openetrm_runtime;

CREATE FUNCTION security.read_fx_tables(catalog uuid,context uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData'],false);
 cut security.operation_read_coordinates;
 result jsonb;
BEGIN
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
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
  'reason',t.reason,
  'entries',market_data.fx_table_entries_json(catalog,t.id)
 ) ORDER BY t.code,t.revision DESC),'[]'::jsonb)
 INTO result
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
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
EXCEPTION WHEN no_data_found THEN
 RAISE EXCEPTION 'fx_table_context';
END$$;
ALTER FUNCTION security.read_fx_tables(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_fx_tables(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_fx_tables(uuid,uuid) TO openetrm_security_owner,openetrm_runtime;

-- 4. FX CIP curves read & atomic fixing entry RPCs.
CREATE FUNCTION security.read_fx_curves(catalog uuid,context uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData'],false);
 cut security.operation_read_coordinates;
 result jsonb;
BEGIN
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'definitionRevisionId',f.revision_id,
  'code',f.code,
  'referenceCatalogId',f.reference_catalog_id,
  'referenceRevisionId',f.reference_revision_id,
  'baseCurrency',f.base_currency_code,
  'quoteCurrency',f.quote_currency_code,
  'spotSeriesId',f.spot_series_id,
  'sourceCode',f.source_code,
  'baseRateCurveCode',f.base_rate_curve_code,
  'quoteRateCurveCode',f.quote_rate_curve_code,
  'publicationCalendarCode',f.publication_calendar_code,
  'countingCalendarCode',f.counting_calendar_code,
  'valueCalendarCode',f.value_calendar_code,
  'sourceClockCode',f.source_clock_code,
  'settlementClockCode',f.settlement_clock_code,
  'anchorTime',to_char(f.anchor_time,'HH24:MI:SS'),
  'releaseTime',to_char(f.release_time,'HH24:MI:SS'),
  'settlementTime',to_char(f.settlement_time,'HH24:MI:SS'),
  'spotLag',f.spot_lag,
  'basisPolicy',f.basis_policy,
  'bundlePolicy',f.bundle_policy,
  'fixingPolicy',f.fixing_policy,
  'carryPolicy',f.carry_policy,
  'settlementPolicy',f.settlement_policy,
  'datePolicy',f.date_policy,
  'fixings',coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'observationId',o.id,
    'firstObservationId',r.first_observation_id,
    'correctsObservationId',o.corrects_id,
    'anchorAt',r.anchor_at,
    'publishedAt',r.published_at,
    'knownAt',mk.known_from,
    'value',trim_scale(o.value)::text,
    'sourceEventId',o.source_event_id,
    'sourceRevisionId',o.source_revision_id
   ) ORDER BY r.anchor_at DESC,ke.event_order DESC)
   FROM market_data.fx_fixing_releases r
   JOIN market_data.observations o ON(o.catalog_id,o.id)=(r.catalog_id,r.observation_id)
   JOIN market_data.knowledge_events ke ON(ke.catalog_id,ke.observation_id)=(o.catalog_id,o.id)
   JOIN market_data.market_knowledge_receipts mk ON(mk.catalog_id,mk.event_order,mk.publication_xid)=(ke.catalog_id,ke.event_order,ke.publication_xid)
   WHERE(r.catalog_id,r.definition_revision_id,r.curve_code)=(f.catalog_id,f.revision_id,f.code)
    AND ke.event_order<=cut.market_prefix
    AND mk.known_from<=cut.known_at
    AND o.observed_at<((cut.effective_on+1)::timestamp AT TIME ZONE 'UTC')
  ),'[]'::jsonb)
 ) ORDER BY f.code,f.revision_id),'[]'::jsonb)
 INTO result
 FROM market_data.fx_curves f
 JOIN market_data.revisions rev ON(rev.catalog_id,rev.id)=(f.catalog_id,f.revision_id)
 JOIN ref_data.revisions rr ON(rr.catalog_id,rr.id)=(f.reference_catalog_id,f.reference_revision_id)
 WHERE f.catalog_id=catalog
  AND rev.state='sealed'
  AND rr.state='sealed'
  AND security.reference_access(f.reference_catalog_id,'ReadMarketData')
  AND EXISTS(
   SELECT 1 FROM market_data.knowledge_events ke
   JOIN market_data.market_knowledge_receipts mk ON(mk.catalog_id,mk.event_order,mk.publication_xid)=(ke.catalog_id,ke.event_order,ke.publication_xid)
   JOIN market_data.revision_periods p ON(p.catalog_id,p.revision_id)=(ke.catalog_id,ke.revision_id)
   WHERE ke.catalog_id=f.catalog_id AND ke.revision_id=f.revision_id AND ke.observation_id IS NULL
    AND ke.event_order<=cut.market_prefix AND mk.known_from<=cut.known_at
    AND p.effective_from<=cut.effective_on AND cut.effective_on<p.effective_to);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
EXCEPTION WHEN no_data_found THEN
 RAISE EXCEPTION 'fx_curve_context';
END$$;
ALTER FUNCTION security.read_fx_curves(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_fx_curves(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_fx_curves(uuid,uuid) TO openetrm_security_owner,openetrm_runtime;

CREATE FUNCTION security.record_fx_fixing(catalog uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData','ImportObservations'],true);
 actor uuid=security.custom_curve_actor(catalog,'ImportObservations');
 operation uuid; def_rev uuid; ccode text; anchor_at timestamptz; published_at timestamptz;
 val_num numeric; event_id text; rev_id text; corrects_id uuid;
 fx_def market_data.fx_curves; prior_cmd market_data.fx_fixing_commands;
 existing_obs market_data.observations; existing_rel market_data.fx_fixing_releases;
 prev_obs market_data.observations; prev_rel market_data.fx_fixing_releases;
 first_obs uuid; obs_id uuid; received_at timestamptz; canonical jsonb; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','definitionRevisionId','curveCode','anchorAt','publishedAt',
   'value','sourceEventId','sourceRevisionId','correctsObservationId']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'definitionRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'curveCode') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'anchorAt') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'publishedAt') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'value') IS DISTINCT FROM 'string'
  OR body->>'value' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  OR jsonb_typeof(body->'sourceEventId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'sourceRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'correctsObservationId') NOT IN('string','null')
  OR pg_column_size(body)>16384
  OR actor IS NULL
 THEN RAISE EXCEPTION 'fx_fixing_input'; END IF;

 operation=(body->>'requestId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 ccode=btrim(body->>'curveCode');
 anchor_at=(body->>'anchorAt')::timestamptz;
 published_at=(body->>'publishedAt')::timestamptz;
 val_num=(body->>'value')::numeric;
 event_id=btrim(body->>'sourceEventId');
 rev_id=btrim(body->>'sourceRevisionId');
 corrects_id=CASE WHEN body->>'correctsObservationId' IS NULL THEN NULL ELSE (body->>'correctsObservationId')::uuid END;

 IF operation='00000000-0000-0000-0000-000000000000'::uuid OR val_num<=0
  OR length(event_id) NOT BETWEEN 1 AND 200 OR length(rev_id) NOT BETWEEN 1 AND 64
  OR NOT isfinite(anchor_at) OR NOT isfinite(published_at)
  OR published_at<anchor_at OR published_at>clock_timestamp()
 THEN RAISE EXCEPTION 'fx_fixing_input'; END IF;

 SELECT * INTO fx_def FROM market_data.fx_curves f
  WHERE(f.catalog_id,f.revision_id,f.code)=(catalog,def_rev,ccode);
 IF NOT FOUND
  OR NOT EXISTS(SELECT 1 FROM market_data.revisions mr WHERE(mr.catalog_id,mr.id)=(catalog,def_rev) AND mr.state='sealed')
  OR NOT EXISTS(SELECT 1 FROM ref_data.revisions rr WHERE(rr.catalog_id,rr.id)=(fx_def.reference_catalog_id,fx_def.reference_revision_id) AND rr.state='sealed')
  OR security.custom_curve_source_visible(catalog,def_rev) IS NOT TRUE
  OR security.reference_access(fx_def.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(fx_def.reference_catalog_id,fx_def.reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'fx_fixing_source' USING ERRCODE='42501'; END IF;

 canonical=jsonb_build_object(
  'requestId',operation,'definitionRevisionId',def_rev,'curveCode',ccode,
  'anchorAt',anchor_at,'publishedAt',published_at,'value',trim_scale(val_num)::text,
  'sourceEventId',event_id,'sourceRevisionId',rev_id,'correctsObservationId',corrects_id);

 PERFORM pg_advisory_xact_lock(730849102);

 SELECT * INTO prior_cmd FROM market_data.fx_fixing_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  IF prior_cmd.command<>canonical THEN RAISE EXCEPTION 'fx_fixing_request_conflict'; END IF;
  RETURN prior_cmd.outcome;
 END IF;

 -- Duplicate-fact idempotency (D238): identical source event/revision + value returns existing fact.
 SELECT * INTO existing_obs FROM market_data.observations o
  WHERE(o.catalog_id,o.source_code,o.source_event_id,o.source_revision_id)=(catalog,fx_def.source_code,event_id,rev_id);
 IF FOUND THEN
  SELECT * INTO existing_rel FROM market_data.fx_fixing_releases r WHERE(r.catalog_id,r.observation_id)=(catalog,existing_obs.id);
  IF existing_rel.observation_id IS NULL
   OR existing_obs.definition_revision_id IS DISTINCT FROM def_rev
   OR existing_obs.series_id IS DISTINCT FROM fx_def.spot_series_id
   OR existing_obs.observed_at IS DISTINCT FROM anchor_at
   OR existing_obs.value IS DISTINCT FROM val_num
   OR existing_obs.corrects_id IS DISTINCT FROM corrects_id
   OR existing_rel.curve_code IS DISTINCT FROM ccode
   OR existing_rel.published_at IS DISTINCT FROM published_at
  THEN RAISE EXCEPTION 'fx_fixing_conflict'; END IF;
  outcome=jsonb_build_object(
   'observationId',existing_obs.id,'firstObservationId',existing_rel.first_observation_id,
   'correctsObservationId',existing_obs.corrects_id,'definitionRevisionId',def_rev,'curveCode',ccode,
   'anchorAt',existing_rel.anchor_at,'publishedAt',existing_rel.published_at,
   'value',trim_scale(existing_obs.value)::text,'sourceEventId',event_id,'sourceRevisionId',rev_id,
   'changed',false,'requestId',operation);
  INSERT INTO market_data.fx_fixing_commands VALUES(catalog,actor,operation,canonical,existing_obs.id,outcome,deadline);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  RETURN outcome;
 END IF;

 received_at=greatest(published_at,clock_timestamp());
 IF corrects_id IS NOT NULL THEN
  SELECT * INTO prev_obs FROM market_data.observations o WHERE(o.catalog_id,o.id)=(catalog,corrects_id);
  SELECT * INTO prev_rel FROM market_data.fx_fixing_releases r WHERE(r.catalog_id,r.observation_id)=(catalog,corrects_id);
  IF prev_obs.id IS NULL OR prev_rel.observation_id IS NULL
   OR prev_obs.source_event_id IS DISTINCT FROM event_id
   OR (prev_rel.definition_revision_id,prev_rel.curve_code,prev_rel.anchor_at,prev_rel.published_at)
     IS DISTINCT FROM (def_rev,ccode,anchor_at,published_at)
  THEN RAISE EXCEPTION 'fx_fixing_lineage'; END IF;
  first_obs=prev_rel.first_observation_id;
  IF received_at<prev_obs.received_at THEN received_at=prev_obs.received_at; END IF;
 END IF;

 obs_id=gen_random_uuid();
 IF first_obs IS NULL THEN first_obs=obs_id; END IF;

 INSERT INTO market_data.observations(
  catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,
  source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id)
 VALUES(
  catalog,obs_id,def_rev,fx_def.spot_series_id,fx_def.reference_catalog_id,fx_def.reference_revision_id,
  fx_def.source_code,event_id,rev_id,'index_fixing','final',anchor_at,received_at,val_num,corrects_id);

 INSERT INTO market_data.fx_fixing_releases(
  catalog_id,observation_id,definition_revision_id,curve_code,first_observation_id,anchor_at,published_at)
 VALUES(
  catalog,obs_id,def_rev,ccode,first_obs,anchor_at,published_at);

 outcome=jsonb_build_object(
  'observationId',obs_id,'firstObservationId',first_obs,'correctsObservationId',corrects_id,
  'definitionRevisionId',def_rev,'curveCode',ccode,'anchorAt',anchor_at,'publishedAt',published_at,
  'value',trim_scale(val_num)::text,'sourceEventId',event_id,'sourceRevisionId',rev_id,
  'changed',true,'requestId',operation);
 INSERT INTO market_data.fx_fixing_commands VALUES(catalog,actor,operation,canonical,obs_id,outcome,deadline);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'fx_fixing_input';
END$$;
ALTER FUNCTION security.record_fx_fixing(uuid,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.record_fx_fixing(uuid,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.record_fx_fixing(uuid,jsonb) TO openetrm_security_owner,openetrm_runtime;

-- 5. Currency discount defaults read & set RPCs.
CREATE FUNCTION security.read_currency_discount_defaults(catalog uuid,context uuid,as_of timestamptz) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData'],false);
 cut security.operation_read_coordinates;
 result jsonb;
BEGIN
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 IF as_of IS NULL OR NOT isfinite(as_of) OR as_of>cut.known_at THEN RAISE EXCEPTION 'currency_discount_context'; END IF;
 WITH visible AS(
  SELECT d.*,k.known_from,
   CASE WHEN d.effective_at<=as_of THEN
    row_number() OVER(
     PARTITION BY d.definition_revision_id,d.reference_catalog_id,d.reference_revision_id,d.currency_code,(d.effective_at<=as_of)
     ORDER BY d.effective_at DESC,d.publication_order DESC
    )
   ELSE NULL END AS active_rn
  FROM trading.currency_discount_defaults d
  JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(d.catalog_id,d.publication_order)
  JOIN market_data.revisions rev ON(rev.catalog_id,rev.id)=(d.catalog_id,d.definition_revision_id)
  JOIN ref_data.revisions rr ON(rr.catalog_id,rr.id)=(d.reference_catalog_id,d.reference_revision_id)
  WHERE d.catalog_id=catalog
   AND d.publication_order<=cut.trading_prefix
   AND k.known_from<=cut.known_at
   AND rev.state='sealed'
   AND rr.state='sealed'
   AND security.reference_access(d.reference_catalog_id,'ReadMarketData')
   AND EXISTS(
    SELECT 1 FROM market_data.knowledge_events ke
    JOIN market_data.market_knowledge_receipts mk ON(mk.catalog_id,mk.event_order,mk.publication_xid)=(ke.catalog_id,ke.event_order,ke.publication_xid)
    JOIN market_data.revision_periods p ON(p.catalog_id,p.revision_id)=(ke.catalog_id,ke.revision_id)
    WHERE ke.catalog_id=d.catalog_id AND ke.revision_id=d.definition_revision_id AND ke.observation_id IS NULL
     AND ke.event_order<=cut.market_prefix AND mk.known_from<=cut.known_at
     AND p.effective_from<=cut.effective_on AND cut.effective_on<p.effective_to)
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',v.id,
  'definitionRevisionId',v.definition_revision_id,
  'referenceCatalogId',v.reference_catalog_id,
  'referenceRevisionId',v.reference_revision_id,
  'currencyCode',v.currency_code,
  'curveCode',v.curve_code,
  'effectiveAt',v.effective_at,
  'knownAt',v.known_from,
  'publicationOrder',v.publication_order,
  'active',coalesce(v.active_rn=1,false),
  'status',CASE WHEN coalesce(v.active_rn=1,false) THEN 'active' WHEN v.effective_at>as_of THEN 'scheduled' ELSE 'superseded' END
 ) ORDER BY v.currency_code,v.definition_revision_id,v.effective_at DESC,v.publication_order DESC),'[]'::jsonb)
 INTO result FROM visible v;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN result;
EXCEPTION WHEN no_data_found THEN
 RAISE EXCEPTION 'currency_discount_context';
END$$;
ALTER FUNCTION security.read_currency_discount_defaults(uuid,uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_currency_discount_defaults(uuid,uuid,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_currency_discount_defaults(uuid,uuid,timestamptz) TO openetrm_security_owner,openetrm_runtime;

CREATE FUNCTION security.set_currency_discount_default(catalog uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData','SealMarketDefinitions'],true);
 actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 operation uuid; def_rev uuid; ccy text; curve_c text; eff_at timestamptz;
 rc market_data.rate_curves; prior_cmd trading.currency_discount_default_commands;
 matched trading.currency_discount_defaults;
 canonical jsonb; new_id uuid; pub_ord integer; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','definitionRevisionId','currencyCode','curveCode','effectiveAt']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'definitionRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'currencyCode') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'curveCode') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'effectiveAt') IS DISTINCT FROM 'string'
  OR pg_column_size(body)>8192
  OR actor IS NULL
 THEN RAISE EXCEPTION 'currency_discount_input'; END IF;

 operation=(body->>'requestId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 ccy=btrim(body->>'currencyCode');
 curve_c=btrim(body->>'curveCode');
 eff_at=(body->>'effectiveAt')::timestamptz;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid
  OR NOT isfinite(eff_at) OR eff_at<TIMESTAMPTZ '1901-01-01Z' OR eff_at>=TIMESTAMPTZ '2200-01-01Z'
 THEN RAISE EXCEPTION 'currency_discount_input'; END IF;

 SELECT * INTO rc FROM market_data.rate_curves r
  WHERE(r.catalog_id,r.revision_id,r.code)=(catalog,def_rev,curve_c);
 IF NOT FOUND OR rc.currency_code IS DISTINCT FROM ccy
  OR NOT EXISTS(SELECT 1 FROM market_data.revisions mr WHERE(mr.catalog_id,mr.id)=(catalog,def_rev) AND mr.state='sealed')
  OR NOT EXISTS(SELECT 1 FROM ref_data.revisions rr WHERE(rr.catalog_id,rr.id)=(rc.reference_catalog_id,rc.reference_revision_id) AND rr.state='sealed')
  OR security.custom_curve_source_visible(catalog,def_rev) IS NOT TRUE
  OR security.reference_access(rc.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(rc.reference_catalog_id,rc.reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'currency_discount_source' USING ERRCODE='42501'; END IF;

 canonical=jsonb_build_object(
  'requestId',operation,'definitionRevisionId',def_rev,'currencyCode',ccy,
  'curveCode',curve_c,'effectiveAt',eff_at);

 PERFORM pg_advisory_xact_lock(730849102);

 SELECT * INTO prior_cmd FROM trading.currency_discount_default_commands r
  WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  IF prior_cmd.command<>canonical THEN RAISE EXCEPTION 'currency_discount_request_conflict'; END IF;
  RETURN prior_cmd.outcome;
 END IF;

 -- Duplicate-fact idempotency (D238): if the latest recorded default at this key + effective_at already selects curve_c,
 -- return it as a no-op; reverting from a newer curve writes a new revision.
 SELECT * INTO matched FROM trading.currency_discount_defaults d
  WHERE(d.catalog_id,d.definition_revision_id,d.reference_catalog_id,d.reference_revision_id,d.currency_code,d.effective_at)
   =(catalog,def_rev,rc.reference_catalog_id,rc.reference_revision_id,ccy,eff_at)
  ORDER BY d.publication_order DESC LIMIT 1;
 IF FOUND AND matched.curve_code=curve_c THEN
  outcome=jsonb_build_object(
   'id',matched.id,'definitionRevisionId',matched.definition_revision_id,
   'referenceCatalogId',matched.reference_catalog_id,'referenceRevisionId',matched.reference_revision_id,
   'currencyCode',matched.currency_code,'curveCode',matched.curve_code,
   'effectiveAt',matched.effective_at,'publicationOrder',matched.publication_order,
   'changed',false,'requestId',operation);
  INSERT INTO trading.currency_discount_default_commands VALUES(catalog,actor,operation,canonical,matched.id,outcome,deadline);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  RETURN outcome;
 END IF;

 new_id=gen_random_uuid();
 SELECT coalesce(max(publication_order),0)+1 INTO pub_ord FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub_ord,pg_current_xact_id());
 INSERT INTO trading.currency_discount_defaults(
  catalog_id,id,definition_revision_id,reference_catalog_id,reference_revision_id,
  currency_code,curve_code,publication_order,effective_at)
 VALUES(
  catalog,new_id,def_rev,rc.reference_catalog_id,rc.reference_revision_id,
  ccy,curve_c,pub_ord,eff_at);

 outcome=jsonb_build_object(
  'id',new_id,'definitionRevisionId',def_rev,
  'referenceCatalogId',rc.reference_catalog_id,'referenceRevisionId',rc.reference_revision_id,
  'currencyCode',ccy,'curveCode',curve_c,
  'effectiveAt',eff_at,'publicationOrder',pub_ord,
  'changed',true,'requestId',operation);
 INSERT INTO trading.currency_discount_default_commands VALUES(catalog,actor,operation,canonical,new_id,outcome,deadline);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'currency_discount_input';
END$$;
ALTER FUNCTION security.set_currency_discount_default(uuid,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.set_currency_discount_default(uuid,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.set_currency_discount_default(uuid,jsonb) TO openetrm_security_owner,openetrm_runtime;

COMMIT;
