-- module: core
-- D606: Product-agnostic P46 settlement product registry and polymorphic adapter
-- dispatch for settlement terms, document preview, document issuance, document
-- view and deferred document conservation. Product modules register their own
-- typed line tables and adapters without adding product branches to core.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;

-- Registered P46 statement products. Each product stores canonical text function
-- signatures (avoiding pg_upgrade-blocking regprocedure table columns) verified
-- on insert and dispatch for exact ownership, schema, argument list and return type.
CREATE TABLE settlement_data.statement_products(
 product text PRIMARY KEY CHECK(product=ANY(desk.products())),
 display_label text NOT NULL CHECK(display_label=btrim(display_label) AND length(display_label) BETWEEN 1 AND 80),
 assemble_fn text NOT NULL,
 persist_fn text NOT NULL,
 view_lines_fn text NOT NULL,
 verify_fn text NOT NULL,
 sort_order integer NOT NULL CHECK(sort_order BETWEEN 1 AND 1000)
);
ALTER TABLE settlement_data.statement_products OWNER TO openetrm_security_owner;
ALTER TABLE settlement_data.statement_products ENABLE ROW LEVEL SECURITY;
ALTER TABLE settlement_data.statement_products FORCE ROW LEVEL SECURITY;
CREATE POLICY internal_content ON settlement_data.statement_products TO openetrm_security_owner USING(true) WITH CHECK(true);
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON settlement_data.statement_products FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
REVOKE ALL ON settlement_data.statement_products FROM PUBLIC,openetrm_runtime,openetrm_risk_worker;

-- Verify a registered adapter text signature resolves to a unique, non-overloaded
-- regular function owned by openetrm_security_owner in an approved schema with
-- exact argument and return types, returning its safely quoted schema.name.
CREATE FUNCTION settlement_data.adapter_call_name(fn text,expected_args text,expected_ret regtype) RETURNS text
 LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE proc_oid oid;schema_name text;func_name text;owner_name text;kind "char";ret_type oid;actual_args text;overload_count integer;BEGIN
 proc_oid=pg_catalog.to_regprocedure(fn)::oid;
 IF proc_oid IS NULL THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 SELECT n.nspname,p.proname,r.rolname,p.prokind,p.prorettype,pg_catalog.pg_get_function_identity_arguments(p.oid),
  (SELECT count(*)::integer FROM pg_catalog.pg_proc p2 WHERE(p2.pronamespace,p2.proname)=(p.pronamespace,p.proname))
 INTO schema_name,func_name,owner_name,kind,ret_type,actual_args,overload_count
 FROM pg_catalog.pg_proc p
 JOIN pg_catalog.pg_namespace n ON n.oid=p.pronamespace
 JOIN pg_catalog.pg_roles r ON r.oid=p.proowner
 WHERE p.oid=proc_oid;
 IF kind IS DISTINCT FROM 'f' OR owner_name IS DISTINCT FROM 'openetrm_security_owner'
  OR schema_name NOT IN('settlement_data','security')
  OR actual_args IS DISTINCT FROM expected_args
  OR ret_type IS DISTINCT FROM expected_ret::oid
  OR overload_count<>1
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 RETURN quote_ident(schema_name)||'.'||quote_ident(func_name);
END$$;

CREATE FUNCTION settlement_data.validate_statement_product() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 PERFORM settlement_data.adapter_call_name(NEW.assemble_fn,
  'catalog uuid, context uuid, as_of timestamp with time zone, scope_code text, scope_month date, entity_ref uuid, party_ref uuid, ref_catalog uuid, ref_revision uuid, ref_code text, doc_kind text, has_prior boolean, terms desk.settlement_terms',
  'jsonb'::regtype);
 PERFORM settlement_data.adapter_call_name(NEW.persist_fn,'catalog uuid, doc_id uuid, lines jsonb','void'::regtype);
 PERFORM settlement_data.adapter_call_name(NEW.view_lines_fn,'catalog uuid, doc_id uuid','jsonb'::regtype);
 PERFORM settlement_data.adapter_call_name(NEW.verify_fn,'d settlement_data.counterparty_documents, terms desk.settlement_terms','jsonb'::regtype);
 RETURN NEW;
END$$;
CREATE TRIGGER validate_statement_product BEFORE INSERT ON settlement_data.statement_products
 FOR EACH ROW EXECUTE FUNCTION settlement_data.validate_statement_product();

-- Child rows of a counterparty document may only be inserted in the exact
-- transaction that inserts the parent document row, guaranteeing the parent's
-- deferred conserved_counterparty_document trigger always runs on commit.
CREATE FUNCTION settlement_data.require_new_document_child() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 IF NOT EXISTS(SELECT FROM settlement_data.counterparty_documents d
  WHERE(d.catalog_id,d.id)=(NEW.catalog_id,NEW.document_id)
   AND d.xmin::text::bigint=(pg_current_xact_id()::text::bigint & 4294967295))
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 RETURN NEW;
END$$;
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'settlement_data.counterparty_document_due_rows',
  'settlement_data.counterparty_document_exclusions',
  'settlement_data.counterparty_document_gas_bills',
  'settlement_data.counterparty_document_gas_lines'] LOOP
  EXECUTE format('CREATE TRIGGER new_document_child BEFORE INSERT ON %s FOR EACH ROW EXECUTE FUNCTION settlement_data.require_new_document_child()',t);
 END LOOP;
END$$;

-- Set-based election comparison so product ordering never causes SQL/C# drift.
CREATE OR REPLACE FUNCTION settlement_data.same_election(a desk.settlement_terms,b desk.settlement_terms) RETURNS boolean
 LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT(a.procedure,a.scope_policy,a.due_grouping,a.clock_catalog_id,a.clock_revision_id,a.clock_code,a.tax_treatment)
  IS NOT DISTINCT FROM(b.procedure,b.scope_policy,b.due_grouping,b.clock_catalog_id,b.clock_revision_id,b.clock_code,b.tax_treatment)
  AND a.products<@b.products AND b.products<@a.products
$$;

