-- F3: evidenced parcel costs and immutable determinations. Native quantity and
-- commercial document writers remain authoritative and require no finance right.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

INSERT INTO security.permissions VALUES('RecordParcelCosts');
INSERT INTO security.roles(id,code,name) VALUES
 ('a0000000-0000-0000-0000-000000000015','parcel_cost_recorder','Parcel cost source operator'),
 ('a0000000-0000-0000-0000-000000000016','parcel_cost_recorder_agent','Parcel cost source agent');
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r CROSS JOIN(VALUES('ReadMarketData'),('ReadTrades'),('ReadParcelCosts'),('RecordParcelCosts')) v(p)
 WHERE r.code IN('parcel_cost_recorder','parcel_cost_recorder_agent');
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r CROSS JOIN(VALUES('ReadPhysical'),('ReadRecInventory'),('ReadGasOwnedHoldings')) v(p)
 WHERE r.code='parcel_cost_recorder';
-- No existing role or principal gains the new operation right.
DO $upgrade$
DECLARE spec record;p record;source text;changed text;BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.guard_agent_roles()','efab6aa98096664c81516fd1f8676c75','trigger',false,NULL::text[],
   '{openetrm_security_owner=X/openetrm_security_owner}',
   '''a0000000-0000-0000-0000-000000000014'')','''a0000000-0000-0000-0000-000000000014'',''a0000000-0000-0000-0000-000000000016'')'),
  ('security.administration_directory()','8599528902b6449e1802a2dd7d75edeb','jsonb',true,NULL::text[],
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}',
   '''a0000000-0000-0000-0000-000000000014'')','''a0000000-0000-0000-0000-000000000014'',''a0000000-0000-0000-0000-000000000016'')'),
  ('security.apply_administration(jsonb)','c1d2913d44d6d278e9470d45bacdb1a1','jsonb',true,ARRAY['request'],
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}',
   '''parcel_cost_agent'']::text[]','''parcel_cost_agent'',''parcel_cost_recorder_agent'']::text[]')
 )v(signature,source_hash,result_type,definer,arg_names,acl,needle,replacement) LOOP
  SELECT f.*,l.lanname INTO p FROM pg_proc f JOIN pg_language l ON l.oid=f.prolang WHERE f.oid=to_regprocedure(spec.signature);
  IF NOT FOUND OR md5(p.prosrc) IS DISTINCT FROM spec.source_hash OR p.lanname<>'plpgsql'
   OR p.proowner<>'openetrm_security_owner'::regrole OR p.prosecdef IS DISTINCT FROM spec.definer
   OR p.prorettype<>spec.result_type::regtype OR p.prokind<>'f' OR p.proretset OR p.proisstrict OR p.proleakproof
   OR p.provolatile<>'v' OR p.proparallel<>'u' OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog']
   OR p.proargnames IS DISTINCT FROM spec.arg_names OR p.proargmodes IS NOT NULL OR p.proallargtypes IS NOT NULL OR p.provariadic<>0
   OR p.pronargs<>coalesce(cardinality(spec.arg_names),0)
   OR p.proargtypes IS DISTINCT FROM(CASE WHEN spec.arg_names IS NULL THEN ''::oidvector ELSE('jsonb'::regtype::oid::text)::oidvector END)
   OR p.pronargdefaults<>0 OR p.proargdefaults IS NOT NULL OR p.probin IS NOT NULL OR p.prosqlbody IS NOT NULL
   OR p.procost<>100 OR p.prorows<>0 OR p.prosupport<>0 OR p.protrftypes IS NOT NULL OR p.proacl IS DISTINCT FROM spec.acl::aclitem[]
  THEN RAISE EXCEPTION 'crude_cost_sources_upgrade: unexpected helper %',spec.signature;END IF;
  source=pg_get_functiondef(p.oid);
  IF length(source)-length(replace(source,spec.needle,''))<>length(spec.needle)
  THEN RAISE EXCEPTION 'crude_cost_sources_upgrade: unexpected helper %',spec.signature;END IF;
  changed=replace(source,spec.needle,spec.replacement);EXECUTE changed;
 END LOOP;
END$upgrade$;

ALTER TABLE accounting.book_source_participation
 ADD COLUMN invoice_id uuid,ADD COLUMN invoice_void_id uuid,
 ADD FOREIGN KEY(catalog_id,invoice_id) REFERENCES trading.crude_invoices(catalog_id,id),
 ADD FOREIGN KEY(catalog_id,invoice_void_id) REFERENCES trading.crude_invoice_voids(catalog_id,id),
 ADD CHECK(num_nonnulls(dispatch_id,invoice_id,invoice_void_id)<=1),
 DROP CONSTRAINT book_source_participation_catalog_id_enrollment_id_dispatch_key,
 ADD UNIQUE NULLS NOT DISTINCT(catalog_id,enrollment_id,dispatch_id,invoice_id,invoice_void_id);

CREATE FUNCTION accounting.append_crude_invoice_participation() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE e trading.crude_parcel_cost_enrollments;i trading.crude_invoices;n bigint;BEGIN
 PERFORM pg_advisory_xact_lock(730849102);
 IF TG_TABLE_NAME='crude_invoices' THEN i=NEW;
 ELSE SELECT * INTO STRICT i FROM trading.crude_invoices x WHERE(x.catalog_id,x.id)=(NEW.catalog_id,NEW.invoice_id);END IF;
 SELECT * INTO e FROM trading.crude_parcel_cost_enrollments x
  WHERE(x.catalog_id,x.receipt_id,x.purchase_trade_id)=(i.catalog_id,i.receipt_id,i.trade_id) AND i.slot=1;
 IF NOT FOUND THEN RETURN NULL;END IF;
 SELECT coalesce(max(generation),0)+1 INTO n FROM accounting.book_source_participation x WHERE(x.catalog_id,x.book_id)=(e.catalog_id,e.accounting_book_id);
 INSERT INTO accounting.book_source_participation(catalog_id,book_id,generation,enrollment_id,invoice_id,invoice_void_id)
 VALUES(e.catalog_id,e.accounting_book_id,n,e.id,CASE WHEN TG_TABLE_NAME='crude_invoices' THEN NEW.id END,
  CASE WHEN TG_TABLE_NAME='crude_invoice_voids' THEN NEW.id END);
 RETURN NULL;
