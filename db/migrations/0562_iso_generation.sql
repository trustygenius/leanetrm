-- module: power
-- PJM generation. The trade owns four distinct interval definitions. All values,
-- corrections and withdrawals stay in the existing series publication stream.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.iso_generation_sides(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL, role text NOT NULL CHECK(role IN('da_energy','rt_deviation')),
 economic_version text NOT NULL, economic_canonical text NOT NULL CHECK(length(economic_canonical)>1),
 economic_hash bytea NOT NULL CHECK(octet_length(economic_hash)=32),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id), UNIQUE(catalog_id,id,role),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.iso_generation_instruments(
 catalog_id uuid NOT NULL, instrument_id uuid NOT NULL, definition_revision_id uuid NOT NULL,
 reference_catalog_id uuid NOT NULL, reference_revision_id uuid NOT NULL,
 market_code ref_data.code NOT NULL CHECK(market_code='pjm'), node_id uuid NOT NULL,
 resource ref_data.code NOT NULL, unit_code ref_data.code NOT NULL,
 delivery_from date NOT NULL, delivery_to date NOT NULL,
 meter_range text NOT NULL CHECK(meter_range IN('net_output_nonnegative_v1','signed_net_output_v1')),
 mark_code ref_data.code, payment_calendar ref_data.code,
 terms jsonb NOT NULL CHECK(jsonb_typeof(terms)='object'),
 economic_version text NOT NULL, economic_canonical text NOT NULL CHECK(length(economic_canonical)>1),
 economic_hash bytea NOT NULL CHECK(octet_length(economic_hash)=32),
 PRIMARY KEY(catalog_id,instrument_id),
 CHECK(delivery_from>=DATE '2000-01-01' AND delivery_from<delivery_to AND delivery_to<=DATE '2100-12-31'),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.instruments(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id,reference_catalog_id,reference_revision_id)
  REFERENCES market_data.revisions(catalog_id,id,reference_catalog_id,reference_revision_id),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,market_code) REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,resource) REFERENCES ref_data.locations(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,unit_code) REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,payment_calendar) REFERENCES ref_data.calendars(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,node_id,market_code) REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,definition_revision_id,mark_code) REFERENCES market_data.curves(catalog_id,revision_id,code)
);
CREATE INDEX iso_generation_resource ON trading.iso_generation_instruments(catalog_id,reference_catalog_id,resource,delivery_from);

CREATE TABLE trading.iso_generation_memberships(
 catalog_id uuid NOT NULL, instrument_id uuid NOT NULL, slot integer NOT NULL, side_id uuid NOT NULL,
 role text NOT NULL, coefficient integer NOT NULL CHECK(coefficient=1),
 CHECK((slot=0 AND role='da_energy') OR (slot=1 AND role='rt_deviation')),
 PRIMARY KEY(catalog_id,instrument_id,slot),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.iso_generation_instruments(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,side_id,role) REFERENCES trading.iso_generation_sides(catalog_id,id,role)
);

CREATE TABLE trading.iso_generation_trade_revisions(
 catalog_id uuid NOT NULL, trade_id uuid NOT NULL, revision integer NOT NULL CHECK(revision=1),
 official boolean NOT NULL CHECK(official), binding_id uuid NOT NULL, instrument_id uuid NOT NULL,
 book_id uuid NOT NULL, iso_account_id uuid NOT NULL, operator_resource text NOT NULL
  CHECK(btrim(operator_resource)=operator_resource AND length(operator_resource) BETWEEN 1 AND 128),
 quantity ref_data.exact_number NOT NULL CHECK(quantity=1),
 award_series uuid NOT NULL, instruction_series uuid NOT NULL, available_series uuid NOT NULL, meter_series uuid NOT NULL,
 trade_date date NOT NULL, legal_entity_id uuid NOT NULL, legal_entity_revision integer NOT NULL,
 counterparty_id uuid NOT NULL, counterparty_revision integer NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL, effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,trade_id,revision), UNIQUE(catalog_id,binding_id), UNIQUE(catalog_id,instrument_id),
 UNIQUE(catalog_id,award_series), UNIQUE(catalog_id,instruction_series),
 UNIQUE(catalog_id,available_series), UNIQUE(catalog_id,meter_series),
 FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading_ledger.trades(catalog_id,id,official),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.iso_generation_instruments(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,iso_account_id) REFERENCES settlement_data.iso_accounts(catalog_id,id),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,counterparty_id,counterparty_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order),
 FOREIGN KEY(catalog_id,award_series) REFERENCES market_data.interval_series(catalog_id,id),
 FOREIGN KEY(catalog_id,instruction_series) REFERENCES market_data.interval_series(catalog_id,id),
 FOREIGN KEY(catalog_id,available_series) REFERENCES market_data.interval_series(catalog_id,id),
 FOREIGN KEY(catalog_id,meter_series) REFERENCES market_data.interval_series(catalog_id,id)
);
CREATE INDEX iso_generation_book ON trading.iso_generation_trade_revisions(catalog_id,book_id);