-- Exact ref_data.exact_number range/scale guard so excess precision raises a
-- structured refusal rather than a raw domain check violation.
CREATE FUNCTION settlement_data.fits_exact_number(val numeric) RETURNS boolean
 LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT val IS NOT NULL AND val::text NOT IN('NaN','Infinity','-Infinity')
  AND scale(trim_scale(val))<=18 AND abs(val)<1e24
$$;

-- Relax desk.settlement_terms.products from a hardcoded single-product check to
-- any non-empty subset of desk.products(); save_settlement_terms validates every
-- elected product against settlement_data.statement_products and the agreement's
-- historical/current product coverage.
DO $$DECLARE c record;BEGIN
 FOR c IN SELECT conname FROM pg_catalog.pg_constraint
   WHERE conrelid='desk.settlement_terms'::regclass AND contype='c'
     AND pg_get_constraintdef(oid) LIKE '%products%' LOOP
  EXECUTE format('ALTER TABLE desk.settlement_terms DROP CONSTRAINT %I',c.conname);
 END LOOP;
END$$;
ALTER TABLE desk.settlement_terms
 ADD CONSTRAINT settlement_terms_products_registered_check
 CHECK(cardinality(products)>=1 AND products<@desk.products() AND array_position(products,NULL) IS NULL);

CREATE OR REPLACE FUNCTION desk.save_settlement_terms(catalog uuid,operation uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;original_until timestamptz;expected int;agreement desk.agreements;head desk.settlement_terms;month date;agreement_ref uuid;
 clock_ref jsonb;clock_catalog uuid;clock_revision uuid;clock_name text;products text[];covered_products text[];terms jsonb;fingerprint bytea;request_hash bytea;
 receipt desk.requests;identifier uuid;rev int;result jsonb;
BEGIN
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'settlement_terms_input';END IF;
 actor=desk.authority(catalog,'ManageAgreements',true);original_until=security.authority_until('ManageAgreements');
 IF NOT trading.rec_keys(body,ARRAY['agreementId','effectiveMonth','procedure','scopePolicy','products','dueGrouping','clock','taxTreatment','expectedRevision'])
  OR jsonb_typeof(body->'agreementId') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveMonth') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR jsonb_typeof(body->'products') IS DISTINCT FROM 'array'
  OR jsonb_typeof(body->'clock') NOT IN('object','null') THEN RAISE EXCEPTION 'settlement_terms_input';END IF;
 IF jsonb_typeof(body->'procedure') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'scopePolicy') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'dueGrouping') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'taxTreatment') IS DISTINCT FROM 'string'
  THEN RAISE EXCEPTION 'settlement_terms_policy';END IF;
 expected=(body->>'expectedRevision')::int;month=(body->>'effectiveMonth')::date;agreement_ref=(body->>'agreementId')::uuid;
 IF expected<0 OR NOT isfinite(month) OR extract(day FROM month)<>1 THEN RAISE EXCEPTION 'settlement_terms_input';END IF;
 IF jsonb_array_length(body->'products')=0
  OR EXISTS(SELECT FROM jsonb_array_elements(body->'products') x WHERE jsonb_typeof(x)<>'string')
 THEN RAISE EXCEPTION 'settlement_terms_product';END IF;
 SELECT array_agg(DISTINCT x ORDER BY x) INTO products FROM jsonb_array_elements_text(body->'products') x;
 IF products IS NULL OR cardinality(products)<>jsonb_array_length(body->'products')
  OR EXISTS(SELECT FROM unnest(products) p WHERE NOT EXISTS(SELECT FROM settlement_data.statement_products sp WHERE sp.product=p))
 THEN RAISE EXCEPTION 'settlement_terms_product';END IF;
 IF body->>'procedure' NOT IN('gross_each_payee_invoices_v1','net_we_issue_v1','net_counterparty_issues_v1')
  OR body->>'scopePolicy' IS DISTINCT FROM 'agreement_delivery_month_v1' OR body->>'taxTreatment' IS DISTINCT FROM 'no_tax_lines_v1'
  OR body->>'dueGrouping' NOT IN('due_instant_v1','due_date_in_zone_v1') THEN RAISE EXCEPTION 'settlement_terms_policy';END IF;
 clock_ref=body->'clock';
 IF (body->>'dueGrouping'='due_date_in_zone_v1')<>(jsonb_typeof(clock_ref)='object') THEN RAISE EXCEPTION 'settlement_terms_clock';END IF;
 IF jsonb_typeof(clock_ref)='object' THEN
  IF NOT trading.rec_keys(clock_ref,ARRAY['catalogId','revisionId','code']) THEN RAISE EXCEPTION 'settlement_terms_clock';END IF;
  clock_catalog=(clock_ref->>'catalogId')::uuid;clock_revision=(clock_ref->>'revisionId')::uuid;clock_name=clock_ref->>'code';
  IF NOT EXISTS(SELECT FROM ref_data.clock_captures c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed')
    WHERE(c.catalog_id,c.revision_id,c.clock_code)=(clock_catalog,clock_revision,clock_name))
   OR NOT security.reference_access(clock_catalog,'ReadMarketData') OR NOT security.reference_version_visible(clock_catalog,clock_revision)
   THEN RAISE EXCEPTION 'settlement_terms_clock';END IF;
 END IF;
 terms=jsonb_build_object('operation','settlement_terms_v1','agreementId',agreement_ref,'effectiveMonth',month,'procedure',body->>'procedure',
  'scopePolicy',body->>'scopePolicy','products',to_jsonb(products),'dueGrouping',body->>'dueGrouping','taxTreatment',body->>'taxTreatment',
  'clock',CASE WHEN clock_name IS NULL THEN NULL ELSE jsonb_build_array(clock_catalog,clock_revision,clock_name) END);
 fingerprint=sha256(convert_to(terms::text,'UTF8'));request_hash=sha256(fingerprint||int4send(expected));
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM desk.authority(catalog,'ManageAgreements',true);
 PERFORM desk.require_authority(catalog,'ManageAgreements',original_until);
 SELECT * INTO receipt FROM desk.requests WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF receipt.command_hash<>request_hash THEN RAISE EXCEPTION 'desk_request_conflict';END IF;
  RETURN receipt.outcome;
 END IF;
 SELECT * INTO agreement FROM desk.agreements a WHERE(a.catalog_id,a.id)=(catalog,agreement_ref);
 IF agreement.id IS NULL OR NOT desk.visible(catalog,agreement.publication_order,agreement.effective_at)
 THEN RAISE EXCEPTION 'settlement_terms_agreement';END IF;
 -- Agreement narrowing restricts new bookings, not settlement of deliveries booked under earlier revisions.
 SELECT array_agg(DISTINCT p) INTO covered_products
 FROM desk.agreements a CROSS JOIN LATERAL unnest(a.products) p
 WHERE(a.catalog_id,a.code)=(catalog,agreement.code) AND desk.visible(catalog,a.publication_order,a.effective_at);
 IF covered_products IS NULL OR NOT (products<@covered_products) THEN RAISE EXCEPTION 'settlement_terms_agreement';END IF;
 IF EXISTS(SELECT FROM desk.agreements a WHERE(a.catalog_id,a.code)=(catalog,agreement.code) AND a.revision>agreement.revision) THEN RAISE EXCEPTION 'desk_stale';END IF;
 SELECT * INTO head FROM desk.settlement_terms t WHERE(t.catalog_id,t.agreement_code)=(catalog,agreement.code) ORDER BY t.revision DESC LIMIT 1;
 IF head.id IS NOT NULL AND head.fact_hash=fingerprint THEN identifier=head.id;rev=head.revision;
 ELSE
  IF expected<>coalesce(head.revision,0) THEN RAISE EXCEPTION 'desk_stale';END IF;
  identifier=gen_random_uuid();rev=expected+1;
  INSERT INTO desk.settlement_terms VALUES(catalog,identifier,agreement.code,rev,agreement.id,month,body->>'procedure',body->>'scopePolicy',products,
   body->>'dueGrouping',clock_catalog,clock_revision,clock_name,body->>'taxTreatment',actor,desk.publication(catalog),fingerprint);
 END IF;
 result=jsonb_build_object('id',identifier,'agreementCode',agreement.code,'revision',rev);
 INSERT INTO desk.requests VALUES(catalog,actor,operation,request_hash,result);
 PERFORM desk.require_authority(catalog,'ManageAgreements',original_until);
 RETURN result;
