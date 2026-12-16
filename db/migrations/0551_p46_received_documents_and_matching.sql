-- module: core
-- D607: Shared P46 Phase E received counterparty/operator documents, polymorphic
-- product matching adapter registry, and immutable dispute/resolution ledger.
-- Core contains zero commodity switches or product-specific foreign keys; each
-- product module registers its own typed match table and adapter functions.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Opt-in permissions and role for received invoice recording, matching and dispute
-- resolution. Existing roles and principals gain no write authority automatically;
-- ReadSettlementStatements readers may inspect received documents and matches.
INSERT INTO security.permissions VALUES('RecordReceivedSettlements'),('ResolveSettlementDisputes');
INSERT INTO security.roles(id,code,name) VALUES(gen_random_uuid(),'settlement_matcher','Received settlement matching and disputes');
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r
 CROSS JOIN unnest(ARRAY[
  'ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings',
  'ReadSettlementStatements','RecordReceivedSettlements','ResolveSettlementDisputes']) p
 WHERE r.code='settlement_matcher';

-- Registered P46 Phase E received-document product match adapters.
-- Canonical text signatures avoid pg_upgrade-blocking regprocedure columns and
-- are verified on insert and dispatch via settlement_data.adapter_call_name.
CREATE TABLE settlement_data.received_document_match_adapters(
 product text PRIMARY KEY CHECK(product=ANY(desk.products())),
 display_label text NOT NULL CHECK(display_label=btrim(display_label) AND length(display_label) BETWEEN 1 AND 80),
 sort_order integer NOT NULL CHECK(sort_order BETWEEN 1 AND 1000),
 match_fn text NOT NULL,
 view_matches_fn text NOT NULL,
 find_match_fn text NOT NULL
);

CREATE FUNCTION settlement_data.validate_received_match_adapter() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 PERFORM settlement_data.adapter_call_name(NEW.match_fn,
  'doc settlement_data.received_documents, body jsonb, actor uuid, at_time timestamp with time zone, context uuid, publication integer',
  'jsonb'::regtype);
 PERFORM settlement_data.adapter_call_name(NEW.view_matches_fn,
  'catalog uuid, doc_id uuid, context uuid, as_of timestamp with time zone',
  'jsonb'::regtype);
 PERFORM settlement_data.adapter_call_name(NEW.find_match_fn,
  'catalog uuid, doc_id uuid, match_ref uuid, context uuid, as_of timestamp with time zone',
  'jsonb'::regtype);
 RETURN NEW;
END$$;
CREATE TRIGGER validate_received_match_adapter BEFORE INSERT ON settlement_data.received_document_match_adapters
 FOR EACH ROW EXECUTE FUNCTION settlement_data.validate_received_match_adapter();

