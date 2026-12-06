-- F2 crude parcel landed-cost enrollment, shared accounting-book coverage,
-- four-eyes policy publication, minimal native structural visibility (CP24)
-- and atomic system-derived native dispatch/void participation (CP22/CP23/CP25).
-- Current consumers: CrudeParcelCostStore, CrudeParcelStore, CrudeLifecycleStore,
-- and tools/check_crude_parcel_cost.py.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Pin every existing function upgraded by this migration (definition, owner, ACL, settings).
DO $guard$
DECLARE
 spec record;
 p pg_proc;
 actual_acl aclitem[];
 expected_acl aclitem[];
BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('security.read_crude_lifecycle(uuid,uuid)',
   '4407d5f6bd51a0c125f1d3c65a84be1dad9435743471f01b040b87609ec31e17',
   'openetrm_security_owner',true,'v',false,false,'u',ARRAY['search_path=pg_catalog'],
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']),
  ('security.read_crude_parcel(uuid,uuid)',
   '907fc57c401e4c25496531a8a6a7bd19d76185f0fbcd182a22d26fe9ec014621',
   'openetrm_security_owner',true,'v',false,false,'u',ARRAY['search_path=pg_catalog'],
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']),
  ('security.record_crude_lifecycle(uuid,text,jsonb,timestamp with time zone,uuid)',
   '008291f21d6a71d01e78774b008488fccf9b5d4f18d022c51c750382704ee459',
   'openetrm_security_owner',true,'v',false,false,'u',ARRAY['search_path=pg_catalog'],
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']),
  ('security.record_crude_parcel_command(uuid,uuid,text,jsonb,jsonb,timestamp with time zone,uuid,uuid)',
   '803e05647134fe9fefaf3976c414599dce55ba0e5364f8df28ab2623b318e65d',
   'openetrm_security_owner',true,'v',false,false,'u',ARRAY['search_path=pg_catalog'],
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']),
  ('trading.crude_parcel_fact(text,jsonb,timestamp with time zone)',
   '65706f69e535dba0a5dbeee92e5330b16363bb386e577ac5ba52d5c8e0954224',
   'openetrm_security_owner',false,'i',false,false,'u',ARRAY['search_path=pg_catalog'],
   ARRAY['openetrm_security_owner=X/openetrm_security_owner'])
 ) AS v(signature,digest,owner_name,definer,vol_code,is_strict,leakproof,par_code,config_vals,acl_items)
 LOOP
  SELECT * INTO p FROM pg_proc WHERE oid=to_regprocedure(spec.signature);
  IF NOT FOUND THEN
   RAISE EXCEPTION 'crude_parcel_cost_upgrade: missing helper %',spec.signature;
  END IF;
  SELECT array_agg(a ORDER BY a::text) INTO actual_acl FROM unnest(coalesce(p.proacl,acldefault('f',p.proowner))) a;
  SELECT array_agg(x::aclitem ORDER BY x::aclitem::text) INTO expected_acl FROM unnest(spec.acl_items) x;
  IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex') IS DISTINCT FROM spec.digest
   OR pg_get_userbyid(p.proowner) IS DISTINCT FROM spec.owner_name
   OR p.prosecdef IS DISTINCT FROM spec.definer
   OR p.provolatile IS DISTINCT FROM spec.vol_code::"char"
   OR p.proisstrict IS DISTINCT FROM spec.is_strict
   OR p.proleakproof IS DISTINCT FROM spec.leakproof
   OR p.proparallel IS DISTINCT FROM spec.par_code::"char"
   OR p.proconfig IS DISTINCT FROM spec.config_vals
   OR actual_acl IS DISTINCT FROM expected_acl
  THEN
   RAISE EXCEPTION 'crude_parcel_cost_upgrade: unexpected helper %',spec.signature;
  END IF;
 END LOOP;
END$guard$;

-- Explicit F0 finance capabilities: no automatic grants to existing roles.
INSERT INTO security.permissions VALUES
 ('ReadParcelCosts'),
 ('RecordParcelCosts'),
 ('ManageAccountingPolicies');

-- Pin exact (trade_id, revision, [instrument_id], book_id) on the official trade ledger table
-- so enrolled cost scopes and dispatch participations enforce trading-book membership at FK level.
ALTER TABLE trading_ledger.crude_trade_revisions
 ADD CONSTRAINT crude_trade_revisions_trade_book_key UNIQUE(catalog_id,trade_id,revision,book_id),
 ADD CONSTRAINT crude_trade_revisions_trade_instrument_book_key UNIQUE(catalog_id,trade_id,revision,instrument_id,book_id);

-- Resolve effective enabled human accountable principal for four-eyes approval checks (AC28).
-- Direct humans resolve to themselves; delegated agents resolve to their enabled human delegator
-- through the active workspace-scoped delegation. Service principals, service-delegated agents,
-- un-delegated agents, disabled humans, and revoked/expired delegations return NULL.
CREATE FUNCTION security.effective_accountable_principal(actor uuid,delegation uuid,tenant uuid,workspace uuid) RETURNS uuid
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT CASE
  WHEN delegation IS NULL THEN (
   SELECT p.id FROM security.principals p
   WHERE p.id=actor AND p.kind='human' AND p.enabled IS TRUE
  )
  ELSE (
   SELECT h.id
   FROM security.agent_delegations d
   JOIN security.principals a ON a.id=d.agent_id AND a.kind='agent' AND a.enabled IS TRUE
   JOIN security.principals h ON h.id=d.delegator_id AND h.kind='human' AND h.enabled IS TRUE
   WHERE d.id=delegation AND d.agent_id=actor
    AND (d.tenant_id,d.workspace_id)=(tenant,workspace)
    AND NOT d.revoked
    AND d.granted_from<=clock_timestamp() AND d.granted_to>clock_timestamp()
  )
 END
$$;

-- Shared cross-asset accounting-book identity, versioned trading-book coverage,
-- immutable book source-population generation log and four-eyes cost policy profiles.
CREATE TABLE settlement_data.accounting_books(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 code ref_data.code NOT NULL,
 name text NOT NULL CHECK(btrim(name)<>'' AND length(name)<=120),
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL,
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 currency_code ref_data.code NOT NULL,
 context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,code),
 UNIQUE(catalog_id,id,legal_entity_id,legal_entity_revision),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.accounting_book_coverage_revisions(
 catalog_id uuid NOT NULL,
 accounting_book_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 previous_revision integer,
 evidence text NOT NULL CHECK(btrim(evidence)<>'' AND length(evidence)<=500),
 context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,accounting_book_id,revision),
 CHECK((revision=1)=(previous_revision IS NULL)),
 CHECK(previous_revision IS NULL OR previous_revision=revision-1),
 FOREIGN KEY(catalog_id,accounting_book_id) REFERENCES settlement_data.accounting_books(catalog_id,id),
 FOREIGN KEY(catalog_id,accounting_book_id,previous_revision) REFERENCES settlement_data.accounting_book_coverage_revisions(catalog_id,accounting_book_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.accounting_book_coverage_books(
 catalog_id uuid NOT NULL,
 accounting_book_id uuid NOT NULL,
 coverage_revision integer NOT NULL,
 trading_book_id uuid NOT NULL,
 PRIMARY KEY(catalog_id,accounting_book_id,coverage_revision,trading_book_id),
 FOREIGN KEY(catalog_id,accounting_book_id,coverage_revision) REFERENCES settlement_data.accounting_book_coverage_revisions(catalog_id,accounting_book_id,revision),
 FOREIGN KEY(catalog_id,trading_book_id) REFERENCES trading.books(catalog_id,id)
);

CREATE TABLE settlement_data.accounting_book_population_events(
 catalog_id uuid NOT NULL,
 accounting_book_id uuid NOT NULL,
 generation bigint NOT NULL CHECK(generation>0),
 event_kind text NOT NULL CHECK(event_kind IN('coverage_revision','parcel_cost_enrollment','crude_dispatch_participation','crude_invoice_void_participation')),
 source_id uuid NOT NULL,
 parcel_id uuid,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,accounting_book_id,generation),
 UNIQUE(catalog_id,accounting_book_id,event_kind,source_id),
 FOREIGN KEY(catalog_id,accounting_book_id) REFERENCES settlement_data.accounting_books(catalog_id,id),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.parcel_cost_policy_proposals(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 policy_code ref_data.code NOT NULL,
 version integer NOT NULL CHECK(version>0),
 accounting_book_id uuid NOT NULL,
 accounting_book_coverage_revision integer NOT NULL,
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 currency_code ref_data.code NOT NULL,
 quantity_code ref_data.code NOT NULL,
 rounding_policy text NOT NULL CHECK(rounding_policy='currency_minor_units_to_even_v1'),
 decimal_places integer NOT NULL CHECK(decimal_places BETWEEN 0 AND 12),
 max_lifetime_claims integer NOT NULL CHECK(max_lifetime_claims BETWEEN 1 AND 1000),
 max_accepted_freight_revisions integer NOT NULL CHECK(max_accepted_freight_revisions BETWEEN 1 AND 100000),
 request_digest text NOT NULL CHECK(request_digest ~ '^[0-9a-f]{64}$'),
 evidence text NOT NULL CHECK(btrim(evidence)<>'' AND length(evidence)<=500),
 preparer_actor_id uuid NOT NULL REFERENCES security.principals(id),
 preparer_accountable_id uuid NOT NULL REFERENCES security.principals(id),
 preparer_delegation_id uuid REFERENCES security.agent_delegations(id),
 context_id uuid NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,accounting_book_id,policy_code,version),
 FOREIGN KEY(catalog_id,accounting_book_id) REFERENCES settlement_data.accounting_books(catalog_id,id),
 FOREIGN KEY(catalog_id,accounting_book_id,accounting_book_coverage_revision)
  REFERENCES settlement_data.accounting_book_coverage_revisions(catalog_id,accounting_book_id,revision),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,quantity_code) REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.parcel_cost_policy_approvals(
 catalog_id uuid NOT NULL,
 proposal_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 previous_revision integer,
 state text NOT NULL CHECK(state IN('published','withdrawn')),
 expected_digest text NOT NULL CHECK(expected_digest ~ '^[0-9a-f]{64}$'),
 evidence text NOT NULL CHECK(btrim(evidence)<>'' AND length(evidence)<=500),
 approver_actor_id uuid NOT NULL REFERENCES security.principals(id),
 approver_accountable_id uuid NOT NULL REFERENCES security.principals(id),
 approver_delegation_id uuid REFERENCES security.agent_delegations(id),
 context_id uuid NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,proposal_id,revision),
 CHECK((revision=1)=(previous_revision IS NULL)),
 CHECK(previous_revision IS NULL OR previous_revision=revision-1),
 FOREIGN KEY(catalog_id,proposal_id) REFERENCES settlement_data.parcel_cost_policy_proposals(catalog_id,id),
 FOREIGN KEY(catalog_id,proposal_id,previous_revision) REFERENCES settlement_data.parcel_cost_policy_approvals(catalog_id,proposal_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Parcel cost scope enrollment over an existing D533 parcel & whole owned receipt.
CREATE TABLE trading.crude_parcel_cost_scopes(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 fulfillment_plan_id uuid NOT NULL,
 fulfillment_ordinal integer NOT NULL,
 receipt_id uuid NOT NULL,
 purchase_trade_id uuid NOT NULL,
 purchase_trade_revision integer NOT NULL,
 purchase_instrument_id uuid NOT NULL,
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL,
 accounting_book_id uuid NOT NULL,
 accounting_book_coverage_revision integer NOT NULL,
 trading_book_id uuid NOT NULL,
 policy_proposal_id uuid NOT NULL,
 policy_approval_revision integer NOT NULL,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 evidence text NOT NULL CHECK(btrim(evidence)<>'' AND length(evidence)<=500),
 context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_id),
 UNIQUE(catalog_id,receipt_id),
 UNIQUE(catalog_id,id,parcel_id,receipt_id,trading_book_id),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,fulfillment_plan_id,fulfillment_ordinal) REFERENCES trading.crude_parcel_fulfillments(catalog_id,plan_id,ordinal),
 FOREIGN KEY(catalog_id,receipt_id,purchase_trade_id) REFERENCES trading.crude_receipts(catalog_id,id,trade_id),
 FOREIGN KEY(catalog_id,purchase_trade_id,purchase_trade_revision,purchase_instrument_id,trading_book_id)
  REFERENCES trading_ledger.crude_trade_revisions(catalog_id,trade_id,revision,instrument_id,book_id),
 FOREIGN KEY(catalog_id,accounting_book_id,legal_entity_id,legal_entity_revision)
  REFERENCES settlement_data.accounting_books(catalog_id,id,legal_entity_id,legal_entity_revision),
 FOREIGN KEY(catalog_id,accounting_book_id,accounting_book_coverage_revision,trading_book_id)
  REFERENCES settlement_data.accounting_book_coverage_books(catalog_id,accounting_book_id,coverage_revision,trading_book_id),
 FOREIGN KEY(catalog_id,policy_proposal_id,policy_approval_revision)
  REFERENCES settlement_data.parcel_cost_policy_approvals(catalog_id,proposal_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Disclosed structural-only revisions visible under native trade/parcel authority (CP24).
-- Advances ONLY when a disclosed structural constraint changes, never on hidden financial state.
CREATE TABLE trading.crude_parcel_structural_revisions(
 catalog_id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 enrollment_id uuid NOT NULL,
 receipt_id uuid NOT NULL,
 required_quantity ref_data.exact_number NOT NULL CHECK(required_quantity>0),
 allowed_trading_book_id uuid NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,parcel_id,revision),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,enrollment_id) REFERENCES trading.crude_parcel_cost_scopes(catalog_id,id),
 FOREIGN KEY(catalog_id,receipt_id) REFERENCES trading.crude_receipts(catalog_id,id),
 FOREIGN KEY(catalog_id,allowed_trading_book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_parcel_structural_receipt_idx ON trading.crude_parcel_structural_revisions(catalog_id,receipt_id,revision DESC);

-- System-derived dispatch participation keyed uniquely by native trading.crude_dispatches.id (CP23).
CREATE TABLE trading.crude_parcel_cost_dispatches(
 catalog_id uuid NOT NULL,
 dispatch_id uuid NOT NULL,
 cost_scope_id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 receipt_id uuid NOT NULL,
 allocation_id uuid NOT NULL,
 sale_trade_id uuid NOT NULL,
 sale_trade_revision integer NOT NULL,
 sale_trading_book_id uuid NOT NULL,
 allocation_ordinal integer NOT NULL CHECK(allocation_ordinal>0),
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 accounting_book_id uuid NOT NULL,
 coverage_revision integer NOT NULL,
 population_generation bigint NOT NULL CHECK(population_generation>0),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,dispatch_id),
 UNIQUE(catalog_id,cost_scope_id,allocation_ordinal),
 FOREIGN KEY(catalog_id,dispatch_id) REFERENCES trading.crude_dispatches(catalog_id,id),
 FOREIGN KEY(catalog_id,cost_scope_id,parcel_id,receipt_id,sale_trading_book_id)
  REFERENCES trading.crude_parcel_cost_scopes(catalog_id,id,parcel_id,receipt_id,trading_book_id),
 FOREIGN KEY(catalog_id,allocation_id) REFERENCES trading.crude_inventory_allocations(catalog_id,id),
 FOREIGN KEY(catalog_id,sale_trade_id,sale_trade_revision,sale_trading_book_id)
  REFERENCES trading_ledger.crude_trade_revisions(catalog_id,trade_id,revision,book_id),
 FOREIGN KEY(catalog_id,accounting_book_id,population_generation)
  REFERENCES settlement_data.accounting_book_population_events(catalog_id,accounting_book_id,generation),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- System-derived pending participation on permitted native acquisition-invoice void (CP25).
CREATE TABLE trading.crude_parcel_cost_void_events(
 catalog_id uuid NOT NULL,
 void_event_id uuid NOT NULL,
 invoice_id uuid NOT NULL,
 cost_scope_id uuid NOT NULL,
 accounting_book_id uuid NOT NULL,
 population_generation bigint NOT NULL CHECK(population_generation>0),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,void_event_id),
 FOREIGN KEY(catalog_id,void_event_id) REFERENCES trading.crude_invoice_voids(catalog_id,id),
 FOREIGN KEY(catalog_id,invoice_id) REFERENCES trading.crude_invoices(catalog_id,id),
 FOREIGN KEY(catalog_id,cost_scope_id) REFERENCES trading.crude_parcel_cost_scopes(catalog_id,id),
 FOREIGN KEY(catalog_id,accounting_book_id,population_generation)
  REFERENCES settlement_data.accounting_book_population_events(catalog_id,accounting_book_id,generation),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Actor-private idempotent command receipts for accounting books, cost policies and enrollments.
CREATE TABLE trading.crude_parcel_cost_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 operation_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 command_kind text NOT NULL CHECK(command_kind IN(
  'create_accounting_book','revise_book_coverage','propose_cost_policy','approve_cost_policy','enroll_parcel_cost')),
 target_id uuid NOT NULL,
 request jsonb NOT NULL CHECK(pg_column_size(request)<=65536),
 fact jsonb NOT NULL CHECK(pg_column_size(fact)<=65536),
 outcome jsonb NOT NULL CHECK(pg_column_size(outcome)<=65536),
 recorded_until ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,operation_id)
);
CREATE INDEX crude_parcel_cost_commands_fact_idx ON trading.crude_parcel_cost_commands(catalog_id,target_id,command_kind);

-- Enable forced RLS, immutability and strict access boundaries on all new tables.
DO $$DECLARE spec record;BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('settlement_data','accounting_books','finance'),
  ('settlement_data','accounting_book_coverage_revisions','finance'),
  ('settlement_data','accounting_book_coverage_books','finance_child'),
  ('settlement_data','accounting_book_population_events','finance'),
  ('settlement_data','parcel_cost_policy_proposals','finance'),
  ('settlement_data','parcel_cost_policy_approvals','finance'),
  ('trading','crude_parcel_cost_scopes','finance'),
  ('trading','crude_parcel_structural_revisions','native'),
  ('trading','crude_parcel_cost_dispatches','finance'),
  ('trading','crude_parcel_cost_void_events','finance'),
  ('trading','crude_parcel_cost_commands','private')
 ) AS v(sch,tbl,policy_mode)
 LOOP
  EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY',spec.sch,spec.tbl);
  EXECUTE format('ALTER TABLE %I.%I FORCE ROW LEVEL SECURITY',spec.sch,spec.tbl);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %I.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',spec.sch,spec.tbl);
  EXECUTE format('CREATE POLICY owner_access ON %I.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',spec.sch,spec.tbl);
  EXECUTE format('GRANT SELECT,INSERT ON %I.%I TO openetrm_security_owner',spec.sch,spec.tbl);
  IF spec.policy_mode='private' THEN
   EXECUTE format('CREATE POLICY command_private ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(false)',spec.sch,spec.tbl);
  ELSIF spec.policy_mode='native' THEN
   EXECUTE format('CREATE POLICY current_authority ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(security.trading_access(catalog_id,''ReadTrades''))',spec.sch,spec.tbl);
   EXECUTE format('CREATE POLICY history_scope ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(security.trading_visible(catalog_id,publication_order,effective_at))',spec.sch,spec.tbl);
  ELSIF spec.policy_mode='finance_child' THEN
   EXECUTE format('CREATE POLICY current_authority ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(security.trading_access(catalog_id,''ReadTrades'') AND (security.has_permission(''ReadParcelCosts'') OR security.has_permission(''ManageAccountingPolicies'')))',spec.sch,spec.tbl);
   EXECUTE format('CREATE POLICY history_scope ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(EXISTS(SELECT 1 FROM settlement_data.accounting_book_coverage_revisions r WHERE(r.catalog_id,r.accounting_book_id,r.revision)=(catalog_id,accounting_book_id,coverage_revision) AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)))',spec.sch,spec.tbl);
  ELSE
   EXECUTE format('CREATE POLICY current_authority ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(security.trading_access(catalog_id,''ReadTrades'') AND (security.has_permission(''ReadParcelCosts'') OR security.has_permission(''ManageAccountingPolicies'')))',spec.sch,spec.tbl);
   EXECUTE format('CREATE POLICY history_scope ON %I.%I AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(security.trading_visible(catalog_id,publication_order,effective_at))',spec.sch,spec.tbl);
  END IF;
 END LOOP;
END$$;

-- Authority helpers for F2 operations (distinct from native AmendTrade).
CREATE FUNCTION security.crude_parcel_cost_authority(catalog uuid,required_permission text,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;
BEGIN
 IF coalesce(required_permission,'') NOT IN('ReadParcelCosts','RecordParcelCosts','ManageAccountingPolicies')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.has_permission(required_permission) IS NOT TRUE
  OR (required_permission='RecordParcelCosts' AND security.has_permission('ReadParcelCosts') IS NOT TRUE)
 THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
 IF writing AND security.current_write_context() IS NOT TRUE THEN
  RAISE EXCEPTION 'historical_read_only';
 END IF;
 deadline=least(
  security.authority_until('ReadMarketData'),
  security.authority_until('ReadTrades'),
  security.authority_until(required_permission)
 );
 IF required_permission='RecordParcelCosts' THEN
  deadline=least(deadline,security.authority_until('ReadParcelCosts'));
 END IF;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 RETURN deadline;
END$$;

CREATE FUNCTION security.require_crude_parcel_cost_commit(catalog uuid,required_permission text,writing boolean,expected_until timestamptz) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 IF expected_until IS NULL OR clock_timestamp()>=expected_until THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 PERFORM security.crude_parcel_cost_authority(catalog,required_permission,writing);
END$$;

CREATE FUNCTION security.crude_parcel_cost_owner(catalog uuid,required_permission text) RETURNS text
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.crude_parcel_cost_authority(catalog,required_permission,false);
 RETURN presentation.preference_owner(security.presentation_actor(),'crude_parcel_costs:'||catalog::text);
END$$;

-- Context-binding wrapper translating native crude_parcel_context to crude_parcel_cost_context.
CREATE FUNCTION trading.crude_parcel_cost_bound(catalog uuid) RETURNS security.request_contexts
LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
BEGIN
 RETURN trading.crude_parcel_bound(catalog);
EXCEPTION WHEN OTHERS THEN
 IF SQLERRM='crude_parcel_context' THEN RAISE EXCEPTION 'crude_parcel_cost_context';END IF;
 RAISE;
END$$;

-- Strict JSON integer parser for direct SQL defense-in-depth.
CREATE FUNCTION trading.crude_parcel_cost_require_int(obj jsonb,key text,min_val integer,max_val integer) RETURNS integer
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE raw numeric;
BEGIN
 IF obj IS NULL OR NOT obj?key OR jsonb_typeof(obj->key)<>'number' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 raw=(obj->>key)::numeric;
 IF raw<>trunc(raw) OR raw<min_val OR raw>max_val THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 RETURN raw::integer;
END$$;

CREATE FUNCTION trading.crude_parcel_cost_require_uuid(obj jsonb,key text) RETURNS uuid
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE raw text;val uuid;
BEGIN
 IF obj IS NULL OR NOT obj?key OR jsonb_typeof(obj->key)<>'string' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 raw=obj->>key;
 IF raw !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 val=raw::uuid;
 IF val='00000000-0000-0000-0000-000000000000' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 RETURN val;
END$$;

CREATE FUNCTION trading.crude_parcel_cost_require_text(obj jsonb,key text,max_len integer) RETURNS text
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE val text;
BEGIN
 IF obj IS NULL OR NOT obj?key OR jsonb_typeof(obj->key)<>'string' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 val=btrim(obj->>key);
 IF val='' OR length(val)>max_len OR val ~ '[[:cntrl:]]' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 RETURN val;
END$$;

CREATE FUNCTION trading.crude_parcel_cost_require_code(obj jsonb,key text) RETURNS text
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE val text;
BEGIN
 IF obj IS NULL OR NOT obj?key OR jsonb_typeof(obj->key)<>'string' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 val=obj->>key;
 IF val !~ '^[a-z][a-z0-9_.-]{0,63}$' THEN
  RAISE EXCEPTION 'crude_parcel_cost_input';
 END IF;
 RETURN val;
END$$;

CREATE FUNCTION trading.crude_parcel_cost_require_books(obj jsonb) RETURNS uuid[]
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE elem jsonb;raw text;val uuid;arr uuid[]=ARRAY[]::uuid[];
BEGIN
 IF obj IS NULL OR NOT obj?'tradingBookIds' OR jsonb_typeof(obj->'tradingBookIds')<>'array'
  OR jsonb_array_length(obj->'tradingBookIds') NOT BETWEEN 1 AND 64
 THEN RAISE EXCEPTION 'crude_parcel_cost_input';END IF;
 FOR elem IN SELECT value FROM jsonb_array_elements(obj->'tradingBookIds') LOOP
  IF jsonb_typeof(elem)<>'string' THEN RAISE EXCEPTION 'crude_parcel_cost_input';END IF;
  raw=elem#>>'{}';
  IF raw !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$' THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  val=raw::uuid;
  IF val='00000000-0000-0000-0000-000000000000' OR val=ANY(arr) THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  arr=array_append(arr,val);
 END LOOP;
 SELECT array_agg(x ORDER BY x) INTO arr FROM unnest(arr) x;
 RETURN arr;
END$$;

-- Normalize native trade authorization failures into HTTP-403 crude_parcel_cost_denied (CP14).
CREATE FUNCTION trading.crude_parcel_cost_require_trade(catalog uuid,trade uuid) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.require_crude_lifecycle(catalog,trade,false);
EXCEPTION WHEN OTHERS THEN
 IF SQLSTATE='42501' OR SQLERRM='crude_lifecycle_trade' THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 RAISE;
END$$;

-- Fail-closed authorization over parcel delivery reference and every trade visible on the parcel (CP14).
CREATE FUNCTION trading.crude_parcel_cost_require_parcel_trades(catalog uuid,parcel uuid,context uuid,as_of timestamptz) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE p trading.crude_parcels;rec record;
BEGIN
 SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,x.publication_order,context,false)
  AND x.effective_at<=as_of;
 IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_source';END IF;
 IF security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
 FOR rec IN
  SELECT DISTINCT trade_id,trade_revision FROM(
   SELECT l.trade_id,l.trade_revision FROM trading.crude_parcel_allocation_plans ap
    JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
    WHERE(ap.catalog_id,ap.parcel_id)=(catalog,parcel) AND l.trade_id IS NOT NULL
     AND trading.crude_parcel_known(catalog,ap.publication_order,context,false) AND ap.effective_at<=as_of
   UNION
   SELECT ia.sale_trade_id,ia.sale_revision FROM trading.crude_parcel_allocation_plans ap
    JOIN trading.crude_parcel_fulfillments f ON(f.catalog_id,f.plan_id)=(ap.catalog_id,ap.id)
    JOIN trading.crude_inventory_allocations ia ON(ia.catalog_id,ia.receipt_id)=(f.catalog_id,f.native_event_id)
    JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
    WHERE(ap.catalog_id,ap.parcel_id)=(catalog,parcel)
     AND trading.crude_parcel_known(catalog,ap.publication_order,context,false) AND ap.effective_at<=as_of
     AND trading.crude_parcel_known(catalog,e.publication_order,context,false) AND e.effective_at<=as_of
   UNION
   SELECT sc.purchase_trade_id,sc.purchase_trade_revision FROM trading.crude_parcel_cost_scopes sc
    WHERE(sc.catalog_id,sc.parcel_id)=(catalog,parcel)
     AND trading.crude_parcel_known(catalog,sc.publication_order,context,false) AND sc.effective_at<=as_of
   UNION
   SELECT ia.sale_trade_id,ia.sale_revision FROM trading.crude_parcel_cost_scopes sc
    JOIN trading.crude_inventory_allocations ia ON(ia.catalog_id,ia.receipt_id)=(sc.catalog_id,sc.receipt_id)
    JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
    WHERE(sc.catalog_id,sc.parcel_id)=(catalog,parcel)
     AND trading.crude_parcel_known(catalog,sc.publication_order,context,false) AND sc.effective_at<=as_of
     AND trading.crude_parcel_known(catalog,e.publication_order,context,false) AND e.effective_at<=as_of
   UNION
   SELECT d.sale_trade_id,d.sale_trade_revision FROM trading.crude_parcel_cost_scopes sc
    JOIN trading.crude_parcel_cost_dispatches d ON(d.catalog_id,d.cost_scope_id)=(sc.catalog_id,sc.id)
    WHERE(sc.catalog_id,sc.parcel_id)=(catalog,parcel)
     AND trading.crude_parcel_known(catalog,sc.publication_order,context,false) AND sc.effective_at<=as_of
     AND trading.crude_parcel_known(catalog,d.publication_order,context,false) AND d.effective_at<=as_of
  ) s
 LOOP
  PERFORM trading.crude_parcel_cost_require_trade(catalog,rec.trade_id);
  IF NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,rec.trade_id,rec.trade_revision,context,as_of)) THEN
   RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
  END IF;
 END LOOP;