END$$;

CREATE OR REPLACE FUNCTION desk.settlement_terms_directory(catalog uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM desk.authority(catalog,'ReadTradeParties',false);
 RETURN jsonb_build_object(
  'procedures',jsonb_build_array('gross_each_payee_invoices_v1','net_we_issue_v1','net_counterparty_issues_v1'),
  'dueGroupings',jsonb_build_array('due_instant_v1','due_date_in_zone_v1'),
  'products',(SELECT coalesce(jsonb_agg(sp.product ORDER BY sp.sort_order,sp.product),'[]') FROM settlement_data.statement_products sp),
  'productLabels',(SELECT coalesce(jsonb_object_agg(sp.product,sp.display_label),'{}') FROM settlement_data.statement_products sp),
  'scopePolicy','agreement_delivery_month_v1','taxTreatment','no_tax_lines_v1','working',security.current_write_context(),
  'canEdit',security.trading_access(catalog,'ManageAgreements') AND security.current_write_context(),
  'terms',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',t.id,'agreementCode',t.agreement_code,'revision',t.revision,'agreementId',t.agreement_id,
    'effectiveMonth',t.effective_month,'procedure',t.procedure,'scopePolicy',t.scope_policy,'products',to_jsonb(t.products),'dueGrouping',t.due_grouping,
    'clock',CASE WHEN t.clock_code IS NULL THEN NULL ELSE jsonb_build_object('catalogId',t.clock_catalog_id,'revisionId',t.clock_revision_id,'code',t.clock_code) END,
    'taxTreatment',t.tax_treatment) ORDER BY t.agreement_code,t.revision DESC),'[]')
   FROM desk.settlement_terms t WHERE t.catalog_id=catalog AND desk.visible(catalog,t.publication_order,'-infinity')),
  'agreements',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',a.id,'code',a.code,'name',a.name,'revision',a.revision) ORDER BY a.code),'[]') FROM(
   SELECT DISTINCT ON(a.code) a.* FROM desk.agreements a WHERE a.catalog_id=catalog AND desk.visible(catalog,a.publication_order,a.effective_at)
   ORDER BY a.code,a.revision DESC)a WHERE EXISTS(
    SELECT FROM desk.agreements hist CROSS JOIN LATERAL unnest(hist.products) p
    JOIN settlement_data.statement_products sp ON sp.product=p
    WHERE(hist.catalog_id,hist.code)=(catalog,a.code) AND desk.visible(catalog,hist.publication_order,hist.effective_at))),
  'agreementProducts',(SELECT coalesce(jsonb_object_agg(a.id::text,(
    SELECT coalesce(jsonb_agg(sp.product ORDER BY sp.sort_order,sp.product),'[]')
    FROM settlement_data.statement_products sp WHERE EXISTS(
     SELECT FROM desk.agreements hist WHERE(hist.catalog_id,hist.code)=(catalog,a.code)
      AND desk.visible(catalog,hist.publication_order,hist.effective_at) AND sp.product=ANY(hist.products)))),'{}') FROM(
   SELECT DISTINCT ON(a.code) a.* FROM desk.agreements a WHERE a.catalog_id=catalog AND desk.visible(catalog,a.publication_order,a.effective_at)
   ORDER BY a.code,a.revision DESC)a WHERE EXISTS(
    SELECT FROM desk.agreements hist CROSS JOIN LATERAL unnest(hist.products) p
    JOIN settlement_data.statement_products sp ON sp.product=p
    WHERE(hist.catalog_id,hist.code)=(catalog,a.code) AND desk.visible(catalog,hist.publication_order,hist.effective_at))),
  'clocks',(SELECT coalesce(jsonb_agg(jsonb_build_object('catalogId',c.catalog_id,'revisionId',c.revision_id,'code',c.clock_code) ORDER BY c.clock_code,c.revision_id),'[]')
   FROM ref_data.clock_captures c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed')
   WHERE security.reference_access(c.catalog_id,'ReadMarketData') AND security.reference_version_visible(c.catalog_id,c.revision_id)));