CREATE TABLE trading.iso_generation_requests(
 catalog_id uuid NOT NULL, actor_id uuid NOT NULL REFERENCES security.principals(id), request_id uuid NOT NULL,
 trade_id uuid NOT NULL, revision integer NOT NULL,
 kind text NOT NULL CHECK(kind IN('book','award','instruction','available','meter')),
 command_hash text NOT NULL CHECK(command_hash ~ '^[0-9a-f]{64}$'),
 document_sha256 text CHECK(document_sha256 ~ '^[0-9a-f]{64}$'), operator_reference text,
 outcome jsonb NOT NULL, recorded_at ref_data.instant NOT NULL,
 CHECK((document_sha256 IS NULL)=(operator_reference IS NULL)),
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,trade_id,revision) REFERENCES trading.iso_generation_trade_revisions(catalog_id,trade_id,revision)
);

DO $storage$
DECLARE tbl text;
BEGIN
 FOREACH tbl IN ARRAY ARRAY['iso_generation_sides','iso_generation_instruments','iso_generation_memberships',
   'iso_generation_trade_revisions','iso_generation_requests'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',tbl);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',tbl);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',tbl);
  EXECUTE format('CREATE POLICY private_storage ON trading.%I FOR SELECT TO openetrm_runtime USING(false)',tbl);
  EXECUTE format('CREATE POLICY owner_access ON trading.%I FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',tbl);
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC',tbl);
  EXECUTE format('GRANT SELECT ON trading.%I TO openetrm_runtime',tbl);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',tbl);
 END LOOP;
END$storage$;

-- Both booking paths hold the trading publication lock. Check actual normalization
-- assets across reference revisions, never a price location or a meter identifier.
DO $ppa$
DECLARE body text;
 marker text:='instrument=security.retain_ppa_terms(catalog,terms,publication,executed,operation);';
BEGIN
 body:=pg_get_functiondef('security.save_ppa_booking(uuid,uuid,jsonb)'::regprocedure);
 IF strpos(body,marker)=0 THEN RAISE EXCEPTION 'iso_generation_ppa_upgrade';END IF;
 EXECUTE replace(body,marker,marker||$guard$
  IF EXISTS(SELECT 1 FROM trading.ppa_instrument_assets x
   JOIN market_data.generation_assets a ON(a.catalog_id,a.revision_id,a.code)=(x.catalog_id,x.definition_revision_id,x.asset_code)
   JOIN trading.iso_generation_instruments g ON(g.catalog_id,g.reference_catalog_id,g.resource)=(a.catalog_id,a.reference_catalog_id,a.location_code)
   WHERE(x.catalog_id,x.instrument_id)=(catalog,instrument))
  THEN RAISE EXCEPTION 'iso_generation_ppa';END IF;$guard$);
END$ppa$;