END$$;

-- Structural-only view for native parcel reads (CP24): NEVER joins hidden finance state.
CREATE FUNCTION trading.crude_parcel_structural_view(catalog uuid,parcel uuid,context uuid,as_of timestamptz,include_current_xact boolean DEFAULT false) RETURNS jsonb
LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE sr trading.crude_parcel_structural_revisions;book_name text;qty_text text;
BEGIN
 SELECT x.* INTO sr FROM trading.crude_parcel_structural_revisions x
  WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel)
   AND trading.crude_parcel_known(catalog,x.publication_order,context,include_current_xact)
   AND x.effective_at<=as_of
  ORDER BY x.revision DESC LIMIT 1;
 IF NOT FOUND THEN
  RETURN jsonb_build_object(
   'enrolled',false,'structuralRevision',0,'constraints','[]'::jsonb,
   'allowedMutations',jsonb_build_object(
    'split',true,'release',true,'cancel',true,'measure',true,
    'compatiblePlanUpdate',true,'dispatch',true,'invoiceVoid',true
   )
  );
 END IF;
 SELECT b.name INTO STRICT book_name FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,sr.allowed_trading_book_id);
 qty_text=trim_scale(sr.required_quantity)::text;
 RETURN jsonb_build_object(
  'enrolled',true,
  'enrollmentId',sr.enrollment_id,
  'parcelId',sr.parcel_id,
  'receiptId',sr.receipt_id,
  'requiredQuantity',qty_text,
  'allowedTradingBookId',sr.allowed_trading_book_id,
  'allowedTradingBookName',book_name,
  'structuralRevision',sr.revision,
  'effectiveAt',sr.effective_at,
  'constraints',jsonb_build_array(
   jsonb_build_object('code','no_split','reason','This enrolled parcel cannot be split.'),
   jsonb_build_object('code','fixed_governing_quantity','reason','Supply and disposition governing quantities must remain '||qty_text||'.'),
   jsonb_build_object('code','no_release_or_cancel','reason','This enrolled parcel cannot be cancelled or have its allocation plan released.'),
   jsonb_build_object('code','single_trading_book','reason','Reservations and dispatches on this enrolled receipt must belong to trading book '||book_name||'.'),
   jsonb_build_object('code','requires_parcel_sale_fulfillment','reason','Reservations on this enrolled receipt must link a compatible parcel sale allocation line.'),
   jsonb_build_object('code','compatible_sale_terms','reason','Sales consuming this enrolled receipt must be fixed-price standard-volume sales matching its currency, quantity basis and legal entity.')
  ),
  'allowedMutations',jsonb_build_object(
   'split',false,'release',false,'cancel',false,'measure',true,
   'compatiblePlanUpdate',true,'dispatch',true,'invoiceVoid',true
  )
 );