END$$;

CREATE OR REPLACE FUNCTION settlement_data.document_body_view(lines jsonb,due jsonb,excluded jsonb,receive numeric,pay numeric,net numeric) RETURNS jsonb
 LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object(
  'lines',(SELECT coalesce(jsonb_agg(jsonb_build_object('tradeId',l.trade_id,'billId',l.bill_id,'billOrdinal',l.bill_ordinal,
    'direction',CASE l.direction WHEN 1 THEN 'receive' ELSE 'pay' END,'dueAt',settlement_data.instant_text(l.due_at),'dueGroup',l.due_group,
    'amount',trim_scale(l.amount)::text)
    ||CASE WHEN l.product IS NOT NULL THEN jsonb_build_object('product',l.product,'sourceLabel',l.source_label) ELSE '{}'::jsonb END
    ORDER BY l.trade_id,l.bill_ordinal,l.direction DESC,l.due_at),'[]')
   FROM jsonb_to_recordset(lines) l(trade_id uuid,bill_id uuid,bill_ordinal integer,direction integer,due_at timestamptz,due_group text,amount numeric,product text,source_label text)),
  'dueRows',(SELECT coalesce(jsonb_agg(jsonb_build_object('dueGroup',r.due_group,'receive',trim_scale(r.receive)::text,'pay',trim_scale(r.pay)::text,
    'net',trim_scale(r.net)::text) ORDER BY r.due_group),'[]') FROM jsonb_to_recordset(due) r(due_group text,receive numeric,pay numeric,net numeric)),
  'totals',jsonb_build_object('receive',trim_scale(receive)::text,'pay',trim_scale(pay)::text,'net',trim_scale(net)::text),
  'notIncluded',(SELECT coalesce(jsonb_agg(jsonb_build_object('tradeId',x.trade_id,'cashSlot',x.cash_slot,'code',x.code,'reason',x.reason)
    ORDER BY x.trade_id,x.cash_slot),'[]') FROM jsonb_to_recordset(excluded) x(trade_id uuid,cash_slot integer,code text,reason text)))
$$;

CREATE OR REPLACE FUNCTION settlement_data.counterparty_document_view(d settlement_data.counterparty_documents) RETURNS jsonb
 LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE sp settlement_data.statement_products;part jsonb;all_lines jsonb='[]';BEGIN
 FOR sp IN SELECT * FROM settlement_data.statement_products ORDER BY sort_order,product LOOP
  EXECUTE format('SELECT %s($1,$2)',settlement_data.adapter_call_name(sp.view_lines_fn,'catalog uuid, doc_id uuid','jsonb'::regtype))
   INTO part USING d.catalog_id,d.id;
  IF part IS NOT NULL AND jsonb_typeof(part)='array' AND jsonb_array_length(part)>0 THEN
   all_lines=all_lines||part;
  END IF;
 END LOOP;
 RETURN jsonb_build_object('id',d.id,'number',d.display_number,'kind',d.kind,'label',d.label,'ordinal',d.ordinal,'previousId',d.previous_id,
  'month',to_char(d.month,'YYYY-MM-DD'),'documentDate',to_char(d.document_date,'YYYY-MM-DD'),'issuedAfterDue',d.issued_after_due,
  'layoutVersion',d.layout_version,'contentDigest',d.content_digest,'evidence',d.evidence,'effectiveAt',settlement_data.instant_text(d.effective_at),
  'agreement',(SELECT jsonb_build_object('id',a.id,'code',a.code,'name',a.name,'revision',a.revision) FROM desk.agreements a WHERE(a.catalog_id,a.id)=(d.catalog_id,d.agreement_id)),
  'currency',jsonb_build_object('catalogId',d.reference_catalog_id,'revisionId',d.reference_revision_id,'code',d.currency_code),
  'terms',(SELECT settlement_data.document_terms_view(t) FROM desk.settlement_terms t WHERE(t.catalog_id,t.id)=(d.catalog_id,d.terms_id)),
  'series',(SELECT jsonb_build_object('id',s.id,'code',s.code) FROM settlement_data.document_series s WHERE(s.catalog_id,s.id)=(d.catalog_id,d.series_id)),
  'legalEntity',settlement_data.document_party_view(d.catalog_id,'legal_entity',d.legal_entity_id,d.legal_entity_revision,d.legal_entity_details_id),
  'counterparty',settlement_data.document_party_view(d.catalog_id,'counterparty',d.counterparty_id,d.counterparty_revision,d.counterparty_details_id))
 ||settlement_data.document_body_view(
  all_lines,
  (SELECT coalesce(jsonb_agg(to_jsonb(r)),'[]') FROM settlement_data.counterparty_document_due_rows r WHERE(r.catalog_id,r.document_id)=(d.catalog_id,d.id)),
  (SELECT coalesce(jsonb_agg(to_jsonb(x)),'[]') FROM settlement_data.counterparty_document_exclusions x WHERE(x.catalog_id,x.document_id)=(d.catalog_id,d.id)),
  d.receive_total,d.pay_total,d.net_total);
END$$;

