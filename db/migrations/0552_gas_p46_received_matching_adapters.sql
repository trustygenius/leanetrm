-- module: gas
-- D607: Gas module P46 Phase E received-document match tables and adapters for
-- physical_gas (trading.gas_bills) and gas_storage (trading.gas_storage_settlements).
-- Uses exact typed foreign keys per source with zero generic obligation registry.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Bind all 5 identifying columns of a gas storage settlement into one composite key
-- so match rows can enforce a single coherent 5-column foreign key.
ALTER TABLE trading.gas_storage_settlements
 ADD UNIQUE(catalog_id,id,instrument_id,month_start,revision);

CREATE TABLE settlement_data.received_document_gas_bill_matches(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 received_document_id uuid NOT NULL,
 bill_id uuid NOT NULL,
 direction integer NOT NULL CHECK(direction IN(-1,1)),
 expected_amount ref_data.exact_number NOT NULL CHECK(scale(trim_scale(expected_amount))<=18),
 invoiced_amount ref_data.exact_number NOT NULL CHECK(scale(trim_scale(invoiced_amount))<=18),
 variance ref_data.exact_number NOT NULL CHECK(variance=invoiced_amount-expected_amount),
 initial_status text NOT NULL CHECK(initial_status IN('matched','variance_accepted','disputed')),
 reason text CHECK(reason IS NULL OR (reason=btrim(reason) AND length(reason) BETWEEN 1 AND 500)),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,received_document_id,bill_id,direction),
 CHECK(variance=0 OR initial_status<>'matched'),
 CHECK(initial_status='matched' OR reason IS NOT NULL),
 FOREIGN KEY(catalog_id,received_document_id) REFERENCES settlement_data.received_documents(catalog_id,id),
 FOREIGN KEY(catalog_id,bill_id) REFERENCES trading.gas_bills(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.received_document_gas_storage_matches(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 received_document_id uuid NOT NULL,
 settlement_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 month_start date NOT NULL,
 settlement_revision integer NOT NULL,
 direction integer NOT NULL CHECK(direction IN(-1,1)),
 expected_amount ref_data.exact_number NOT NULL CHECK(scale(trim_scale(expected_amount))<=18),
 invoiced_amount ref_data.exact_number NOT NULL CHECK(scale(trim_scale(invoiced_amount))<=18),
 variance ref_data.exact_number NOT NULL CHECK(variance=invoiced_amount-expected_amount),
 initial_status text NOT NULL CHECK(initial_status IN('matched','variance_accepted','disputed')),
 reason text CHECK(reason IS NULL OR (reason=btrim(reason) AND length(reason) BETWEEN 1 AND 500)),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,received_document_id,settlement_id),
 CHECK(variance=0 OR initial_status<>'matched'),
 CHECK(initial_status='matched' OR reason IS NOT NULL),
 FOREIGN KEY(catalog_id,received_document_id) REFERENCES settlement_data.received_documents(catalog_id,id),
 FOREIGN KEY(catalog_id,settlement_id,instrument_id,month_start,settlement_revision)
  REFERENCES trading.gas_storage_settlements(catalog_id,id,instrument_id,month_start,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'settlement_data.received_document_gas_bill_matches',
  'settlement_data.received_document_gas_storage_matches'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- =============================================================================
-- Adapter 1: physical_gas (trading.gas_bills)
-- =============================================================================
CREATE FUNCTION settlement_data.p46_received_gas_bill_match(
 doc settlement_data.received_documents,body jsonb,actor uuid,at_time timestamptz,context uuid,publication integer) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE fields text[]=ARRAY['receivedDocumentId','product','billId','direction','invoicedAmount','initialStatus','reason','evidence'];
 bill_ref uuid;dir integer;inv_amt numeric;init_status text;reason_text text;ev_text text;
 b trading.gas_bills;expected_amt numeric;var_amt numeric;
 party_ok boolean;ag_ok boolean;curr_ok boolean;
 existing settlement_data.received_document_gas_bill_matches;
 canonical jsonb;f_hash bytea;match_id uuid;changed boolean=false;BEGIN
 IF NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'billId')<>'string' OR jsonb_typeof(body->'direction')<>'number'
  OR (body->>'direction') NOT IN('-1','1')
  OR jsonb_typeof(body->'invoicedAmount')<>'string' OR jsonb_typeof(body->'initialStatus')<>'string'
  OR jsonb_typeof(body->'reason') NOT IN('string','null') OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'received_match_input';END IF;

 bill_ref=settlement_data.parse_non_empty_uuid(body->>'billId','received_match_input');
 dir=(body->>'direction')::integer;
 inv_amt=settlement_data.parse_bounded_numeric(body->>'invoicedAmount','received_match_input');
 init_status=body->>'initialStatus';
 reason_text=CASE WHEN body->>'reason' IS NOT NULL THEN btrim(body->>'reason') END;
 IF reason_text='' THEN reason_text=NULL;END IF;
 ev_text=btrim(body->>'evidence');

 IF init_status NOT IN('matched','variance_accepted','disputed')
  OR (reason_text IS NOT NULL AND length(reason_text)>500)
  OR length(ev_text) NOT BETWEEN 1 AND 500
 THEN RAISE EXCEPTION 'received_match_input';END IF;

 SELECT * INTO b FROM trading.gas_bills gb
  WHERE(gb.catalog_id,gb.id)=(doc.catalog_id,bill_ref)
   AND security.ppa_visible_at(doc.catalog_id,gb.publication_order,gb.effective_at,context,at_time);
 IF b.id IS NULL THEN RAISE EXCEPTION 'received_match_source_unavailable';END IF;

 IF doc.service_month IS NOT NULL AND b.month<>doc.service_month THEN RAISE EXCEPTION 'received_match_scope_mismatch';END IF;

 -- Validate entity, counterparty, agreement and currency against each determination's
 -- own exact trade revision (matching 0550 p46_physical_gas_verify).
 SELECT sum(bl.amount),
  bool_and((tr.legal_entity_id,tr.counterparty_id)=(doc.legal_entity_id,doc.counterparty_id)
   AND security.ppa_visible_at(doc.catalog_id,tr.publication_order,tr.effective_at,context,at_time)),
  bool_and(doc.agreement_code IS NULL
   OR security.settlement_agreement_code(doc.catalog_id,det.trade_id,det.trade_revision,context,at_time)=doc.agreement_code),
  bool_and((det.reference_catalog_id,det.reference_revision_id,det.currency_code)=(doc.reference_catalog_id,doc.reference_revision_id,doc.currency_code))
 INTO expected_amt,party_ok,ag_ok,curr_ok
 FROM trading.gas_bill_lines bl
 JOIN trading.gas_cash_determinations det ON(det.catalog_id,det.id)=(bl.catalog_id,bl.determination_id)
 JOIN trading.gas_trade_revisions tr ON(tr.catalog_id,tr.trade_id,tr.revision)=(det.catalog_id,det.trade_id,det.trade_revision)
 JOIN trading.gas_component_terms m ON(m.catalog_id,m.instrument_id,m.slot)=(det.catalog_id,det.instrument_id,det.cash_slot)
 WHERE(bl.catalog_id,bl.bill_id)=(doc.catalog_id,b.id) AND m.direction=dir;

 IF expected_amt IS NULL THEN RAISE EXCEPTION 'received_match_source_unavailable';END IF;
 IF party_ok IS NOT TRUE THEN RAISE EXCEPTION 'received_match_party_mismatch';END IF;
 IF ag_ok IS NOT TRUE THEN RAISE EXCEPTION 'received_match_scope_mismatch';END IF;
 IF curr_ok IS NOT TRUE THEN RAISE EXCEPTION 'received_document_currency_mismatch';END IF;

 expected_amt=trim_scale(expected_amt);
 IF NOT settlement_data.fits_exact_number(expected_amt) THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 var_amt=trim_scale(inv_amt-expected_amt);
 IF NOT settlement_data.fits_exact_number(var_amt) THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 IF var_amt<>0 AND init_status='matched' THEN RAISE EXCEPTION 'received_match_variance_review_required';END IF;
 IF init_status<>'matched' AND reason_text IS NULL THEN RAISE EXCEPTION 'received_match_reason_required';END IF;

 canonical=jsonb_build_object('op','match_gas_bill_v1','docId',doc.id,'billId',b.id,'direction',dir,
  'expectedAmount',expected_amt::text,'invoicedAmount',inv_amt::text,'initialStatus',init_status,
  'reason',reason_text,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 SELECT * INTO existing FROM settlement_data.received_document_gas_bill_matches m
  WHERE(m.catalog_id,m.received_document_id,m.bill_id,m.direction)=(doc.catalog_id,doc.id,b.id,dir);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN RAISE EXCEPTION 'received_match_duplicate';END IF;
  match_id=existing.id;changed=false;
 ELSE
  -- Evaluate exclusivity at (context, at_time) so future or unseen rejections cannot
  -- authorize a backdated or stale-context double-claim.
  IF EXISTS(SELECT FROM settlement_data.received_document_gas_bill_matches other
   WHERE(other.catalog_id,other.bill_id,other.direction)=(doc.catalog_id,b.id,dir)
    AND settlement_data.received_match_current_status(
     other.catalog_id,other.received_document_id,'physical_gas',other.id,other.initial_status,context,at_time)
     NOT IN('resolved_rejected','resolved_superseded'))
  THEN RAISE EXCEPTION 'received_match_already_claimed';END IF;

  match_id=gen_random_uuid();
  INSERT INTO settlement_data.received_document_gas_bill_matches VALUES(
   doc.catalog_id,match_id,doc.id,b.id,dir,expected_amt,inv_amt,var_amt,init_status,reason_text,ev_text,actor,publication,at_time,f_hash);
  changed=true;
 END IF;

 RETURN jsonb_build_object('matchId',match_id,'receivedDocumentId',doc.id,'product','physical_gas','sourceId',b.id,
  'direction',CASE WHEN dir=1 THEN 'receive' ELSE 'pay' END,'expectedAmount',expected_amt::text,
  'invoicedAmount',inv_amt::text,'variance',var_amt::text,'initialStatus',init_status,'changed',changed);
END$$;

CREATE FUNCTION settlement_data.p46_received_gas_bill_view(catalog uuid,doc_id uuid,context uuid,as_of timestamptz) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'matchId',m.id,'product','physical_gas','sourceId',m.bill_id,'tradeId',b.trade_id,
   'sourceLabel',CASE b.ordinal WHEN 1 THEN 'Monthly bill' ELSE 'Adjustment note '||(b.ordinal-1) END,
   'serviceMonth',b.month,'direction',CASE WHEN m.direction=1 THEN 'receive' ELSE 'pay' END,
   'expectedAmount',trim_scale(m.expected_amount)::text,'invoicedAmount',trim_scale(m.invoiced_amount)::text,
   'variance',trim_scale(m.variance)::text,'initialStatus',m.initial_status,'reason',m.reason,'evidence',m.evidence,
   'effectiveAt',settlement_data.instant_text(m.effective_at)) ORDER BY b.trade_id,b.ordinal,m.direction,m.id),'[]')
 FROM settlement_data.received_document_gas_bill_matches m
 JOIN trading.gas_bills b ON(b.catalog_id,b.id)=(m.catalog_id,m.bill_id)
 WHERE(m.catalog_id,m.received_document_id)=(catalog,doc_id)
  AND security.ppa_visible_at(catalog,m.publication_order,m.effective_at,context,as_of)