END$$;

-- Structural-only view for native lifecycle trade reads (CP24).
-- Verifies caller visibility of every trade on the parcel and the disclosed trading book.
CREATE FUNCTION trading.crude_trade_structural_view(catalog uuid,trade uuid) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'enrolled',true,
  'enrollmentId',sr.enrollment_id,
  'parcelId',sr.parcel_id,
  'receiptId',sr.receipt_id,
  'requiredQuantity',trim_scale(sr.required_quantity)::text,
  'allowedTradingBookId',sr.allowed_trading_book_id,
  'allowedTradingBookName',b.name,
  'structuralRevision',sr.revision,
  'effectiveAt',sr.effective_at,
  'constraints',jsonb_build_array(
   jsonb_build_object('code','no_split','reason','This enrolled parcel cannot be split.'),
   jsonb_build_object('code','fixed_governing_quantity','reason','Supply and disposition governing quantities must remain '||trim_scale(sr.required_quantity)::text||'.'),
   jsonb_build_object('code','no_release_or_cancel','reason','This enrolled parcel cannot be cancelled or have its allocation plan released.'),
   jsonb_build_object('code','single_trading_book','reason','Reservations and dispatches on this enrolled receipt must belong to trading book '||b.name||'.'),
   jsonb_build_object('code','requires_parcel_sale_fulfillment','reason','Reservations on this enrolled receipt must link a compatible parcel sale allocation line.'),
   jsonb_build_object('code','compatible_sale_terms','reason','Sales consuming this enrolled receipt must be fixed-price standard-volume sales matching its currency, quantity basis and legal entity.')
  ),
  'allowedMutations',jsonb_build_object(
   'split',false,'release',false,'cancel',false,'measure',true,
   'compatiblePlanUpdate',true,'dispatch',true,'invoiceVoid',true
  )
 ) ORDER BY sr.receipt_id),'[]'::jsonb)
 FROM(
  SELECT DISTINCT ON(x.parcel_id) x.*
  FROM trading.crude_parcel_structural_revisions x
  JOIN trading.crude_receipts r ON(r.catalog_id,r.id)=(x.catalog_id,x.receipt_id)
  JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
  JOIN trading.crude_parcels p ON(p.catalog_id,p.id)=(x.catalog_id,x.parcel_id)
  JOIN security.request_contexts q ON q.backend_pid=pg_backend_pid()
   AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user
   AND q.market_catalog_id=catalog
   AND q.market_context_id IS NOT NULL
   AND q.trading_as_of IS NOT NULL
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
   AND security.trading_visible(e.catalog_id,e.publication_order,e.effective_at)
   AND security.trading_visible(x.catalog_id,x.publication_order,x.effective_at)
   AND security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS TRUE
   AND security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS TRUE
   AND NOT EXISTS(
    SELECT 1 FROM trading.crude_parcel_allocation_plans ap
    JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
    WHERE(ap.catalog_id,ap.parcel_id)=(catalog,p.id) AND l.trade_id IS NOT NULL
     AND trading.crude_parcel_known(catalog,ap.publication_order,q.market_context_id,false)
     AND ap.effective_at<=q.trading_as_of
     AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,q.market_context_id,q.trading_as_of))
   )
  ORDER BY x.parcel_id,x.revision DESC
 ) sr
 JOIN trading.books b ON(b.catalog_id,b.id)=(sr.catalog_id,sr.allowed_trading_book_id)
  AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
$$;

-- Structural revision & disclosed enrollment-time check inside record_crude_parcel_command (CP24).
CREATE FUNCTION trading.crude_parcel_cost_check_structural_rev(
 catalog uuid,parcel uuid,body jsonb,context uuid,cut_at timestamptz,requested_at timestamptz
) RETURNS void LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE committed_sr trading.crude_parcel_structural_revisions;committed_rev integer=0;visible_rev integer=0;
BEGIN
 SELECT x.* INTO committed_sr FROM trading.crude_parcel_structural_revisions x
  WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel) ORDER BY x.revision DESC LIMIT 1;
 IF FOUND THEN committed_rev=committed_sr.revision;END IF;
 SELECT coalesce(max(x.revision),0) INTO visible_rev
  FROM trading.crude_parcel_structural_revisions x
  WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel)
   AND trading.crude_parcel_known(catalog,x.publication_order,context,false)
   AND x.effective_at<=cut_at;
 IF body?'expectedStructuralRevision' THEN
  IF (body->>'expectedStructuralRevision')::integer IS DISTINCT FROM committed_rev
   OR committed_rev<>visible_rev
  THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
 ELSIF committed_rev>0 AND committed_rev<>visible_rev THEN
  RAISE EXCEPTION 'crude_parcel_stale';
 END IF;
 IF committed_rev>0 AND requested_at<committed_sr.effective_at THEN
  RAISE EXCEPTION 'crude_parcel_backdated_unsupported';
 END IF;
END$$;

-- Verify a sale trade satisfies F2 first-profile book, legal-entity, fixed-price, exact reference revision and quote compatibility.
CREATE FUNCTION trading.crude_parcel_cost_verify_sale(
 catalog uuid,admitted_book uuid,le_id uuid,le_rev integer,
 ref_cat uuid,ref_rev uuid,currency text,qty_code text,dec_places integer,
 sale_trade uuid,sale_rev integer,scope_error text
) RETURNS void LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE rec record;
BEGIN
 SELECT tr.book_id,tr.direction,tr.legal_entity_id,tr.legal_entity_revision,
  si.profile,si.consideration_direction,si.fixed_price,
  sa.reference_catalog_id,sa.reference_revision_id,
  sq.multiplier,sq.currency_code,sq.quantity_code,c.display_minor_units
 INTO rec
 FROM trading.crude_trade_revisions tr
 JOIN trading.crude_instruments si ON(si.catalog_id,si.instrument_id)=(catalog,tr.instrument_id)
 JOIN market_data.crude_valuation_assignments sa ON(sa.catalog_id,sa.revision_id,sa.code)=(catalog,si.definition_revision_id,si.assignment_code)
 JOIN market_data.curves sv ON(sv.catalog_id,sv.revision_id,sv.code)=(catalog,si.definition_revision_id,sa.curve_code)
 JOIN ref_data.quote_specifications sq ON(sq.catalog_id,sq.revision_id,sq.code)=(sa.reference_catalog_id,sa.reference_revision_id,sv.quote_code)
 JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(sq.catalog_id,sq.revision_id,sq.currency_code)
 WHERE(tr.catalog_id,tr.trade_id,tr.revision)=(catalog,sale_trade,sale_rev);
 IF NOT FOUND THEN RAISE EXCEPTION '%',scope_error;END IF;
 IF rec.book_id IS DISTINCT FROM admitted_book
  OR (rec.legal_entity_id,rec.legal_entity_revision) IS DISTINCT FROM (le_id,le_rev)
 THEN RAISE EXCEPTION 'crude_parcel_cost_book';END IF;
 IF rec.direction<>-1 OR rec.profile IS DISTINCT FROM 'physical_crude_standard_volume_v1'
  OR rec.consideration_direction<>1 OR rec.fixed_price IS NULL OR rec.fixed_price<=0
  OR rec.multiplier<>1 OR rec.currency_code<>currency OR rec.quantity_code<>qty_code
  OR rec.display_minor_units<>dec_places
  OR (rec.reference_catalog_id,rec.reference_revision_id) IS DISTINCT FROM (ref_cat,ref_rev)
 THEN RAISE EXCEPTION '%',scope_error;END IF;
END$$;

-- Structural scope guard inside record_crude_parcel_command (CP19/CP22).
CREATE FUNCTION trading.crude_parcel_cost_guard_parcel_write(catalog uuid,parcel uuid,cmd_kind text,p_plan_id uuid,body jsonb) RETURNS void
LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE sc trading.crude_parcel_cost_scopes;prop settlement_data.parcel_cost_policy_proposals;
 gq record;supply_count integer;sale_line record;
BEGIN
 SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel);
 IF NOT FOUND THEN RETURN;END IF;
 IF cmd_kind IN('split','release') THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
 IF cmd_kind='stage' THEN
  IF body->>'stage'='cancelled' THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  SELECT * INTO STRICT gq FROM trading.crude_parcel_governing_quantities(catalog,parcel,NULL,NULL,true);
  IF gq.supply_qty IS DISTINCT FROM sc.quantity OR gq.disposition_qty IS DISTINCT FROM sc.quantity THEN
   RAISE EXCEPTION 'crude_parcel_cost_scope';
  END IF;
 ELSIF cmd_kind='governing' THEN
  SELECT * INTO STRICT gq FROM trading.crude_parcel_governing_quantities(catalog,parcel,NULL,NULL,true);
  IF gq.supply_qty IS DISTINCT FROM sc.quantity OR gq.disposition_qty IS DISTINCT FROM sc.quantity THEN
   RAISE EXCEPTION 'crude_parcel_cost_scope';
  END IF;
 ELSIF cmd_kind='allocate' THEN
  SELECT count(*) INTO supply_count FROM trading.crude_parcel_allocations a
   WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,p_plan_id,'supply');
  IF supply_count<>1 OR NOT EXISTS(
   SELECT 1 FROM trading.crude_parcel_allocations a
   JOIN trading.crude_parcel_fulfillments f ON(f.catalog_id,f.plan_id,f.ordinal)=(a.catalog_id,a.plan_id,a.ordinal)
   WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,p_plan_id,'supply')
    AND(a.trade_id,a.trade_revision,a.quantity)=(sc.purchase_trade_id,sc.purchase_trade_revision,sc.quantity)
    AND f.native_event_id=sc.receipt_id
  ) THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  SELECT * INTO STRICT prop FROM settlement_data.parcel_cost_policy_proposals p WHERE(p.catalog_id,p.id)=(catalog,sc.policy_proposal_id);
  FOR sale_line IN SELECT a.trade_id,a.trade_revision FROM trading.crude_parcel_allocations a
   WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,p_plan_id,'sale')
  LOOP
   PERFORM trading.crude_parcel_cost_verify_sale(
    catalog,sc.trading_book_id,sc.legal_entity_id,sc.legal_entity_revision,
    prop.reference_catalog_id,prop.reference_revision_id,prop.currency_code,prop.quantity_code,prop.decimal_places,
    sale_line.trade_id,sale_line.trade_revision,'crude_parcel_cost_scope');
  END LOOP;
 END IF;
END$$;

-- Atomic native lifecycle hook inside record_crude_lifecycle (CP22/CP23/CP25).
-- Never checks finance rights, policy withdrawal or hidden financial heads.
CREATE FUNCTION trading.crude_parcel_cost_lifecycle_hook(
 catalog uuid,command_kind text,event_id uuid,trade uuid,receipt uuid,prior_event uuid,
 allocation uuid,sale_trade uuid,sale_rev integer,invoice uuid,qty numeric,
 body jsonb,publication integer,at_time timestamptz
) RETURNS void LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE sc trading.crude_parcel_cost_scopes;prop settlement_data.parcel_cost_policy_proposals;
 sr trading.crude_parcel_structural_revisions;inv_row trading.crude_invoices;
 head_plan uuid;next_ord integer;next_gen bigint;cov_rev integer;