CREATE OR REPLACE FUNCTION settlement_data.assemble_counterparty_document(catalog uuid,context uuid,as_of timestamptz,p jsonb) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE scope_code text=p->>'agreementCode';scope_month date=(p->>'month')::date;
 entity_ref uuid=(p->>'legalEntityId')::uuid;party_ref uuid=(p->>'counterpartyId')::uuid;series_ref uuid=(p->>'seriesId')::uuid;
 ref_catalog uuid=(p#>>'{currency,catalogId}')::uuid;ref_revision uuid=(p#>>'{currency,revisionId}')::uuid;ref_code text=p#>>'{currency,code}';
 agreement desk.agreements;terms desk.settlement_terms;doc_kind text;prior settlement_data.counterparty_documents;series settlement_data.document_series;
 entity_revision integer;party_revision integer;entity_details uuid;party_details uuid;doc_date date;next_number bigint;
 sp settlement_data.statement_products;part jsonb;
 terms_valid boolean;later_doc boolean;changed_terms boolean;
 total_trades integer=0;any_unresolved boolean=false;any_spanning boolean=false;any_missing_terms boolean=false;
 any_incomplete boolean=false;any_currency_mismatch boolean=false;any_precision_error boolean=false;
 all_currency_revs text[]='{}';coverage_keys text[]='{}';
 lines jsonb='[]';due jsonb;excluded jsonb='[]';receive numeric;pay numeric;net numeric;doc_label text;late boolean;digest text;
 assemble_sig constant text='catalog uuid, context uuid, as_of timestamp with time zone, scope_code text, scope_month date, entity_ref uuid, party_ref uuid, ref_catalog uuid, ref_revision uuid, ref_code text, doc_kind text, has_prior boolean, terms desk.settlement_terms';
BEGIN
 SELECT * INTO agreement FROM desk.agreements a WHERE(a.catalog_id,a.code)=(catalog,scope_code)
  AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,as_of) ORDER BY a.revision DESC LIMIT 1;
 IF agreement.id IS NULL OR(agreement.legal_entity_id,agreement.counterparty_id) IS DISTINCT FROM(entity_ref,party_ref) THEN RAISE EXCEPTION 'settlement_document_input';END IF;
 SELECT * INTO terms FROM desk.settlement_terms t WHERE(t.catalog_id,t.agreement_code)=(catalog,scope_code) AND t.effective_month<=scope_month
  AND security.ppa_visible_at(catalog,t.publication_order,as_of,context,as_of) ORDER BY t.effective_month DESC,t.revision DESC LIMIT 1;
 terms_valid=(terms.id IS NOT NULL AND EXISTS(SELECT FROM unnest(terms.products) x JOIN settlement_data.statement_products rp ON rp.product=x));
 doc_kind=CASE WHEN terms_valid THEN CASE terms.procedure WHEN 'gross_each_payee_invoices_v1' THEN 'invoice' WHEN 'net_we_issue_v1' THEN 'net_statement' END END;
 later_doc=EXISTS(SELECT FROM settlement_data.counterparty_documents d WHERE(d.catalog_id,d.agreement_code,d.month)=(catalog,scope_code,scope_month) AND d.effective_at>as_of);
 changed_terms=terms_valid AND EXISTS(SELECT FROM settlement_data.counterparty_documents d JOIN desk.settlement_terms t ON(t.catalog_id,t.id)=(d.catalog_id,d.terms_id)
  WHERE(d.catalog_id,d.agreement_code,d.month)=(catalog,scope_code,scope_month) AND NOT settlement_data.same_election(t,terms));
 IF doc_kind IS NOT NULL THEN
  SELECT * INTO prior FROM settlement_data.counterparty_documents d WHERE(d.catalog_id,d.agreement_code,d.month,d.reference_catalog_id,d.reference_revision_id,d.currency_code,d.kind)
   =(catalog,scope_code,scope_month,ref_catalog,ref_revision,ref_code,doc_kind) ORDER BY d.ordinal DESC LIMIT 1;
 END IF;

 -- Run every registered product adapter before raising scope-level refusals so
 -- refusal precedence matches CounterpartyStatement.Assess identically.
 FOR sp IN SELECT * FROM settlement_data.statement_products ORDER BY sort_order,product LOOP
  EXECUTE format('SELECT %s($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13)',settlement_data.adapter_call_name(sp.assemble_fn,assemble_sig,'jsonb'::regtype))
   INTO part USING catalog,context,as_of,scope_code,scope_month,entity_ref,party_ref,ref_catalog,ref_revision,ref_code,doc_kind,(prior.id IS NOT NULL),terms;
  total_trades=total_trades+coalesce((part->>'tradeCount')::integer,0);
  IF total_trades>256 THEN RAISE EXCEPTION 'settlement_statement_limit';END IF;
  any_unresolved=any_unresolved OR coalesce((part->>'hasUnresolved')::boolean,false);
  any_spanning=any_spanning OR coalesce((part->>'hasSpanning')::boolean,false);
  IF coalesce((part->>'hasScopeActivity')::boolean,false) AND (NOT terms_valid OR NOT (sp.product=ANY(terms.products))) THEN
   any_missing_terms=true;
  END IF;
  IF terms_valid AND sp.product=ANY(terms.products) THEN
   any_currency_mismatch=any_currency_mismatch OR coalesce((part->>'hasCurrencyMismatch')::boolean,false);
   any_precision_error=any_precision_error OR coalesce((part->>'hasPrecisionError')::boolean,false);
   any_incomplete=any_incomplete OR coalesce((part->>'hasIncompleteOriginal')::boolean,false);
   IF part->'currencyRevisions' IS NOT NULL AND jsonb_typeof(part->'currencyRevisions')='array' THEN
    all_currency_revs=all_currency_revs||ARRAY(SELECT x FROM jsonb_array_elements_text(part->'currencyRevisions') x);
   END IF;
   IF part->'lines' IS NOT NULL AND jsonb_typeof(part->'lines')='array' AND jsonb_array_length(part->'lines')>0 THEN
    lines=lines||(part->'lines');
   END IF;
   IF part->'excluded' IS NOT NULL AND jsonb_typeof(part->'excluded')='array' AND jsonb_array_length(part->'excluded')>0 THEN
    excluded=excluded||(part->'excluded');
   END IF;
   IF part->'coverageKeys' IS NOT NULL AND jsonb_typeof(part->'coverageKeys')='array' THEN
    coverage_keys=coverage_keys||ARRAY(SELECT x FROM jsonb_array_elements_text(part->'coverageKeys') x);
   END IF;
  END IF;
 END LOOP;

 IF any_unresolved THEN RAISE EXCEPTION 'agreement_unresolved';END IF;
 IF any_spanning THEN RAISE EXCEPTION 'bill_spans_agreements';END IF;
 IF NOT terms_valid OR any_missing_terms THEN RAISE EXCEPTION 'settlement_terms_required';END IF;
 IF later_doc THEN RAISE EXCEPTION 'settlement_statement_later_document';END IF;
 IF changed_terms THEN RAISE EXCEPTION 'settlement_terms_changed_after_issue';END IF;
 IF any_currency_mismatch OR (SELECT count(DISTINCT x) FROM unnest(all_currency_revs) x)>1
 THEN RAISE EXCEPTION 'currency_revision_mismatch';END IF;
 IF doc_kind IS NULL THEN RAISE EXCEPTION 'settlement_document_procedure';END IF;
 IF any_precision_error THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 IF prior.id IS NULL AND any_incomplete THEN RAISE EXCEPTION 'settlement_statement_incomplete';END IF;
 IF jsonb_array_length(lines)=0 THEN RAISE EXCEPTION 'settlement_document_empty';END IF;
 IF EXISTS(SELECT FROM jsonb_array_elements(lines) l WHERE l->>'due_group' IS NULL) THEN RAISE EXCEPTION 'settlement_clock_coverage';END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object('due_group',r.due_group,'receive',r.receive,'pay',r.pay,'net',CASE WHEN doc_kind='net_statement' THEN r.receive+r.pay END)),'[]'),
  coalesce(sum(r.receive),0),coalesce(sum(r.pay),0) INTO due,receive,pay FROM(
  SELECT l.due_group,coalesce(sum(l.amount) FILTER(WHERE l.direction=1),0) receive,coalesce(sum(l.amount) FILTER(WHERE l.direction=-1),0) pay
  FROM jsonb_to_recordset(lines) l(due_group text,direction integer,amount numeric) GROUP BY l.due_group)r;
 net=CASE WHEN doc_kind='net_statement' THEN receive+pay END;
 IF NOT settlement_data.fits_exact_number(receive) OR NOT settlement_data.fits_exact_number(pay)
  OR (net IS NOT NULL AND NOT settlement_data.fits_exact_number(net))
  OR EXISTS(SELECT FROM jsonb_to_recordset(due) r(receive numeric,pay numeric,net numeric)
   WHERE NOT settlement_data.fits_exact_number(r.receive) OR NOT settlement_data.fits_exact_number(r.pay)
    OR (r.net IS NOT NULL AND NOT settlement_data.fits_exact_number(r.net)))
  OR EXISTS(SELECT FROM jsonb_to_recordset(lines) l(amount numeric) WHERE NOT settlement_data.fits_exact_number(l.amount))
 THEN RAISE EXCEPTION 'settlement_amount_precision';END IF;
 doc_label=CASE WHEN doc_kind='net_statement' THEN 'net_statement' WHEN receive>0 THEN 'invoice' WHEN receive<0 THEN 'credit_note' ELSE 'nil_statement' END;
 SELECT EXISTS(SELECT FROM jsonb_to_recordset(lines) l(due_at timestamptz) WHERE l.due_at<as_of) INTO late;

 SELECT e.revision INTO entity_revision FROM trading.legal_entities e WHERE(e.catalog_id,e.id)=(catalog,entity_ref)
  AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of) ORDER BY e.revision DESC LIMIT 1;
 SELECT e.revision INTO party_revision FROM trading.counterparties e WHERE(e.catalog_id,e.id)=(catalog,party_ref)
  AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of) ORDER BY e.revision DESC LIMIT 1;
 SELECT d.id INTO entity_details FROM desk.legal_entity_billing_details d WHERE(d.catalog_id,d.party_id)=(catalog,entity_ref)
  AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of) ORDER BY d.effective_at DESC,d.revision DESC LIMIT 1;
 SELECT d.id INTO party_details FROM desk.counterparty_billing_details d WHERE(d.catalog_id,d.party_id)=(catalog,party_ref)
  AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of) ORDER BY d.effective_at DESC,d.revision DESC LIMIT 1;
 IF entity_revision IS NULL OR party_revision IS NULL THEN RAISE EXCEPTION 'settlement_document_input';END IF;
 IF entity_details IS NULL OR party_details IS NULL THEN RAISE EXCEPTION 'settlement_billing_details_required';END IF;
 SELECT * INTO series FROM settlement_data.document_series s WHERE(s.catalog_id,s.id)=(catalog,series_ref)
  AND security.ppa_visible_at(catalog,s.publication_order,as_of,context,as_of);
 IF series.id IS NULL THEN RAISE EXCEPTION 'settlement_document_input';END IF;
 IF series.legal_entity_id<>entity_ref THEN RAISE EXCEPTION 'settlement_series_entity';END IF;
 doc_date=settlement_data.clock_local_date(series.clock_catalog_id,series.clock_revision_id,series.clock_code,as_of);
 IF doc_date IS NULL THEN RAISE EXCEPTION 'settlement_clock_coverage';END IF;
 IF EXISTS(SELECT FROM settlement_data.counterparty_documents d WHERE(d.catalog_id,d.series_id)=(catalog,series.id) AND d.document_date>doc_date)
  THEN RAISE EXCEPTION 'settlement_document_date_out_of_order';END IF;
 SELECT coalesce(max(d.number)+1,series.first_number) INTO next_number FROM settlement_data.counterparty_documents d WHERE(d.catalog_id,d.series_id)=(catalog,series.id);
 IF next_number>=10::numeric^series.width THEN RAISE EXCEPTION 'settlement_series_exhausted';END IF;
 digest=settlement_data.counterparty_document_digest(doc_kind,agreement.id,scope_month,ref_catalog,ref_revision,ref_code,terms.id,series.id,doc_date,
  entity_ref,entity_revision,entity_details,party_ref,party_revision,party_details,
  ARRAY(SELECT DISTINCT x FROM unnest(coverage_keys) x),
  ARRAY(SELECT x.trade_id||'/'||x.cash_slot||'/'||x.reason||'/'||x.code FROM jsonb_to_recordset(excluded) x(trade_id uuid,cash_slot integer,reason text,code text)));
 RETURN jsonb_build_object('digest',digest,'number',next_number,'nextNumber',series.prefix||lpad(next_number::text,series.width,'0'),
  'model',jsonb_build_object('kind',doc_kind,'label',doc_label,'ordinal',coalesce(prior.ordinal,0)+1,'previousId',prior.id,
   'month',to_char(scope_month,'YYYY-MM-DD'),'documentDate',to_char(doc_date,'YYYY-MM-DD'),'issuedAfterDue',late,'layoutVersion','counterparty_document_layout_v1',
   'agreement',jsonb_build_object('id',agreement.id,'code',agreement.code,'name',agreement.name,'revision',agreement.revision),
   'currency',jsonb_build_object('catalogId',ref_catalog,'revisionId',ref_revision,'code',ref_code),
   'terms',settlement_data.document_terms_view(terms),'series',jsonb_build_object('id',series.id,'code',series.code),
   'legalEntity',settlement_data.document_party_view(catalog,'legal_entity',entity_ref,entity_revision,entity_details),
   'counterparty',settlement_data.document_party_view(catalog,'counterparty',party_ref,party_revision,party_details))
   ||settlement_data.document_body_view(lines,due,excluded,receive,pay,net),
  'record',jsonb_build_object('kind',doc_kind,'label',doc_label,'agreement_id',agreement.id,'terms_id',terms.id,'series_id',series.id,
   'prefix',series.prefix,'width',series.width,'prior_id',prior.id,'ordinal',coalesce(prior.ordinal,0)+1,'document_date',doc_date,
   'entity_revision',entity_revision,'party_revision',party_revision,'entity_details',entity_details,'party_details',party_details,
   'receive',receive,'pay',pay,'net',net,'late',late,'lines',lines,'due',due,'excluded',excluded));