END$$;
CREATE TRIGGER crude_cost_participation AFTER INSERT ON trading.crude_invoices FOR EACH ROW EXECUTE FUNCTION accounting.append_crude_invoice_participation();
CREATE TRIGGER crude_cost_participation AFTER INSERT ON trading.crude_invoice_voids FOR EACH ROW EXECUTE FUNCTION accounting.append_crude_invoice_participation();
-- The enrollment sentinel precedes existing invoice participation. This also
-- handles native documents issued before a new F3 enrollment, not just upgrades.
CREATE FUNCTION accounting.capture_crude_invoice_participation(catalog uuid,enrollment uuid) RETURNS void
LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE r record;n bigint;BEGIN
 PERFORM pg_advisory_xact_lock(730849102);
 FOR r IN
  SELECT e.catalog_id,e.accounting_book_id,e.id AS enrollment_id,i.id AS invoice_id,NULL::uuid AS void_id,v.publication_order,v.version
  FROM trading.crude_parcel_cost_enrollments e JOIN trading.crude_invoices i
   ON(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(e.catalog_id,e.receipt_id,e.purchase_trade_id,1)
  JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(i.catalog_id,i.id)
  WHERE(e.catalog_id,e.id)=(catalog,enrollment)
  UNION ALL
  SELECT e.catalog_id,e.accounting_book_id,e.id,NULL::uuid,w.id,v.publication_order,v.version
  FROM trading.crude_parcel_cost_enrollments e JOIN trading.crude_invoices i
   ON(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(e.catalog_id,e.receipt_id,e.purchase_trade_id,1)
  JOIN trading.crude_invoice_voids w ON(w.catalog_id,w.invoice_id)=(i.catalog_id,i.id)
  JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(w.catalog_id,w.id)
  WHERE(e.catalog_id,e.id)=(catalog,enrollment)
  ORDER BY publication_order,version
 LOOP
  IF EXISTS(SELECT 1 FROM accounting.book_source_participation p
   WHERE(p.catalog_id,p.enrollment_id)=(catalog,enrollment)
    AND p.invoice_id IS NOT DISTINCT FROM r.invoice_id AND p.invoice_void_id IS NOT DISTINCT FROM r.void_id)
  THEN CONTINUE;END IF;
  SELECT coalesce(max(generation),0)+1 INTO n FROM accounting.book_source_participation x WHERE(x.catalog_id,x.book_id)=(r.catalog_id,r.accounting_book_id);
  INSERT INTO accounting.book_source_participation(catalog_id,book_id,generation,enrollment_id,invoice_id,invoice_void_id)
  VALUES(r.catalog_id,r.accounting_book_id,n,r.enrollment_id,r.invoice_id,r.void_id);
 END LOOP;
END$$;
CREATE FUNCTION accounting.capture_enrolled_crude_invoices() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 PERFORM accounting.capture_crude_invoice_participation(NEW.catalog_id,NEW.enrollment_id);RETURN NULL;
END$$;
CREATE TRIGGER crude_cost_enrollment_participation AFTER INSERT ON accounting.book_source_participation
 FOR EACH ROW WHEN(NEW.dispatch_id IS NULL AND NEW.invoice_id IS NULL AND NEW.invoice_void_id IS NULL)
 EXECUTE FUNCTION accounting.capture_enrolled_crude_invoices();
-- Existing native evidence gains typed membership, not another native event or a
-- fictional financial determination. Existing generations and dispatch rows stay exact.
DO $$DECLARE e record;BEGIN
 FOR e IN SELECT catalog_id,id FROM trading.crude_parcel_cost_enrollments ORDER BY catalog_id,id LOOP
  PERFORM accounting.capture_crude_invoice_participation(e.catalog_id,e.id);
 END LOOP;
END$$;

CREATE TABLE accounting.crude_acquisition_evidence(
 catalog_id uuid NOT NULL,id uuid NOT NULL,enrollment_id uuid NOT NULL,revision integer NOT NULL CHECK(revision BETWEEN 1 AND 10000),
 previous_id uuid,receipt_id uuid NOT NULL,invoice_id uuid,void_id uuid,
 source_kind text NOT NULL CHECK(source_kind IN('receipt','invoice')),goods_coverage text NOT NULL CHECK(goods_coverage='goods_only_v1'),
 amount ref_data.exact_number NOT NULL CHECK(amount>=0 AND scale(trim_scale(amount))<=2),
 evidence text NOT NULL CHECK(length(evidence) BETWEEN 1 AND 500),effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,enrollment_id,revision),UNIQUE(catalog_id,enrollment_id,id),UNIQUE(catalog_id,enrollment_id,previous_id),
 CHECK((source_kind='invoice')=(invoice_id IS NOT NULL)),CHECK((revision=1)=(previous_id IS NULL)),
 FOREIGN KEY(catalog_id,enrollment_id) REFERENCES trading.crude_parcel_cost_enrollments(catalog_id,id),
 FOREIGN KEY(catalog_id,enrollment_id,previous_id) REFERENCES accounting.crude_acquisition_evidence(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,receipt_id) REFERENCES trading.crude_receipts(catalog_id,id),
 FOREIGN KEY(catalog_id,invoice_id) REFERENCES trading.crude_invoices(catalog_id,id),
 FOREIGN KEY(catalog_id,void_id) REFERENCES trading.crude_invoice_voids(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE accounting.crude_freight_coverage(
 catalog_id uuid NOT NULL,id uuid NOT NULL,enrollment_id uuid NOT NULL,mode text NOT NULL CHECK(mode IN('no_freight','selected_claims')),
 claim_count integer NOT NULL CHECK(claim_count BETWEEN 0 AND 100),evidence text NOT NULL CHECK(length(evidence) BETWEEN 1 AND 500),
 effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,enrollment_id),UNIQUE(catalog_id,enrollment_id,id),CHECK((mode='no_freight')=(claim_count=0)),
 FOREIGN KEY(catalog_id,enrollment_id) REFERENCES trading.crude_parcel_cost_enrollments(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE accounting.crude_freight_claims(
 catalog_id uuid NOT NULL,id uuid NOT NULL,enrollment_id uuid NOT NULL,coverage_id uuid NOT NULL,
 supplier_id uuid NOT NULL,supplier_revision integer NOT NULL,supplier_role text NOT NULL CHECK(supplier_role='service_vendor'),
 claim_key text NOT NULL CHECK(length(claim_key) BETWEEN 1 AND 128),service_key text NOT NULL CHECK(length(service_key) BETWEEN 1 AND 128),
 service_from ref_data.instant NOT NULL,service_to ref_data.instant NOT NULL CHECK(service_to>service_from),
 scope text NOT NULL CHECK(scope='incurred_inbound_owner_v1'),liability_evidence text NOT NULL CHECK(length(liability_evidence) BETWEEN 1 AND 500),
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,enrollment_id,id),UNIQUE(catalog_id,enrollment_id,supplier_id,claim_key),UNIQUE(catalog_id,enrollment_id,service_key),
 FOREIGN KEY(catalog_id,enrollment_id,coverage_id) REFERENCES accounting.crude_freight_coverage(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,supplier_id,supplier_revision) REFERENCES trading.counterparties(catalog_id,id,revision)
);
CREATE TABLE accounting.crude_freight_revisions(
 catalog_id uuid NOT NULL,id uuid NOT NULL,claim_id uuid NOT NULL,enrollment_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision=1),previous_id uuid CHECK(previous_id IS NULL),
 state text NOT NULL CHECK(state IN('estimate','actual')),amount ref_data.exact_number NOT NULL CHECK(amount>=0 AND scale(trim_scale(amount))<=2),
 supplier_id uuid NOT NULL,document_key text NOT NULL CHECK(length(document_key) BETWEEN 1 AND 128),
 document_revision text NOT NULL CHECK(length(document_revision) BETWEEN 1 AND 128),line_key text NOT NULL CHECK(length(line_key) BETWEEN 1 AND 128),
 evidence text NOT NULL CHECK(length(evidence) BETWEEN 1 AND 500),effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,claim_id,revision),UNIQUE(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,enrollment_id,claim_id) REFERENCES accounting.crude_freight_claims(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE UNIQUE INDEX crude_freight_actual_line ON accounting.crude_freight_revisions(catalog_id,supplier_id,document_key,line_key) WHERE state='actual';

CREATE TABLE accounting.crude_cost_determinations(
 catalog_id uuid NOT NULL,id uuid NOT NULL,enrollment_id uuid NOT NULL,revision integer NOT NULL CHECK(revision BETWEEN 1 AND 20000),
 previous_id uuid,plan_id uuid NOT NULL,acquisition_id uuid,freight_coverage_id uuid,
 source_version text NOT NULL CHECK(source_version~'^[0-9a-f]{64}$'),input jsonb NOT NULL,result jsonb NOT NULL,
 source_context_id uuid NOT NULL,source_known_at ref_data.instant NOT NULL,effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 CHECK(octet_length(input::text)<=4194304 AND octet_length(result::text)<=16777216),
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,enrollment_id,id),UNIQUE(catalog_id,enrollment_id,revision),UNIQUE(catalog_id,enrollment_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 FOREIGN KEY(catalog_id,enrollment_id) REFERENCES trading.crude_parcel_cost_enrollments(catalog_id,id),
 FOREIGN KEY(catalog_id,enrollment_id,previous_id) REFERENCES accounting.crude_cost_determinations(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,plan_id) REFERENCES trading.crude_parcel_allocation_plans(catalog_id,id),
 FOREIGN KEY(catalog_id,enrollment_id,acquisition_id) REFERENCES accounting.crude_acquisition_evidence(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,enrollment_id,freight_coverage_id) REFERENCES accounting.crude_freight_coverage(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE accounting.crude_cost_components(
 catalog_id uuid NOT NULL,determination_id uuid NOT NULL,ordinal integer NOT NULL CHECK(ordinal BETWEEN 1 AND 101),
 acquisition_id uuid,freight_revision_id uuid,amount ref_data.exact_number,remaining_cost ref_data.exact_number,
 PRIMARY KEY(catalog_id,determination_id,ordinal),CHECK(num_nonnulls(acquisition_id,freight_revision_id)<=1),
 CHECK(amount>=0 AND remaining_cost>=0 AND remaining_cost<=amount),
 FOREIGN KEY(catalog_id,determination_id) REFERENCES accounting.crude_cost_determinations(catalog_id,id),
 FOREIGN KEY(catalog_id,acquisition_id) REFERENCES accounting.crude_acquisition_evidence(catalog_id,id),
 FOREIGN KEY(catalog_id,freight_revision_id) REFERENCES accounting.crude_freight_revisions(catalog_id,id)
);
CREATE TABLE accounting.crude_cost_native_sources(
 catalog_id uuid NOT NULL,determination_id uuid NOT NULL,event_id uuid NOT NULL,
 PRIMARY KEY(catalog_id,determination_id,event_id),
 FOREIGN KEY(catalog_id,determination_id) REFERENCES accounting.crude_cost_determinations(catalog_id,id),
 FOREIGN KEY(catalog_id,event_id) REFERENCES trading.crude_operational_events(catalog_id,id)
);
CREATE TABLE accounting.crude_cost_dispatches(
 catalog_id uuid NOT NULL,determination_id uuid NOT NULL,dispatch_id uuid NOT NULL,ordinal integer NOT NULL CHECK(ordinal BETWEEN 1 AND 10000),
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 PRIMARY KEY(catalog_id,determination_id,dispatch_id),UNIQUE(catalog_id,determination_id,ordinal),
 FOREIGN KEY(catalog_id,determination_id) REFERENCES accounting.crude_cost_determinations(catalog_id,id),
 FOREIGN KEY(catalog_id,dispatch_id) REFERENCES trading.crude_parcel_cost_dispatches(catalog_id,dispatch_id)
);
CREATE TABLE accounting.crude_cost_allocations(
 catalog_id uuid NOT NULL,determination_id uuid NOT NULL,component_ordinal integer NOT NULL,dispatch_id uuid,amount ref_data.exact_number NOT NULL CHECK(amount>=0),
 UNIQUE NULLS NOT DISTINCT(catalog_id,determination_id,component_ordinal,dispatch_id),
 FOREIGN KEY(catalog_id,determination_id,component_ordinal) REFERENCES accounting.crude_cost_components(catalog_id,determination_id,ordinal),
 FOREIGN KEY(catalog_id,determination_id,dispatch_id) REFERENCES accounting.crude_cost_dispatches(catalog_id,determination_id,dispatch_id)
);
CREATE TABLE accounting.crude_cost_statements(
 catalog_id uuid NOT NULL,id uuid NOT NULL,determination_id uuid NOT NULL,evidence text NOT NULL CHECK(length(evidence) BETWEEN 1 AND 500),
 effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),FOREIGN KEY(catalog_id,determination_id) REFERENCES accounting.crude_cost_determinations(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE accounting.crude_cost_commands(
 catalog_id uuid NOT NULL,operation_id uuid NOT NULL,enrollment_id uuid NOT NULL,determination_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),delegation_id uuid REFERENCES security.agent_delegations(id),
 request jsonb NOT NULL CHECK(octet_length(request::text)<=262144),fact jsonb NOT NULL,outcome jsonb NOT NULL CHECK(octet_length(outcome::text)<=16777216),
 authority_until ref_data.instant NOT NULL,effective_at ref_data.instant NOT NULL,publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,operation_id),
 FOREIGN KEY(catalog_id,enrollment_id,determination_id) REFERENCES accounting.crude_cost_determinations(catalog_id,enrollment_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_cost_fact ON accounting.crude_cost_commands(catalog_id,enrollment_id,md5(fact::text));

DO $$DECLARE t regclass;BEGIN
 FOREACH t IN ARRAY ARRAY['accounting.crude_acquisition_evidence'::regclass,'accounting.crude_freight_coverage'::regclass,
 'accounting.crude_freight_claims'::regclass,'accounting.crude_freight_revisions'::regclass,'accounting.crude_cost_determinations'::regclass,
 'accounting.crude_cost_components'::regclass,'accounting.crude_cost_native_sources'::regclass,'accounting.crude_cost_dispatches'::regclass,'accounting.crude_cost_allocations'::regclass,
 'accounting.crude_cost_statements'::regclass,'accounting.crude_cost_commands'::regclass] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY owner_access ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

CREATE FUNCTION security.crude_cost_source_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;BEGIN
 deadline=security.crude_cost_authority(catalog,'ReadParcelCosts');
 IF writing THEN
  IF security.trading_access(catalog,'RecordParcelCosts') IS NOT TRUE THEN RAISE EXCEPTION 'crude_cost_denied' USING ERRCODE='42501';END IF;
  deadline=least(deadline,security.authority_until('RecordParcelCosts'));
 END IF;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'crude_cost_denied' USING ERRCODE='42501';END IF;
 RETURN deadline;
END$$;
CREATE FUNCTION security.require_crude_cost_source_commit(catalog uuid,writing boolean,until_at timestamptz) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 IF until_at IS NULL OR clock_timestamp()>=until_at THEN RAISE EXCEPTION 'crude_cost_denied' USING ERRCODE='42501';END IF;
 PERFORM security.crude_cost_source_authority(catalog,writing);
END$$;

-- Use exact quotient/remainder in integer cents; division rounding must never
-- decide whether a rational allocation is on either side of a half cent.
CREATE FUNCTION accounting.crude_cost_cumulative(amount numeric,cumulative numeric,quantity numeric) RETURNS numeric
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE n numeric;q numeric;r numeric;BEGIN
 IF amount IS NULL OR cumulative IS NULL OR quantity IS NULL OR amount<0 OR quantity<=0 OR cumulative<0 OR cumulative>quantity
  OR scale(trim_scale(amount))>2 THEN RAISE EXCEPTION 'crude_cost_amount';END IF;
 n=amount*100*cumulative;q=div(n,quantity);r=mod(n,quantity);
 IF 2*r>quantity OR (2*r=quantity AND mod(q,2)=1) THEN q=q+1;END IF;
 RETURN q/100;
END$$;

CREATE FUNCTION accounting.crude_cost_command(body jsonb) RETURNS jsonb
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE kind text=body->>'kind';fields text[];field text;value jsonb;claim jsonb;claims jsonb='[]';amount ref_data.exact_number;BEGIN
 fields=ARRAY['kind','parcelId','planId','expectedHeadId','sourceVersion','evidence'];
 IF kind='adopt_acquisition' THEN fields=fields||ARRAY['previousEvidenceId','sourceKind','invoiceId','goodsCoverage'];
 ELSIF kind='adopt_freight' THEN fields=fields||ARRAY['coverage','currencyCatalogId','currencyRevisionId','currencyCode','claims'];
 ELSIF kind='retain_statement' THEN fields=ARRAY['kind','parcelId','determinationId','evidence'];
 ELSIF kind IS DISTINCT FROM 'record_determination' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 IF body IS NULL OR octet_length(body::text)>262144 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 PERFORM trading.crude_parcel_require_keys(body,fields);
 FOR field,value IN SELECT key,v FROM jsonb_each(body) x(key,v) LOOP
  IF field='claims' THEN CONTINUE;END IF;
  IF field LIKE '%Id' THEN
   IF field IN('expectedHeadId','previousEvidenceId','invoiceId') AND value='null'::jsonb THEN CONTINUE;END IF;
   IF jsonb_typeof(value) IS DISTINCT FROM 'string' OR (value#>>'{}')::uuid='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
   body=jsonb_set(body,ARRAY[field],to_jsonb((value#>>'{}')::uuid));
  ELSE
   IF jsonb_typeof(value) IS DISTINCT FROM 'string' OR length(btrim(value#>>'{}')) NOT BETWEEN 1 AND (CASE WHEN field='evidence' THEN 500 ELSE 128 END)
   THEN RAISE EXCEPTION 'crude_cost_input';END IF;
   body=jsonb_set(body,ARRAY[field],to_jsonb(btrim(value#>>'{}')));
  END IF;
 END LOOP;
 IF kind<>'retain_statement' THEN
  IF body->>'sourceVersion' !~ '^[0-9a-fA-F]{64}$' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
  body=jsonb_set(body,'{sourceVersion}',to_jsonb(lower(body->>'sourceVersion')));
 END IF;
 IF kind='adopt_acquisition' AND (body->>'sourceKind' NOT IN('receipt','invoice') OR body->>'goodsCoverage'<>'goods_only_v1'
  OR (body->>'sourceKind'='invoice')<>((body->>'invoiceId') IS NOT NULL)) THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 IF kind='adopt_freight' THEN
  IF jsonb_typeof(body->'claims') IS DISTINCT FROM 'array' OR jsonb_array_length(body->'claims')>100
   OR body->>'coverage' NOT IN('no_freight','selected_claims')
   OR (body->>'coverage'='selected_claims')<>(jsonb_array_length(body->'claims')>0) THEN RAISE EXCEPTION 'crude_cost_coverage';END IF;
  FOR claim IN SELECT v FROM jsonb_array_elements(body->'claims') x(v) LOOP
   PERFORM trading.crude_parcel_require_keys(claim,ARRAY['claimId','claimKey','supplierId','supplierRevision','supplierRole','serviceKey','serviceFrom','serviceTo',
    'scope','state','amount','documentKey','documentRevision','lineKey','liabilityEvidence','evidence']);
   FOR field,value IN SELECT key,v FROM jsonb_each(claim) x(key,v) LOOP
    IF field='supplierRevision' THEN
     IF jsonb_typeof(value) IS DISTINCT FROM 'number' OR (value#>>'{}') !~ '^[1-9][0-9]*$' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
     claim=jsonb_set(claim,ARRAY[field],to_jsonb((value#>>'{}')::integer));
    ELSE
     IF jsonb_typeof(value) IS DISTINCT FROM 'string' OR length(btrim(value#>>'{}')) NOT BETWEEN 1 AND (CASE WHEN field IN('evidence','liabilityEvidence') THEN 500 ELSE 128 END)
     THEN RAISE EXCEPTION 'crude_cost_input';END IF;
     value=to_jsonb(btrim(value#>>'{}'));
     IF field LIKE '%Id' THEN
      IF (value#>>'{}')::uuid='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
      value=to_jsonb((value#>>'{}')::uuid);
     ELSIF field IN('serviceFrom','serviceTo') THEN
      -- PostgreSQL rounds excess fractional digits. Admit only lossless UTC
      -- microseconds (including the managed formatter's seventh trailing zero).
      IF (value#>>'{}') !~ '^[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]([.][0-9]{1,6}0?)?Z$'
       OR (value#>>'{}')::timestamptz<'0001-01-01T00:00:00Z'::timestamptz
       OR (value#>>'{}')::timestamptz>='9999-12-31T00:00:00Z'::timestamptz
      THEN RAISE EXCEPTION 'crude_cost_input';END IF;
      value=to_jsonb(to_char((value#>>'{}')::ref_data.instant AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'));
     ELSIF field='amount' THEN
      amount=(value#>>'{}')::ref_data.exact_number;
      IF amount<0 OR scale(trim_scale(amount))>2 THEN RAISE EXCEPTION 'crude_cost_amount';END IF;
      value=to_jsonb(trim_scale(amount)::text);
     END IF;
     claim=jsonb_set(claim,ARRAY[field],value);
    END IF;
   END LOOP;
   IF claim->>'supplierRole'<>'service_vendor' OR claim->>'scope'<>'incurred_inbound_owner_v1' OR claim->>'state' NOT IN('estimate','actual')
    OR (claim->>'serviceFrom')::timestamptz >= (claim->>'serviceTo')::timestamptz THEN RAISE EXCEPTION 'crude_cost_coverage';END IF;
   claims=claims||jsonb_build_array(claim);
  END LOOP;
  IF (SELECT count(DISTINCT v->>'claimId') FROM jsonb_array_elements(claims) x(v))<>jsonb_array_length(claims)
   OR (SELECT count(DISTINCT v->>'serviceKey') FROM jsonb_array_elements(claims) x(v))<>jsonb_array_length(claims)
   OR EXISTS(SELECT 1 FROM jsonb_array_elements(claims) x(v) GROUP BY v->>'supplierId',v->>'claimKey' HAVING count(*)>1)
   THEN RAISE EXCEPTION 'crude_cost_coverage';END IF;
  IF EXISTS(SELECT 1 FROM jsonb_array_elements(claims) x(v) WHERE v->>'state'='actual'
   GROUP BY v->>'supplierId',v->>'documentKey',v->>'lineKey' HAVING count(*)>1)
  THEN RAISE EXCEPTION 'crude_cost_source_reuse';END IF;
  SELECT coalesce(jsonb_agg(v ORDER BY(v->>'claimId')::uuid),'[]') INTO claims FROM jsonb_array_elements(claims) x(v);
  body=jsonb_set(body,'{claims}',claims);
 END IF;
 RETURN body;
END$$;

CREATE FUNCTION accounting.crude_cost_supplier(catalog uuid,supplier uuid,selected_revision integer,include_current_xact boolean DEFAULT false) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;BEGIN
 bound=trading.crude_parcel_bound(catalog);
 IF NOT EXISTS(SELECT 1 FROM trading.counterparties p WHERE(p.catalog_id,p.id,p.revision)=(catalog,supplier,selected_revision)
  AND p.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,p.publication_order,bound.market_context_id,include_current_xact))
 THEN RAISE EXCEPTION 'crude_cost_source' USING ERRCODE='42501';END IF;
END$$;

CREATE FUNCTION accounting.crude_acquisition_amount(catalog uuid,enrollment uuid) RETURNS numeric
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE e trading.crude_parcel_cost_enrollments;t trading.crude_trade_revisions;i trading.crude_instruments;
 c accounting.book_coverage_revisions;q ref_data.quote_specifications;r trading.crude_receipts;BEGIN
 SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,enrollment);
 SELECT * INTO STRICT c FROM accounting.book_coverage_revisions x WHERE(x.catalog_id,x.id)=(catalog,e.coverage_id);
 SELECT * INTO STRICT t FROM trading.crude_trade_revisions x WHERE(x.catalog_id,x.trade_id,x.revision)=(catalog,e.purchase_trade_id,e.purchase_revision);
 SELECT * INTO STRICT i FROM trading.crude_instruments x WHERE(x.catalog_id,x.instrument_id)=(catalog,t.instrument_id);
 SELECT * INTO STRICT r FROM trading.crude_receipts x WHERE(x.catalog_id,x.id)=(catalog,e.receipt_id);
 SELECT quote.* INTO STRICT q FROM market_data.crude_valuation_assignments a
 JOIN market_data.curves curve ON(curve.catalog_id,curve.revision_id,curve.code)=(a.catalog_id,a.revision_id,a.curve_code)
 JOIN ref_data.quote_specifications quote ON(quote.catalog_id,quote.revision_id,quote.code)=(a.reference_catalog_id,a.reference_revision_id,curve.quote_code)
 WHERE(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code);
 IF t.direction<>1 OR i.consideration_direction<>-1 OR i.fixed_price<=0 OR q.multiplier<>1 OR i.handling_fee IS NOT NULL
  OR i.profile<>'physical_crude_standard_volume_v1' OR r.quantity<>e.quantity OR r.quantity<>t.quantity
  OR NOT r.title_transferred OR r.disposition<>'owned_inventory' OR r.trade_id<>e.purchase_trade_id
  OR (q.catalog_id,q.revision_id,q.currency_code)<>(c.currency_catalog_id,c.currency_revision_id,c.currency_code)
 THEN RAISE EXCEPTION 'crude_cost_acquisition';END IF;
 RETURN trading.crude_round_cash(e.quantity*i.fixed_price,2);
END$$;

CREATE FUNCTION accounting.crude_cost_manifest(catalog uuid,parcel uuid,include_current_xact boolean DEFAULT false) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;e trading.crude_parcel_cost_enrollments;c accounting.book_coverage_revisions;
 a accounting.crude_acquisition_evidence;f accounting.crude_freight_coverage;head accounting.crude_cost_determinations;
 plan uuid;dispatches jsonb;components jsonb;events jsonb;active_invoices jsonb;voids jsonb;input jsonb;claim record;
 reserved numeric;dispatched numeric;amount numeric;status text;counted integer;BEGIN
 bound=trading.crude_parcel_bound(catalog);
 -- Read authority follows the plan visible at the certified cutoff. Only write
 -- preparation may include its transaction's newly published source facts.
 PERFORM trading.read_crude_parcel_snapshot(catalog,parcel,include_current_xact);
 SELECT p.id INTO STRICT plan FROM trading.crude_parcel_allocation_plans p WHERE(p.catalog_id,p.parcel_id)=(catalog,parcel)
  AND p.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,p.publication_order,bound.market_context_id,include_current_xact) ORDER BY p.revision DESC LIMIT 1;
 PERFORM accounting.require_parcel_finance_sources(catalog,parcel,CASE WHEN include_current_xact THEN NULL ELSE plan END);
 SELECT * INTO e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact);
 IF e.id IS NULL THEN RAISE EXCEPTION 'crude_cost_scope';END IF;
 PERFORM accounting.require_coverage_sources(catalog,e.coverage_id);
 SELECT * INTO STRICT c FROM accounting.book_coverage_revisions x WHERE(x.catalog_id,x.id)=(catalog,e.coverage_id);
 IF (SELECT count(*) FROM(SELECT 1 FROM trading.crude_parcel_cost_dispatches d
  JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(d.catalog_id,d.dispatch_id)
  WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND v.effective_at<=bound.trading_as_of
   AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact) LIMIT 10001) limited)>10000
 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object('dispatchId',d.dispatch_id,'saleTradeId',d.sale_trade_id,'saleRevision',d.sale_revision,
  'ordinal',d.ordinal,'quantity',trim_scale(n.quantity)::text) ORDER BY d.ordinal),'[]'),coalesce(sum(n.quantity),0)
 INTO dispatches,dispatched FROM trading.crude_parcel_cost_dispatches d JOIN trading.crude_dispatches n ON(n.catalog_id,n.id)=(d.catalog_id,d.dispatch_id)
 JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(d.catalog_id,d.dispatch_id)
 WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND v.effective_at<=bound.trading_as_of
  AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact);
 SELECT coalesce(sum(r.quantity),0)-dispatched INTO reserved FROM trading.crude_inventory_allocations r
 JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(r.catalog_id,r.id)
 WHERE(r.catalog_id,r.receipt_id)=(catalog,e.receipt_id) AND v.effective_at<=bound.trading_as_of
  AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact);
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',v.id,'kind',v.kind,'version',v.version,'effectiveAt',
  to_char(v.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')) ORDER BY v.version),'[]') INTO events
 FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(catalog,e.purchase_trade_id)
  AND v.kind IN('receipt','allocation','dispatch','invoice','invoice_void') AND v.effective_at<=bound.trading_as_of
  AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact);
 IF jsonb_array_length(events)>20000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 SELECT coalesce(jsonb_agg(i.id ORDER BY i.ordinal),'[]') INTO active_invoices FROM trading.crude_invoices i
 JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(i.catalog_id,i.id)
 WHERE(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(catalog,e.receipt_id,e.purchase_trade_id,1)
  AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact)
  AND NOT EXISTS(SELECT 1 FROM trading.crude_invoice_voids w JOIN trading.crude_operational_events wv ON(wv.catalog_id,wv.id)=(w.catalog_id,w.id)
   WHERE(w.catalog_id,w.invoice_id)=(catalog,i.id) AND wv.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,wv.publication_order,bound.market_context_id,include_current_xact));
 SELECT coalesce(jsonb_agg(w.id ORDER BY v.version),'[]') INTO voids FROM trading.crude_invoice_voids w
 JOIN trading.crude_invoices i ON(i.catalog_id,i.id)=(w.catalog_id,w.invoice_id)
 JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(w.catalog_id,w.id)
 WHERE(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(catalog,e.receipt_id,e.purchase_trade_id,1)
  AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,include_current_xact);
 SELECT * INTO a FROM accounting.crude_acquisition_evidence x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact) ORDER BY x.revision DESC LIMIT 1;
 status=CASE WHEN a.id IS NULL THEN 'unadopted' WHEN a.source_kind='receipt' AND a.void_id IS DISTINCT FROM(voids->>-1)::uuid THEN 'invoice_void'
  WHEN a.source_kind='receipt' AND jsonb_array_length(active_invoices)>0 THEN 'invoice_confirmation_pending'
  WHEN a.source_kind='invoice' AND NOT active_invoices@>jsonb_build_array(a.invoice_id) THEN 'invoice_void' ELSE 'accepted' END;
 amount=CASE WHEN status='accepted' THEN a.amount END;
 components=jsonb_build_array(jsonb_build_object('componentId',e.id,'revisionId',coalesce(a.id,e.id),'kind','acquisition',
  'state',CASE WHEN amount IS NULL THEN 'missing' ELSE 'actual' END,'amount',trim_scale(amount)::text));
 SELECT * INTO f FROM accounting.crude_freight_coverage x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact);
 counted=0;
 IF f.id IS NOT NULL THEN
  FOR claim IN SELECT l.*,r.id AS revision_id,r.state,r.amount FROM accounting.crude_freight_claims l
   JOIN accounting.crude_freight_revisions r ON(r.catalog_id,r.claim_id)=(l.catalog_id,l.id)
   WHERE(l.catalog_id,l.enrollment_id)=(catalog,e.id) AND r.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,include_current_xact) ORDER BY l.id LOOP
   PERFORM accounting.crude_cost_supplier(catalog,claim.supplier_id,claim.supplier_revision,include_current_xact);
   components=components||jsonb_build_array(jsonb_build_object('componentId',claim.id,'revisionId',claim.revision_id,'kind','freight',
    'state',claim.state,'amount',trim_scale(claim.amount)::text));counted=counted+1;
  END LOOP;
  IF counted<>f.claim_count THEN RAISE EXCEPTION 'crude_cost_manifest';END IF;
 END IF;
 IF (jsonb_array_length(dispatches)+1)*jsonb_array_length(components)>100000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 SELECT * INTO head FROM accounting.crude_cost_determinations x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact) ORDER BY x.revision DESC LIMIT 1;
 input=jsonb_build_object('enrollmentId',e.id,'coverageId',e.coverage_id,'planId',plan,'receiptId',e.receipt_id,
  'implementation',c.profile,'decimalPlaces',2,'rounding','ties_to_even',
  'currency',jsonb_build_object('catalogId',c.currency_catalog_id,'revisionId',c.currency_revision_id,'code',c.currency_code),
  'quantitySpecification',jsonb_build_object('catalogId',c.quantity_catalog_id,'revisionId',c.quantity_revision_id,'code',c.quantity_code),
  'receiptQuantity',trim_scale(e.quantity)::text,'reservedQuantity',trim_scale(reserved)::text,'dispatches',dispatches,'components',components,
  'acquisitionEvidenceId',a.id,'acquisitionStatus',status,'freightCoverageId',f.id,'freightCoverage',coalesce(f.mode,'unselected'),
  'nativeEvents',events,'activeInvoiceIds',active_invoices,'voidIds',voids,
  'stateVersion',trading.crude_parcel_state_version(catalog,parcel,bound.market_context_id,bound.trading_as_of,include_current_xact),
  'withdrawalId',(SELECT w.id FROM accounting.book_coverage_withdrawals w WHERE(w.catalog_id,w.coverage_id)=(catalog,e.coverage_id)
   AND w.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,w.publication_order,bound.market_context_id,include_current_xact)));
 IF octet_length(input::text)>4194304 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN input||jsonb_build_object('sourceVersion',encode(sha256(convert_to(input::text,'UTF8')),'hex'),'headId',head.id);
END$$;

CREATE FUNCTION accounting.prepare_crude_cost(catalog uuid,operation uuid,body jsonb,at_time timestamptz) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE input jsonb;e trading.crude_parcel_cost_enrollments;bound security.request_contexts;
 a accounting.crude_acquisition_evidence;i trading.crude_invoices;amount numeric;claim jsonb;components jsonb;kind text=body->>'kind';
BEGIN
 bound=trading.crude_parcel_bound(catalog);
 input=accounting.crude_cost_manifest(catalog,(body->>'parcelId')::uuid,true);
 SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,(input->>'enrollmentId')::uuid);
 IF (body->>'expectedHeadId')::uuid IS DISTINCT FROM(input->>'headId')::uuid OR body->>'sourceVersion' IS DISTINCT FROM input->>'sourceVersion'
  OR (body->>'planId')::uuid IS DISTINCT FROM(input->>'planId')::uuid THEN RAISE EXCEPTION 'crude_cost_stale';END IF;
 IF EXISTS(SELECT 1 FROM accounting.crude_cost_determinations history
  WHERE(history.catalog_id,history.enrollment_id)=(catalog,e.id) AND history.revision>=20000)
 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 -- An old context cannot admit around a newer source, even if its amounts match.
 IF EXISTS(SELECT 1 FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(catalog,e.purchase_trade_id)
   AND v.kind IN('receipt','allocation','dispatch','invoice','invoice_void')
   AND (v.effective_at>at_time OR NOT trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,true)))
  OR trading.crude_parcel_latest_effective(catalog,e.parcel_id)>at_time
  OR trading.crude_parcel_state_version(catalog,e.parcel_id,NULL,NULL,true)<>(input->>'stateVersion')::integer
  OR EXISTS(SELECT 1 FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id)
   AND(d.effective_at>at_time OR NOT trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,true)))
 THEN RAISE EXCEPTION 'crude_cost_stale';END IF;
 IF e.effective_at>at_time OR EXISTS(SELECT 1 FROM accounting.book_coverage_withdrawals w WHERE(w.catalog_id,w.coverage_id)=(catalog,e.coverage_id))
  OR NOT EXISTS(SELECT 1 FROM accounting.book_coverage_acceptances approval WHERE(approval.catalog_id,approval.coverage_id)=(catalog,e.coverage_id)
   AND approval.effective_at<=at_time AND trading.crude_parcel_known(catalog,approval.publication_order,bound.market_context_id,true))
 THEN RAISE EXCEPTION 'crude_cost_policy';END IF;
 IF kind='adopt_acquisition' THEN
  SELECT * INTO a FROM accounting.crude_acquisition_evidence x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id) ORDER BY x.revision DESC LIMIT 1;
  IF a.id IS DISTINCT FROM(body->>'previousEvidenceId')::uuid THEN RAISE EXCEPTION 'crude_cost_stale';END IF;
  IF coalesce(a.revision,0)>=10000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
  amount=accounting.crude_acquisition_amount(catalog,e.id);
  IF a.id IS NOT NULL AND a.amount<>amount THEN RAISE EXCEPTION 'crude_cost_acquisition';END IF;
  IF body->>'sourceKind'='receipt' THEN
   IF jsonb_array_length(input->'activeInvoiceIds')<>0 THEN RAISE EXCEPTION 'crude_cost_acquisition';END IF;
  ELSE
   SELECT * INTO i FROM trading.crude_invoices x WHERE(x.catalog_id,x.id)=(catalog,(body->>'invoiceId')::uuid);
   IF i.id IS NULL OR input->'activeInvoiceIds'<>jsonb_build_array(i.id)
    OR (i.receipt_id,i.trade_id,i.slot,i.quantity,i.cumulative_quantity,i.direction,i.amount,i.decimal_places,i.rounding_policy)
      IS DISTINCT FROM(e.receipt_id,e.purchase_trade_id,1,e.quantity,e.quantity,-1,amount,2,'crude_cumulative_receipt_cash_v1'::text)
    OR (i.reference_catalog_id,i.reference_revision_id,i.currency_code) IS DISTINCT FROM
      ((input->'currency'->>'catalogId')::uuid,(input->'currency'->>'revisionId')::uuid,input->'currency'->>'code')
    OR i.instrument_id IS DISTINCT FROM(SELECT t.instrument_id FROM trading.crude_trade_revisions t
      WHERE(t.catalog_id,t.trade_id,t.revision)=(catalog,e.purchase_trade_id,e.purchase_revision))
   THEN RAISE EXCEPTION 'crude_cost_acquisition';END IF;
  END IF;
  input=input||jsonb_build_object('acquisitionEvidenceId',operation,'acquisitionStatus','accepted');
  input=jsonb_set(input,'{components,0}',jsonb_build_object('componentId',e.id,'revisionId',operation,'kind','acquisition','state','actual','amount',trim_scale(amount)::text));
 ELSIF kind='adopt_freight' THEN
  IF input->>'freightCoverageId' IS NOT NULL THEN RAISE EXCEPTION 'crude_cost_coverage';END IF;
  IF (body->>'currencyCatalogId',body->>'currencyRevisionId',body->>'currencyCode') IS DISTINCT FROM
   (input->'currency'->>'catalogId',input->'currency'->>'revisionId',input->'currency'->>'code') THEN RAISE EXCEPTION 'crude_cost_amount';END IF;
  components=input->'components';
  FOR claim IN SELECT v FROM jsonb_array_elements(body->'claims') x(v) LOOP
   PERFORM accounting.crude_cost_supplier(catalog,(claim->>'supplierId')::uuid,(claim->>'supplierRevision')::integer,true);
   IF (claim->>'serviceTo')::timestamptz>at_time THEN RAISE EXCEPTION 'crude_cost_coverage';END IF;
   IF EXISTS(SELECT 1 FROM accounting.crude_freight_claims l WHERE(l.catalog_id,l.id)=(catalog,(claim->>'claimId')::uuid))
    OR(claim->>'state'='actual' AND EXISTS(SELECT 1 FROM accounting.crude_freight_revisions r
     WHERE(r.catalog_id,r.supplier_id,r.document_key,r.line_key,r.state)=
      (catalog,(claim->>'supplierId')::uuid,claim->>'documentKey',claim->>'lineKey','actual')))
   THEN RAISE EXCEPTION 'crude_cost_source_reuse';END IF;
   components=components||jsonb_build_array(jsonb_build_object('componentId',(claim->>'claimId')::uuid,'revisionId',(claim->>'claimId')::uuid,
    'kind','freight','state',claim->>'state','amount',claim->>'amount'));
  END LOOP;
  input=input||jsonb_build_object('freightCoverageId',operation,'freightCoverage',body->>'coverage','components',components);
 ELSIF kind<>'record_determination' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 input=input-ARRAY['sourceVersion','headId'];
 IF octet_length(input::text)>4194304 OR (jsonb_array_length(input->'dispatches')+1)*jsonb_array_length(input->'components')>100000
 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN input||jsonb_build_object('sourceVersion',encode(sha256(convert_to(input::text,'UTF8')),'hex'));
END$$;

CREATE FUNCTION accounting.crude_cost_result(input jsonb) RETURNS jsonb
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE components jsonb;dispatches jsonb;reasons jsonb='[]';
 quantity numeric=(input->>'receiptQuantity')::numeric;reserved numeric=(input->>'reservedQuantity')::numeric;
 total numeric;remaining numeric;dispatched numeric;complete boolean;result jsonb;
BEGIN
 IF quantity IS NULL OR reserved IS NULL OR quantity<=0 OR reserved<0 OR jsonb_array_length(input->'dispatches')>10000
  OR jsonb_array_length(input->'components') NOT BETWEEN 1 AND 101
  OR (jsonb_array_length(input->'dispatches')+1)*jsonb_array_length(input->'components')>100000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 IF input->>'freightCoverage' IS NULL OR input->>'freightCoverage' NOT IN('unselected','no_freight','selected_claims')
  OR (SELECT count(*) FROM jsonb_array_elements(input->'components') x(v) WHERE v->>'kind'='acquisition')<>1
  OR (input->>'freightCoverage'='selected_claims') IS DISTINCT FROM
    EXISTS(SELECT 1 FROM jsonb_array_elements(input->'components') x(v) WHERE v->>'kind'='freight')
  OR (SELECT count(DISTINCT(v->>'componentId')::uuid) FROM jsonb_array_elements(input->'components') x(v))<>jsonb_array_length(input->'components')
  OR (SELECT count(DISTINCT(v->>'revisionId')::uuid) FROM jsonb_array_elements(input->'components') x(v))<>jsonb_array_length(input->'components')
  OR EXISTS(SELECT 1 FROM jsonb_array_elements(input->'components') x(v)
    WHERE v->>'kind' IS NULL OR v->>'kind' NOT IN('acquisition','freight')
     OR v->>'state' IS NULL OR v->>'state' NOT IN('missing','estimate','actual')
     OR (v->>'state'='missing') IS DISTINCT FROM(v->>'amount' IS NULL)
     OR (v->>'componentId')::uuid='00000000-0000-0000-0000-000000000000'
     OR (v->>'revisionId')::uuid='00000000-0000-0000-0000-000000000000')
 THEN RAISE EXCEPTION 'crude_cost_manifest';END IF;
 IF quantity>=1e24 OR reserved>=1e24 OR scale(trim_scale(quantity))>18 OR scale(trim_scale(reserved))>18
  OR EXISTS(SELECT 1 FROM jsonb_array_elements(input->'components') x(v)
   WHERE(v->>'amount')::numeric<0 OR (v->>'amount')::numeric>=1e24 OR scale(trim_scale((v->>'amount')::numeric))>2)
 THEN RAISE EXCEPTION 'crude_cost_amount';END IF;
 IF EXISTS(SELECT 1 FROM jsonb_array_elements(input->'dispatches') WITH ORDINALITY x(v,n)
  WHERE(v->>'ordinal')::integer IS DISTINCT FROM n OR (v->>'quantity') IS NULL
   OR (v->>'quantity')::numeric<=0 OR (v->>'quantity')::numeric>=1e24 OR scale(trim_scale((v->>'quantity')::numeric))>18)
 THEN RAISE EXCEPTION 'crude_cost_manifest';END IF;
 SELECT coalesce(sum((v->>'quantity')::numeric),0) INTO dispatched FROM jsonb_array_elements(input->'dispatches') x(v);
 IF dispatched+reserved>quantity THEN RAISE EXCEPTION 'crude_cost_manifest';END IF;
 SELECT coalesce(sum((v->>'amount')::numeric),0),
  coalesce(sum(CASE WHEN v->>'amount' IS NOT NULL THEN(v->>'amount')::numeric
   -accounting.crude_cost_cumulative((v->>'amount')::numeric,dispatched,quantity) END),0),
  coalesce(jsonb_agg('component_missing:'||(v->>'componentId') ORDER BY n) FILTER(WHERE v->>'amount' IS NULL),'[]')
 INTO total,remaining,reasons FROM jsonb_array_elements(input->'components') WITH ORDINALITY x(v,n);
 -- ExactDecimal bounds apply to all intermediate totals, including a known
 -- subtotal suppressed from an incomplete result. Nonnegative cells are bounded
 -- by this total; PostgreSQL's arbitrary numeric precision must not enlarge it.
 IF total>=1e24 THEN RAISE EXCEPTION 'crude_cost_amount';END IF;
 IF input->>'freightCoverage'='unselected' THEN reasons='["freight_coverage_missing"]'::jsonb||reasons;END IF;
 complete=jsonb_array_length(reasons)=0;
 -- Each admitted allocation cell is evaluated once and grouped once. Repeated
 -- JSON array concatenation or per-dispatch scans become quadratic at 10k moves.
 WITH parts AS MATERIALIZED(
  SELECT v,n,(v->>'amount')::numeric AS amount FROM jsonb_array_elements(input->'components') WITH ORDINALITY x(v,n)
 ),moves AS MATERIALIZED(
  SELECT v,n,(v->>'quantity')::numeric AS qty,sum((v->>'quantity')::numeric) OVER(ORDER BY n ROWS UNBOUNDED PRECEDING) AS cumulative
  FROM jsonb_array_elements(input->'dispatches') WITH ORDINALITY x(v,n)
 ),cells AS MATERIALIZED(
  SELECT p.n AS part,m.n AS move,accounting.crude_cost_cumulative(p.amount,m.cumulative,quantity)
   -accounting.crude_cost_cumulative(p.amount,m.cumulative-m.qty,quantity) AS cost
  FROM parts p CROSS JOIN moves m WHERE p.amount IS NOT NULL
 ),part_costs AS(
  SELECT part,jsonb_agg(trim_scale(cost)::text ORDER BY move) AS costs FROM cells GROUP BY part
 ),move_costs AS(
  SELECT move,sum(cost) AS cost FROM cells GROUP BY move
 )
 SELECT
  (SELECT jsonb_agg(jsonb_build_object('componentId',p.v->'componentId','revisionId',p.v->'revisionId',
    'amount',trim_scale(p.amount)::text,'remainingCost',CASE WHEN p.amount IS NOT NULL THEN
     trim_scale(p.amount-accounting.crude_cost_cumulative(p.amount,dispatched,quantity))::text END,
    'dispatchCosts',coalesce(c.costs,'[]')) ORDER BY p.n) FROM parts p LEFT JOIN part_costs c ON c.part=p.n),
  (SELECT coalesce(jsonb_agg(jsonb_build_object('dispatchId',m.v->'dispatchId','saleTradeId',m.v->'saleTradeId',
    'saleRevision',m.v->'saleRevision','ordinal',m.v->'ordinal','cost',CASE WHEN complete THEN trim_scale(c.cost)::text END) ORDER BY m.n),'[]')
   FROM moves m LEFT JOIN move_costs c ON c.move=m.n)
 INTO components,dispatches;
 result=jsonb_build_object('complete',complete,'reasons',reasons,'ownedQuantity',trim_scale(quantity-dispatched)::text,
  'availableQuantity',trim_scale(quantity-dispatched-reserved)::text,'total',CASE WHEN complete THEN trim_scale(total)::text END,
  'remainingCost',CASE WHEN complete THEN trim_scale(remaining)::text END,'components',components,'dispatches',dispatches);
 IF octet_length(result::text)>16777216 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN result;
END$$;

CREATE FUNCTION accounting.require_crude_cost_determination(catalog uuid,determination uuid,include_current_xact boolean DEFAULT false) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE d accounting.crude_cost_determinations;e trading.crude_parcel_cost_enrollments;bound security.request_contexts;r record;BEGIN
 bound=trading.crude_parcel_bound(catalog);
 SELECT * INTO d FROM accounting.crude_cost_determinations x WHERE(x.catalog_id,x.id)=(catalog,determination)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact);
 IF d.id IS NULL THEN RAISE EXCEPTION 'crude_cost_source' USING ERRCODE='42501';END IF;
 SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,d.enrollment_id);
 PERFORM accounting.require_coverage_sources(catalog,e.coverage_id);
 PERFORM accounting.require_parcel_finance_sources(catalog,e.parcel_id,d.plan_id);
 FOR r IN SELECT l.supplier_id,l.supplier_revision FROM accounting.crude_cost_components c
  JOIN accounting.crude_freight_revisions v ON(v.catalog_id,v.id)=(c.catalog_id,c.freight_revision_id)
  JOIN accounting.crude_freight_claims l ON(l.catalog_id,l.id)=(v.catalog_id,v.claim_id)
  WHERE(c.catalog_id,c.determination_id)=(catalog,d.id) LOOP
  PERFORM accounting.crude_cost_supplier(catalog,r.supplier_id,r.supplier_revision,include_current_xact);
 END LOOP;
END$$;

CREATE FUNCTION accounting.prepare_crude_cost_statement(catalog uuid,parcel uuid,determination uuid)
RETURNS accounting.crude_cost_determinations LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE d accounting.crude_cost_determinations;e trading.crude_parcel_cost_enrollments;BEGIN
 PERFORM accounting.require_crude_cost_determination(catalog,determination,true);
 SELECT * INTO STRICT d FROM accounting.crude_cost_determinations x WHERE(x.catalog_id,x.id)=(catalog,determination);
 SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,d.enrollment_id);
 IF e.parcel_id<>parcel THEN RAISE EXCEPTION 'crude_cost_source' USING ERRCODE='42501';END IF;
 IF EXISTS(SELECT 1 FROM accounting.book_coverage_withdrawals w WHERE(w.catalog_id,w.coverage_id)=(catalog,e.coverage_id))
 THEN RAISE EXCEPTION 'crude_cost_policy';END IF;
 IF (SELECT count(*) FROM accounting.crude_cost_statements s JOIN accounting.crude_cost_determinations r ON(r.catalog_id,r.id)=(s.catalog_id,s.determination_id)
  WHERE(r.catalog_id,r.enrollment_id)=(catalog,e.id))>=10000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN d;
END$$;

CREATE FUNCTION accounting.bind_crude_cost_write(catalog uuid,at_time timestamptz,context uuid) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$BEGIN
 IF security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 IF at_time IS NULL OR NOT isfinite(at_time) OR at_time>clock_timestamp() THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.use_market_context(catalog,context);
 IF NOT EXISTS(SELECT 1 FROM security.operation_knowledge k JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(k.catalog_id,k.id)
  WHERE(k.catalog_id,k.id,k.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date)) THEN RAISE EXCEPTION 'crude_cost_context';END IF;
 PERFORM security.use_trading_context(catalog,at_time);
END$$;

CREATE FUNCTION accounting.crude_cost_fact(body jsonb,at_time timestamptz) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('command',body-'expectedHeadId'-CASE WHEN body->>'kind' IN('adopt_acquisition','adopt_freight') THEN 'sourceVersion' ELSE '__unused' END,
  'effectiveAt',to_char(at_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
$$;
CREATE FUNCTION security.recover_crude_cost(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;r accounting.crude_cost_commands;request_value jsonb;fact_value jsonb;BEGIN
 deadline=security.crude_cost_source_authority(catalog,true);body=accounting.crude_cost_command(body);
 PERFORM accounting.bind_crude_cost_write(catalog,at_time,context);bound=trading.crude_parcel_bound(catalog);
 request_value=jsonb_build_object('command',body,'effectiveAt',to_char(at_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'));
 SELECT * INTO r FROM accounting.crude_cost_commands x WHERE(x.catalog_id,x.operation_id)=(catalog,operation);
 IF FOUND THEN
  IF r.actor_id<>bound.actor_id OR r.delegation_id IS DISTINCT FROM bound.delegation_id OR r.request<>request_value THEN RAISE EXCEPTION 'crude_cost_conflict';END IF;
 ELSE
  fact_value=accounting.crude_cost_fact(body,at_time);
  SELECT * INTO r FROM accounting.crude_cost_commands x WHERE x.catalog_id=catalog AND md5(x.fact::text)=md5(fact_value::text) AND x.fact=fact_value LIMIT 1;
 END IF;
 IF r.operation_id IS NOT NULL THEN PERFORM accounting.require_crude_cost_determination(catalog,r.determination_id,true);END IF;
 PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);
 RETURN CASE WHEN r.operation_id IS NULL THEN jsonb_build_object('found',false) ELSE jsonb_build_object('found',true,'outcome',r.outcome) END;
END$$;

CREATE FUNCTION security.preview_crude_cost(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;input jsonb;d accounting.crude_cost_determinations;BEGIN
 deadline=security.crude_cost_source_authority(catalog,true);body=accounting.crude_cost_command(body);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 PERFORM accounting.bind_crude_cost_write(catalog,at_time,context);
 IF body->>'kind'='retain_statement' THEN
  d=accounting.prepare_crude_cost_statement(catalog,(body->>'parcelId')::uuid,(body->>'determinationId')::uuid);
  input=d.input;
 ELSE input=accounting.prepare_crude_cost(catalog,operation,body,at_time);END IF;
 PERFORM accounting.crude_cost_result(input);
 PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);
 RETURN input;
END$$;

CREATE FUNCTION security.record_crude_cost(catalog uuid,operation uuid,body jsonb,computed jsonb,at_time timestamptz,context uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;request_value jsonb;fact_value jsonb;prior accounting.crude_cost_commands;
 input jsonb;expected jsonb;outcome jsonb;e trading.crude_parcel_cost_enrollments;d accounting.crude_cost_determinations;
 previous accounting.crude_cost_determinations;a accounting.crude_acquisition_evidence;claim jsonb;
 publication integer;known_at timestamptz;acquisition uuid;freight uuid;kind text;
BEGIN
 deadline=security.crude_cost_source_authority(catalog,true);body=accounting.crude_cost_command(body);kind=body->>'kind';
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'crude_cost_input';END IF;
 PERFORM accounting.bind_crude_cost_write(catalog,at_time,context);bound=trading.crude_parcel_bound(catalog);
 request_value=jsonb_build_object('command',body,'effectiveAt',to_char(at_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'));
 SELECT * INTO prior FROM accounting.crude_cost_commands x WHERE(x.catalog_id,x.operation_id)=(catalog,operation);
 IF FOUND THEN
  IF prior.actor_id<>bound.actor_id OR prior.delegation_id IS DISTINCT FROM bound.delegation_id OR prior.request<>request_value
  THEN RAISE EXCEPTION 'crude_cost_conflict';END IF;
  PERFORM accounting.require_crude_cost_determination(catalog,prior.determination_id,true);
  PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);RETURN prior.outcome;
 END IF;
 fact_value=accounting.crude_cost_fact(body,at_time);
 SELECT * INTO prior FROM accounting.crude_cost_commands x WHERE x.catalog_id=catalog AND md5(x.fact::text)=md5(fact_value::text) AND x.fact=fact_value LIMIT 1;
 IF FOUND THEN
  PERFORM accounting.require_crude_cost_determination(catalog,prior.determination_id,true);
  INSERT INTO accounting.crude_cost_commands VALUES(catalog,operation,prior.enrollment_id,prior.determination_id,bound.actor_id,bound.delegation_id,
   request_value,fact_value,prior.outcome,deadline,at_time,prior.publication_order);
  PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);RETURN prior.outcome;
 END IF;
 IF kind='retain_statement' THEN
  d=accounting.prepare_crude_cost_statement(catalog,(body->>'parcelId')::uuid,(body->>'determinationId')::uuid);
  SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,d.enrollment_id);
  input=d.input;expected=d.result;
 ELSE
  input=accounting.prepare_crude_cost(catalog,operation,body,at_time);expected=accounting.crude_cost_result(input);
  SELECT * INTO STRICT e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.id)=(catalog,(input->>'enrollmentId')::uuid);
  SELECT * INTO previous FROM accounting.crude_cost_determinations x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id) ORDER BY x.revision DESC LIMIT 1;
  IF coalesce(previous.revision,0)>=20000 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 END IF;
 IF computed IS NULL OR computed<>expected THEN RAISE EXCEPTION 'crude_cost_result';END IF;
 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
 IF kind='adopt_acquisition' THEN
  SELECT * INTO a FROM accounting.crude_acquisition_evidence x WHERE(x.catalog_id,x.enrollment_id)=(catalog,e.id) ORDER BY x.revision DESC LIMIT 1;
  INSERT INTO accounting.crude_acquisition_evidence VALUES(catalog,operation,e.id,coalesce(a.revision,0)+1,a.id,e.receipt_id,
   (body->>'invoiceId')::uuid,(input->'voidIds'->>-1)::uuid,body->>'sourceKind',body->>'goodsCoverage',
   (input->'components'->0->>'amount')::numeric,body->>'evidence',at_time,publication);
 ELSIF kind='adopt_freight' THEN
  INSERT INTO accounting.crude_freight_coverage VALUES(catalog,operation,e.id,body->>'coverage',jsonb_array_length(body->'claims'),body->>'evidence',at_time,publication);
  FOR claim IN SELECT v FROM jsonb_array_elements(body->'claims') x(v) LOOP
   INSERT INTO accounting.crude_freight_claims VALUES(catalog,(claim->>'claimId')::uuid,e.id,operation,
    (claim->>'supplierId')::uuid,(claim->>'supplierRevision')::integer,claim->>'supplierRole',claim->>'claimKey',claim->>'serviceKey',
    (claim->>'serviceFrom')::timestamptz,(claim->>'serviceTo')::timestamptz,claim->>'scope',claim->>'liabilityEvidence');
   INSERT INTO accounting.crude_freight_revisions VALUES(catalog,(claim->>'claimId')::uuid,(claim->>'claimId')::uuid,e.id,1,NULL,
    claim->>'state',(claim->>'amount')::numeric,(claim->>'supplierId')::uuid,claim->>'documentKey',claim->>'documentRevision',claim->>'lineKey',
    claim->>'evidence',at_time,publication);
  END LOOP;
 END IF;
 IF kind='retain_statement' THEN
  INSERT INTO accounting.crude_cost_statements VALUES(catalog,operation,d.id,body->>'evidence',at_time,publication);
  outcome=jsonb_build_object('kind',kind,'statementId',operation,'determinationId',d.id,'assessment',d.result);
 ELSE
  acquisition=(input->>'acquisitionEvidenceId')::uuid;freight=(input->>'freightCoverageId')::uuid;
  SELECT k.known_at INTO STRICT known_at FROM security.operation_knowledge k WHERE(k.catalog_id,k.id)=(catalog,context);
  INSERT INTO accounting.crude_cost_determinations VALUES(catalog,operation,e.id,coalesce(previous.revision,0)+1,previous.id,
   (input->>'planId')::uuid,acquisition,freight,input->>'sourceVersion',input,expected,context,known_at,at_time,publication);
  INSERT INTO accounting.crude_cost_native_sources
   SELECT catalog,operation,(v->>'id')::uuid FROM jsonb_array_elements(input->'nativeEvents') x(v);
  INSERT INTO accounting.crude_cost_dispatches
   SELECT catalog,operation,(v->>'dispatchId')::uuid,(v->>'ordinal')::integer,(v->>'quantity')::numeric
   FROM jsonb_array_elements(input->'dispatches') x(v);
  INSERT INTO accounting.crude_cost_components
   SELECT catalog,operation,n,CASE WHEN n=1 THEN acquisition END,CASE WHEN n>1 THEN(v->>'revisionId')::uuid END,
    (v->>'amount')::numeric,(v->>'remainingCost')::numeric
   FROM jsonb_array_elements(expected->'components') WITH ORDINALITY x(v,n);
  INSERT INTO accounting.crude_cost_allocations
   SELECT catalog,operation,n,NULL,(v->>'remainingCost')::numeric
   FROM jsonb_array_elements(expected->'components') WITH ORDINALITY x(v,n) WHERE v->>'amount' IS NOT NULL;
  INSERT INTO accounting.crude_cost_allocations
   SELECT catalog,operation,c.n,(moves.v->>'dispatchId')::uuid,(c.v->'dispatchCosts'->>(moves.n::integer-1))::numeric
   FROM jsonb_array_elements(expected->'components') WITH ORDINALITY c(v,n)
   CROSS JOIN jsonb_array_elements(input->'dispatches') WITH ORDINALITY moves(v,n) WHERE c.v->>'amount' IS NOT NULL;
  d.id=operation;
  outcome=jsonb_build_object('kind',kind,'determinationId',operation,'acquisitionEvidenceId',acquisition,'freightCoverageId',freight,'assessment',expected);
 END IF;
 INSERT INTO accounting.crude_cost_commands VALUES(catalog,operation,e.id,d.id,bound.actor_id,bound.delegation_id,request_value,fact_value,outcome,deadline,at_time,publication);
 PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);RETURN outcome;
END$$;

CREATE FUNCTION accounting.crude_cost_source_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;BEGIN
 PERFORM security.require_crude_cost_source_commit(NEW.catalog_id,true,NEW.authority_until);
 bound=trading.crude_parcel_bound(NEW.catalog_id);
 IF (bound.actor_id,bound.delegation_id) IS DISTINCT FROM(NEW.actor_id,NEW.delegation_id) THEN RAISE EXCEPTION 'crude_cost_denied' USING ERRCODE='42501';END IF;
 PERFORM accounting.require_crude_cost_determination(NEW.catalog_id,NEW.determination_id,true);RETURN NULL;
END$$;
CREATE CONSTRAINT TRIGGER crude_cost_source_commit AFTER INSERT ON accounting.crude_cost_commands
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounting.crude_cost_source_commit();

CREATE FUNCTION security.read_crude_cost_assessment(catalog uuid,parcel uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;manifest_value jsonb;result jsonb;d accounting.crude_cost_determinations;BEGIN
 deadline=security.crude_cost_source_authority(catalog,false);manifest_value=accounting.crude_cost_manifest(catalog,parcel);
 SELECT * INTO d FROM accounting.crude_cost_determinations x WHERE(x.catalog_id,x.id)=(catalog,(manifest_value->>'headId')::uuid);
 IF d.id IS NOT NULL THEN PERFORM accounting.require_crude_cost_determination(catalog,d.id);END IF;
 PERFORM security.require_crude_cost_source_commit(catalog,false,deadline);
 result=jsonb_build_object('input',manifest_value,'sourceVersion',manifest_value->'sourceVersion','headId',manifest_value->'headId',
  'current',coalesce(d.source_version=manifest_value->>'sourceVersion' AND(d.result->>'complete')::boolean,false),
  'accepted',CASE WHEN d.id IS NOT NULL THEN jsonb_build_object('determinationId',d.id,'assessment',d.result) END);
 IF octet_length(result::text)>16777216 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN result;
END$$;
CREATE FUNCTION security.read_crude_cost_statement(catalog uuid,parcel uuid,statement uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;s accounting.crude_cost_statements;d accounting.crude_cost_determinations;result jsonb;BEGIN
 deadline=security.crude_cost_source_authority(catalog,false);bound=trading.crude_parcel_bound(catalog);
 SELECT * INTO s FROM accounting.crude_cost_statements x WHERE(x.catalog_id,x.id)=(catalog,statement)
  AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,false);
 IF s.id IS NULL THEN RAISE EXCEPTION 'crude_cost_source' USING ERRCODE='42501';END IF;
 PERFORM accounting.require_crude_cost_determination(catalog,s.determination_id);
 SELECT x.* INTO STRICT d FROM accounting.crude_cost_determinations x JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(x.catalog_id,x.enrollment_id)
  WHERE(x.catalog_id,x.id,e.parcel_id)=(catalog,s.determination_id,parcel);
 PERFORM security.require_crude_cost_source_commit(catalog,false,deadline);
 result=jsonb_build_object('statementId',s.id,'determinationId',d.id,'input',d.input,'assessment',d.result,'effectiveAt',d.effective_at,
  'sourceKnownAt',d.source_known_at,'acceptedKnownAt',(SELECT k.known_from FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,d.publication_order)),
  'statementKnownAt',(SELECT k.known_from FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,s.publication_order)));
 IF octet_length(result::text)>16777216 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 RETURN result;
END$$;
CREATE FUNCTION security.crude_cost_source_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;r accounting.crude_cost_commands;BEGIN
 deadline=security.crude_cost_source_authority(catalog,false);bound=trading.crude_parcel_bound(catalog);
 SELECT * INTO r FROM accounting.crude_cost_commands x WHERE(x.catalog_id,x.operation_id,x.actor_id)=(catalog,operation,bound.actor_id)
  AND x.delegation_id IS NOT DISTINCT FROM bound.delegation_id;
 IF r.operation_id IS NULL THEN RETURN jsonb_build_object('found',false);END IF;
 PERFORM security.crude_cost_source_authority(catalog,true);
 PERFORM accounting.require_crude_cost_determination(catalog,r.determination_id);
 PERFORM security.require_crude_cost_source_commit(catalog,true,deadline);
 RETURN jsonb_build_object('found',true,'outcome',r.outcome);
END$$;

DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure AS signature FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE(n.nspname='accounting' AND p.proname IN('append_crude_invoice_participation','capture_crude_invoice_participation','capture_enrolled_crude_invoices','crude_cost_cumulative','crude_cost_command',
   'crude_cost_supplier','crude_acquisition_amount','crude_cost_manifest','prepare_crude_cost','crude_cost_result',
   'require_crude_cost_determination','prepare_crude_cost_statement','bind_crude_cost_write','crude_cost_source_commit','crude_cost_fact'))
   OR(n.nspname='security' AND p.proname IN('crude_cost_source_authority','require_crude_cost_source_commit','preview_crude_cost',
    'record_crude_cost','read_crude_cost_assessment','read_crude_cost_statement','crude_cost_source_status','recover_crude_cost')) LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime',f.signature);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION security.crude_cost_source_authority(uuid,boolean),security.require_crude_cost_source_commit(uuid,boolean,timestamptz),
 security.preview_crude_cost(uuid,uuid,jsonb,timestamptz,uuid),security.record_crude_cost(uuid,uuid,jsonb,jsonb,timestamptz,uuid),
 security.recover_crude_cost(uuid,uuid,jsonb,timestamptz,uuid),
 security.read_crude_cost_assessment(uuid,uuid),security.read_crude_cost_statement(uuid,uuid,uuid),security.crude_cost_source_status(uuid,uuid) TO openetrm_runtime;
COMMIT;