BEGIN
 IF command_kind='receipt' THEN
  IF prior_event IS NOT NULL AND EXISTS(SELECT 1 FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.receipt_id)=(catalog,prior_event)) THEN
   RAISE EXCEPTION 'crude_correction_requires_reversal';
  END IF;
  RETURN;
 END IF;

 IF command_kind='allocation' THEN
  SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.receipt_id)=(catalog,receipt);
  IF NOT FOUND THEN RETURN;END IF;
  SELECT * INTO STRICT prop FROM settlement_data.parcel_cost_policy_proposals p WHERE(p.catalog_id,p.id)=(catalog,sc.policy_proposal_id);
  PERFORM trading.crude_parcel_cost_verify_sale(
   catalog,sc.trading_book_id,sc.legal_entity_id,sc.legal_entity_revision,
   prop.reference_catalog_id,prop.reference_revision_id,prop.currency_code,prop.quantity_code,prop.decimal_places,
   sale_trade,sale_rev,'crude_parcel_cost_scope');
  IF NOT body?'parcelAllocations' OR NOT EXISTS(
   SELECT 1 FROM trading.crude_parcel_fulfillments f
   JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
   WHERE(f.catalog_id,f.native_event_id,a.parcel_id,a.allocation_role)=(catalog,event_id,sc.parcel_id,'sale')
  ) THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  RETURN;
 END IF;

 IF command_kind='dispatch' THEN
  SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.receipt_id)=(catalog,receipt);
  IF NOT FOUND THEN RETURN;END IF;
  IF allocation IS NULL THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  -- Disclosed structural enrollment time fence (CP24): never checks hidden finance heads (CP23).
  SELECT * INTO STRICT sr FROM trading.crude_parcel_structural_revisions x
   WHERE(x.catalog_id,x.parcel_id)=(catalog,sc.parcel_id) ORDER BY x.revision DESC LIMIT 1;
  IF at_time<sr.effective_at THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  SELECT * INTO STRICT prop FROM settlement_data.parcel_cost_policy_proposals p WHERE(p.catalog_id,p.id)=(catalog,sc.policy_proposal_id);
  PERFORM trading.crude_parcel_cost_verify_sale(
   catalog,sc.trading_book_id,sc.legal_entity_id,sc.legal_entity_revision,
   prop.reference_catalog_id,prop.reference_revision_id,prop.currency_code,prop.quantity_code,prop.decimal_places,
   sale_trade,sale_rev,'crude_parcel_cost_scope');
  SELECT p.id INTO head_plan FROM trading.crude_parcel_allocation_plans p
   WHERE(p.catalog_id,p.parcel_id)=(catalog,sc.parcel_id) ORDER BY p.revision DESC LIMIT 1;
  IF head_plan IS NULL OR NOT EXISTS(
   SELECT 1 FROM trading.crude_parcel_fulfillments f
   JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
   WHERE(f.catalog_id,f.plan_id,f.native_event_id,a.allocation_role)=(catalog,head_plan,allocation,'sale')
  ) THEN RAISE EXCEPTION 'crude_parcel_cost_scope';END IF;
  -- Pin coverage revision effective at or before the dispatch's effective_at (no future coverage leak).
  SELECT coalesce(max(r.revision),sc.accounting_book_coverage_revision) INTO cov_rev
   FROM settlement_data.accounting_book_coverage_revisions r
   WHERE(r.catalog_id,r.accounting_book_id)=(catalog,sc.accounting_book_id)
    AND r.effective_at<=at_time;
  SELECT coalesce(max(d.allocation_ordinal),0)+1 INTO next_ord FROM trading.crude_parcel_cost_dispatches d
   WHERE(d.catalog_id,d.cost_scope_id)=(catalog,sc.id);
  SELECT coalesce(max(g.generation),0)+1 INTO next_gen FROM settlement_data.accounting_book_population_events g
   WHERE(g.catalog_id,g.accounting_book_id)=(catalog,sc.accounting_book_id);
  INSERT INTO settlement_data.accounting_book_population_events VALUES(
   catalog,sc.accounting_book_id,next_gen,'crude_dispatch_participation',event_id,sc.parcel_id,publication,at_time);
  INSERT INTO trading.crude_parcel_cost_dispatches VALUES(
   catalog,event_id,sc.id,sc.parcel_id,receipt,allocation,sale_trade,sale_rev,sc.trading_book_id,next_ord,qty,
   sc.accounting_book_id,cov_rev,next_gen,publication,at_time);
  RETURN;
 END IF;

 IF command_kind='invoice_void' THEN
  SELECT * INTO inv_row FROM trading.crude_invoices x WHERE(x.catalog_id,x.id)=(catalog,invoice);
  IF NOT FOUND OR inv_row.slot<>1 OR inv_row.receipt_id IS NULL THEN RETURN;END IF;
  SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.receipt_id)=(catalog,inv_row.receipt_id);
  IF NOT FOUND THEN RETURN;END IF;
  SELECT coalesce(max(g.generation),0)+1 INTO next_gen FROM settlement_data.accounting_book_population_events g
   WHERE(g.catalog_id,g.accounting_book_id)=(catalog,sc.accounting_book_id);
  INSERT INTO settlement_data.accounting_book_population_events VALUES(
   catalog,sc.accounting_book_id,next_gen,'crude_invoice_void_participation',event_id,sc.parcel_id,publication,at_time);
  INSERT INTO trading.crude_parcel_cost_void_events VALUES(
   catalog,event_id,inv_row.id,sc.id,sc.accounting_book_id,next_gen,publication,at_time);
 END IF;
END$$;