$$;

CREATE FUNCTION settlement_data.p46_received_gas_bill_find(catalog uuid,doc_id uuid,match_ref uuid,context uuid,as_of timestamptz) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('matchId',m.id,'initialStatus',m.initial_status,'effectiveAt',settlement_data.instant_text(m.effective_at))
 FROM settlement_data.received_document_gas_bill_matches m
 WHERE(m.catalog_id,m.received_document_id,m.id)=(catalog,doc_id,match_ref)
  AND (context IS NULL OR security.ppa_visible_at(catalog,m.publication_order,m.effective_at,context,as_of))
$$;

-- =============================================================================
-- Adapter 2: gas_storage (trading.gas_storage_settlements)
-- =============================================================================
CREATE FUNCTION settlement_data.p46_received_gas_storage_match(
 doc settlement_data.received_documents,body jsonb,actor uuid,at_time timestamptz,context uuid,publication integer) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE fields text[]=ARRAY['receivedDocumentId','product','settlementId','invoicedAmount','initialStatus','reason','evidence'];
 settle_ref uuid;inv_amt numeric;init_status text;reason_text text;ev_text text;
 s trading.gas_storage_settlements;h trading.gas_storage_contracts;tr trading.gas_storage_trade_revisions;
 dir integer;expected_amt numeric;var_amt numeric;ag_code text;
 existing settlement_data.received_document_gas_storage_matches;
 canonical jsonb;f_hash bytea;match_id uuid;changed boolean=false;BEGIN
 IF NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'settlementId')<>'string'
  OR jsonb_typeof(body->'invoicedAmount')<>'string' OR jsonb_typeof(body->'initialStatus')<>'string'
  OR jsonb_typeof(body->'reason') NOT IN('string','null') OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'received_match_input';END IF;

 settle_ref=settlement_data.parse_non_empty_uuid(body->>'settlementId','received_match_input');
 inv_amt=settlement_data.parse_bounded_numeric(body->>'invoicedAmount','received_match_input');
 init_status=body->>'initialStatus';
 reason_text=CASE WHEN body->>'reason' IS NOT NULL THEN btrim(body->>'reason') END;
 IF reason_text='' THEN reason_text=NULL;END IF;
 ev_text=btrim(body->>'evidence');

 IF init_status NOT IN('matched','variance_accepted','disputed')
  OR (reason_text IS NOT NULL AND length(reason_text)>500)
  OR length(ev_text) NOT BETWEEN 1 AND 500
 THEN RAISE EXCEPTION 'received_match_input';END IF;

 SELECT * INTO s FROM trading.gas_storage_settlements gs
  WHERE(gs.catalog_id,gs.id)=(doc.catalog_id,settle_ref)
   AND security.ppa_visible_at(doc.catalog_id,gs.publication_order,gs.effective_at,context,at_time);
 IF s.id IS NULL THEN RAISE EXCEPTION 'received_match_source_unavailable';END IF;

 SELECT * INTO STRICT h FROM trading.gas_storage_contracts c WHERE(c.catalog_id,c.instrument_id)=(doc.catalog_id,s.instrument_id);
 IF trading.gas_storage_readable(h) IS NOT TRUE THEN RAISE EXCEPTION 'received_match_source_unavailable';END IF;
 SELECT * INTO tr FROM trading.gas_storage_trade_revisions r
  WHERE(r.catalog_id,r.instrument_id)=(doc.catalog_id,s.instrument_id)
   AND security.ppa_visible_at(doc.catalog_id,r.publication_order,r.effective_at,context,at_time)
  ORDER BY r.revision DESC LIMIT 1;
 IF tr.trade_id IS NULL OR (tr.legal_entity_id,tr.counterparty_id)<>(doc.legal_entity_id,doc.counterparty_id)
 THEN RAISE EXCEPTION 'received_match_party_mismatch';END IF;

 IF (h.reference_catalog_id,h.reference_revision_id,h.currency_code)<>(doc.reference_catalog_id,doc.reference_revision_id,doc.currency_code)
 THEN RAISE EXCEPTION 'received_document_currency_mismatch';END IF;
 IF doc.service_month IS NOT NULL AND s.month_start<>doc.service_month THEN RAISE EXCEPTION 'received_match_scope_mismatch';END IF;
 IF doc.agreement_code IS NOT NULL THEN
  ag_code=security.settlement_agreement_code(doc.catalog_id,tr.trade_id,tr.revision,context,at_time);
  IF ag_code IS DISTINCT FROM doc.agreement_code THEN RAISE EXCEPTION 'received_match_scope_mismatch';END IF;
 END IF;

 IF NOT settlement_data.fits_exact_number(s.adjustment) THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 dir=settlement_data.gas_storage_settlement_direction(s.catalog_id,s.instrument_id,s.month_start);
 expected_amt=trim_scale(s.adjustment);
 var_amt=trim_scale(inv_amt-expected_amt);
 IF NOT settlement_data.fits_exact_number(var_amt) THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 IF var_amt<>0 AND init_status='matched' THEN RAISE EXCEPTION 'received_match_variance_review_required';END IF;
 IF init_status<>'matched' AND reason_text IS NULL THEN RAISE EXCEPTION 'received_match_reason_required';END IF;

 canonical=jsonb_build_object('op','match_gas_storage_v1','docId',doc.id,'settlementId',s.id,'direction',dir,
  'expectedAmount',expected_amt::text,'invoicedAmount',inv_amt::text,'initialStatus',init_status,
  'reason',reason_text,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 SELECT * INTO existing FROM settlement_data.received_document_gas_storage_matches m
  WHERE(m.catalog_id,m.received_document_id,m.settlement_id)=(doc.catalog_id,doc.id,s.id);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN RAISE EXCEPTION 'received_match_duplicate';END IF;
  match_id=existing.id;changed=false;
 ELSE
  IF EXISTS(SELECT FROM settlement_data.received_document_gas_storage_matches other
   WHERE(other.catalog_id,other.settlement_id)=(doc.catalog_id,s.id)
    AND settlement_data.received_match_current_status(
     other.catalog_id,other.received_document_id,'gas_storage',other.id,other.initial_status,context,at_time)
     NOT IN('resolved_rejected','resolved_superseded'))
  THEN RAISE EXCEPTION 'received_match_already_claimed';END IF;

  match_id=gen_random_uuid();
  INSERT INTO settlement_data.received_document_gas_storage_matches VALUES(
   doc.catalog_id,match_id,doc.id,s.id,s.instrument_id,s.month_start,s.revision,dir,
   expected_amt,inv_amt,var_amt,init_status,reason_text,ev_text,actor,publication,at_time,f_hash);
  changed=true;
 END IF;

 RETURN jsonb_build_object('matchId',match_id,'receivedDocumentId',doc.id,'product','gas_storage','sourceId',s.id,
  'direction',CASE WHEN dir=1 THEN 'receive' ELSE 'pay' END,'expectedAmount',expected_amt::text,
  'invoicedAmount',inv_amt::text,'variance',var_amt::text,'initialStatus',init_status,'changed',changed);
END$$;

CREATE FUNCTION settlement_data.p46_received_gas_storage_view(catalog uuid,doc_id uuid,context uuid,as_of timestamptz) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'matchId',m.id,'product','gas_storage','sourceId',m.settlement_id,'instrumentId',m.instrument_id,
   'tradeId',(SELECT tr.trade_id FROM trading.gas_storage_trade_revisions tr
     WHERE(tr.catalog_id,tr.instrument_id)=(m.catalog_id,m.instrument_id)
      AND security.ppa_visible_at(catalog,tr.publication_order,tr.effective_at,context,as_of)
     ORDER BY tr.revision DESC LIMIT 1),
   'sourceLabel',CASE m.settlement_revision WHEN 1 THEN 'Storage settlement' ELSE 'Storage adjustment '||(m.settlement_revision-1) END,
   'serviceMonth',m.month_start,'direction',CASE WHEN m.direction=1 THEN 'receive' ELSE 'pay' END,
   'expectedAmount',trim_scale(m.expected_amount)::text,'invoicedAmount',trim_scale(m.invoiced_amount)::text,
   'variance',trim_scale(m.variance)::text,'initialStatus',m.initial_status,'reason',m.reason,'evidence',m.evidence,
   'effectiveAt',settlement_data.instant_text(m.effective_at)) ORDER BY m.month_start,m.settlement_revision,m.id),'[]')
 FROM settlement_data.received_document_gas_storage_matches m
 WHERE(m.catalog_id,m.received_document_id)=(catalog,doc_id)
  AND security.ppa_visible_at(catalog,m.publication_order,m.effective_at,context,as_of)