-- Immutable received counterparty or service-vendor invoice/credit/net-statement header.
-- Agreement and service month are optional so non-agreement service vendors (storage
-- operators, freight, pipelines) never require a fictitious commodity agreement.
CREATE TABLE settlement_data.received_documents(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL,
 counterparty_id uuid NOT NULL,
 counterparty_revision integer NOT NULL,
 agreement_code ref_data.code,
 agreement_id uuid,
 service_month date CHECK(service_month IS NULL OR (isfinite(service_month) AND extract(day FROM service_month)=1)),
 counterparty_reference text NOT NULL CHECK(counterparty_reference=btrim(counterparty_reference) AND length(counterparty_reference) BETWEEN 1 AND 128),
 document_kind text NOT NULL CHECK(document_kind IN('invoice','credit_note','net_statement')),
 invoice_date date NOT NULL CHECK(isfinite(invoice_date)),
 due_date date NOT NULL CHECK(isfinite(due_date) AND due_date>=invoice_date),
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 currency_code ref_data.code NOT NULL,
 invoiced_amount ref_data.exact_number NOT NULL CHECK(invoiced_amount<>0 AND scale(trim_scale(invoiced_amount))<=18),
 attachment_digest text CHECK(attachment_digest IS NULL OR attachment_digest ~ '^[0-9a-f]{64}$'),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,legal_entity_id,counterparty_id,counterparty_reference),
 CHECK((agreement_code IS NULL)=(agreement_id IS NULL)),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,counterparty_id,counterparty_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,agreement_id,agreement_code) REFERENCES desk.agreements(catalog_id,id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Append-only dispute and resolution revisions over a product match line.
-- Disputes never mutate native commercial determinations, trade bills or storage settlements.
CREATE TABLE settlement_data.received_document_disputes(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 received_document_id uuid NOT NULL,
 product text NOT NULL REFERENCES settlement_data.received_document_match_adapters(product),
 match_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 1000),
 previous_id uuid,
 status text NOT NULL CHECK(status IN('disputed','variance_accepted','resolved_rejected','resolved_superseded')),
 reason text NOT NULL CHECK(reason=btrim(reason) AND length(reason) BETWEEN 1 AND 500),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,received_document_id,product,match_id,revision),
 UNIQUE(catalog_id,received_document_id,product,match_id,id),
 UNIQUE(catalog_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 FOREIGN KEY(catalog_id,received_document_id) REFERENCES settlement_data.received_documents(catalog_id,id),
 FOREIGN KEY(catalog_id,received_document_id,product,match_id,previous_id)
  REFERENCES settlement_data.received_document_disputes(catalog_id,received_document_id,product,match_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Table-level integrity guard: every dispute row must reference an actual match row
-- in the registered product adapter, form a contiguous revision chain, preserve
-- monotonic effective_at, and obey the legal status transition state machine.
CREATE FUNCTION settlement_data.guard_received_dispute() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE adapter settlement_data.received_document_match_adapters;fn_call text;
 found_match jsonb;prev settlement_data.received_document_disputes;prev_status text;BEGIN
 SELECT * INTO adapter FROM settlement_data.received_document_match_adapters a WHERE a.product=NEW.product;
 IF adapter.product IS NULL THEN RAISE EXCEPTION 'received_match_product';END IF;
 fn_call=settlement_data.adapter_call_name(adapter.find_match_fn,
  'catalog uuid, doc_id uuid, match_ref uuid, context uuid, as_of timestamp with time zone','jsonb'::regtype);
 EXECUTE format('SELECT %s($1,$2,$3,$4,$5)',fn_call) INTO found_match
  USING NEW.catalog_id,NEW.received_document_id,NEW.match_id,NULL::uuid,NULL::timestamptz;
 IF found_match IS NULL OR NEW.effective_at<(found_match->>'effectiveAt')::timestamptz
 THEN RAISE EXCEPTION 'received_dispute_match_unavailable';END IF;
 IF NEW.revision=1 THEN
  prev_status=found_match->>'initialStatus';
 ELSE
  SELECT * INTO prev FROM settlement_data.received_document_disputes d
   WHERE(d.catalog_id,d.received_document_id,d.product,d.match_id,d.id)=
    (NEW.catalog_id,NEW.received_document_id,NEW.product,NEW.match_id,NEW.previous_id);
  IF prev.id IS NULL OR prev.revision<>NEW.revision-1 OR NEW.effective_at<prev.effective_at
  THEN RAISE EXCEPTION 'received_dispute_stale';END IF;
  prev_status=prev.status;
 END IF;
 IF prev_status IN('resolved_rejected','resolved_superseded') THEN RAISE EXCEPTION 'received_dispute_terminal';END IF;
 IF prev_status=NEW.status THEN RAISE EXCEPTION 'received_dispute_transition';END IF;
 IF prev_status IN('matched','variance_accepted') AND NEW.status<>'disputed' THEN RAISE EXCEPTION 'received_dispute_transition';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER guard_received_dispute BEFORE INSERT ON settlement_data.received_document_disputes
 FOR EACH ROW EXECUTE FUNCTION settlement_data.guard_received_dispute();

-- D238 command idempotency receipts for received document recording, matching and disputes.
CREATE TABLE settlement_data.received_document_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,
 action text NOT NULL CHECK(action IN('record','match','dispute')),
 permission text NOT NULL REFERENCES security.permissions(code),
 command_hash bytea NOT NULL,
 outcome jsonb NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'settlement_data.received_document_match_adapters',
  'settlement_data.received_documents',
  'settlement_data.received_document_disputes',
  'settlement_data.received_document_commands'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

CREATE FUNCTION settlement_data.require_received_reader(catalog uuid) RETURNS timestamptz
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTradeParties') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 deadline=least(
  security.authority_until('ReadMarketData'),
  security.authority_until('ReadTrades'),
  security.authority_until('ReadTradeParties'),
  security.authority_until('ReadSettlementStatements'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 RETURN deadline;
END$$;

CREATE FUNCTION settlement_data.require_received_writer(catalog uuid,permission text,expected_until timestamptz DEFAULT NULL)
 RETURNS TABLE(actor_id uuid,deadline timestamptz)
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE rd timestamptz;wd timestamptz;actor uuid;ctx_id uuid;BEGIN
 rd=settlement_data.require_received_reader(catalog);
 IF permission NOT IN('RecordReceivedSettlements','ResolveSettlementDisputes')
  OR security.trading_access(catalog,permission) IS NOT TRUE
 THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 wd=least(rd,security.authority_until(permission));
 IF wd IS NULL OR clock_timestamp()>=wd OR (expected_until IS NOT NULL AND clock_timestamp()>=expected_until)
 THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 IF security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 SELECT q.id,q.actor_id INTO ctx_id,actor FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL OR EXISTS(SELECT 1 FROM automation.pilot_run_contexts b WHERE b.context_id=ctx_id)
 THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 RETURN QUERY SELECT actor,wd;
END$$;

CREATE FUNCTION settlement_data.parse_iso_date(val text,err_code text) RETURNS date
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE parsed date;BEGIN
 IF val IS NULL OR val !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' THEN RAISE EXCEPTION '%',err_code;END IF;
 parsed=val::date;
 IF NOT isfinite(parsed) OR to_char(parsed,'YYYY-MM-DD')<>val THEN RAISE EXCEPTION '%',err_code;END IF;
 RETURN parsed;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION '%',err_code;
END$$;

CREATE FUNCTION settlement_data.parse_non_empty_uuid(val text,err_code text) RETURNS uuid
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE parsed uuid;BEGIN
 IF val IS NULL OR val !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
 THEN RAISE EXCEPTION '%',err_code;END IF;
 parsed=val::uuid;
 IF parsed='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION '%',err_code;END IF;
 RETURN parsed;
EXCEPTION WHEN invalid_text_representation THEN
 RAISE EXCEPTION '%',err_code;
END$$;

CREATE FUNCTION settlement_data.parse_bounded_numeric(val text,err_code text) RETURNS numeric
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE parsed numeric;BEGIN
 IF val IS NULL OR length(val)>80 OR val !~ '^-?[0-9]+(\.[0-9]+)?$' THEN RAISE EXCEPTION '%',err_code;END IF;
 parsed=trim_scale(val::numeric);
 IF NOT settlement_data.fits_exact_number(parsed) THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 RETURN parsed;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION '%',err_code;
END$$;

-- Helper returning latest dispute status for a match line (optionally filtered to a D375 view).
CREATE FUNCTION settlement_data.received_match_current_status(
 catalog uuid,doc_id uuid,prod text,match_ref uuid,initial_status text,context uuid DEFAULT NULL,as_of timestamptz DEFAULT NULL) RETURNS text
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce((
  SELECT d.status FROM settlement_data.received_document_disputes d
  WHERE(d.catalog_id,d.received_document_id,d.product,d.match_id)=(catalog,doc_id,prod,match_ref)
   AND (context IS NULL OR security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of))
  ORDER BY d.revision DESC LIMIT 1),initial_status)
$$;

-- Record an immutable received counterparty or service-vendor invoice/credit/net-statement.
CREATE FUNCTION security.record_received_document(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;deadline timestamptz;
 fields text[]=ARRAY['legalEntityId','counterpartyId','agreementCode','serviceMonth','counterpartyReference',
  'documentKind','invoiceDate','dueDate','currency','invoicedAmount','attachmentDigest','evidence'];
 entity_id uuid;party_id uuid;ag_code text;svc_month date;cp_ref text;doc_kind text;
 inv_date date;due_dt date;curr jsonb;ref_cat uuid;ref_rev uuid;curr_code text;
 amt numeric;att_digest text;ev_text text;
 ent trading.legal_entities;cp trading.counterparties;ag desk.agreements;
 canonical jsonb;f_hash bytea;cmd_hash bytea;
 prior settlement_data.received_document_commands;existing settlement_data.received_documents;
 pub integer;doc_id uuid;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements');
 actor=auth.actor_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'legalEntityId')<>'string' OR jsonb_typeof(body->'counterpartyId')<>'string'
  OR jsonb_typeof(body->'agreementCode') NOT IN('string','null')
  OR jsonb_typeof(body->'serviceMonth') NOT IN('string','null')
  OR jsonb_typeof(body->'counterpartyReference')<>'string'
  OR jsonb_typeof(body->'documentKind')<>'string'
  OR jsonb_typeof(body->'invoiceDate')<>'string' OR jsonb_typeof(body->'dueDate')<>'string'
  OR jsonb_typeof(body->'currency')<>'object' OR NOT (body->'currency') ?& ARRAY['catalogId','revisionId','code']
  OR (body->'currency')-ARRAY['catalogId','revisionId','code']<>'{}'
  OR jsonb_typeof(body->'currency'->'catalogId')<>'string'
  OR jsonb_typeof(body->'currency'->'revisionId')<>'string'
  OR jsonb_typeof(body->'currency'->'code')<>'string'
  OR jsonb_typeof(body->'invoicedAmount')<>'string'
  OR jsonb_typeof(body->'attachmentDigest') NOT IN('string','null')
  OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'received_document_input';END IF;

 entity_id=settlement_data.parse_non_empty_uuid(body->>'legalEntityId','received_document_input');
 party_id=settlement_data.parse_non_empty_uuid(body->>'counterpartyId','received_document_input');
 ag_code=CASE WHEN body->>'agreementCode' IS NOT NULL THEN btrim(body->>'agreementCode') END;
 IF ag_code='' THEN ag_code=NULL;END IF;
 svc_month=CASE WHEN body->>'serviceMonth' IS NOT NULL THEN settlement_data.parse_iso_date(body->>'serviceMonth','received_document_input') END;
 cp_ref=btrim(body->>'counterpartyReference');
 doc_kind=body->>'documentKind';
 inv_date=settlement_data.parse_iso_date(body->>'invoiceDate','received_document_input');
 due_dt=settlement_data.parse_iso_date(body->>'dueDate','received_document_input');
 curr=body->'currency';
 ref_cat=settlement_data.parse_non_empty_uuid(curr->>'catalogId','received_document_input');
 ref_rev=settlement_data.parse_non_empty_uuid(curr->>'revisionId','received_document_input');
 curr_code=btrim(curr->>'code');
 amt=settlement_data.parse_bounded_numeric(body->>'invoicedAmount','received_document_input');
 att_digest=CASE WHEN body->>'attachmentDigest' IS NOT NULL THEN lower(btrim(body->>'attachmentDigest')) END;
 IF att_digest='' THEN att_digest=NULL;END IF;
 ev_text=btrim(body->>'evidence');

 IF length(cp_ref) NOT BETWEEN 1 AND 128
  OR doc_kind NOT IN('invoice','credit_note','net_statement')
  OR due_dt<inv_date
  OR (svc_month IS NOT NULL AND extract(day FROM svc_month)<>1)
  OR amt=0
  OR (att_digest IS NOT NULL AND att_digest !~ '^[0-9a-f]{64}$')
  OR length(ev_text) NOT BETWEEN 1 AND 500
 THEN RAISE EXCEPTION 'received_document_input';END IF;

 canonical=jsonb_build_object('op','record_received_v1','legalEntityId',entity_id,'counterpartyId',party_id,
  'agreementCode',ag_code,'serviceMonth',svc_month,'counterpartyReference',cp_ref,'documentKind',doc_kind,
  'invoiceDate',inv_date,'dueDate',due_dt,'currency',jsonb_build_array(ref_cat,ref_rev,curr_code),
  'invoicedAmount',amt::text,'attachmentDigest',att_digest,'evidence',ev_text,
  'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=f_hash;

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements',deadline);

 SELECT * INTO prior FROM settlement_data.received_document_commands r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'record' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'received_document_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'received_document_context';END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_cat,ref_rev) IS NOT TRUE
  OR NOT EXISTS(SELECT FROM ref_data.currencies c WHERE(c.catalog_id,c.revision_id,c.code)=(ref_cat,ref_rev,curr_code))
 THEN RAISE EXCEPTION 'received_document_currency';END IF;

 SELECT * INTO ent FROM trading.legal_entities e
  WHERE(e.catalog_id,e.id)=(catalog,entity_id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,at_time)
  ORDER BY e.revision DESC LIMIT 1;
 SELECT * INTO cp FROM trading.counterparties p
  WHERE(p.catalog_id,p.id)=(catalog,party_id) AND security.ppa_visible_at(catalog,p.publication_order,p.effective_at,context,at_time)
  ORDER BY p.revision DESC LIMIT 1;
 IF ent.id IS NULL OR cp.id IS NULL THEN RAISE EXCEPTION 'received_document_party';END IF;

 IF ag_code IS NOT NULL THEN
  SELECT * INTO ag FROM desk.agreements a
   WHERE(a.catalog_id,a.code)=(catalog,ag_code)
    AND a.legal_entity_id=entity_id AND a.counterparty_id=party_id
    AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
   ORDER BY a.revision DESC LIMIT 1;
  IF ag.id IS NULL THEN RAISE EXCEPTION 'received_document_agreement';END IF;
 END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing FROM settlement_data.received_documents d
  WHERE(d.catalog_id,d.legal_entity_id,d.counterparty_id,d.counterparty_reference)=(catalog,entity_id,party_id,cp_ref);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN RAISE EXCEPTION 'received_document_duplicate';END IF;
  doc_id=existing.id;changed=false;
 ELSE
  doc_id=gen_random_uuid();
  INSERT INTO settlement_data.received_documents VALUES(
   catalog,doc_id,ent.id,ent.revision,cp.id,cp.revision,ag.code,ag.id,svc_month,
   cp_ref,doc_kind,inv_date,due_dt,ref_cat,ref_rev,curr_code,amt,att_digest,ev_text,actor,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('id',doc_id,'counterpartyReference',cp_ref,'changed',changed);
 INSERT INTO settlement_data.received_document_commands VALUES(catalog,actor,operation,'record','RecordReceivedSettlements',cmd_hash,outcome,pub,at_time);
 PERFORM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements',deadline);
 RETURN outcome;
END$$;

-- Match a line on a received counterparty/operator document against an authoritative
-- native obligation through its registered product adapter.
CREATE FUNCTION security.match_received_document(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;deadline timestamptz;
 doc_id uuid;prod text;inv_amt numeric;reason_text text;ev_text text;norm_body jsonb;
 adapter settlement_data.received_document_match_adapters;
 doc settlement_data.received_documents;prior settlement_data.received_document_commands;
 cmd_hash bytea;pub integer;fn_call text;res jsonb;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements');
 actor=auth.actor_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR jsonb_typeof(body->'receivedDocumentId')<>'string'
  OR jsonb_typeof(body->'product')<>'string'
  OR jsonb_typeof(body->'invoicedAmount')<>'string'
  OR jsonb_typeof(body->'initialStatus')<>'string'
  OR jsonb_typeof(body->'reason') NOT IN('string','null')
  OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'received_match_input';END IF;

 doc_id=settlement_data.parse_non_empty_uuid(body->>'receivedDocumentId','received_match_input');
 prod=btrim(body->>'product');
 inv_amt=settlement_data.parse_bounded_numeric(body->>'invoicedAmount','received_match_input');
 reason_text=CASE WHEN body->>'reason' IS NOT NULL THEN btrim(body->>'reason') END;
 IF reason_text='' THEN reason_text=NULL;END IF;
 ev_text=btrim(body->>'evidence');
 IF prod='' OR length(ev_text) NOT BETWEEN 1 AND 500 THEN RAISE EXCEPTION 'received_match_input';END IF;

 norm_body=body||jsonb_build_object(
  'receivedDocumentId',doc_id::text,'product',prod,'invoicedAmount',inv_amt::text,
  'reason',reason_text,'evidence',ev_text);
 cmd_hash=sha256(convert_to(jsonb_build_object('op','match_received_v1','body',norm_body,'effectiveAt',settlement_data.instant_text(at_time))::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements',deadline);

 SELECT * INTO prior FROM settlement_data.received_document_commands r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'match' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'received_document_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'received_document_context';END IF;

 SELECT * INTO adapter FROM settlement_data.received_document_match_adapters a WHERE a.product=prod;
 IF adapter.product IS NULL THEN RAISE EXCEPTION 'received_match_product';END IF;

 SELECT * INTO doc FROM settlement_data.received_documents d
  WHERE(d.catalog_id,d.id)=(catalog,doc_id) AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,at_time);
 IF doc.id IS NULL THEN RAISE EXCEPTION 'received_document_unavailable';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 fn_call=settlement_data.adapter_call_name(adapter.match_fn,
  'doc settlement_data.received_documents, body jsonb, actor uuid, at_time timestamp with time zone, context uuid, publication integer',
  'jsonb'::regtype);
 EXECUTE format('SELECT %s($1,$2,$3,$4,$5,$6)',fn_call) INTO res USING doc,norm_body,actor,at_time,context,pub;

 outcome=res;
 INSERT INTO settlement_data.received_document_commands VALUES(catalog,actor,operation,'match','RecordReceivedSettlements',cmd_hash,outcome,pub,at_time);
 PERFORM settlement_data.require_received_writer(catalog,'RecordReceivedSettlements',deadline);
 RETURN outcome;
END$$;

-- Append an immutable dispute or resolution revision for a matched line.
-- Never mutates native commercial determinations, gas bills or storage settlements.
CREATE FUNCTION security.resolve_received_dispute(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;deadline timestamptz;
 fields text[]=ARRAY['receivedDocumentId','product','matchId','status','reason','evidence','expectedRevision'];
 doc_id uuid;prod text;match_ref uuid;next_status text;reason_text text;ev_text text;expected_rev integer;
 adapter settlement_data.received_document_match_adapters;doc settlement_data.received_documents;
 found_match jsonb;fn_call text;latest settlement_data.received_document_disputes;
 cur_status text;canonical jsonb;f_hash bytea;cmd_hash bytea;
 prior settlement_data.received_document_commands;
 pub integer;disp_id uuid;rev integer;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM settlement_data.require_received_writer(catalog,'ResolveSettlementDisputes');
 actor=auth.actor_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'receivedDocumentId')<>'string'
  OR jsonb_typeof(body->'product')<>'string'
  OR jsonb_typeof(body->'matchId')<>'string'
  OR jsonb_typeof(body->'status')<>'string'
  OR jsonb_typeof(body->'reason')<>'string'
  OR jsonb_typeof(body->'evidence')<>'string'
  OR jsonb_typeof(body->'expectedRevision')<>'number'
  OR (body->>'expectedRevision') !~ '^[0-9]{1,4}$'
 THEN RAISE EXCEPTION 'received_dispute_input';END IF;

 doc_id=settlement_data.parse_non_empty_uuid(body->>'receivedDocumentId','received_dispute_input');
 prod=btrim(body->>'product');
 match_ref=settlement_data.parse_non_empty_uuid(body->>'matchId','received_dispute_input');
 next_status=body->>'status';
 reason_text=btrim(body->>'reason');
 ev_text=btrim(body->>'evidence');
 expected_rev=(body->>'expectedRevision')::integer;

 IF next_status NOT IN('disputed','variance_accepted','resolved_rejected','resolved_superseded')
  OR length(reason_text) NOT BETWEEN 1 AND 500
  OR length(ev_text) NOT BETWEEN 1 AND 500
  OR expected_rev NOT BETWEEN 0 AND 1000
 THEN RAISE EXCEPTION 'received_dispute_input';END IF;

 canonical=jsonb_build_object('op','resolve_dispute_v1','receivedDocumentId',doc_id,'product',prod,'matchId',match_ref,
  'status',next_status,'reason',reason_text,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=sha256(convert_to((canonical||jsonb_build_object('expectedRevision',expected_rev))::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM settlement_data.require_received_writer(catalog,'ResolveSettlementDisputes',deadline);

 SELECT * INTO prior FROM settlement_data.received_document_commands r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'dispute' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'received_document_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'received_document_context';END IF;

 SELECT * INTO adapter FROM settlement_data.received_document_match_adapters a WHERE a.product=prod;
 IF adapter.product IS NULL THEN RAISE EXCEPTION 'received_match_product';END IF;

 SELECT * INTO doc FROM settlement_data.received_documents d
  WHERE(d.catalog_id,d.id)=(catalog,doc_id) AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,at_time);
 IF doc.id IS NULL THEN RAISE EXCEPTION 'received_document_unavailable';END IF;

 fn_call=settlement_data.adapter_call_name(adapter.find_match_fn,
  'catalog uuid, doc_id uuid, match_ref uuid, context uuid, as_of timestamp with time zone','jsonb'::regtype);
 EXECUTE format('SELECT %s($1,$2,$3,$4,$5)',fn_call) INTO found_match USING catalog,doc_id,match_ref,context,at_time;
 IF found_match IS NULL OR (found_match->>'effectiveAt')::timestamptz>at_time THEN RAISE EXCEPTION 'received_dispute_match_unavailable';END IF;

 SELECT * INTO latest FROM settlement_data.received_document_disputes d
  WHERE(d.catalog_id,d.received_document_id,d.product,d.match_id)=(catalog,doc_id,prod,match_ref)
  ORDER BY d.revision DESC LIMIT 1;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 IF latest.id IS NOT NULL AND latest.fact_hash=f_hash
  AND security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time) THEN
  disp_id=latest.id;rev=latest.revision;changed=false;
 ELSE
  IF expected_rev<>coalesce(latest.revision,0)
   OR (latest.id IS NOT NULL AND (latest.effective_at>at_time OR NOT security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time)))
  THEN RAISE EXCEPTION 'received_dispute_stale';END IF;
  cur_status=coalesce(latest.status,found_match->>'initialStatus');
  IF cur_status IN('resolved_rejected','resolved_superseded') THEN RAISE EXCEPTION 'received_dispute_terminal';END IF;
  IF cur_status=next_status THEN RAISE EXCEPTION 'received_dispute_transition';END IF;
  IF cur_status IN('matched','variance_accepted') AND next_status<>'disputed' THEN RAISE EXCEPTION 'received_dispute_transition';END IF;

  disp_id=gen_random_uuid();rev=coalesce(latest.revision,0)+1;
  INSERT INTO settlement_data.received_document_disputes VALUES(
   catalog,disp_id,doc_id,prod,match_ref,rev,latest.id,next_status,reason_text,ev_text,actor,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('id',disp_id,'receivedDocumentId',doc_id,'product',prod,'matchId',match_ref,
  'revision',rev,'status',next_status,'changed',changed);
 INSERT INTO settlement_data.received_document_commands VALUES(catalog,actor,operation,'dispute','ResolveSettlementDisputes',cmd_hash,outcome,pub,at_time);
 PERFORM settlement_data.require_received_writer(catalog,'ResolveSettlementDisputes',deadline);
 RETURN outcome;
END$$;

-- D375-visible read of received documents, their polymorphic typed product matches,
-- dispute revisions, and exact backend-computed reconciliation totals.
CREATE FUNCTION security.read_received_documents(
 catalog uuid,context uuid,as_of timestamptz,entity_ref uuid DEFAULT NULL,party_ref uuid DEFAULT NULL,
 service_month_filter date DEFAULT NULL,working_context boolean DEFAULT NULL) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;doc settlement_data.received_documents;
 adapter settlement_data.received_document_match_adapters;fn_call text;
 docs_json jsonb='[]';all_matches jsonb;prod_matches jsonb;enriched_matches jsonb;m jsonb;
 disputes_json jsonb;cur_status text;is_active boolean;
 matched_invoiced numeric;expected_total numeric;total_variance numeric;unallocated numeric;
 active_count integer;disputed_count integer;accepted_var_count integer;overallocated boolean;doc_state text;
 ent_name text;cp_name text;products_json jsonb;labels_json jsonb;editable boolean;BEGIN
 deadline=settlement_data.require_received_reader(catalog);
 IF context IS NULL OR as_of IS NULL OR NOT isfinite(as_of) OR as_of<timestamptz '0001-01-01 00:00:00+00'
  OR (service_month_filter IS NOT NULL AND (NOT isfinite(service_month_filter) OR extract(day FROM service_month_filter)<>1))
 THEN RAISE EXCEPTION 'received_document_input';END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'received_document_context';END IF;

 SELECT coalesce(jsonb_agg(a.product ORDER BY a.sort_order,a.product),'[]'),
  coalesce(jsonb_object_agg(a.product,a.display_label),'{}')
 INTO products_json,labels_json
 FROM settlement_data.received_document_match_adapters a;

 IF(SELECT count(*) FROM settlement_data.received_documents d
   WHERE d.catalog_id=catalog
    AND (entity_ref IS NULL OR d.legal_entity_id=entity_ref)
    AND (party_ref IS NULL OR d.counterparty_id=party_ref)
    AND (service_month_filter IS NULL OR d.service_month=service_month_filter)
    AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of))>500
 THEN RAISE EXCEPTION 'received_document_limit';END IF;

 FOR doc IN
  SELECT d.* FROM settlement_data.received_documents d
  WHERE d.catalog_id=catalog
   AND (entity_ref IS NULL OR d.legal_entity_id=entity_ref)
   AND (party_ref IS NULL OR d.counterparty_id=party_ref)
   AND (service_month_filter IS NULL OR d.service_month=service_month_filter)
   AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of)
  ORDER BY d.invoice_date DESC,d.counterparty_reference,d.id LOOP

  SELECT e.name INTO ent_name FROM trading.legal_entities e
   WHERE(e.catalog_id,e.id,e.revision)=(catalog,doc.legal_entity_id,doc.legal_entity_revision);
  SELECT p.name INTO cp_name FROM trading.counterparties p
   WHERE(p.catalog_id,p.id,p.revision)=(catalog,doc.counterparty_id,doc.counterparty_revision);

  all_matches='[]'::jsonb;
  FOR adapter IN SELECT * FROM settlement_data.received_document_match_adapters ORDER BY sort_order,product LOOP
   fn_call=settlement_data.adapter_call_name(adapter.view_matches_fn,
    'catalog uuid, doc_id uuid, context uuid, as_of timestamp with time zone','jsonb'::regtype);
   EXECUTE format('SELECT %s($1,$2,$3,$4)',fn_call) INTO prod_matches USING catalog,doc.id,context,as_of;
   all_matches=all_matches||coalesce(prod_matches,'[]'::jsonb);
  END LOOP;

  enriched_matches='[]'::jsonb;
  matched_invoiced=0;expected_total=0;active_count=0;disputed_count=0;accepted_var_count=0;

  FOR m IN SELECT value FROM jsonb_array_elements(all_matches) value LOOP
   SELECT coalesce(jsonb_agg(jsonb_build_object(
     'id',r.id,'revision',r.revision,'previousId',r.previous_id,'status',r.status,
     'reason',r.reason,'evidence',r.evidence,'effectiveAt',settlement_data.instant_text(r.effective_at))
     ORDER BY r.revision),'[]') INTO disputes_json
   FROM settlement_data.received_document_disputes r
   WHERE(r.catalog_id,r.received_document_id,r.product,r.match_id)=(catalog,doc.id,m->>'product',(m->>'matchId')::uuid)
    AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,as_of);

   cur_status=coalesce(disputes_json->(jsonb_array_length(disputes_json)-1)->>'status',m->>'initialStatus');
   is_active=cur_status NOT IN('resolved_rejected','resolved_superseded');

   IF is_active THEN
    active_count=active_count+1;
    matched_invoiced=matched_invoiced+(m->>'invoicedAmount')::numeric;
    expected_total=expected_total+(m->>'expectedAmount')::numeric;
    IF cur_status='disputed' THEN disputed_count=disputed_count+1;
    ELSIF cur_status='variance_accepted' THEN accepted_var_count=accepted_var_count+1;END IF;
   END IF;

   enriched_matches=enriched_matches||jsonb_build_array(
    m||jsonb_build_object('currentStatus',cur_status,'active',is_active,'disputes',disputes_json));
  END LOOP;

  total_variance=matched_invoiced-expected_total;
  unallocated=doc.invoiced_amount-matched_invoiced;
  overallocated=false;
  IF active_count>0 THEN
   IF doc.invoiced_amount<0 AND matched_invoiced<doc.invoiced_amount THEN overallocated=true;
   ELSIF doc.invoiced_amount>0 AND matched_invoiced>doc.invoiced_amount THEN overallocated=true;
   ELSIF doc.document_kind<>'net_statement' AND matched_invoiced<>0 AND sign(matched_invoiced)<>sign(doc.invoiced_amount) THEN overallocated=true;END IF;
  END IF;

  doc_state=CASE
   WHEN active_count=0 THEN 'unmatched'
   WHEN overallocated THEN 'overallocated'
   WHEN disputed_count>0 THEN 'disputed'
   WHEN unallocated<>0 THEN 'partially_matched'
   WHEN accepted_var_count>0 THEN 'variance_accepted'
   ELSE 'matched'
  END;

  docs_json=docs_json||jsonb_build_array(jsonb_build_object(
   'id',doc.id,
   'legalEntity',jsonb_build_object('id',doc.legal_entity_id,'revision',doc.legal_entity_revision,'name',ent_name),
   'counterparty',jsonb_build_object('id',doc.counterparty_id,'revision',doc.counterparty_revision,'name',cp_name),
   'agreementCode',doc.agreement_code,
   'serviceMonth',doc.service_month,
   'counterpartyReference',doc.counterparty_reference,
   'documentKind',doc.document_kind,
   'invoiceDate',doc.invoice_date,
   'dueDate',doc.due_date,
   'currency',jsonb_build_object('catalogId',doc.reference_catalog_id,'revisionId',doc.reference_revision_id,'code',doc.currency_code),
   'invoicedAmount',trim_scale(doc.invoiced_amount)::text,
   'attachmentDigest',doc.attachment_digest,
   'evidence',doc.evidence,
   'effectiveAt',settlement_data.instant_text(doc.effective_at),
   'totals',jsonb_build_object(
    'matchedInvoiced',trim_scale(matched_invoiced)::text,
    'expected',trim_scale(expected_total)::text,
    'variance',trim_scale(total_variance)::text,
    'unallocated',trim_scale(unallocated)::text),
   'state',doc_state,
   'matches',enriched_matches));
 END LOOP;

 editable=coalesce(working_context,security.current_write_context());
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 PERFORM settlement_data.require_received_reader(catalog);
 RETURN jsonb_build_object(
  'documents',docs_json,
  'products',products_json,
  'productLabels',labels_json,
  'canRecord',security.trading_access(catalog,'RecordReceivedSettlements') AND editable,
  'canResolveDisputes',security.trading_access(catalog,'ResolveSettlementDisputes') AND editable);
END$$;

-- Anti-oracle D375-aware command status lookup: checks historical visibility first
-- and hides records whose write permission is no longer held behind found=false.
CREATE FUNCTION security.received_document_command_status(catalog uuid,operation uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;actor uuid;prior settlement_data.received_document_commands;BEGIN
 deadline=settlement_data.require_received_reader(catalog);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'received_document_input';END IF;
 SELECT q.actor_id INTO actor FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO prior FROM settlement_data.received_document_commands r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF NOT FOUND
  OR (security.current_write_context() IS NOT TRUE AND NOT security.trading_visible(catalog,prior.publication_order,prior.effective_at))
  OR security.trading_access(catalog,prior.permission) IS NOT TRUE
 THEN
  PERFORM settlement_data.require_received_reader(catalog);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
  RETURN jsonb_build_object('found',false);
 END IF;
 deadline=least(deadline,security.authority_until(prior.permission));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 PERFORM settlement_data.require_received_reader(catalog);
 RETURN jsonb_build_object('found',true,'action',prior.action,'outcome',prior.outcome);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'settlement_data.validate_received_match_adapter()',
  'settlement_data.guard_received_dispute()',
  'settlement_data.require_received_reader(uuid)',
  'settlement_data.require_received_writer(uuid,text,timestamptz)',
  'settlement_data.parse_iso_date(text,text)',
  'settlement_data.parse_non_empty_uuid(text,text)',
  'settlement_data.parse_bounded_numeric(text,text)',
  'settlement_data.received_match_current_status(uuid,uuid,text,uuid,text,uuid,timestamptz)',
  'security.record_received_document(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.match_received_document(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.resolve_received_dispute(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.read_received_documents(uuid,uuid,timestamptz,uuid,uuid,date,boolean)',
  'security.received_document_command_status(uuid,uuid)']::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION
 security.record_received_document(uuid,uuid,jsonb,timestamptz,uuid),
 security.match_received_document(uuid,uuid,jsonb,timestamptz,uuid),
 security.resolve_received_dispute(uuid,uuid,jsonb,timestamptz,uuid),
 security.read_received_documents(uuid,uuid,timestamptz,uuid,uuid,date,boolean),
 security.received_document_command_status(uuid,uuid)
 TO openetrm_runtime;
COMMIT;