-- Upgrade the five pinned helpers cleanly, preserving exact owners, ACLs and settings.
DO $patch$
DECLARE source text;marker text;replacement text;
BEGIN
 -- 1. trading.crude_parcel_fact: ignore optional expectedStructuralRevision for D238 no-op matching.
 SELECT pg_get_functiondef('trading.crude_parcel_fact(text,jsonb,timestamptz)'::regprocedure) INTO STRICT source;
 marker=$m$'expectedAllocationPlanId'])$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: fact anchor changed';END IF;
 EXECUTE replace(source,marker,$m$'expectedAllocationPlanId','expectedStructuralRevision'])$m$);

 -- 2. security.read_crude_parcel: attach disclosed structuralConstraints under native authority (CP24).
 SELECT pg_get_functiondef('security.read_crude_parcel(uuid,uuid)'::regprocedure) INTO STRICT source;
 marker=$m$RETURN snapshot||jsonb_build_object('authorityUntil',deadline);$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: parcel read anchor changed';END IF;
 EXECUTE replace(source,marker,$m$RETURN snapshot||jsonb_build_object(
  'structuralConstraints',trading.crude_parcel_structural_view(catalog,parcel,(snapshot->>'contextId')::uuid,(snapshot->>'asOf')::timestamptz,false),
  'authorityUntil',deadline);$m$);

 -- 3. security.read_crude_lifecycle: attach disclosed structuralConstraints for enrolled visible receipts (CP24).
 SELECT pg_get_functiondef('security.read_crude_lifecycle(uuid,uuid)'::regprocedure) INTO STRICT source;
 marker=$m$PERFORM security.require_crude_lifecycle(catalog,trade,false);RETURN result;$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: lifecycle read anchor changed';END IF;
 EXECUTE replace(source,marker,$m$result=result||jsonb_build_object('structuralConstraints',trading.crude_trade_structural_view(catalog,trade));
 PERFORM security.require_crude_lifecycle(catalog,trade,false);RETURN result;$m$);

 -- 4. security.record_crude_lifecycle: invoke atomic F2 structural guard & dispatch/void participation hook.
 SELECT pg_get_functiondef('security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)'::regprocedure) INTO STRICT source;
 marker=$m$outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'eventId',identity,'version',version+1,'unchanged',false);$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: lifecycle write anchor changed';END IF;
 EXECUTE replace(source,marker,$m$PERFORM trading.crude_parcel_cost_lifecycle_hook(catalog,command_kind,identity,trade,r.id,prior.id,allocation.id,s.trade_id,s.revision,inv.id,qty,body,publication,at_time);
 outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'eventId',identity,'version',version+1,'unchanged',false);$m$);

 -- 5. security.record_crude_parcel_command: allow optional expectedStructuralRevision & enforce F2 scope guards.
 SELECT pg_get_functiondef('security.record_crude_parcel_command(uuid,uuid,text,jsonb,jsonb,timestamptz,uuid,uuid)'::regprocedure) INTO STRICT source;
 marker=$m$ -- Closed-schema key validation for every command kind (C3)$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: parcel cmd schema anchor changed';END IF;
 source=replace(source,marker,$m$ IF body?'expectedStructuralRevision' THEN
  IF cmd_kind='create' OR jsonb_typeof(body->'expectedStructuralRevision')<>'number'
   OR (body->>'expectedStructuralRevision')::numeric<>trunc((body->>'expectedStructuralRevision')::numeric)
   OR (body->>'expectedStructuralRevision')::numeric<0
   OR (body->>'expectedStructuralRevision')::numeric>2147483647
  THEN RAISE EXCEPTION 'crude_parcel_input';END IF;
 END IF;
 -- Closed-schema key validation for every command kind (C3)$m$);
 marker=$m$crude_parcel_require_keys(body,ARRAY[$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>8 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: parcel cmd key anchor changed';END IF;
 source=replace(source,marker,$m$crude_parcel_require_keys(body-'expectedStructuralRevision',ARRAY[$m$);
 marker=$m$IF state_ver<>(body->>'expectedStateVersion')::integer OR state_ver<>vis_ver THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: parcel cmd stale anchor changed';END IF;
 source=replace(source,marker,marker||E'\n   PERFORM trading.crude_parcel_cost_check_structural_rev(catalog,v_parcel_id,body,context,cut_at,requested_at);');
 marker=$m$result=jsonb_set(result,'{stateVersion}',to_jsonb(trading.crude_parcel_state_version(catalog,v_parcel_id,NULL,NULL,true)));$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_upgrade: parcel cmd commit anchor changed';END IF;
 source=replace(source,marker,$m$PERFORM trading.crude_parcel_cost_guard_parcel_write(catalog,v_parcel_id,cmd_kind,v_plan_id,body);
 result=jsonb_set(result,'{stateVersion}',to_jsonb(trading.crude_parcel_state_version(catalog,v_parcel_id,NULL,NULL,true)));$m$);
 EXECUTE source;
END$patch$;

-- Canonical proposal digest helper shared by propose & approve to prevent digest tampering.
CREATE FUNCTION settlement_data.parcel_cost_policy_digest(
 policy_code text,version integer,accounting_book_id uuid,coverage_revision integer,
 reference_catalog_id uuid,reference_revision_id uuid,
 currency_code text,quantity_code text,rounding_policy text,decimal_places integer,
 max_lifetime_claims integer,max_accepted_freight_revisions integer
) RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT encode(sha256(convert_to(
  policy_code||'|'||version::text||'|'||lower(accounting_book_id::text)||'|'||coverage_revision::text||'|'||
  lower(reference_catalog_id::text)||'|'||lower(reference_revision_id::text)||'|'||
  currency_code||'|'||quantity_code||'|'||rounding_policy||'|'||decimal_places::text||'|'||
  max_lifetime_claims::text||'|'||max_accepted_freight_revisions::text,
  'UTF8')),'hex')
$$;

-- Shared accounting-book, coverage, policy proposal/approval and parcel cost enrollment writer.
CREATE FUNCTION security.record_crude_parcel_cost_command(
 catalog uuid,operation uuid,cmd_kind text,body jsonb,requested_at timestamptz,context uuid
) RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 required_perm text;deadline timestamptz;actor uuid;delegation uuid;req_tenant uuid;req_workspace uuid;accountable uuid;
 cut_at timestamptz;publication integer;v_eff_text text;
 prior trading.crude_parcel_cost_commands;
 req_envelope jsonb;v_fact jsonb;result jsonb;
 exact_retry boolean=false;semantic_noop boolean=false;
 v_target_id uuid;
 -- Parsed canonical input locals
 v_code text;v_name text;v_evidence text;v_le_id uuid;v_le_rev integer;
 v_ref_cat uuid;v_ref_rev uuid;v_currency text;v_qty_code text;v_rounding text;
 v_version integer;v_dec_places integer;v_max_claims integer;v_max_revs integer;
 v_book_id uuid;v_policy_id uuid;v_cov_rev integer;v_app_rev integer;v_state_ver integer;
 v_action text;v_digest text;
 -- Accounting book & coverage locals
 ab settlement_data.accounting_books;cov_head settlement_data.accounting_book_coverage_revisions;
 book_ids uuid[];cur_book_ids uuid[];book_id uuid;next_gen bigint;
 -- Policy proposal / approval locals
 prop settlement_data.parcel_cost_policy_proposals;app_head settlement_data.parcel_cost_policy_approvals;
 computed_digest text;curr_places integer;next_app_rev integer;
 -- Enrollment locals
 p trading.crude_parcels;sc trading.crude_parcel_cost_scopes;gq record;state_ver integer;vis_ver integer;
 supply_line trading.crude_parcel_allocations;supply_ful trading.crude_parcel_fulfillments;
 rec trading.crude_receipts;rec_ev trading.crude_operational_events;
 pt record;pi trading.crude_instruments;pa market_data.crude_valuation_assignments;pq record;
 sale_rec record;admitted_book uuid;cov_book_count integer;
 min_eff timestamptz;
BEGIN
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'
  OR coalesce(cmd_kind,'') NOT IN('create_accounting_book','revise_book_coverage','propose_cost_policy','approve_cost_policy','enroll_parcel_cost')
  OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>65536
  OR body->>'kind' IS DISTINCT FROM cmd_kind
  OR requested_at IS NULL OR NOT isfinite(requested_at)
  OR context IS NULL
 THEN RAISE EXCEPTION 'crude_parcel_cost_input';END IF;

 required_perm=CASE WHEN cmd_kind='enroll_parcel_cost' THEN 'RecordParcelCosts' ELSE 'ManageAccountingPolicies' END;
 deadline=security.crude_parcel_cost_authority(catalog,required_perm,true);

 v_eff_text=to_char(requested_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"');

 -- Closed-schema key validation, strict JSON typing and canonical D238 fact construction.
 IF cmd_kind='create_accounting_book' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','code','name','legalEntityId','legalEntityRevision',
   'referenceCatalogId','referenceRevisionId','currencyCode','tradingBookIds','evidence']);
  v_code=trading.crude_parcel_cost_require_code(body,'code');
  v_name=trading.crude_parcel_cost_require_text(body,'name',120);
  v_le_id=trading.crude_parcel_cost_require_uuid(body,'legalEntityId');
  v_le_rev=trading.crude_parcel_cost_require_int(body,'legalEntityRevision',1,1000000);
  v_ref_cat=trading.crude_parcel_cost_require_uuid(body,'referenceCatalogId');
  v_ref_rev=trading.crude_parcel_cost_require_uuid(body,'referenceRevisionId');
  v_currency=trading.crude_parcel_cost_require_code(body,'currencyCode');
  book_ids=trading.crude_parcel_cost_require_books(body);
  v_evidence=trading.crude_parcel_cost_require_text(body,'evidence',500);
  v_fact=jsonb_build_object(
   'kind','create_accounting_book','code',v_code,'name',v_name,
   'legalEntityId',v_le_id,'legalEntityRevision',v_le_rev,
   'referenceCatalogId',v_ref_cat,'referenceRevisionId',v_ref_rev,
   'currencyCode',v_currency,'tradingBookIds',to_jsonb(book_ids),
   'evidence',v_evidence,'effectiveAt',v_eff_text);
 ELSIF cmd_kind='revise_book_coverage' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','accountingBookId','expectedCoverageRevision','tradingBookIds','evidence']);
  v_target_id=trading.crude_parcel_cost_require_uuid(body,'accountingBookId');
  v_cov_rev=trading.crude_parcel_cost_require_int(body,'expectedCoverageRevision',1,1000000);
  book_ids=trading.crude_parcel_cost_require_books(body);
  v_evidence=trading.crude_parcel_cost_require_text(body,'evidence',500);
  v_fact=jsonb_build_object(
   'kind','revise_book_coverage','accountingBookId',v_target_id,
   'tradingBookIds',to_jsonb(book_ids),'evidence',v_evidence,'effectiveAt',v_eff_text);
 ELSIF cmd_kind='propose_cost_policy' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','policyCode','version','accountingBookId','expectedCoverageRevision',
   'referenceCatalogId','referenceRevisionId','currencyCode','quantityCode',
   'roundingPolicy','decimalPlaces','maxLifetimeClaims','maxAcceptedFreightRevisions',
   'requestDigest','evidence']);
  v_code=trading.crude_parcel_cost_require_code(body,'policyCode');
  v_version=trading.crude_parcel_cost_require_int(body,'version',1,1000000);
  v_book_id=trading.crude_parcel_cost_require_uuid(body,'accountingBookId');
  v_cov_rev=trading.crude_parcel_cost_require_int(body,'expectedCoverageRevision',1,1000000);
  v_ref_cat=trading.crude_parcel_cost_require_uuid(body,'referenceCatalogId');
  v_ref_rev=trading.crude_parcel_cost_require_uuid(body,'referenceRevisionId');
  v_currency=trading.crude_parcel_cost_require_code(body,'currencyCode');
  v_qty_code=trading.crude_parcel_cost_require_code(body,'quantityCode');
  IF jsonb_typeof(body->'roundingPolicy')<>'string' OR body->>'roundingPolicy'<>'currency_minor_units_to_even_v1' THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  v_rounding=body->>'roundingPolicy';
  v_dec_places=trading.crude_parcel_cost_require_int(body,'decimalPlaces',0,12);
  v_max_claims=trading.crude_parcel_cost_require_int(body,'maxLifetimeClaims',1,1000);
  v_max_revs=trading.crude_parcel_cost_require_int(body,'maxAcceptedFreightRevisions',1,100000);
  IF jsonb_typeof(body->'requestDigest')<>'string' OR body->>'requestDigest' !~ '^[0-9a-f]{64}$' THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  v_digest=body->>'requestDigest';
  v_evidence=trading.crude_parcel_cost_require_text(body,'evidence',500);
  computed_digest=settlement_data.parcel_cost_policy_digest(
   v_code,v_version,v_book_id,v_cov_rev,v_ref_cat,v_ref_rev,
   v_currency,v_qty_code,v_rounding,v_dec_places,v_max_claims,v_max_revs);
  IF computed_digest IS DISTINCT FROM v_digest THEN RAISE EXCEPTION 'crude_parcel_cost_input';END IF;
  v_fact=jsonb_build_object(
   'kind','propose_cost_policy','policyCode',v_code,'version',v_version,
   'accountingBookId',v_book_id,'expectedCoverageRevision',v_cov_rev,
   'referenceCatalogId',v_ref_cat,'referenceRevisionId',v_ref_rev,
   'currencyCode',v_currency,'quantityCode',v_qty_code,
   'roundingPolicy',v_rounding,'decimalPlaces',v_dec_places,
   'maxLifetimeClaims',v_max_claims,'maxAcceptedFreightRevisions',v_max_revs,
   'requestDigest',computed_digest,'evidence',v_evidence,'effectiveAt',v_eff_text);
 ELSIF cmd_kind='approve_cost_policy' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','policyProposalId','action','expectedApprovalRevision','expectedDigest','evidence']);
  v_target_id=trading.crude_parcel_cost_require_uuid(body,'policyProposalId');
  IF jsonb_typeof(body->'action')<>'string' OR body->>'action' NOT IN('publish','withdraw') THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  v_action=body->>'action';
  v_app_rev=trading.crude_parcel_cost_require_int(body,'expectedApprovalRevision',0,1000000);
  IF jsonb_typeof(body->'expectedDigest')<>'string' OR body->>'expectedDigest' !~ '^[0-9a-f]{64}$' THEN
   RAISE EXCEPTION 'crude_parcel_cost_input';
  END IF;
  v_digest=body->>'expectedDigest';
  v_evidence=trading.crude_parcel_cost_require_text(body,'evidence',500);
  v_fact=jsonb_build_object(
   'kind','approve_cost_policy','policyProposalId',v_target_id,
   'action',v_action,'expectedDigest',v_digest,'evidence',v_evidence,'effectiveAt',v_eff_text);
 ELSIF cmd_kind='enroll_parcel_cost' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedParcelStateVersion','accountingBookId',
   'expectedCoverageRevision','policyProposalId','expectedPolicyApprovalRevision','evidence']);
  v_target_id=trading.crude_parcel_cost_require_uuid(body,'parcelId');
  v_state_ver=trading.crude_parcel_cost_require_int(body,'expectedParcelStateVersion',0,10000000);
  v_book_id=trading.crude_parcel_cost_require_uuid(body,'accountingBookId');
  v_cov_rev=trading.crude_parcel_cost_require_int(body,'expectedCoverageRevision',1,1000000);
  v_policy_id=trading.crude_parcel_cost_require_uuid(body,'policyProposalId');
  v_app_rev=trading.crude_parcel_cost_require_int(body,'expectedPolicyApprovalRevision',1,1000000);
  v_evidence=trading.crude_parcel_cost_require_text(body,'evidence',500);
  v_fact=jsonb_build_object(
   'kind','enroll_parcel_cost','parcelId',v_target_id,
   'accountingBookId',v_book_id,'policyProposalId',v_policy_id,
   'evidence',v_evidence,'effectiveAt',v_eff_text);
 END IF;

 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_crude_parcel_cost_commit(catalog,required_perm,true,deadline);

 SELECT q.actor_id,q.delegation_id,q.tenant_id,q.workspace_id INTO STRICT actor,delegation,req_tenant,req_workspace
  FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 accountable=security.effective_accountable_principal(actor,delegation,req_tenant,req_workspace);
 IF cmd_kind IN('propose_cost_policy','approve_cost_policy') AND accountable IS NULL THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 req_envelope=jsonb_build_object('command',body,'effectiveAt',v_eff_text);
 cut_at=((requested_at AT TIME ZONE 'UTC')::date+INTERVAL '1 day'-INTERVAL '1 microsecond') AT TIME ZONE 'UTC';

 -- Subtransaction: temporarily bind certified context, resolve retry/no-op, validate preconditions.
 BEGIN
  PERFORM security.use_market_context(catalog,context);
  IF NOT EXISTS(SELECT 1 FROM security.operation_knowledge t JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
   WHERE(t.catalog_id,t.id)=(catalog,context) AND t.effective_on=(requested_at AT TIME ZONE 'UTC')::date)
  THEN RAISE EXCEPTION 'crude_parcel_cost_context';END IF;
  PERFORM security.use_trading_context(catalog,cut_at);
  PERFORM trading.crude_parcel_cost_bound(catalog);

  -- 1. Exact operation_id retry (D238) under current authority over the exact command target
  SELECT * INTO prior FROM trading.crude_parcel_cost_commands c WHERE(c.catalog_id,c.operation_id)=(catalog,operation);
  IF FOUND THEN
   IF prior.actor_id<>actor OR prior.command_kind<>cmd_kind OR prior.request IS DISTINCT FROM req_envelope THEN
    RAISE EXCEPTION 'crude_parcel_cost_conflict';
   END IF;
   IF cmd_kind IN('create_accounting_book','revise_book_coverage') THEN
    SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
    IF NOT FOUND OR security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
    THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   ELSIF cmd_kind IN('propose_cost_policy','approve_cost_policy') THEN
    SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
    IF NOT FOUND OR security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_version_visible(prop.reference_catalog_id,prop.reference_revision_id) IS NOT TRUE
    THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   ELSIF cmd_kind='enroll_parcel_cost' THEN
    SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
    SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.id)=(catalog,(prior.outcome->>'enrollmentId')::uuid);
    IF NOT FOUND OR p.id IS NULL OR security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
    THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
    SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,sc.accounting_book_id);
    SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,sc.policy_proposal_id);
    IF ab.id IS NULL OR prop.id IS NULL
     OR security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
     OR security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_version_visible(prop.reference_catalog_id,prop.reference_revision_id) IS NOT TRUE
    THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
    -- Re-authorize ONLY the exact enrolled scope (purchase + enrollment fulfillment plan trades).
    PERFORM trading.crude_parcel_cost_require_trade(catalog,sc.purchase_trade_id);
    FOR sale_rec IN SELECT DISTINCT l.trade_id FROM trading.crude_parcel_allocations l
     WHERE(l.catalog_id,l.plan_id)=(catalog,sc.fulfillment_plan_id) AND l.trade_id IS NOT NULL
    LOOP PERFORM trading.crude_parcel_cost_require_trade(catalog,sale_rec.trade_id);END LOOP;
   END IF;
   exact_retry=true;
   v_target_id=prior.target_id;
   result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
   RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel cost retry certified';
  END IF;

  IF cmd_kind='create_accounting_book' THEN
   IF security.reference_access(v_ref_cat,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(v_ref_cat,v_ref_rev) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   IF NOT EXISTS(SELECT 1 FROM ref_data.currencies c WHERE(c.catalog_id,c.revision_id,c.code)=(v_ref_cat,v_ref_rev,v_currency)) THEN
    RAISE EXCEPTION 'crude_parcel_cost_source';
   END IF;
   IF NOT EXISTS(SELECT 1 FROM trading.legal_entities le WHERE(le.catalog_id,le.id,le.revision)=(catalog,v_le_id,v_le_rev)
    AND trading.crude_parcel_known(catalog,le.publication_order,context,false) AND le.effective_at<=requested_at) THEN
    RAISE EXCEPTION 'crude_parcel_cost_source';
   END IF;
   FOREACH book_id IN ARRAY book_ids LOOP
    IF NOT EXISTS(SELECT 1 FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,book_id)
     AND trading.crude_parcel_known(catalog,b.publication_order,context,false) AND b.effective_at<=requested_at) THEN
     RAISE EXCEPTION 'crude_parcel_cost_source';
    END IF;
   END LOOP;
   SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.code)=(catalog,v_code);
   IF FOUND THEN
    SELECT c.* INTO prior FROM trading.crude_parcel_cost_commands c
     WHERE(c.catalog_id,c.target_id,c.command_kind)=(catalog,ab.id,'create_accounting_book') AND c.fact=v_fact
      AND trading.crude_parcel_known(catalog,ab.publication_order,context,false) AND ab.effective_at<=cut_at
     ORDER BY c.operation_id LIMIT 1;
    IF FOUND THEN
     semantic_noop=true;v_target_id=ab.id;
     result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
     RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Accounting book noop certified';
    END IF;
    RAISE EXCEPTION 'crude_parcel_cost_conflict';
   END IF;
   v_target_id=operation;

  ELSIF cmd_kind='revise_book_coverage' THEN
   SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,v_target_id)
    AND trading.crude_parcel_known(catalog,x.publication_order,context,false) AND x.effective_at<=cut_at;
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_source';END IF;
   IF security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   FOREACH book_id IN ARRAY book_ids LOOP
    IF NOT EXISTS(SELECT 1 FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,book_id)
     AND trading.crude_parcel_known(catalog,b.publication_order,context,false) AND b.effective_at<=requested_at) THEN
     RAISE EXCEPTION 'crude_parcel_cost_source';
    END IF;
   END LOOP;
   SELECT * INTO STRICT cov_head FROM settlement_data.accounting_book_coverage_revisions r
    WHERE(r.catalog_id,r.accounting_book_id)=(catalog,v_target_id) ORDER BY r.revision DESC LIMIT 1;
   -- D238 semantic no-op when latest visible coverage revision already equals this exact fact.
   IF trading.crude_parcel_known(catalog,cov_head.publication_order,context,false)
    AND cov_head.effective_at<=cut_at
    AND v_cov_rev IN(cov_head.revision,coalesce(cov_head.previous_revision,0))
   THEN
    SELECT c.* INTO prior FROM trading.crude_parcel_cost_commands c
     WHERE(c.catalog_id,c.target_id,c.command_kind)=(catalog,v_target_id,'revise_book_coverage')
      AND c.fact=v_fact AND (c.outcome->>'coverageRevision')::integer=cov_head.revision
     ORDER BY c.operation_id LIMIT 1;
    IF FOUND THEN
     semantic_noop=true;
     result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
     RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Coverage revision noop certified';
    END IF;
   END IF;
   IF cov_head.revision IS DISTINCT FROM v_cov_rev
    OR NOT trading.crude_parcel_known(catalog,cov_head.publication_order,context,false)
    OR cov_head.effective_at>cut_at
   THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   IF requested_at<cov_head.effective_at THEN RAISE EXCEPTION 'crude_parcel_cost_backdated';END IF;
   SELECT array_agg(cb.trading_book_id ORDER BY cb.trading_book_id) INTO cur_book_ids
    FROM settlement_data.accounting_book_coverage_books cb
    WHERE(cb.catalog_id,cb.accounting_book_id,cb.coverage_revision)=(catalog,v_target_id,cov_head.revision);
   IF book_ids=cur_book_ids THEN RAISE EXCEPTION 'crude_parcel_cost_conflict';END IF;
   -- Cannot remove a trading book that still holds an active enrolled parcel cost scope (CP22/AC21).
   IF EXISTS(
    SELECT 1 FROM trading.crude_parcel_cost_scopes x
    WHERE(x.catalog_id,x.accounting_book_id)=(catalog,v_target_id)
     AND NOT (x.trading_book_id=ANY(book_ids))
   ) THEN RAISE EXCEPTION 'crude_parcel_cost_coverage_locked';END IF;

  ELSIF cmd_kind='propose_cost_policy' THEN
   SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,v_book_id)
    AND trading.crude_parcel_known(catalog,x.publication_order,context,false) AND x.effective_at<=cut_at;
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_source';END IF;
   IF security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
    OR security.reference_access(v_ref_cat,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(v_ref_cat,v_ref_rev) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   IF v_ref_cat<>ab.reference_catalog_id OR v_ref_rev<>ab.reference_revision_id OR v_currency<>ab.currency_code THEN
    RAISE EXCEPTION 'crude_parcel_cost_policy';
   END IF;
   SELECT c.display_minor_units INTO curr_places FROM ref_data.currencies c
    WHERE(c.catalog_id,c.revision_id,c.code)=(v_ref_cat,v_ref_rev,v_currency);
   IF curr_places IS NULL OR curr_places<>v_dec_places THEN
    RAISE EXCEPTION 'crude_parcel_cost_policy';
   END IF;
   IF NOT EXISTS(SELECT 1 FROM ref_data.quantity_specifications qs
    WHERE(qs.catalog_id,qs.revision_id,qs.code)=(v_ref_cat,v_ref_rev,v_qty_code)
     AND qs.dimension_code='volume') THEN
    RAISE EXCEPTION 'crude_parcel_cost_policy';
   END IF;
   SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x
    WHERE(x.catalog_id,x.accounting_book_id,x.policy_code,x.version)=(catalog,ab.id,v_code,v_version);
   IF FOUND THEN
    SELECT c.* INTO prior FROM trading.crude_parcel_cost_commands c
     WHERE(c.catalog_id,c.target_id,c.command_kind)=(catalog,prop.id,'propose_cost_policy') AND c.fact=v_fact
      AND trading.crude_parcel_known(catalog,prop.publication_order,context,false) AND prop.effective_at<=cut_at
     ORDER BY c.operation_id LIMIT 1;
    IF FOUND THEN
     semantic_noop=true;v_target_id=prop.id;
     result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
     RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Policy proposal noop certified';
    END IF;
    RAISE EXCEPTION 'crude_parcel_cost_conflict';
   END IF;
   SELECT * INTO STRICT cov_head FROM settlement_data.accounting_book_coverage_revisions r
    WHERE(r.catalog_id,r.accounting_book_id)=(catalog,ab.id) ORDER BY r.revision DESC LIMIT 1;
   IF cov_head.revision IS DISTINCT FROM v_cov_rev
    OR NOT trading.crude_parcel_known(catalog,cov_head.publication_order,context,false)
    OR cov_head.effective_at>cut_at
   THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   IF requested_at<greatest(ab.effective_at,cov_head.effective_at) THEN RAISE EXCEPTION 'crude_parcel_cost_backdated';END IF;
   v_target_id=operation;

  ELSIF cmd_kind='approve_cost_policy' THEN
   SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,v_target_id)
    AND trading.crude_parcel_known(catalog,x.publication_order,context,false) AND x.effective_at<=cut_at;
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_source';END IF;
   IF security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(prop.reference_catalog_id,prop.reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   IF v_digest IS DISTINCT FROM prop.request_digest THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   -- Independent four-eyes approval on BOTH raw actor_id AND resolved accountable principal (AC28).
   IF v_action='publish' AND (actor=prop.preparer_actor_id OR accountable=prop.preparer_accountable_id) THEN
    RAISE EXCEPTION 'crude_parcel_cost_self_approval' USING ERRCODE='42501';
   END IF;
   SELECT * INTO app_head FROM settlement_data.parcel_cost_policy_approvals a
    WHERE(a.catalog_id,a.proposal_id)=(catalog,v_target_id) ORDER BY a.revision DESC LIMIT 1;
   -- D238 semantic no-op when latest visible approval revision already equals this exact fact.
   IF app_head.revision IS NOT NULL
    AND trading.crude_parcel_known(catalog,app_head.publication_order,context,false)
    AND app_head.effective_at<=cut_at
    AND v_app_rev IN(app_head.revision,coalesce(app_head.previous_revision,0))
   THEN
    SELECT c.* INTO prior FROM trading.crude_parcel_cost_commands c
     WHERE(c.catalog_id,c.target_id,c.command_kind)=(catalog,v_target_id,'approve_cost_policy')
      AND c.fact=v_fact AND (c.outcome->>'approvalRevision')::integer=app_head.revision
     ORDER BY c.operation_id LIMIT 1;
    IF FOUND THEN
     semantic_noop=true;
     result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
     RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Policy approval noop certified';
    END IF;
   END IF;
   IF coalesce(app_head.revision,0) IS DISTINCT FROM v_app_rev THEN
    RAISE EXCEPTION 'crude_parcel_cost_stale';
   END IF;
   IF app_head.revision IS NOT NULL AND (NOT trading.crude_parcel_known(catalog,app_head.publication_order,context,false) OR app_head.effective_at>cut_at) THEN
    RAISE EXCEPTION 'crude_parcel_cost_stale';
   END IF;
   IF requested_at<greatest(prop.effective_at,coalesce(app_head.effective_at,prop.effective_at)) THEN
    RAISE EXCEPTION 'crude_parcel_cost_backdated';
   END IF;
   IF v_action='publish' THEN
    -- Withdrawal is terminal; only an unapproved proposal (revision IS NULL) may be published.
    IF app_head.revision IS NOT NULL THEN RAISE EXCEPTION 'crude_parcel_cost_conflict';END IF;
    -- Both preparer and approver accountable humans must be currently enabled humans (AC28).
    IF NOT EXISTS(SELECT 1 FROM security.principals pr WHERE pr.id=prop.preparer_accountable_id AND pr.kind='human' AND pr.enabled IS TRUE) THEN
     RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
    END IF;
    -- Coverage revision pinned at proposal time must still be the current coverage head at approval time.
    SELECT * INTO STRICT cov_head FROM settlement_data.accounting_book_coverage_revisions r
     WHERE(r.catalog_id,r.accounting_book_id)=(catalog,prop.accounting_book_id) ORDER BY r.revision DESC LIMIT 1;
    IF cov_head.revision IS DISTINCT FROM prop.accounting_book_coverage_revision
     OR NOT trading.crude_parcel_known(catalog,cov_head.publication_order,context,false)
     OR cov_head.effective_at>cut_at
    THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   ELSE
    IF app_head.state IS DISTINCT FROM 'published' THEN RAISE EXCEPTION 'crude_parcel_cost_conflict';END IF;
   END IF;
   next_app_rev=coalesce(app_head.revision,0)+1;

  ELSIF cmd_kind='enroll_parcel_cost' THEN
   -- Fail-closed authorization over parcel, all visible trades/reservations, accounting book and policy FIRST (zero oracle).
   PERFORM trading.crude_parcel_cost_require_parcel_trades(catalog,v_target_id,context,cut_at);
   SELECT * INTO STRICT p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,v_target_id);

   SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,v_book_id)
    AND trading.crude_parcel_known(catalog,x.publication_order,context,false) AND x.effective_at<=cut_at;
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_source';END IF;
   IF security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;

   SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x
    WHERE(x.catalog_id,x.id)=(catalog,v_policy_id)
     AND trading.crude_parcel_known(catalog,x.publication_order,context,false) AND x.effective_at<=cut_at;
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_policy';END IF;
   IF security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(prop.reference_catalog_id,prop.reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
   IF prop.accounting_book_id<>ab.id THEN RAISE EXCEPTION 'crude_parcel_cost_policy';END IF;

   -- Semantic no-op check on already-enrolled parcel (D238) AFTER full authorization.
   SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.parcel_id)=(catalog,v_target_id);
   IF FOUND THEN
    PERFORM trading.crude_parcel_cost_require_trade(catalog,sc.purchase_trade_id);
    IF v_cov_rev=sc.accounting_book_coverage_revision AND v_app_rev=sc.policy_approval_revision
     AND trading.crude_parcel_known(catalog,sc.publication_order,context,false) AND sc.effective_at<=cut_at
    THEN
     SELECT c.* INTO prior FROM trading.crude_parcel_cost_commands c
      WHERE(c.catalog_id,c.target_id,c.command_kind)=(catalog,v_target_id,'enroll_parcel_cost')
       AND c.fact=v_fact AND (c.outcome->>'enrollmentId')::uuid=sc.id
      ORDER BY c.operation_id LIMIT 1;
     IF FOUND THEN
      semantic_noop=true;
      result=prior.outcome||jsonb_build_object('operationId',operation,'changed',false);
      RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Parcel cost enrollment noop certified';
     END IF;
    END IF;
    RAISE EXCEPTION 'crude_parcel_cost_conflict';
   END IF;

   -- Verify single-trading-book coverage and published policy heads.
   SELECT * INTO STRICT cov_head FROM settlement_data.accounting_book_coverage_revisions r
    WHERE(r.catalog_id,r.accounting_book_id)=(catalog,ab.id) ORDER BY r.revision DESC LIMIT 1;
   IF cov_head.revision IS DISTINCT FROM v_cov_rev
    OR NOT trading.crude_parcel_known(catalog,cov_head.publication_order,context,false) OR cov_head.effective_at>cut_at
   THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   SELECT count(*),min(cb.trading_book_id::text)::uuid INTO cov_book_count,admitted_book
    FROM settlement_data.accounting_book_coverage_books cb
    WHERE(cb.catalog_id,cb.accounting_book_id,cb.coverage_revision)=(catalog,ab.id,cov_head.revision);
   IF cov_book_count<>1 THEN RAISE EXCEPTION 'crude_parcel_cost_policy';END IF;

   SELECT * INTO app_head FROM settlement_data.parcel_cost_policy_approvals a
    WHERE(a.catalog_id,a.proposal_id)=(catalog,prop.id) ORDER BY a.revision DESC LIMIT 1;
   IF app_head.revision IS DISTINCT FROM v_app_rev
    OR NOT trading.crude_parcel_known(catalog,app_head.publication_order,context,false) OR app_head.effective_at>cut_at
   THEN RAISE EXCEPTION 'crude_parcel_cost_stale';END IF;
   IF app_head.state IS DISTINCT FROM 'published' THEN RAISE EXCEPTION 'crude_parcel_cost_policy';END IF;

   -- Verify parcel optimistic state version, unsplit status, and whole-receipt eligibility.
   state_ver=trading.crude_parcel_state_version(catalog,v_target_id,NULL,NULL,true);
   vis_ver=trading.crude_parcel_state_version(catalog,v_target_id,context,cut_at,false);
   IF state_ver IS DISTINCT FROM v_state_ver OR state_ver<>vis_ver THEN
    RAISE EXCEPTION 'crude_parcel_cost_stale';
   END IF;
   IF p.parent_parcel_id IS NOT NULL OR p.parent_split_id IS NOT NULL
    OR EXISTS(SELECT 1 FROM trading.crude_parcel_splits sp WHERE(sp.catalog_id,sp.parent_parcel_id)=(catalog,v_target_id))
   THEN RAISE EXCEPTION 'crude_parcel_cost_ineligible';END IF;
   IF (p.legal_entity_id,p.legal_entity_revision) IS DISTINCT FROM (ab.legal_entity_id,ab.legal_entity_revision) THEN
    RAISE EXCEPTION 'crude_parcel_cost_book';
   END IF;
   SELECT * INTO STRICT gq FROM trading.crude_parcel_governing_quantities(catalog,v_target_id,NULL,NULL,true);
   IF gq.stage='cancelled' OR gq.allocation_plan_id IS NULL OR gq.allocation_kind IS DISTINCT FROM 'allocate' THEN
    RAISE EXCEPTION 'crude_parcel_cost_ineligible';
   END IF;
   IF (SELECT count(*) FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,gq.allocation_plan_id,'supply'))<>1 THEN
    RAISE EXCEPTION 'crude_parcel_cost_ineligible';
   END IF;
   SELECT a.* INTO STRICT supply_line FROM trading.crude_parcel_allocations a
    WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,gq.allocation_plan_id,'supply');
   SELECT f.* INTO supply_ful FROM trading.crude_parcel_fulfillments f
    WHERE(f.catalog_id,f.plan_id,f.ordinal)=(catalog,supply_line.plan_id,supply_line.ordinal);
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_cost_ineligible';END IF;
   SELECT r.* INTO rec FROM trading.crude_receipts r WHERE(r.catalog_id,r.id)=(catalog,supply_ful.native_event_id);
   IF NOT FOUND OR rec.disposition<>'owned_inventory' OR rec.title_transferred IS NOT TRUE
    OR EXISTS(SELECT 1 FROM trading.crude_receipts newer WHERE(newer.catalog_id,newer.previous_id)=(catalog,rec.id))
   THEN RAISE EXCEPTION 'crude_parcel_cost_ineligible';END IF;
   IF EXISTS(SELECT 1 FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.receipt_id)=(catalog,rec.id)) THEN
    RAISE EXCEPTION 'crude_parcel_cost_conflict';
   END IF;
   SELECT e.* INTO STRICT rec_ev FROM trading.crude_operational_events e WHERE(e.catalog_id,e.id)=(catalog,rec.id);
   IF NOT trading.crude_parcel_known(catalog,rec_ev.publication_order,context,false) OR rec_ev.effective_at>cut_at THEN
    RAISE EXCEPTION 'crude_parcel_cost_stale';
   END IF;

   -- Verify purchase trade fixed-price terms, whole receipt, admitted book and full source authority.
   PERFORM trading.crude_parcel_cost_require_trade(catalog,supply_line.trade_id);
   SELECT tr.* INTO pt FROM trading.crude_trade_revisions tr
    WHERE(tr.catalog_id,tr.trade_id,tr.revision)=(catalog,supply_line.trade_id,supply_line.trade_revision);
   IF NOT FOUND OR pt.direction<>1 OR pt.trade_id<>rec.trade_id THEN RAISE EXCEPTION 'crude_parcel_cost_ineligible';END IF;
   IF pt.book_id IS DISTINCT FROM admitted_book
    OR (pt.legal_entity_id,pt.legal_entity_revision) IS DISTINCT FROM (ab.legal_entity_id,ab.legal_entity_revision)
   THEN RAISE EXCEPTION 'crude_parcel_cost_book';END IF;
   IF rec.quantity IS DISTINCT FROM pt.quantity OR rec.quantity IS DISTINCT FROM gq.supply_qty OR rec.quantity IS DISTINCT FROM gq.disposition_qty THEN
    RAISE EXCEPTION 'crude_parcel_cost_ineligible';
   END IF;
   SELECT i.* INTO STRICT pi FROM trading.crude_instruments i WHERE(i.catalog_id,i.instrument_id)=(catalog,pt.instrument_id);
   IF pi.profile IS DISTINCT FROM 'physical_crude_standard_volume_v1'
    OR pi.consideration_direction<>-1 OR pi.fixed_price IS NULL OR pi.fixed_price<=0 OR pi.handling_fee IS NOT NULL
   THEN RAISE EXCEPTION 'crude_parcel_cost_ineligible';END IF;
   SELECT a.* INTO STRICT pa FROM market_data.crude_valuation_assignments a
    WHERE(a.catalog_id,a.revision_id,a.code)=(catalog,pi.definition_revision_id,pi.assignment_code);
   SELECT q.currency_code,q.quantity_code,q.multiplier,c.display_minor_units,pa.reference_catalog_id,pa.reference_revision_id
    INTO STRICT pq
    FROM market_data.curves v
    JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(pa.reference_catalog_id,pa.reference_revision_id,v.quote_code)
    JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code)
    WHERE(v.catalog_id,v.revision_id,v.code)=(catalog,pi.definition_revision_id,pa.curve_code);
   IF pq.multiplier<>1 OR pq.currency_code<>prop.currency_code OR pq.quantity_code<>prop.quantity_code
    OR pq.display_minor_units<>prop.decimal_places
    OR (pq.reference_catalog_id,pq.reference_revision_id) IS DISTINCT FROM (prop.reference_catalog_id,prop.reference_revision_id)
   THEN RAISE EXCEPTION 'crude_parcel_cost_policy';END IF;

   -- Refuse preexisting dispatches and unlinked reservations; require every sale in admitted book & readable.
   IF EXISTS(SELECT 1 FROM trading.crude_dispatches d WHERE(d.catalog_id,d.receipt_id)=(catalog,rec.id)) THEN
    RAISE EXCEPTION 'crude_parcel_cost_ineligible';
   END IF;
   IF EXISTS(
    SELECT 1 FROM trading.crude_inventory_allocations ia
    WHERE(ia.catalog_id,ia.receipt_id)=(catalog,rec.id)
     AND NOT EXISTS(
      SELECT 1 FROM trading.crude_parcel_fulfillments f
      JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
      WHERE(f.catalog_id,f.plan_id,f.native_event_id,a.allocation_role)=(catalog,gq.allocation_plan_id,ia.id,'sale')
     )
   ) THEN RAISE EXCEPTION 'crude_parcel_cost_unlinked_reservation';END IF;

   FOR sale_rec IN
    SELECT DISTINCT sref.trade_id,sref.trade_revision
    FROM(
     SELECT a.trade_id,a.trade_revision FROM trading.crude_parcel_allocations a
      WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,gq.allocation_plan_id,'sale')
     UNION
     SELECT ia.sale_trade_id,ia.sale_revision FROM trading.crude_inventory_allocations ia
      WHERE(ia.catalog_id,ia.receipt_id)=(catalog,rec.id)
    ) sref
   LOOP
    PERFORM trading.crude_parcel_cost_require_trade(catalog,sale_rec.trade_id);
    PERFORM trading.crude_parcel_cost_verify_sale(
     catalog,admitted_book,ab.legal_entity_id,ab.legal_entity_revision,
     prop.reference_catalog_id,prop.reference_revision_id,prop.currency_code,prop.quantity_code,prop.decimal_places,
     sale_rec.trade_id,sale_rec.trade_revision,'crude_parcel_cost_ineligible');
   END LOOP;

   min_eff=greatest(
    trading.crude_parcel_latest_effective(catalog,v_target_id),
    rec_ev.effective_at,
    cov_head.effective_at,
    app_head.effective_at
   );
   IF requested_at<min_eff THEN RAISE EXCEPTION 'crude_parcel_cost_backdated';END IF;
  END IF;

  RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel cost write certified';
 EXCEPTION WHEN SQLSTATE 'PZ343' THEN NULL;END;

 -- Outer write transaction: commit exact retry, no-op, or new immutable facts.
 IF exact_retry THEN
  PERFORM security.require_crude_parcel_cost_commit(catalog,required_perm,true,deadline);
  IF cmd_kind IN('propose_cost_policy','approve_cost_policy')
   AND security.effective_accountable_principal(actor,delegation,req_tenant,req_workspace) IS DISTINCT FROM accountable
  THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
  RETURN result;
 END IF;
 IF semantic_noop THEN
  INSERT INTO trading.crude_parcel_cost_commands VALUES(catalog,operation,actor,cmd_kind,v_target_id,req_envelope,v_fact,result,deadline);
  PERFORM security.require_crude_parcel_cost_commit(catalog,required_perm,true,deadline);
  IF cmd_kind IN('propose_cost_policy','approve_cost_policy')
   AND security.effective_accountable_principal(actor,delegation,req_tenant,req_workspace) IS DISTINCT FROM accountable
  THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
  RETURN result;
 END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());

 IF cmd_kind='create_accounting_book' THEN
  INSERT INTO settlement_data.accounting_books VALUES(
   catalog,v_target_id,v_code,v_name,v_le_id,v_le_rev,v_ref_cat,v_ref_rev,v_currency,
   context,actor,publication,requested_at);
  INSERT INTO settlement_data.accounting_book_coverage_revisions VALUES(
   catalog,v_target_id,1,NULL,v_evidence,context,actor,publication,requested_at);
  FOREACH book_id IN ARRAY book_ids LOOP
   INSERT INTO settlement_data.accounting_book_coverage_books VALUES(catalog,v_target_id,1,book_id);
  END LOOP;
  INSERT INTO settlement_data.accounting_book_population_events VALUES(
   catalog,v_target_id,1,'coverage_revision',operation,NULL,publication,requested_at);
  result=jsonb_build_object(
   'operationId',operation,'accountingBookId',v_target_id,'code',v_code,
   'coverageRevision',1,'populationGeneration',1,'changed',true);

 ELSIF cmd_kind='revise_book_coverage' THEN
  INSERT INTO settlement_data.accounting_book_coverage_revisions VALUES(
   catalog,v_target_id,cov_head.revision+1,cov_head.revision,v_evidence,context,actor,publication,requested_at);
  FOREACH book_id IN ARRAY book_ids LOOP
   INSERT INTO settlement_data.accounting_book_coverage_books VALUES(catalog,v_target_id,cov_head.revision+1,book_id);
  END LOOP;
  SELECT coalesce(max(g.generation),0)+1 INTO next_gen FROM settlement_data.accounting_book_population_events g
   WHERE(g.catalog_id,g.accounting_book_id)=(catalog,v_target_id);
  INSERT INTO settlement_data.accounting_book_population_events VALUES(
   catalog,v_target_id,next_gen,'coverage_revision',operation,NULL,publication,requested_at);
  result=jsonb_build_object(
   'operationId',operation,'accountingBookId',v_target_id,
   'coverageRevision',cov_head.revision+1,'populationGeneration',next_gen,'changed',true);

 ELSIF cmd_kind='propose_cost_policy' THEN
  INSERT INTO settlement_data.parcel_cost_policy_proposals VALUES(
   catalog,v_target_id,v_code,v_version,ab.id,cov_head.revision,
   v_ref_cat,v_ref_rev,v_currency,v_qty_code,v_rounding,v_dec_places,
   v_max_claims,v_max_revs,computed_digest,v_evidence,actor,accountable,delegation,context,publication,requested_at);
  result=jsonb_build_object(
   'operationId',operation,'policyProposalId',v_target_id,'policyCode',v_code,
   'version',v_version,'accountingBookCoverageRevision',cov_head.revision,
   'requestDigest',computed_digest,'approvalRevision',0,'changed',true);

 ELSIF cmd_kind='approve_cost_policy' THEN
  INSERT INTO settlement_data.parcel_cost_policy_approvals VALUES(
   catalog,v_target_id,next_app_rev,app_head.revision,
   CASE WHEN v_action='publish' THEN 'published' ELSE 'withdrawn' END,
   v_digest,v_evidence,actor,accountable,delegation,context,publication,requested_at);
  result=jsonb_build_object(
   'operationId',operation,'policyProposalId',v_target_id,'approvalRevision',next_app_rev,
   'state',CASE WHEN v_action='publish' THEN 'published' ELSE 'withdrawn' END,'changed',true);

 ELSIF cmd_kind='enroll_parcel_cost' THEN
  INSERT INTO trading.crude_parcel_cost_scopes VALUES(
   catalog,operation,v_target_id,supply_line.plan_id,supply_line.ordinal,rec.id,
   pt.trade_id,pt.revision,pt.instrument_id,ab.legal_entity_id,ab.legal_entity_revision,
   ab.id,cov_head.revision,admitted_book,prop.id,app_head.revision,rec.quantity,
   v_evidence,context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_structural_revisions VALUES(
   catalog,v_target_id,1,operation,rec.id,rec.quantity,admitted_book,publication,requested_at);
  SELECT coalesce(max(g.generation),0)+1 INTO next_gen FROM settlement_data.accounting_book_population_events g
   WHERE(g.catalog_id,g.accounting_book_id)=(catalog,ab.id);
  INSERT INTO settlement_data.accounting_book_population_events VALUES(
   catalog,ab.id,next_gen,'parcel_cost_enrollment',operation,v_target_id,publication,requested_at);
  result=jsonb_build_object(
   'operationId',operation,'enrollmentId',operation,'parcelId',v_target_id,'receiptId',rec.id,
   'accountingBookId',ab.id,'coverageRevision',cov_head.revision,'tradingBookId',admitted_book,
   'policyProposalId',prop.id,'policyApprovalRevision',app_head.revision,
   'structuralRevision',1,'populationGeneration',next_gen,'changed',true);
 END IF;

 INSERT INTO trading.crude_parcel_cost_commands VALUES(catalog,operation,actor,cmd_kind,v_target_id,req_envelope,v_fact,result,deadline);
 PERFORM security.require_crude_parcel_cost_commit(catalog,required_perm,true,deadline);
 IF cmd_kind IN('propose_cost_policy','approve_cost_policy')
  AND security.effective_accountable_principal(actor,delegation,req_tenant,req_workspace) IS DISTINCT FROM accountable
 THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
 RETURN result;
END$$;

-- Authorized finance read of an enrolled parcel's cost scope, dispatch sequence & void participation (CP14/CP23/CP25).
CREATE FUNCTION security.read_crude_parcel_cost_scope(catalog uuid,parcel uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 deadline timestamptz;bound security.request_contexts;ctx_known_at timestamptz;
 sc trading.crude_parcel_cost_scopes;
 ab settlement_data.accounting_books;prop settlement_data.parcel_cost_policy_proposals;
 app_head settlement_data.parcel_cost_policy_approvals;
 dispatches jsonb;voids jsonb;reservations jsonb;
 disp_qty numeric;res_qty numeric;pop_gen bigint;cov_rev integer;
BEGIN
 deadline=security.crude_parcel_cost_authority(catalog,'ReadParcelCosts',false);
 bound=trading.crude_parcel_cost_bound(catalog);
 SELECT t.known_at INTO STRICT ctx_known_at FROM security.operation_knowledge t
  WHERE(t.catalog_id,t.id)=(catalog,bound.market_context_id);

 -- Authorize parcel delivery reference and every visible trade/reservation BEFORE probing enrollment status (CP14).
 PERFORM trading.crude_parcel_cost_require_parcel_trades(catalog,parcel,bound.market_context_id,bound.trading_as_of);

 SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,false)
  AND x.effective_at<=bound.trading_as_of;
 IF NOT FOUND THEN
  PERFORM security.require_crude_parcel_cost_commit(catalog,'ReadParcelCosts',false,deadline);
  RETURN jsonb_build_object(
   'contextId',bound.market_context_id,'asOf',bound.trading_as_of,'knownAt',ctx_known_at,
   'parcelId',parcel,'enrolled',false,'authorityUntil',deadline);
 END IF;

 SELECT * INTO STRICT ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,sc.accounting_book_id);
 SELECT * INTO STRICT prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,sc.policy_proposal_id);
 IF security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE
  OR security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(prop.reference_catalog_id,prop.reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;

 SELECT * INTO app_head FROM settlement_data.parcel_cost_policy_approvals a
  WHERE(a.catalog_id,a.proposal_id)=(catalog,prop.id)
   AND trading.crude_parcel_known(catalog,a.publication_order,bound.market_context_id,false)
   AND a.effective_at<=bound.trading_as_of
  ORDER BY a.revision DESC LIMIT 1;
 SELECT coalesce(max(r.revision),sc.accounting_book_coverage_revision) INTO cov_rev
  FROM settlement_data.accounting_book_coverage_revisions r
  WHERE(r.catalog_id,r.accounting_book_id)=(catalog,ab.id)
   AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,false)
   AND r.effective_at<=bound.trading_as_of;
 SELECT coalesce(max(g.generation),0) INTO pop_gen
  FROM settlement_data.accounting_book_population_events g
  WHERE(g.catalog_id,g.accounting_book_id)=(catalog,ab.id)
   AND trading.crude_parcel_known(catalog,g.publication_order,bound.market_context_id,false)
   AND g.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'allocationOrdinal',d.allocation_ordinal,
  'dispatchId',d.dispatch_id,
  'allocationId',d.allocation_id,
  'saleTradeId',d.sale_trade_id,
  'saleTradeRevision',d.sale_trade_revision,
  'saleTradingBookId',d.sale_trading_book_id,
  'quantity',trim_scale(d.quantity)::text,
  'coverageRevision',d.coverage_revision,
  'populationGeneration',d.population_generation,
  'effectiveAt',d.effective_at,
  'costStatus','pending'
 ) ORDER BY d.allocation_ordinal),'[]'::jsonb),coalesce(sum(d.quantity),0)
 INTO dispatches,disp_qty
 FROM trading.crude_parcel_cost_dispatches d
 WHERE(d.catalog_id,d.cost_scope_id)=(catalog,sc.id)
  AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false)
  AND d.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'voidEventId',v.void_event_id,'invoiceId',v.invoice_id,
  'populationGeneration',v.population_generation,'effectiveAt',v.effective_at,'status','pending'
 ) ORDER BY v.population_generation),'[]'::jsonb) INTO voids
 FROM trading.crude_parcel_cost_void_events v
 WHERE(v.catalog_id,v.cost_scope_id)=(catalog,sc.id)
  AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false)
  AND v.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'reservationId',r.id,'saleTradeId',r.sale_trade_id,'saleTradeRevision',r.sale_revision,
  'reservedQuantity',trim_scale(r.quantity)::text,'remainingQuantity',trim_scale(r.remaining)::text
 ) ORDER BY r.effective_at,r.id),'[]'::jsonb),coalesce(sum(r.remaining),0)
 INTO reservations,res_qty
 FROM(
  SELECT ia.id,ia.sale_trade_id,ia.sale_revision,ia.quantity,e.effective_at,
   ia.quantity-coalesce((SELECT sum(d.quantity) FROM trading.crude_parcel_cost_dispatches d
    WHERE(d.catalog_id,d.cost_scope_id,d.allocation_id)=(catalog,sc.id,ia.id)
     AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false)
     AND d.effective_at<=bound.trading_as_of),0) AS remaining
  FROM trading.crude_inventory_allocations ia
  JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
  WHERE(ia.catalog_id,ia.receipt_id)=(catalog,sc.receipt_id)
   AND trading.crude_parcel_known(catalog,e.publication_order,bound.market_context_id,false)
   AND e.effective_at<=bound.trading_as_of
 ) r WHERE r.remaining>0;

 PERFORM security.require_crude_parcel_cost_commit(catalog,'ReadParcelCosts',false,deadline);
 RETURN jsonb_build_object(
  'contextId',bound.market_context_id,'asOf',bound.trading_as_of,'knownAt',ctx_known_at,
  'enrolled',true,
  'enrollmentId',sc.id,
  'parcelId',sc.parcel_id,
  'fulfillmentPlanId',sc.fulfillment_plan_id,
  'fulfillmentOrdinal',sc.fulfillment_ordinal,
  'receiptId',sc.receipt_id,
  'purchaseTradeId',sc.purchase_trade_id,
  'purchaseTradeRevision',sc.purchase_trade_revision,
  'purchaseInstrumentId',sc.purchase_instrument_id,
  'legalEntityId',sc.legal_entity_id,
  'legalEntityRevision',sc.legal_entity_revision,
  'accountingBookId',ab.id,
  'accountingBookCode',ab.code,
  'enrolledCoverageRevision',sc.accounting_book_coverage_revision,
  'currentCoverageRevision',cov_rev,
  'tradingBookId',sc.trading_book_id,
  'policyProposalId',prop.id,
  'policyCode',prop.policy_code,
  'policyVersion',prop.version,
  'enrolledPolicyApprovalRevision',sc.policy_approval_revision,
  'currentPolicyState',coalesce(app_head.state,'unknown'),
  'currencyCode',prop.currency_code,
  'quantityCode',prop.quantity_code,
  'decimalPlaces',prop.decimal_places,
  'roundingPolicy',prop.rounding_policy,
  'bookPopulationGeneration',pop_gen,
  'completeness','incomplete',
  'quantities',jsonb_build_object(
   'parcelQuantity',trim_scale(sc.quantity)::text,
   'dispatchedQuantity',trim_scale(disp_qty)::text,
   'ownedRemainingQuantity',trim_scale(sc.quantity-disp_qty)::text,
   'reservedQuantity',trim_scale(res_qty)::text,
   'availableQuantity',trim_scale(sc.quantity-disp_qty-res_qty)::text
  ),
  'reservations',reservations,
  'dispatches',dispatches,
  'pendingInvoiceVoids',voids,
  'authorityUntil',deadline
 );