END$$;

CREATE OR REPLACE FUNCTION security.issue_counterparty_document(catalog uuid,body jsonb,as_of timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE until_at timestamptz;p jsonb=body->'preview';operation uuid=(body->>'operationId')::uuid;old jsonb;draft jsonb;r jsonb;actor uuid;
 sp settlement_data.statement_products;identity uuid=gen_random_uuid();result jsonb;BEGIN
 until_at=settlement_data.document_authority(catalog);
 old=security.replay_counterparty_document(catalog,operation,body);IF old IS NOT NULL THEN RETURN old;END IF;
 IF as_of IS NULL OR NOT isfinite(as_of) OR context IS NULL THEN RAISE EXCEPTION 'settlement_document_input';END IF;
 PERFORM settlement_data.require_document_issuer(catalog,until_at);
 draft=settlement_data.assemble_counterparty_document(catalog,context,as_of,p);r=draft->'record';
 IF draft->>'digest' IS DISTINCT FROM body->>'contentDigest' THEN RAISE EXCEPTION 'settlement_document_stale_preview';END IF;
 IF(r->>'prior_id')::uuid IS DISTINCT FROM(body->>'expectedPreviousId')::uuid THEN RAISE EXCEPTION 'settlement_document_conflict';END IF;
 SELECT q.actor_id INTO actor FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
  AND q.runtime_login=session_user;
 INSERT INTO settlement_data.counterparty_documents VALUES(catalog,identity,p->>'agreementCode',(r->>'agreement_id')::uuid,(p->>'month')::date,
  (p#>>'{currency,catalogId}')::uuid,(p#>>'{currency,revisionId}')::uuid,p#>>'{currency,code}',r->>'kind',(r->>'ordinal')::integer,(r->>'prior_id')::uuid,
  (r->>'terms_id')::uuid,(r->>'series_id')::uuid,(p->>'legalEntityId')::uuid,(r->>'entity_revision')::integer,(p->>'counterpartyId')::uuid,
  (r->>'party_revision')::integer,(r->>'entity_details')::uuid,(r->>'party_details')::uuid,(draft->>'number')::bigint,draft->>'nextNumber',
  (r->>'document_date')::date,r->>'label',(r->>'receive')::numeric,(r->>'pay')::numeric,(r->>'net')::numeric,(r->>'late')::boolean,
  'counterparty_document_layout_v1',draft->>'digest',btrim(body->>'evidence'),actor,desk.publication(catalog),as_of);
 INSERT INTO settlement_data.counterparty_document_due_rows SELECT catalog,identity,x.due_group,x.receive,x.pay,x.net
  FROM jsonb_to_recordset(r->'due') x(due_group text,receive numeric,pay numeric,net numeric);
 FOR sp IN SELECT * FROM settlement_data.statement_products ORDER BY sort_order,product LOOP
  EXECUTE format('SELECT %s($1,$2,$3)',settlement_data.adapter_call_name(sp.persist_fn,'catalog uuid, doc_id uuid, lines jsonb','void'::regtype))
   USING catalog,identity,(r->'lines');
 END LOOP;
 INSERT INTO settlement_data.counterparty_document_exclusions SELECT catalog,identity,x.trade_id,x.cash_slot,x.code,x.reason
  FROM jsonb_to_recordset(r->'excluded') x(trade_id uuid,cash_slot integer,code text,reason text);
 result=jsonb_build_object('operationId',operation,'documentId',identity,'number',draft->>'nextNumber','kind',r->>'kind','label',r->>'label',
  'ordinal',(r->>'ordinal')::integer,'previousId',(r->>'prior_id')::uuid);
 INSERT INTO settlement_data.counterparty_document_commands VALUES(catalog,operation,actor,identity,body,result);
 PERFORM settlement_data.require_document_issuer(catalog,until_at);
 RETURN result;
END$$;

CREATE OR REPLACE FUNCTION settlement_data.require_conserved_counterparty_document() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE agreement desk.agreements;terms desk.settlement_terms;prev_terms desk.settlement_terms;
 series settlement_data.document_series;sp settlement_data.statement_products;
 part jsonb;all_lines jsonb='[]';coverage_keys text[]='{}';receive numeric;pay numeric;BEGIN
 SELECT * INTO STRICT agreement FROM desk.agreements a WHERE(a.catalog_id,a.id)=(NEW.catalog_id,NEW.agreement_id);
 SELECT * INTO STRICT terms FROM desk.settlement_terms t WHERE(t.catalog_id,t.id)=(NEW.catalog_id,NEW.terms_id);
 SELECT * INTO STRICT series FROM settlement_data.document_series s WHERE(s.catalog_id,s.id)=(NEW.catalog_id,NEW.series_id);
 IF (agreement.legal_entity_id,agreement.counterparty_id) IS DISTINCT FROM (NEW.legal_entity_id,NEW.counterparty_id)
  OR terms.effective_month>NEW.month
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 IF NEW.previous_id IS NOT NULL THEN
  SELECT t.* INTO prev_terms FROM settlement_data.counterparty_documents d
   JOIN desk.settlement_terms t ON(t.catalog_id,t.id)=(d.catalog_id,d.terms_id)
   WHERE(d.catalog_id,d.id)=(NEW.catalog_id,NEW.previous_id);
  IF prev_terms.id IS NULL OR NOT settlement_data.same_election(prev_terms,terms)
  THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 END IF;
 FOR sp IN SELECT * FROM settlement_data.statement_products ORDER BY sort_order,product LOOP
  EXECUTE format('SELECT %s($1,$2)',settlement_data.adapter_call_name(sp.verify_fn,'d settlement_data.counterparty_documents, terms desk.settlement_terms','jsonb'::regtype))
   INTO part USING NEW,terms;
  IF part->'lines' IS NOT NULL AND jsonb_typeof(part->'lines')='array' AND jsonb_array_length(part->'lines')>0 THEN
   all_lines=all_lines||(part->'lines');
  END IF;
  IF part->'coverageKeys' IS NOT NULL AND jsonb_typeof(part->'coverageKeys')='array' THEN
   coverage_keys=coverage_keys||ARRAY(SELECT x FROM jsonb_array_elements_text(part->'coverageKeys') x);
  END IF;
 END LOOP;
 SELECT coalesce(sum(r.receive),0),coalesce(sum(r.pay),0) INTO receive,pay FROM settlement_data.counterparty_document_due_rows r
  WHERE(r.catalog_id,r.document_id)=(NEW.catalog_id,NEW.id);
 IF jsonb_array_length(all_lines)=0 OR cardinality(coverage_keys)=0
  OR EXISTS(SELECT FROM(
    SELECT l.due_group,coalesce(sum(l.amount) FILTER(WHERE l.direction=1),0) receive,coalesce(sum(l.amount) FILTER(WHERE l.direction=-1),0) pay
    FROM jsonb_to_recordset(all_lines) l(due_group text,direction integer,amount numeric) GROUP BY l.due_group)want
   FULL JOIN(SELECT r.due_group,r.receive,r.pay,r.net FROM settlement_data.counterparty_document_due_rows r WHERE(r.catalog_id,r.document_id)=(NEW.catalog_id,NEW.id))have
    USING(due_group)
   WHERE(want.receive,want.pay) IS DISTINCT FROM(have.receive,have.pay) OR have.net IS DISTINCT FROM CASE WHEN NEW.kind='net_statement' THEN want.receive+want.pay END)
  OR(NEW.receive_total,NEW.pay_total,NEW.net_total) IS DISTINCT FROM(receive,pay,CASE WHEN NEW.kind='net_statement' THEN receive+pay END)
  OR NEW.label IS DISTINCT FROM(CASE WHEN NEW.kind='net_statement' THEN 'net_statement' WHEN receive>0 THEN 'invoice' WHEN receive<0 THEN 'credit_note' ELSE 'nil_statement' END)
  OR NEW.issued_after_due IS DISTINCT FROM EXISTS(SELECT FROM jsonb_to_recordset(all_lines) l(due_at timestamptz) WHERE l.due_at<NEW.effective_at)
  OR NEW.kind IS DISTINCT FROM(CASE terms.procedure WHEN 'gross_each_payee_invoices_v1' THEN 'invoice' WHEN 'net_we_issue_v1' THEN 'net_statement' END)
  OR NEW.display_number IS DISTINCT FROM series.prefix||lpad(NEW.number::text,series.width,'0') OR NEW.number>=10::numeric^series.width
  OR NEW.document_date IS DISTINCT FROM settlement_data.clock_local_date(series.clock_catalog_id,series.clock_revision_id,series.clock_code,NEW.effective_at)
  OR NEW.previous_id IS NOT NULL AND NOT EXISTS(SELECT FROM settlement_data.counterparty_documents d WHERE(d.catalog_id,d.id)=(NEW.catalog_id,NEW.previous_id)
   AND d.ordinal=NEW.ordinal-1 AND d.effective_at<=NEW.effective_at)
  OR NEW.content_digest IS DISTINCT FROM settlement_data.counterparty_document_digest(NEW.kind,NEW.agreement_id,NEW.month,NEW.reference_catalog_id,
   NEW.reference_revision_id,NEW.currency_code,NEW.terms_id,NEW.series_id,NEW.document_date,NEW.legal_entity_id,NEW.legal_entity_revision,
   NEW.legal_entity_details_id,NEW.counterparty_id,NEW.counterparty_revision,NEW.counterparty_details_id,
   ARRAY(SELECT DISTINCT x FROM unnest(coverage_keys) x),
   ARRAY(SELECT x.trade_id||'/'||x.cash_slot||'/'||x.reason||'/'||x.code FROM settlement_data.counterparty_document_exclusions x
    WHERE(x.catalog_id,x.document_id)=(NEW.catalog_id,NEW.id)))
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 RETURN NEW;
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'settlement_data.adapter_call_name(text,text,regtype)',
  'settlement_data.validate_statement_product()',
  'settlement_data.require_new_document_child()',
  'settlement_data.same_election(desk.settlement_terms,desk.settlement_terms)',
  'settlement_data.fits_exact_number(numeric)',
  'desk.save_settlement_terms(uuid,uuid,jsonb)',
  'desk.settlement_terms_directory(uuid)',
  'settlement_data.document_body_view(jsonb,jsonb,jsonb,numeric,numeric,numeric)',
  'settlement_data.counterparty_document_view(settlement_data.counterparty_documents)',
  'settlement_data.assemble_counterparty_document(uuid,uuid,timestamptz,jsonb)',
  'security.issue_counterparty_document(uuid,jsonb,timestamptz,uuid)',
  'settlement_data.require_conserved_counterparty_document()'
 ]::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION desk.save_settlement_terms(uuid,uuid,jsonb),desk.settlement_terms_directory(uuid),
 security.issue_counterparty_document(uuid,jsonb,timestamptz,uuid) TO openetrm_runtime;
COMMIT;