-- Called before resolving a potentially expired snapshot and again inside the
-- publication lock. Historical contexts and revoked permissions cannot replay.
CREATE FUNCTION security.iso_generation_replay(catalog uuid, req uuid, action text, digest text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid; prior trading.iso_generation_requests;
BEGIN
 IF req IS NULL OR req='00000000-0000-0000-0000-000000000000' OR digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
  OR action IS NULL OR action NOT IN('book','award','instruction','available','meter')
 THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 actor:=security.iso_ftr_scope(catalog,CASE WHEN action='book' THEN 'BookTrade' ELSE 'AmendTrade' END,true);
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR
   (action<>'book' AND security.market_access(catalog,'ImportObservations') IS NOT TRUE)
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO prior FROM trading.iso_generation_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF prior.kind<>action OR prior.command_hash<>digest THEN RAISE EXCEPTION 'iso_generation_request_conflict';END IF;
 IF NOT EXISTS(SELECT 1 FROM trading.iso_generation_trade_revisions r
   JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
   WHERE(r.catalog_id,r.trade_id)=(catalog,prior.trade_id) AND security.reference_access(i.reference_catalog_id,'ReadMarketData'))
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION security.iso_generation_book(catalog uuid, req uuid, digest text, payload jsonb, at_time timestamptz)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 b jsonb:=payload->'booking'; actor uuid; result jsonb; m ref_data.iso_markets;
 rc uuid:=(b->>'isoReferenceCatalogId')::uuid; rr uuid:=(b->>'isoReferenceRevisionId')::uuid;
 dr uuid:=(b->>'definitionRevisionId')::uuid; node uuid:=(b->>'nodeId')::uuid;
 acct uuid:=(b->>'isoAccountId')::uuid; book uuid:=(b->>'bookId')::uuid;
 first_day date:=(b->>'deliveryFrom')::date; end_day date:=(b->>'deliveryTo')::date;
 trade uuid:=gen_random_uuid(); binding uuid:=gen_random_uuid(); inst uuid:=(payload->>'instrumentId')::uuid;
 pub integer; member jsonb; seq integer; canonical text;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'BookTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.iso_generation_replay(catalog,req,'book',digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 IF security.reference_access(rc,'ReadMarketData') IS NOT TRUE THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 IF (b->>'requestId')::uuid IS DISTINCT FROM req OR at_time IS NULL OR NOT isfinite(at_time)
  OR b#>>'{payment,frequency}' IS DISTINCT FROM 'monthly'
  OR b#>>'{payment,implementation}' IS DISTINCT FROM 'monthly_payment_date_rules_v1'
  OR coalesce(b#>>'{actualRule,anchor}','') NOT IN('interval_start','interval_end')
  OR coalesce((b#>>'{actualRule,offsetMinutes}')::int,-1) NOT BETWEEN 0 AND 10080
  OR coalesce(b#>>'{actualRule,version}','') NOT IN('interval_actual_due_v1','pjm_da_normal_release_replay_v1')
  OR (b#>>'{actualRule,version}'='pjm_da_normal_release_replay_v1'
      AND (b#>>'{actualRule,anchor}'<>'interval_end' OR b#>>'{actualRule,offsetMinutes}'<>'0'))
  OR (b->>'quantity')::numeric IS DISTINCT FROM 1 OR b->>'isoMarketCode' IS DISTINCT FROM 'pjm'
  OR b->>'settlementPolicy' IS DISTINCT FROM 'iso_energy_two_settlement_v1' OR b->>'measure' IS DISTINCT FROM 'total_lmp'
  OR b->>'awardProfile' IS DISTINCT FROM 'da_award_flat_within_interval_v1'
  OR b->>'meterGrid' IS DISTINCT FROM 'native_interval_meter_v1'
  OR b->>'expectedOutput' IS DISTINCT FROM 'instruction_else_award_capped_by_available_v1'
  OR b#>>'{deadline,version}' IS DISTINCT FROM 'meter_due_v1'
  OR coalesce((b#>>'{deadline,offsetMinutes}')::integer,-1) NOT BETWEEN 0 AND 129600
  OR coalesce(b->>'pendingRule','') NOT IN('gap_until_actual_v1','estimate_until_meter_deadline_v1')
  OR b->>'contractRule' IS DISTINCT FROM (CASE WHEN b->>'mark' IS NULL THEN 'none' ELSE 'operating_day_contract_v1' END)
  OR jsonb_array_length(payload->'sides') IS DISTINCT FROM 2
 THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 IF EXISTS(SELECT FROM trading.trades t WHERE(t.catalog_id,t.operation_id)=(catalog,req))
 THEN RAISE EXCEPTION 'iso_generation_request_conflict';END IF;
 IF (SELECT count(*) FROM trading.trades t WHERE t.catalog_id=catalog)>=100000 THEN RAISE EXCEPTION 'trade_limit_reached';END IF;

 SELECT x.* INTO m FROM ref_data.iso_markets x
 JOIN ref_data.revisions v ON(v.catalog_id,v.id)=(x.catalog_id,x.revision_id) AND v.state='sealed'
 JOIN market_data.revisions d ON(d.reference_catalog_id,d.reference_revision_id)=(v.catalog_id,v.id) AND d.state='sealed'
 WHERE(x.catalog_id,x.revision_id,x.code)=(rc,rr,'pjm') AND(d.catalog_id,d.id)=(catalog,dr)
  AND security.market_fact_visible(catalog,dr,NULL)
  AND x.da_settlement_minutes=60 AND x.rt_physical_settlement_minutes=5 AND x.lmp_structure='energy_congestion_loss';
 IF NOT FOUND OR NOT EXISTS(SELECT FROM market_data.iso_pricing_nodes n
  JOIN market_data.iso_network_models net ON(net.catalog_id,net.id)=(n.catalog_id,n.network_model_id)
  WHERE(n.catalog_id,n.id,n.iso_market_code)=(catalog,node,'pjm')
   AND(net.iso_reference_catalog_id,net.iso_reference_revision_id)=(rc,rr)
   AND n.node_kind IN('generator','bus','resource_node')
   AND n.active_from<=first_day AND (n.active_to IS NULL OR n.active_to>=end_day)
   AND net.effective_from<=first_day AND (net.effective_to IS NULL OR net.effective_to>=end_day))
 THEN RAISE EXCEPTION 'iso_generation_node';END IF;
 IF b->>'mark' IS NOT NULL AND NOT EXISTS(
    SELECT FROM market_data.curves c JOIN ref_data.quote_specifications q
     ON(q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code)
    WHERE(c.catalog_id,c.revision_id,c.code)=(catalog,dr,b->>'mark')
     AND(q.catalog_id,q.revision_id,q.currency_code,q.quantity_code,q.multiplier,q.kind)=
         (rc,rr,m.currency_code,m.energy_quantity_code,1,'outright'))
 THEN RAISE EXCEPTION 'iso_generation_mark';END IF;
 IF NOT EXISTS(SELECT FROM trading.books k JOIN trading.portfolios p ON(p.catalog_id,p.id)=(k.catalog_id,k.portfolio_id)
    WHERE(k.catalog_id,k.id)=(catalog,book) AND k.effective_at<=at_time AND p.effective_at<=at_time)
  OR NOT EXISTS(SELECT FROM settlement_data.iso_accounts a
    WHERE(a.catalog_id,a.id,a.iso_market_code,a.account_role)=(catalog,acct,'pjm','generator')
     AND(a.iso_reference_catalog_id,a.iso_reference_revision_id)=(rc,rr)
     AND(a.legal_entity_id,a.legal_entity_revision)=((b->>'legalEntityId')::uuid,(b->>'legalEntityRevision')::integer)
     AND a.effective_from<=first_day AND (a.effective_to IS NULL OR a.effective_to>=end_day))
 THEN RAISE EXCEPTION 'iso_generation_account';END IF;
 PERFORM security.require_trade_parties(catalog,jsonb_build_object('tradeDate',b->>'tradeDate',
  'legalEntityId',b->>'legalEntityId','legalEntityRevision',b->'legalEntityRevision',
  'counterpartyId',b->>'counterpartyId','counterpartyRevision',b->'counterpartyRevision'),at_time);

 IF EXISTS(SELECT FROM trading.ppa_instrument_assets x JOIN market_data.generation_assets a
    ON(a.catalog_id,a.revision_id,a.code)=(x.catalog_id,x.definition_revision_id,x.asset_code)
    WHERE(a.catalog_id,a.reference_catalog_id,a.location_code)=(catalog,rc,b->>'resource'))
 THEN RAISE EXCEPTION 'iso_generation_ppa';END IF;
 IF EXISTS(SELECT FROM trading.iso_generation_instruments g JOIN trading.iso_generation_trade_revisions t USING(catalog_id,instrument_id)
    WHERE g.catalog_id=catalog AND g.delivery_from<end_day AND first_day<g.delivery_to
     AND ((g.reference_catalog_id,g.resource)=(rc,b->>'resource') OR
          (t.iso_account_id,t.operator_resource)=(acct,b->>'operatorResource')))
 THEN RAISE EXCEPTION 'iso_generation_position_conflict';END IF;
 IF (SELECT count(*) FROM (VALUES
    ((b->>'awardSeries')::uuid,'da_award_power',60,m.power_quantity_code),
    ((b->>'instructionSeries')::uuid,'rt_dispatch_power',5,m.power_quantity_code),
    ((b->>'availableSeries')::uuid,'available_power',5,m.power_quantity_code),
    ((b->>'meterSeries')::uuid,'metered_energy',5,m.energy_quantity_code)
   ) expected(id,kind,minutes,unit)
   JOIN market_data.interval_series s ON(s.catalog_id,s.id,s.kind,s.interval_minutes,s.quantity_code)=
    (catalog,expected.id,expected.kind,expected.minutes,expected.unit)
   WHERE(s.reference_catalog_id,s.reference_revision_id,s.clock_code)=(rc,rr,m.clock_code))<>4
 THEN RAISE EXCEPTION 'iso_generation_series';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
 INSERT INTO trading.instruments VALUES(catalog,inst,pub,TIMESTAMPTZ '0001-01-01 00:00:00+00');
 canonical:=payload->>'canonical';
 INSERT INTO trading.iso_generation_instruments VALUES(catalog,inst,dr,rc,rr,'pjm',node,b->>'resource',
  m.power_quantity_code,first_day,end_day,b->>'meterRange',b->>'mark',b#>>'{payment,calendar}',
  (SELECT jsonb_object_agg(k,b->k) FROM unnest(ARRAY['settlementPolicy','measure','payment','actualRule',
    'awardProfile','meterGrid','deadline','meterRange','expectedOutput','pendingRule','contractRule','mark']) k),
  payload->>'version',canonical,sha256(convert_to(canonical,'UTF8')));
 FOR seq IN 0..1 LOOP
  member:=payload->'sides'->seq;
  canonical:=member->>'canonical';
  INSERT INTO trading.iso_generation_sides VALUES(catalog,(member->>'id')::uuid,member->>'role',
   member->>'version',canonical,sha256(convert_to(canonical,'UTF8')),pub);
  INSERT INTO trading.iso_generation_memberships VALUES(catalog,inst,seq,(member->>'id')::uuid,member->>'role',1);
 END LOOP;
 PERFORM security.stamp_trade_booking(catalog);
 INSERT INTO trading.trades(catalog_id,id,book_id,operation_id,actor_id,request,publication_order,effective_at)
  VALUES(catalog,trade,book,req,actor,b,pub,at_time);
 INSERT INTO trading.iso_generation_trade_revisions VALUES(catalog,trade,1,true,binding,inst,book,acct,b->>'operatorResource',1,
  (b->>'awardSeries')::uuid,(b->>'instructionSeries')::uuid,(b->>'availableSeries')::uuid,(b->>'meterSeries')::uuid,
  (b->>'tradeDate')::date,(b->>'legalEntityId')::uuid,(b->>'legalEntityRevision')::int,
  (b->>'counterpartyId')::uuid,(b->>'counterpartyRevision')::int,actor,pub,at_time);
 result:=jsonb_build_object('requestId',req,'tradeId',trade,'revision',1,'bindingId',binding,'instrumentId',inst);
 INSERT INTO trading.iso_generation_requests VALUES(catalog,actor,req,trade,1,'book',digest,NULL,NULL,result,clock_timestamp());
 PERFORM security.iso_ftr_scope(catalog,'BookTrade',true);
 RETURN result;
END$$;

-- Serialize with every writer of the existing interval store. Read the head and
-- compare *inside* the same gate used by append_interval_series_revision. A head
-- change between comparison and append is therefore impossible.
CREATE FUNCTION security.iso_generation_record(catalog uuid, req uuid, digest text, trade uuid,
 action text, op_day date, justification text, doc_hash text, operator_ref text,
 starts timestamptz[], vals text[]) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid; result jsonb; r trading.iso_generation_trade_revisions; i trading.iso_generation_instruments;
 series uuid; head integer; step interval; day_start timestamptz; day_end timestamptz;
 changed timestamptz[]; ends timestamptz[]; amounts text[]; reason_text text;
BEGIN
 IF action='book' THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.iso_generation_replay(catalog,req,action,digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 SELECT * INTO r FROM trading.iso_generation_trade_revisions t WHERE(t.catalog_id,t.trade_id)=(catalog,trade);
 SELECT * INTO i FROM trading.iso_generation_instruments h WHERE(h.catalog_id,h.instrument_id)=(catalog,r.instrument_id);
 IF NOT FOUND OR security.reference_access(i.reference_catalog_id,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 IF EXISTS(SELECT FROM market_data.interval_series_requests s WHERE(s.catalog_id,s.actor_id,s.request_id)=(catalog,actor,req))
 THEN RAISE EXCEPTION 'iso_generation_request_conflict';END IF;
 series:=CASE action WHEN 'award' THEN r.award_series WHEN 'instruction' THEN r.instruction_series
   WHEN 'available' THEN r.available_series WHEN 'meter' THEN r.meter_series END;
 step:=CASE WHEN action='award' THEN interval '1 hour' ELSE interval '5 minutes' END;
 SELECT security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,op_day),
        security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,op_day+1)
 INTO day_start,day_end FROM ref_data.iso_markets m
 WHERE(m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code);
 IF op_day IS NULL OR op_day<i.delivery_from OR op_day>=i.delivery_to OR day_start IS NULL OR day_end IS NULL
   OR coalesce(cardinality(starts),0) NOT BETWEEN 1 AND 300 OR cardinality(vals) IS DISTINCT FROM cardinality(starts)
   OR (SELECT count(DISTINCT x) FROM unnest(starts) x)<>cardinality(starts)
   OR EXISTS(SELECT FROM unnest(starts,vals) u(s,v)
     WHERE u.s<day_start OR u.s>=day_end OR date_bin(step,u.s,day_start)<>u.s
      OR (u.v IS NOT NULL AND (u.v !~ '^-?(0|[1-9][0-9]*)(\.[0-9]{1,18})?$'
       OR NOT pg_input_is_valid(u.v,'ref_data.exact_number')
       OR (u.v::numeric<0 AND (action<>'meter' OR i.meter_range<>'signed_net_output_v1')))))
   OR justification IS NULL OR btrim(justification)='' OR (doc_hash IS NULL)<>(operator_ref IS NULL)
   OR (doc_hash IS NOT NULL AND (action<>'award' OR length(btrim(operator_ref)) NOT BETWEEN 1 AND 128
    OR cardinality(starts)<>extract(epoch FROM day_end-day_start)/3600 OR array_position(vals,NULL) IS NOT NULL))
 THEN RAISE EXCEPTION 'iso_generation_fact';END IF;
 reason_text:=justification||coalesce(' / '||operator_ref||' / SHA-256 '||doc_hash,'');
 IF length(reason_text)>500 THEN RAISE EXCEPTION 'iso_generation_reason';END IF;

 SELECT coalesce(max(h.revision),0) INTO head FROM market_data.interval_series_revisions h
 WHERE(h.catalog_id,h.series_id)=(catalog,series);
 SELECT array_agg(u.s ORDER BY u.s), array_agg(u.s+step ORDER BY u.s), array_agg(u.v ORDER BY u.s)
 INTO changed,ends,amounts FROM unnest(starts,vals) u(s,v)
 LEFT JOIN LATERAL(SELECT v.value FROM market_data.interval_series_values v
   WHERE(v.catalog_id,v.series_id,v.starts_at)=(catalog,series,u.s) ORDER BY v.revision DESC LIMIT 1) previous ON true
 WHERE previous.value IS DISTINCT FROM u.v::numeric;
 IF changed IS NULL THEN
  result:=jsonb_build_object('requestId',req,'seriesId',series,'revision',head,'intervals',0);
 ELSE
  result:=market_data.append_interval_series_revision(series,req,digest,head,reason_text,changed,ends,amounts);
 END IF;
 result:=result||jsonb_build_object('tradeId',trade,'kind',action,'documentSha256',doc_hash,'operatorReference',operator_ref);
 INSERT INTO trading.iso_generation_requests VALUES(catalog,actor,req,trade,1,action,digest,doc_hash,operator_ref,result,clock_timestamp());
 PERFORM security.iso_generation_replay(catalog,req,action,digest);
 RETURN result;
END$$;

-- A null cutoff uses the caller's bound trading context (the blotter) or
-- current authority (recording). An explicit fact replay also bounds booking.
CREATE FUNCTION security.iso_generation_positions(catalog uuid, books uuid[], portfolios uuid[], trade uuid, cutoff timestamptz)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE ctx uuid; ctx_cat uuid; result jsonb; complete boolean;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 SELECT c.market_context_id,c.market_catalog_id INTO ctx,ctx_cat FROM security.request_contexts c
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF ctx IS NOT NULL THEN
  IF ctx_cat IS DISTINCT FROM catalog THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
  PERFORM security.require_trading_history(catalog,ctx);
 END IF;
 IF cutoff IS NOT NULL THEN
  IF NOT isfinite(cutoff) OR cutoff>clock_timestamp() THEN RAISE EXCEPTION 'iso_generation_cutoff';END IF;
  PERFORM security.resolve_operation_context(catalog,cutoff::date,cutoff);
 END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'head',to_jsonb(r)||jsonb_build_object('trade_reference',tr.reference_number,'instrument_reference',ir.reference_number,
    'legal_entity',le.name,'counterparty',cp.name,'booker_id',bf.booker_id,'booker_name',bf.booker_name,
    'booker_login',bf.booker_login,'executed_at',bf.executed_at,'implementation',bf.implementation,
    'label_captured_at',bf.label_captured_at,'book',bk.name,'portfolio_id',pf.id,'portfolio',pf.name),
   'booking',t.request,'node',n.node_code,'currency',ccy.display_code,'currencyCode',m.currency_code,'unit',m.power_quantity_code,
   'energy',m.energy_quantity_code,'commodity',cm.code,'commodityName',cm.name,
   'sides',(SELECT jsonb_agg(jsonb_build_object('role',s.role,'id',s.side_id,'coefficient',s.coefficient) ORDER BY s.slot)
    FROM trading.iso_generation_memberships s WHERE(s.catalog_id,s.instrument_id)=(catalog,r.instrument_id))
   ) ORDER BY tr.reference_number),'[]'::jsonb),
  coalesce(bool_and(coalesce(security.market_fact_visible(catalog,i.definition_revision_id,NULL)
    AND security.reference_access(i.reference_catalog_id,'ReadMarketData')
    AND security.reference_version_visible(i.reference_catalog_id,i.reference_revision_id)
    AND tr.reference_number IS NOT NULL AND ir.reference_number IS NOT NULL AND bf.booker_id IS NOT NULL,false)),true)
 INTO result,complete
 FROM trading.iso_generation_trade_revisions r
 JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
 JOIN trading.trades t ON(t.catalog_id,t.id)=(r.catalog_id,r.trade_id)
 JOIN trading.books bk ON(bk.catalog_id,bk.id)=(r.catalog_id,r.book_id)
 JOIN trading.portfolios pf ON(pf.catalog_id,pf.id)=(bk.catalog_id,bk.portfolio_id)
 JOIN ref_data.iso_markets m ON(m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code)
 JOIN ref_data.currencies ccy ON(ccy.catalog_id,ccy.revision_id,ccy.code)=(m.catalog_id,m.revision_id,m.currency_code)
 JOIN ref_data.quantity_specifications q ON(q.catalog_id,q.revision_id,q.code)=(m.catalog_id,m.revision_id,m.energy_quantity_code)
 JOIN ref_data.commodities cm ON(cm.catalog_id,cm.revision_id,cm.code)=(q.catalog_id,q.revision_id,q.commodity_code)
 JOIN market_data.iso_pricing_nodes n ON(n.catalog_id,n.id)=(catalog,i.node_id)
 JOIN trading.legal_entities le ON(le.catalog_id,le.id,le.revision)=(catalog,r.legal_entity_id,r.legal_entity_revision)
 JOIN trading.counterparties cp ON(cp.catalog_id,cp.id,cp.revision)=(catalog,r.counterparty_id,r.counterparty_revision)
 LEFT JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(catalog,r.trade_id)
 LEFT JOIN trading.instrument_references ir ON(ir.catalog_id,ir.instrument_id)=(catalog,r.instrument_id)
 LEFT JOIN trading.booking_facts bf ON(bf.catalog_id,bf.trade_id)=(catalog,r.trade_id)
 WHERE r.catalog_id=catalog AND (trade IS NULL OR r.trade_id=trade)
  AND (cardinality(books)=0 OR r.book_id=ANY(books)) AND (cardinality(portfolios)=0 OR pf.id=ANY(portfolios))
  AND (cutoff IS NULL OR EXISTS(SELECT FROM trading.knowledge_receipts k
    WHERE(k.catalog_id,k.publication_order)=(catalog,r.publication_order) AND k.known_from<=cutoff))
  AND (ctx IS NULL OR (security.trading_visible(catalog,r.publication_order,r.effective_at)
    AND security.trading_visible(catalog,bk.publication_order,bk.effective_at)
    AND security.trading_visible(catalog,pf.publication_order,pf.effective_at)));
 IF complete IS NOT TRUE THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN result;
END$$;

-- One certified knowledge cut for all four deltas, including withdrawn values.
CREATE FUNCTION security.iso_generation_facts(catalog uuid, trade uuid, first_at timestamptz, last_at timestamptz, cutoff timestamptz)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE r trading.iso_generation_trade_revisions; result jsonb;
BEGIN
 IF cutoff IS NULL OR first_at IS NULL OR last_at IS NULL OR first_at>=last_at
  OR last_at-first_at>interval '25 hours' OR trade IS NULL
  OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,cutoff))<>1
 THEN RAISE EXCEPTION 'iso_generation_window';END IF;
 SELECT * INTO STRICT r FROM trading.iso_generation_trade_revisions t WHERE(t.catalog_id,t.trade_id)=(catalog,trade);
 SELECT coalesce(jsonb_agg(to_jsonb(latest) ORDER BY latest.start_at,latest.kind),'[]') INTO result
 FROM (
  SELECT DISTINCT ON(v.series_id,v.starts_at) v.series_id,v.starts_at start_at,v.ends_at end_at,v.revision,
   trim_scale(v.value)::text amount,k.known_from,source.kind
  FROM (VALUES(r.award_series,'award'),(r.instruction_series,'instruction'),
   (r.available_series,'available'),(r.meter_series,'meter')) source(id,kind)
  JOIN market_data.interval_series_values v ON(v.catalog_id,v.series_id)=(catalog,source.id)
  JOIN market_data.interval_series_revisions h USING(catalog_id,series_id,revision)
  JOIN market_data.interval_series_knowledge_receipts k USING(catalog_id,publication_order,publication_xid)
  WHERE v.starts_at>=first_at AND v.starts_at<last_at AND k.known_from<=cutoff
  ORDER BY v.series_id,v.starts_at,k.known_from DESC,v.revision DESC
 ) latest;
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN result;
END$$;

DO $access$
DECLARE f regprocedure;
BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.iso_generation_replay(uuid,uuid,text,text)'::regprocedure,
  'security.iso_generation_book(uuid,uuid,text,jsonb,timestamptz)'::regprocedure,
  'security.iso_generation_record(uuid,uuid,text,uuid,text,date,text,text,text,timestamptz[],text[])'::regprocedure,
  'security.iso_generation_positions(uuid,uuid[],uuid[],uuid,timestamptz)'::regprocedure,
  'security.iso_generation_facts(uuid,uuid,timestamptz,timestamptz,timestamptz)'::regprocedure
 ] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
  EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f);
 END LOOP;
END$access$;
COMMIT;