END$$;

-- Actor-private idempotent command status lookup with current target/source re-authorization.
CREATE FUNCTION security.crude_parcel_cost_status(catalog uuid,operation uuid,required_permission text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;prior trading.crude_parcel_cost_commands;actor uuid;
 p trading.crude_parcels;sc trading.crude_parcel_cost_scopes;
 ab settlement_data.accounting_books;prop settlement_data.parcel_cost_policy_proposals;
BEGIN
 IF required_permission NOT IN('ReadParcelCosts','ManageAccountingPolicies') THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 deadline=security.crude_parcel_cost_authority(catalog,required_permission,false);
 SELECT q.actor_id INTO STRICT actor FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 SELECT * INTO prior FROM trading.crude_parcel_cost_commands c WHERE(c.catalog_id,c.operation_id)=(catalog,operation);
 IF NOT FOUND OR prior.actor_id IS DISTINCT FROM actor THEN
  PERFORM security.require_crude_parcel_cost_commit(catalog,required_permission,false,deadline);
  RETURN jsonb_build_object('found',false);
 END IF;
 IF prior.command_kind='enroll_parcel_cost' THEN
  IF required_permission<>'ReadParcelCosts' THEN
   PERFORM security.require_crude_parcel_cost_commit(catalog,required_permission,false,deadline);
   RETURN jsonb_build_object('found',false);
  END IF;
  IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE THEN
   RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
  END IF;
  SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
  SELECT * INTO sc FROM trading.crude_parcel_cost_scopes x WHERE(x.catalog_id,x.id)=(catalog,(prior.outcome->>'enrollmentId')::uuid);
  IF NOT FOUND OR p.id IS NULL OR security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
   RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
  END IF;
  SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,sc.accounting_book_id);
  SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,sc.policy_proposal_id);
  IF ab.id IS NULL OR prop.id IS NULL
   OR security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
   OR security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
  IF EXISTS(
   SELECT 1 FROM(
    SELECT sc.purchase_trade_id AS trade_id,sc.purchase_trade_revision AS trade_revision
    UNION
    SELECT l.trade_id,l.trade_revision FROM trading.crude_parcel_allocations l
     WHERE(l.catalog_id,l.plan_id)=(catalog,sc.fulfillment_plan_id) AND l.trade_id IS NOT NULL
   ) t
   JOIN trading.crude_trade_revisions tr ON(tr.catalog_id,tr.trade_id,tr.revision)=(catalog,t.trade_id,t.trade_revision)
   JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(tr.catalog_id,tr.instrument_id)
   JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
   WHERE security.reference_access(a.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_access(a.delivery_catalog_id,'ReadMarketData') IS NOT TRUE
    OR (a.setup_id IS NOT NULL AND security.crude_setup_visible(catalog,a.setup_id) IS NOT TRUE)
  ) THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;
 ELSE
  IF required_permission<>'ManageAccountingPolicies' THEN
   PERFORM security.require_crude_parcel_cost_commit(catalog,required_permission,false,deadline);
   RETURN jsonb_build_object('found',false);
  END IF;
  IF prior.command_kind IN('create_accounting_book','revise_book_coverage') THEN
   SELECT * INTO ab FROM settlement_data.accounting_books x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
   IF NOT FOUND OR security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
   END IF;
  ELSE
   SELECT * INTO prop FROM settlement_data.parcel_cost_policy_proposals x WHERE(x.catalog_id,x.id)=(catalog,prior.target_id);
   IF NOT FOUND OR security.reference_access(prop.reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
   END IF;
  END IF;
 END IF;
 PERFORM security.require_crude_parcel_cost_commit(catalog,required_permission,false,deadline);
 RETURN jsonb_build_object(
  'found',true,'operationId',prior.operation_id,'kind',prior.command_kind,
  'targetId',prior.target_id,'command',prior.request->'command',
  'effectiveAt',prior.request->>'effectiveAt','outcome',prior.outcome
 );
END$$;

-- Authorized read of accounting books, coverage revisions and policy proposals/approvals at explicit cutoff.
CREATE FUNCTION security.read_crude_parcel_cost_governance(catalog uuid,required_permission text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;ctx_known_at timestamptz;
 books jsonb;policies jsonb;
BEGIN
 IF required_permission NOT IN('ReadParcelCosts','ManageAccountingPolicies') THEN
  RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';
 END IF;
 deadline=security.crude_parcel_cost_authority(catalog,required_permission,false);
 bound=trading.crude_parcel_cost_bound(catalog);
 SELECT t.known_at INTO STRICT ctx_known_at FROM security.operation_knowledge t
  WHERE(t.catalog_id,t.id)=(catalog,bound.market_context_id);
 IF EXISTS(
  SELECT 1 FROM settlement_data.accounting_books ab
  WHERE ab.catalog_id=catalog
   AND trading.crude_parcel_known(catalog,ab.publication_order,bound.market_context_id,false)
   AND ab.effective_at<=bound.trading_as_of
   AND (security.reference_access(ab.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(ab.reference_catalog_id,ab.reference_revision_id) IS NOT TRUE)
 ) OR EXISTS(
  SELECT 1 FROM settlement_data.parcel_cost_policy_proposals p
  WHERE p.catalog_id=catalog
   AND trading.crude_parcel_known(catalog,p.publication_order,bound.market_context_id,false)
   AND p.effective_at<=bound.trading_as_of
   AND (security.reference_access(p.reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(p.reference_catalog_id,p.reference_revision_id) IS NOT TRUE)
 ) THEN RAISE EXCEPTION 'crude_parcel_cost_denied' USING ERRCODE='42501';END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'accountingBookId',ab.id,'code',ab.code,'name',ab.name,
  'legalEntityId',ab.legal_entity_id,'legalEntityRevision',ab.legal_entity_revision,
  'referenceCatalogId',ab.reference_catalog_id,'referenceRevisionId',ab.reference_revision_id,
  'currencyCode',ab.currency_code,'effectiveAt',ab.effective_at,
  'coverageRevision',cov.revision,
  'tradingBookIds',coalesce((
   SELECT jsonb_agg(cb.trading_book_id ORDER BY cb.trading_book_id)
   FROM settlement_data.accounting_book_coverage_books cb
   WHERE(cb.catalog_id,cb.accounting_book_id,cb.coverage_revision)=(catalog,ab.id,cov.revision)
  ),'[]'::jsonb),
  'populationGeneration',coalesce((
   SELECT max(g.generation) FROM settlement_data.accounting_book_population_events g
   WHERE(g.catalog_id,g.accounting_book_id)=(catalog,ab.id)
    AND trading.crude_parcel_known(catalog,g.publication_order,bound.market_context_id,false)
    AND g.effective_at<=bound.trading_as_of
  ),0)
 ) ORDER BY ab.code,ab.id),'[]'::jsonb) INTO books
 FROM settlement_data.accounting_books ab
 LEFT JOIN LATERAL(
  SELECT r.revision FROM settlement_data.accounting_book_coverage_revisions r
  WHERE(r.catalog_id,r.accounting_book_id)=(catalog,ab.id)
   AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,false)
   AND r.effective_at<=bound.trading_as_of
  ORDER BY r.revision DESC LIMIT 1
 ) cov ON true
 WHERE ab.catalog_id=catalog
  AND trading.crude_parcel_known(catalog,ab.publication_order,bound.market_context_id,false)
  AND ab.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'policyProposalId',p.id,'policyCode',p.policy_code,'version',p.version,
  'accountingBookId',p.accounting_book_id,
  'accountingBookCoverageRevision',p.accounting_book_coverage_revision,
  'referenceCatalogId',p.reference_catalog_id,'referenceRevisionId',p.reference_revision_id,
  'currencyCode',p.currency_code,'quantityCode',p.quantity_code,
  'roundingPolicy',p.rounding_policy,'decimalPlaces',p.decimal_places,
  'maxLifetimeClaims',p.max_lifetime_claims,'maxAcceptedFreightRevisions',p.max_accepted_freight_revisions,
  'requestDigest',p.request_digest,'preparerActorId',p.preparer_actor_id,'preparerAccountableId',p.preparer_accountable_id,
  'approvalRevision',coalesce(app.revision,0),'state',coalesce(app.state,'pending'),
  'approverActorId',app.approver_actor_id,'approverAccountableId',app.approver_accountable_id,
  'effectiveAt',p.effective_at
 ) ORDER BY p.policy_code,p.version,p.id),'[]'::jsonb) INTO policies
 FROM settlement_data.parcel_cost_policy_proposals p
 LEFT JOIN LATERAL(
  SELECT a.revision,a.state,a.approver_actor_id,a.approver_accountable_id
  FROM settlement_data.parcel_cost_policy_approvals a
  WHERE(a.catalog_id,a.proposal_id)=(catalog,p.id)
   AND trading.crude_parcel_known(catalog,a.publication_order,bound.market_context_id,false)
   AND a.effective_at<=bound.trading_as_of
  ORDER BY a.revision DESC LIMIT 1
 ) app ON true
 WHERE p.catalog_id=catalog
  AND trading.crude_parcel_known(catalog,p.publication_order,bound.market_context_id,false)
  AND p.effective_at<=bound.trading_as_of;

 PERFORM security.require_crude_parcel_cost_commit(catalog,required_permission,false,deadline);
 RETURN jsonb_build_object(
  'contextId',bound.market_context_id,'asOf',bound.trading_as_of,'knownAt',ctx_known_at,
  'accountingBooks',books,'policyProposals',policies,'authorityUntil',deadline
 );