$$;

CREATE FUNCTION settlement_data.p46_received_gas_storage_find(catalog uuid,doc_id uuid,match_ref uuid,context uuid,as_of timestamptz) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('matchId',m.id,'initialStatus',m.initial_status,'effectiveAt',settlement_data.instant_text(m.effective_at))
 FROM settlement_data.received_document_gas_storage_matches m
 WHERE(m.catalog_id,m.received_document_id,m.id)=(catalog,doc_id,match_ref)
  AND (context IS NULL OR security.ppa_visible_at(catalog,m.publication_order,m.effective_at,context,as_of))
$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'settlement_data.p46_received_gas_bill_match(settlement_data.received_documents,jsonb,uuid,timestamptz,uuid,integer)',
  'settlement_data.p46_received_gas_bill_view(uuid,uuid,uuid,timestamptz)',
  'settlement_data.p46_received_gas_bill_find(uuid,uuid,uuid,uuid,timestamptz)',
  'settlement_data.p46_received_gas_storage_match(settlement_data.received_documents,jsonb,uuid,timestamptz,uuid,integer)',
  'settlement_data.p46_received_gas_storage_view(uuid,uuid,uuid,timestamptz)',
  'settlement_data.p46_received_gas_storage_find(uuid,uuid,uuid,uuid,timestamptz)']::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;

INSERT INTO settlement_data.received_document_match_adapters VALUES
 ('physical_gas','Physical gas',1,
  'settlement_data.p46_received_gas_bill_match(settlement_data.received_documents,jsonb,uuid,timestamptz,uuid,integer)',
  'settlement_data.p46_received_gas_bill_view(uuid,uuid,uuid,timestamptz)',
  'settlement_data.p46_received_gas_bill_find(uuid,uuid,uuid,uuid,timestamptz)'),
 ('gas_storage','Gas storage',2,
  'settlement_data.p46_received_gas_storage_match(settlement_data.received_documents,jsonb,uuid,timestamptz,uuid,integer)',
  'settlement_data.p46_received_gas_storage_view(uuid,uuid,uuid,timestamptz)',
  'settlement_data.p46_received_gas_storage_find(uuid,uuid,uuid,uuid,timestamptz)');
COMMIT;