END$$;

-- Owner & execute privileges on all new functions.
DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure signature,n.nspname FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE (n.nspname='security' AND p.proname IN(
    'effective_accountable_principal','crude_parcel_cost_authority','require_crude_parcel_cost_commit',
    'crude_parcel_cost_owner','record_crude_parcel_cost_command','read_crude_parcel_cost_scope',
    'read_crude_parcel_cost_governance','crude_parcel_cost_status'
  )) OR (n.nspname='trading' AND p.proname IN(
    'crude_parcel_cost_bound','crude_parcel_cost_require_int','crude_parcel_cost_require_uuid',
    'crude_parcel_cost_require_text','crude_parcel_cost_require_code','crude_parcel_cost_require_books',
    'crude_parcel_cost_require_trade','crude_parcel_cost_require_parcel_trades',
    'crude_parcel_structural_view','crude_trade_structural_view','crude_parcel_cost_check_structural_rev',
    'crude_parcel_cost_verify_sale','crude_parcel_cost_guard_parcel_write','crude_parcel_cost_lifecycle_hook'
  )) OR (n.nspname='settlement_data' AND p.proname IN('parcel_cost_policy_digest'))
 LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
  IF f.nspname='security' AND f.signature::text NOT LIKE 'security.effective_accountable_principal%' THEN
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f.signature);
  END IF;
 END LOOP;
END$$;

COMMIT;
