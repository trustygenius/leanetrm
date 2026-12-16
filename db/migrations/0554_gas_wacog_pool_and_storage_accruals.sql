-- module: gas
-- D608: Gas module book-scoped WACOG inventory cost pools over Owned Gas Holdings
-- (D605 storage working-gas transfers & lots) and month-end storage fee accrual +
-- matched operator-invoice AP clearing bridge (D607). Every event posts an immutable
-- balanced double-entry journal batch through core accounting.post_balanced_journal_batch.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Book-scoped WACOG inventory cost pool bound to one owned_inventory account.
CREATE TABLE accounting.gas_wacog_pools(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 owned_account_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,owned_account_id),
 UNIQUE(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id),
 FOREIGN KEY(catalog_id,owned_account_id) REFERENCES trading.gas_owned_accounts(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Append-only moving-average WACOG inventory costing events with exact typed FKs.
CREATE TABLE accounting.gas_wacog_events(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 pool_id uuid NOT NULL,
 book_id uuid NOT NULL,
 ordinal integer NOT NULL CHECK(ordinal>=1),
 previous_id uuid,
 event_kind text NOT NULL CHECK(event_kind IN('opening_cost','injection_capitalization','withdrawal_cogs')),
 transfer_id uuid,
 lot_id uuid NOT NULL,
 period_month date NOT NULL CHECK(isfinite(period_month) AND extract(day FROM period_month)=1),
 quantity_before ref_data.exact_number NOT NULL CHECK(quantity_before>=0),
 gross_quantity ref_data.exact_number NOT NULL CHECK(gross_quantity>0),
 fuel_quantity ref_data.exact_number NOT NULL CHECK(fuel_quantity>=0),
 net_quantity ref_data.exact_number NOT NULL CHECK(net_quantity>0),
 quantity_after ref_data.exact_number NOT NULL CHECK(quantity_after>=0),
 commodity_cost ref_data.exact_number NOT NULL CHECK(commodity_cost>=0),
 inbound_transport_cost ref_data.exact_number NOT NULL CHECK(inbound_transport_cost>=0),
 injection_fee_cost ref_data.exact_number NOT NULL CHECK(injection_fee_cost>=0),
 capitalized_cost ref_data.exact_number NOT NULL CHECK(capitalized_cost>=0),
 expensed_fuel_cost ref_data.exact_number NOT NULL CHECK(expensed_fuel_cost>=0),
 expensed_fee_cost ref_data.exact_number NOT NULL CHECK(expensed_fee_cost>=0),
 relieved_cogs_cost ref_data.exact_number NOT NULL CHECK(relieved_cogs_cost>=0),
 cost_pool_before ref_data.exact_number NOT NULL CHECK(cost_pool_before>=0),
 cost_pool_after ref_data.exact_number NOT NULL CHECK(cost_pool_after>=0),
 unit_wacog_after ref_data.exact_number CHECK(unit_wacog_after IS NULL OR unit_wacog_after>=0),
 journal_batch_id uuid NOT NULL,
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,pool_id,ordinal),
 UNIQUE(catalog_id,pool_id,id),
 UNIQUE(catalog_id,previous_id),
 UNIQUE(catalog_id,pool_id,transfer_id),
 UNIQUE(catalog_id,journal_batch_id),
 CHECK((ordinal=1)=(previous_id IS NULL)),
 CHECK(net_quantity+fuel_quantity=gross_quantity),
 CHECK((event_kind='opening_cost')=(transfer_id IS NULL)),
 FOREIGN KEY(catalog_id,book_id,pool_id) REFERENCES accounting.gas_wacog_pools(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,pool_id,previous_id) REFERENCES accounting.gas_wacog_events(catalog_id,pool_id,id),
 FOREIGN KEY(catalog_id,transfer_id) REFERENCES trading.gas_storage_owned_transfers(catalog_id,id),
 FOREIGN KEY(catalog_id,lot_id) REFERENCES trading.gas_owned_lots(catalog_id,id),
 FOREIGN KEY(catalog_id,book_id,journal_batch_id) REFERENCES accounting.journal_batches(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Month-end unbilled storage service fee accruals linked to exact gas_storage_settlements.
CREATE TABLE accounting.gas_storage_accruals(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 settlement_id uuid NOT NULL,
 period_month date NOT NULL CHECK(isfinite(period_month) AND extract(day FROM period_month)=1),
 accrued_amount ref_data.exact_number NOT NULL CHECK(accrued_amount>0 AND scale(trim_scale(accrued_amount))<=6),
 journal_batch_id uuid NOT NULL,
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,settlement_id),
 UNIQUE(catalog_id,book_id,id),
 UNIQUE(catalog_id,journal_batch_id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id),
 FOREIGN KEY(catalog_id,settlement_id) REFERENCES trading.gas_storage_settlements(catalog_id,id),
 FOREIGN KEY(catalog_id,book_id,journal_batch_id) REFERENCES accounting.journal_batches(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Reversal/AP clearing of a month-end storage fee accrual once matched to an approved
-- operator invoice line under D607 (received_document_gas_storage_matches).
CREATE TABLE accounting.gas_storage_accrual_clearings(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 accrual_id uuid NOT NULL,
 received_match_id uuid NOT NULL,
 period_month date NOT NULL CHECK(isfinite(period_month) AND extract(day FROM period_month)=1),
 accrued_amount ref_data.exact_number NOT NULL CHECK(accrued_amount>0),
 invoiced_payable ref_data.exact_number NOT NULL CHECK(invoiced_payable>0),
 variance_amount ref_data.exact_number NOT NULL CHECK(variance_amount=invoiced_payable-accrued_amount),
 journal_batch_id uuid NOT NULL,
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,accrual_id),
 UNIQUE(catalog_id,book_id,received_match_id),
 UNIQUE(catalog_id,journal_batch_id),
 FOREIGN KEY(catalog_id,book_id,accrual_id) REFERENCES accounting.gas_storage_accruals(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,received_match_id) REFERENCES settlement_data.received_document_gas_storage_matches(catalog_id,id),
 FOREIGN KEY(catalog_id,book_id,journal_batch_id) REFERENCES accounting.journal_batches(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'accounting.gas_wacog_pools',
  'accounting.gas_wacog_events',
  'accounting.gas_storage_accruals',
  'accounting.gas_storage_accrual_clearings'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- Bind an accounting book to a compatible owned_inventory gas account to form a WACOG cost pool.
CREATE FUNCTION security.register_gas_wacog_pool(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['bookId','ownedAccountId'];
 p_book_id uuid;p_acct_id uuid;
 ledger accounting.book_ledgers;bk accounting.books;acc trading.gas_owned_accounts;
 existing accounting.gas_wacog_pools;canonical jsonb;f_hash bytea;
 prior accounting.journal_commands;pub integer;p_pool_id uuid;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'PostAccountingJournals');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(deadline,security.authority_until('ReadGasOwnedHoldings'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'bookId')<>'string' OR jsonb_typeof(body->'ownedAccountId')<>'string'
 THEN RAISE EXCEPTION 'wacog_input';END IF;

 p_book_id=settlement_data.parse_non_empty_uuid(body->>'bookId','wacog_input');
 p_acct_id=settlement_data.parse_non_empty_uuid(body->>'ownedAccountId','wacog_input');
 canonical=jsonb_build_object('op','register_gas_wacog_pool_v1','bookId',p_book_id,'ownedAccountId',p_acct_id,
  'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'register_wacog_pool' OR prior.command_hash<>f_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT * INTO ledger FROM accounting.book_ledgers l
  WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,at_time);
 IF ledger.book_id IS NULL THEN RAISE EXCEPTION 'accounting_book_unavailable';END IF;
 SELECT * INTO STRICT bk FROM accounting.books b WHERE(b.catalog_id,b.id)=(catalog,p_book_id);

 SELECT * INTO acc FROM trading.gas_owned_accounts a
  WHERE(a.catalog_id,a.id)=(catalog,p_acct_id) AND a.kind='owned_inventory'
   AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
   AND a.book_id=ledger.trading_book_id
   AND (a.legal_entity_id,a.legal_entity_revision)=(bk.legal_entity_id,bk.legal_entity_revision)
   AND (a.reference_catalog_id,a.reference_revision_id,a.currency_code)=(ledger.currency_catalog_id,ledger.currency_revision_id,ledger.currency_code);
 IF acc.id IS NULL THEN RAISE EXCEPTION 'wacog_account_incompatible';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing FROM accounting.gas_wacog_pools p
  WHERE(p.catalog_id,p.book_id,p.owned_account_id)=(catalog,p_book_id,p_acct_id);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash
   OR NOT security.ppa_visible_at(catalog,existing.publication_order,existing.effective_at,context,at_time)
  THEN RAISE EXCEPTION 'wacog_pool_conflict';END IF;
  p_pool_id=existing.id;changed=false;
 ELSE
  p_pool_id=gen_random_uuid();
  INSERT INTO accounting.gas_wacog_pools VALUES(catalog,p_pool_id,p_book_id,p_acct_id,actor,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('poolId',p_pool_id,'bookId',p_book_id,'ownedAccountId',p_acct_id,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'register_wacog_pool',ARRAY['PostAccountingJournals','ReadGasOwnedHoldings'],f_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
END$$;

-- Record an immutable moving-average WACOG event (opening_cost, injection_capitalization,
-- or withdrawal_cogs) and atomically post its balanced double-entry journal batch.
CREATE FUNCTION security.record_gas_wacog_event(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['poolId','eventKind','periodMonth','transferId','lotId','commodityCost','inboundTransportCost','injectionFeeCost','expectedOrdinal','evidence'];
 p_pool_id uuid;ev_kind text;p_month date;p_transfer_id uuid;p_lot_id uuid;
 comm_cost numeric;tr_cost numeric;inj_fee_cost numeric;exp_ord integer;ev_text text;
 pool accounting.gas_wacog_pools;ledger accounting.book_ledgers;pol accounting.book_policy_revisions;
 prev accounting.gas_wacog_events;tr trading.gas_storage_owned_transfers;gd trading.gas_storage_days;
 prev_gas_day date;prev_tr_eff timestamptz;
 latest_act trading.gas_storage_actuals;orig_act trading.gas_storage_actuals;
 orig_d trading.gas_storage_actual_days;orig_prev trading.gas_storage_actual_days;
 curr_d trading.gas_storage_actual_days;curr_prev trading.gas_storage_actual_days;
 lot_pos trading.gas_owned_positions;lot_row trading.gas_owned_lots;consumed_q numeric;
 q_before numeric;c_before numeric;gross_q numeric;net_q numeric;fuel_q numeric;q_after numeric;
 cap_cost numeric=0;exp_fuel numeric=0;exp_fee numeric=0;rel_cogs numeric=0;total_rel numeric=0;c_after numeric;
 minor_inc numeric;unit_after numeric;j_lines jsonb='[]';j_res record;j_desc text;j_purpose text;
 canonical jsonb;f_hash bytea;cmd_hash bytea;prior accounting.journal_commands;
 pub integer;ev_id uuid;ord integer;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'PostAccountingJournals');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(deadline,security.authority_until('ReadGasOwnedHoldings'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'poolId')<>'string' OR jsonb_typeof(body->'eventKind')<>'string'
  OR jsonb_typeof(body->'periodMonth')<>'string'
  OR jsonb_typeof(body->'transferId') NOT IN('string','null')
  OR jsonb_typeof(body->'lotId') NOT IN('string','null')
  OR jsonb_typeof(body->'commodityCost')<>'string'
  OR jsonb_typeof(body->'inboundTransportCost')<>'string'
  OR jsonb_typeof(body->'injectionFeeCost')<>'string'
  OR jsonb_typeof(body->'expectedOrdinal')<>'number' OR (body->>'expectedOrdinal') !~ '^[0-9]{1,7}$'
  OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'wacog_input';END IF;

 p_pool_id=settlement_data.parse_non_empty_uuid(body->>'poolId','wacog_input');
 ev_kind=body->>'eventKind';
 p_month=settlement_data.parse_iso_date(body->>'periodMonth','wacog_input');
 p_transfer_id=CASE WHEN body->>'transferId' IS NOT NULL THEN settlement_data.parse_non_empty_uuid(body->>'transferId','wacog_input') END;
 p_lot_id=CASE WHEN body->>'lotId' IS NOT NULL THEN settlement_data.parse_non_empty_uuid(body->>'lotId','wacog_input') END;
 comm_cost=settlement_data.parse_bounded_numeric(body->>'commodityCost','wacog_input');
 tr_cost=settlement_data.parse_bounded_numeric(body->>'inboundTransportCost','wacog_input');
 inj_fee_cost=settlement_data.parse_bounded_numeric(body->>'injectionFeeCost','wacog_input');
 exp_ord=(body->>'expectedOrdinal')::integer;
 ev_text=btrim(body->>'evidence');

 IF ev_kind NOT IN('opening_cost','injection_capitalization','withdrawal_cogs')
  OR extract(day FROM p_month)<>1 OR comm_cost<0 OR tr_cost<0 OR inj_fee_cost<0
  OR length(ev_text) NOT BETWEEN 1 AND 500
  OR (ev_kind='opening_cost' AND (p_transfer_id IS NOT NULL OR p_lot_id IS NULL))
  OR (ev_kind IN('injection_capitalization','withdrawal_cogs') AND (p_transfer_id IS NULL OR p_lot_id IS NOT NULL))
 THEN RAISE EXCEPTION 'wacog_input';END IF;

 canonical=jsonb_build_object('op','wacog_event_v1','poolId',p_pool_id,'eventKind',ev_kind,'periodMonth',p_month,
  'transferId',p_transfer_id,'lotId',p_lot_id,'commodityCost',comm_cost::text,'inboundTransportCost',tr_cost::text,
  'injectionFeeCost',inj_fee_cost::text,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=sha256(convert_to((canonical||jsonb_build_object('expectedOrdinal',exp_ord))::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'wacog_event' OR prior.command_hash<>cmd_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT * INTO pool FROM accounting.gas_wacog_pools p
  WHERE(p.catalog_id,p.id)=(catalog,p_pool_id)
   AND security.ppa_visible_at(catalog,p.publication_order,p.effective_at,context,at_time);
 IF pool.id IS NULL THEN RAISE EXCEPTION 'wacog_pool_unavailable';END IF;
 SELECT * INTO STRICT ledger FROM accounting.book_ledgers l WHERE(l.catalog_id,l.book_id)=(catalog,pool.book_id);

 IF scale(comm_cost)>ledger.minor_units OR scale(tr_cost)>ledger.minor_units OR scale(inj_fee_cost)>ledger.minor_units
 THEN RAISE EXCEPTION 'wacog_input';END IF;
 minor_inc=trim_scale(1::numeric/(ARRAY[1,10,100,1000,10000,100000,1000000])[ledger.minor_units+1]::numeric);

 SELECT r.* INTO pol FROM accounting.book_policy_revisions r
  JOIN accounting.book_policy_acceptances a ON(a.catalog_id,a.policy_id)=(r.catalog_id,r.id)
  WHERE(r.catalog_id,r.book_id)=(catalog,pool.book_id)
   AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,at_time)
   AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
  ORDER BY r.revision DESC LIMIT 1;
 IF pol.id IS NULL THEN RAISE EXCEPTION 'accounting_policy_required';END IF;
 IF pol.inventory_costing_method<>'wacog_moving_average_v1' THEN RAISE EXCEPTION 'accounting_policy_invalid';END IF;

 SELECT * INTO prev FROM accounting.gas_wacog_events e
  WHERE(e.catalog_id,e.pool_id)=(catalog,pool.id) ORDER BY e.ordinal DESC LIMIT 1;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 IF prev.id IS NOT NULL AND prev.fact_hash=f_hash
  AND security.ppa_visible_at(catalog,prev.publication_order,prev.effective_at,context,at_time) THEN
  outcome=jsonb_build_object('eventId',prev.id,'poolId',pool.id,'ordinal',prev.ordinal,'eventKind',prev.event_kind,
   'quantityAfter',trim_scale(prev.quantity_after)::text,'costPoolAfter',trim_scale(prev.cost_pool_after)::text,
   'unitWacogAfter',CASE WHEN prev.unit_wacog_after IS NOT NULL THEN trim_scale(prev.unit_wacog_after)::text END,
   'capitalizedCost',trim_scale(prev.capitalized_cost)::text,'relievedCogsCost',trim_scale(prev.relieved_cogs_cost)::text,
   'expensedFuelCost',trim_scale(prev.expensed_fuel_cost)::text,'expensedFeeCost',trim_scale(prev.expensed_fee_cost)::text,
   'journalBatchId',prev.journal_batch_id,'changed',false);
  INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'wacog_event',ARRAY['PostAccountingJournals','ReadGasOwnedHoldings'],cmd_hash,outcome,pub,at_time);
  PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
  IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
  RETURN outcome;
 END IF;

 IF exp_ord<>coalesce(prev.ordinal,0)
  OR (prev.id IS NOT NULL AND (prev.effective_at>at_time OR NOT security.ppa_visible_at(catalog,prev.publication_order,prev.effective_at,context,at_time)))
 THEN RAISE EXCEPTION 'wacog_stale';END IF;

 q_before=coalesce(prev.quantity_after,0);
 c_before=coalesce(prev.cost_pool_after,0);

 IF ev_kind='opening_cost' THEN
  IF tr_cost<>0 OR inj_fee_cost<>0 OR comm_cost<=0 THEN RAISE EXCEPTION 'wacog_input';END IF;
  SELECT * INTO lot_row FROM trading.gas_owned_lots l WHERE(l.catalog_id,l.id,l.account_id)=(catalog,p_lot_id,pool.owned_account_id);
  SELECT * INTO lot_pos FROM trading.gas_owned_positions_at(catalog,context,at_time) p
   WHERE(p.catalog_id,p.id,p.account_id,p.kind)=(catalog,p_lot_id,pool.owned_account_id,'owned_stock')
    AND security.ppa_visible_at(catalog,p.publication_order,p.effective_at,context,at_time);
  IF lot_row.id IS NULL OR lot_pos.id IS NULL OR lot_pos.quantity<=0 OR lot_row.available_at>at_time
   OR lot_pos.origin_policy='gas_storage_injection_v1'
   OR EXISTS(SELECT 1 FROM trading.gas_storage_owned_transfers t WHERE(t.catalog_id,t.lot_id)=(catalog,p_lot_id))
  THEN RAISE EXCEPTION 'wacog_source_unavailable';END IF;
  SELECT coalesce(sum(c.quantity),0) INTO consumed_q FROM trading.gas_owned_consumptions_at(catalog,context,at_time) c
   WHERE c.lot_id=p_lot_id AND security.ppa_visible_at(catalog,c.publication_order,c.effective_at,context,at_time);
  IF consumed_q>0 THEN RAISE EXCEPTION 'wacog_source_unavailable';END IF;
  IF EXISTS(SELECT FROM accounting.gas_wacog_events e WHERE(e.catalog_id,e.pool_id,e.lot_id)=(catalog,pool.id,p_lot_id))
  THEN RAISE EXCEPTION 'wacog_source_already_costed';END IF;
  gross_q=trim_scale(lot_pos.quantity);net_q=gross_q;fuel_q=0;
  cap_cost=comm_cost;c_after=trim_scale(c_before+cap_cost);q_after=trim_scale(q_before+net_q);
  j_purpose='wacog_opening_cost';j_desc='Capitalize opening working-gas inventory into WACOG pool';
  j_lines=jsonb_build_array(
   jsonb_build_object('accountRole','inventory_asset','side','debit','amount',cap_cost::text,'memo','Capitalize opening working-gas inventory'),
   jsonb_build_object('accountRole','inventory_clearing_payable','side','credit','amount',cap_cost::text,'memo','Opening working-gas inventory clearing'));
 ELSE
  SELECT * INTO tr FROM trading.gas_storage_owned_transfers t
   WHERE(t.catalog_id,t.id,t.account_id)=(catalog,p_transfer_id,pool.owned_account_id)
    AND security.ppa_visible_at(catalog,t.publication_order,t.effective_at,context,at_time);
  IF tr.id IS NULL THEN RAISE EXCEPTION 'wacog_source_unavailable';END IF;
  SELECT * INTO STRICT gd FROM trading.gas_storage_days d
   WHERE(d.catalog_id,d.instrument_id,d.ordinal)=(tr.catalog_id,tr.instrument_id,tr.ordinal);
  -- Enforce fiscal period matches transfer operating gas_day month.
  IF p_month<>date_trunc('month',gd.gas_day)::date THEN RAISE EXCEPTION 'wacog_input';END IF;
  -- Enforce chronological physical transfer sequence (prevent path-dependent WACOG manipulation).
  SELECT gd_p.gas_day,tr_p.effective_at INTO prev_gas_day,prev_tr_eff
   FROM accounting.gas_wacog_events e
   JOIN trading.gas_storage_owned_transfers tr_p ON(tr_p.catalog_id,tr_p.id)=(e.catalog_id,e.transfer_id)
   JOIN trading.gas_storage_days gd_p ON(gd_p.catalog_id,gd_p.instrument_id,gd_p.ordinal)=(tr_p.catalog_id,tr_p.instrument_id,tr_p.ordinal)
   WHERE(e.catalog_id,e.pool_id)=(catalog,pool.id) AND e.transfer_id IS NOT NULL
   ORDER BY e.ordinal DESC LIMIT 1;
  IF FOUND AND (gd.gas_day<prev_gas_day OR tr.effective_at<prev_tr_eff) THEN RAISE EXCEPTION 'wacog_stale';END IF;
  -- Refuse costing a transfer whose day requires actuals restatement reconciliation (D605 0548).
  SELECT * INTO latest_act FROM trading.gas_storage_actuals a
   WHERE(a.catalog_id,a.instrument_id)=(catalog,tr.instrument_id)
    AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
   ORDER BY a.revision DESC LIMIT 1;
  IF latest_act.id IS NULL THEN RAISE EXCEPTION 'wacog_source_unavailable';END IF;
  IF latest_act.revision<>tr.actual_revision THEN
   SELECT * INTO STRICT orig_act FROM trading.gas_storage_actuals a
    WHERE(a.catalog_id,a.instrument_id,a.revision)=(catalog,tr.instrument_id,tr.actual_revision);
   SELECT * INTO STRICT orig_d FROM trading.gas_storage_actual_days d
    WHERE(d.catalog_id,d.instrument_id,d.revision,d.ordinal)=(catalog,tr.instrument_id,tr.actual_revision,tr.ordinal);
   IF tr.ordinal>0 THEN
    SELECT * INTO orig_prev FROM trading.gas_storage_actual_days d
     WHERE(d.catalog_id,d.instrument_id,d.revision,d.ordinal)=(catalog,tr.instrument_id,tr.actual_revision,tr.ordinal-1);
    SELECT * INTO curr_prev FROM trading.gas_storage_actual_days d
     WHERE(d.catalog_id,d.instrument_id,d.revision,d.ordinal)=(catalog,tr.instrument_id,latest_act.revision,tr.ordinal-1);
   END IF;
   SELECT * INTO curr_d FROM trading.gas_storage_actual_days d
    WHERE(d.catalog_id,d.instrument_id,d.revision,d.ordinal)=(catalog,tr.instrument_id,latest_act.revision,tr.ordinal);
   IF curr_d.ordinal IS NULL
    OR curr_d.injection IS DISTINCT FROM orig_d.injection
    OR curr_d.withdrawal IS DISTINCT FROM orig_d.withdrawal
    OR curr_d.closing IS DISTINCT FROM orig_d.closing
    OR coalesce(curr_prev.closing,latest_act.opening) IS DISTINCT FROM coalesce(orig_prev.closing,orig_act.opening)
   THEN RAISE EXCEPTION 'wacog_source_unavailable';END IF;
  END IF;

  IF EXISTS(SELECT FROM accounting.gas_wacog_events e WHERE(e.catalog_id,e.pool_id,e.transfer_id)=(catalog,pool.id,tr.id))
  THEN RAISE EXCEPTION 'wacog_source_already_costed';END IF;
  p_lot_id=tr.lot_id;
  gross_q=trim_scale(tr.gross_quantity);net_q=trim_scale(tr.net_quantity);fuel_q=trim_scale(tr.fuel_quantity);

  IF ev_kind='injection_capitalization' THEN
   IF tr.direction<>'injection' OR (comm_cost+tr_cost+inj_fee_cost)<=0 THEN RAISE EXCEPTION 'wacog_input';END IF;
   IF pol.injection_fee_policy='capitalize_into_inventory_v1' THEN exp_fee=0; ELSE exp_fee=inj_fee_cost; END IF;
   IF pol.fuel_shrinkage_policy='expense_as_incurred_v1' AND fuel_q>0 THEN
    exp_fuel=accounting.round_ratio_half_to_even((comm_cost+tr_cost)*fuel_q,gross_q,ledger.minor_units);
   ELSE exp_fuel=0; END IF;
   cap_cost=trim_scale((comm_cost+tr_cost-exp_fuel)+(inj_fee_cost-exp_fee));
   IF cap_cost<=0 THEN RAISE EXCEPTION 'wacog_input';END IF;
   c_after=trim_scale(c_before+cap_cost);
   q_after=trim_scale(q_before+net_q);
   j_purpose='wacog_injection';j_desc='Capitalize storage injection into book WACOG inventory pool';
   j_lines='[]'::jsonb;
   IF cap_cost>0 THEN j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','inventory_asset','side','debit','amount',cap_cost::text,'memo','Capitalize injected working gas into WACOG pool'));END IF;
   IF exp_fuel>0 THEN j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','fuel_loss_expense','side','debit','amount',exp_fuel::text,'memo','In-kind injection fuel shrinkage expense'));END IF;
   IF exp_fee>0 THEN j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','storage_fee_expense','side','debit','amount',exp_fee::text,'memo','Storage injection fee expense'));END IF;
   j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','inventory_clearing_payable','side','credit','amount',trim_scale(comm_cost+tr_cost+inj_fee_cost)::text,'memo','Working-gas purchase, transport and injection clearing'));
  ELSE
   IF tr.direction<>'withdrawal' OR comm_cost<>0 OR tr_cost<>0 OR inj_fee_cost<>0 THEN RAISE EXCEPTION 'wacog_input';END IF;
   IF q_before<gross_q OR c_before<=0 THEN RAISE EXCEPTION 'wacog_insufficient_inventory';END IF;
   IF gross_q=q_before THEN
    total_rel=c_before;
   ELSE
    total_rel=accounting.round_ratio_half_to_even(c_before*gross_q,q_before,ledger.minor_units);
    IF total_rel<=0 THEN RAISE EXCEPTION 'wacog_rounding_zero_relief';END IF;
    -- Preserve at least one minor unit of carrying cost while positive inventory quantity remains.
    IF total_rel>=c_before THEN
     IF c_before<=minor_inc THEN RAISE EXCEPTION 'wacog_insufficient_inventory';END IF;
     total_rel=trim_scale(c_before-minor_inc);
    END IF;
   END IF;
   IF pol.fuel_shrinkage_policy='expense_as_incurred_v1' AND fuel_q>0 THEN
    exp_fuel=accounting.round_ratio_half_to_even(total_rel*fuel_q,gross_q,ledger.minor_units);
   ELSE exp_fuel=0; END IF;
   rel_cogs=trim_scale(total_rel-exp_fuel);
   c_after=trim_scale(c_before-total_rel);
   q_after=trim_scale(q_before-gross_q);
   j_purpose='wacog_withdrawal';j_desc='Relieve moving-average WACOG inventory to COGS on storage withdrawal';
   j_lines='[]'::jsonb;
   IF rel_cogs>0 THEN j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','cogs_expense','side','debit','amount',rel_cogs::text,'memo','Relieve moving-average WACOG to COGS on withdrawal'));END IF;
   IF exp_fuel>0 THEN j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','fuel_loss_expense','side','debit','amount',exp_fuel::text,'memo','In-kind withdrawal fuel shrinkage expense'));END IF;
   j_lines=j_lines||jsonb_build_array(jsonb_build_object('accountRole','inventory_asset','side','credit','amount',trim_scale(total_rel)::text,'memo','Reduce working-gas inventory carrying cost'));
  END IF;
 END IF;

 unit_after=CASE WHEN q_after>0 THEN accounting.round_ratio_half_to_even(c_after,q_after,6) ELSE NULL END;

 SELECT * INTO STRICT j_res FROM accounting.post_balanced_journal_batch(
  catalog,pool.book_id,p_month,'gas',j_purpose,j_desc,ev_text,j_lines,actor,pub,at_time,context);

 ev_id=gen_random_uuid();ord=coalesce(prev.ordinal,0)+1;
 INSERT INTO accounting.gas_wacog_events VALUES(
  catalog,ev_id,pool.id,pool.book_id,ord,prev.id,ev_kind,p_transfer_id,p_lot_id,p_month,
  q_before,gross_q,fuel_q,net_q,q_after,comm_cost,tr_cost,inj_fee_cost,
  cap_cost,exp_fuel,exp_fee,rel_cogs,c_before,c_after,unit_after,j_res.batch_id,ev_text,actor,pub,at_time,f_hash);
 changed=true;

 outcome=jsonb_build_object('eventId',ev_id,'poolId',pool.id,'ordinal',ord,'eventKind',ev_kind,
  'quantityAfter',trim_scale(q_after)::text,'costPoolAfter',trim_scale(c_after)::text,
  'unitWacogAfter',CASE WHEN unit_after IS NOT NULL THEN trim_scale(unit_after)::text END,
  'capitalizedCost',trim_scale(cap_cost)::text,'relievedCogsCost',trim_scale(rel_cogs)::text,
  'expensedFuelCost',trim_scale(exp_fuel)::text,'expensedFeeCost',trim_scale(exp_fee)::text,
  'journalBatchId',j_res.batch_id,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'wacog_event',ARRAY['PostAccountingJournals','ReadGasOwnedHoldings'],cmd_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
END$$;

-- Accrue month-end unbilled storage service fees from a posted gas_storage_settlements row,
-- honoring approved capacity/injection/withdrawal fee policies and reclassifying already-booked
-- WACOG injection fee clearing liabilities without double-counting.
CREATE FUNCTION security.record_gas_storage_fee_accrual(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['bookId','settlementId','periodMonth','evidence'];
 p_book_id uuid;p_settle_id uuid;p_month date;ev_text text;
 ledger accounting.book_ledgers;bk accounting.books;pol accounting.book_policy_revisions;
 s trading.gas_storage_settlements;h trading.gas_storage_contracts;tr trading.gas_storage_trade_revisions;
 cap_fee numeric;inj_fee numeric;wd_fee numeric;booked_inj_fee numeric;unbooked_inj_fee numeric;fee_amt numeric;
 existing accounting.gas_storage_accruals;
 canonical jsonb;f_hash bytea;prior accounting.journal_commands;
 pub integer;acc_id uuid;j_res record;j_lines jsonb;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'PostAccountingJournals');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(deadline,security.authority_until('ReadGasOwnedHoldings'),security.authority_until('ReadSettlementStatements'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'bookId')<>'string' OR jsonb_typeof(body->'settlementId')<>'string'
  OR jsonb_typeof(body->'periodMonth')<>'string' OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 p_book_id=settlement_data.parse_non_empty_uuid(body->>'bookId','accounting_accrual_input');
 p_settle_id=settlement_data.parse_non_empty_uuid(body->>'settlementId','accounting_accrual_input');
 p_month=settlement_data.parse_iso_date(body->>'periodMonth','accounting_accrual_input');
 ev_text=btrim(body->>'evidence');
 IF extract(day FROM p_month)<>1 OR length(ev_text) NOT BETWEEN 1 AND 500 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 canonical=jsonb_build_object('op','storage_fee_accrual_v1','bookId',p_book_id,'settlementId',p_settle_id,
  'periodMonth',p_month,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'storage_fee_accrual' OR prior.command_hash<>f_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT * INTO ledger FROM accounting.book_ledgers l
  WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,at_time);
 IF ledger.book_id IS NULL THEN RAISE EXCEPTION 'accounting_book_unavailable';END IF;
 SELECT * INTO STRICT bk FROM accounting.books b WHERE(b.catalog_id,b.id)=(catalog,p_book_id);

 SELECT r.* INTO pol FROM accounting.book_policy_revisions r
  JOIN accounting.book_policy_acceptances a ON(a.catalog_id,a.policy_id)=(r.catalog_id,r.id)
  WHERE(r.catalog_id,r.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,at_time)
   AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
  ORDER BY r.revision DESC LIMIT 1;
 IF pol.id IS NULL THEN RAISE EXCEPTION 'accounting_policy_required';END IF;

 SELECT * INTO s FROM trading.gas_storage_settlements gs
  WHERE(gs.catalog_id,gs.id)=(catalog,p_settle_id)
   AND security.ppa_visible_at(catalog,gs.publication_order,gs.effective_at,context,at_time);
 IF s.id IS NULL THEN RAISE EXCEPTION 'accounting_source_unavailable';END IF;
 IF p_month<s.month_start THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;
 SELECT * INTO STRICT h FROM trading.gas_storage_contracts c WHERE(c.catalog_id,c.instrument_id)=(catalog,s.instrument_id);
 IF trading.gas_storage_readable(h) IS NOT TRUE THEN RAISE EXCEPTION 'accounting_source_unavailable';END IF;
 SELECT * INTO tr FROM trading.gas_storage_trade_revisions r
  WHERE(r.catalog_id,r.instrument_id)=(catalog,s.instrument_id)
   AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,at_time)
  ORDER BY r.revision DESC LIMIT 1;
 IF tr.trade_id IS NULL OR tr.book_id<>ledger.trading_book_id
  OR (tr.legal_entity_id,tr.legal_entity_revision)<>(bk.legal_entity_id,bk.legal_entity_revision)
  OR (h.reference_catalog_id,h.reference_revision_id,h.currency_code)<>(ledger.currency_catalog_id,ledger.currency_revision_id,ledger.currency_code)
 THEN RAISE EXCEPTION 'accounting_scope_mismatch';END IF;

 -- Require initial unbundled service-fee settlement not superseded by a visible restatement.
 IF s.convention<>'gas_storage_monthly_service_fees_v1' OR s.revision<>1
  OR EXISTS(SELECT 1 FROM trading.gas_storage_settlements newer
    WHERE(newer.catalog_id,newer.instrument_id,newer.month_start)=(catalog,s.instrument_id,s.month_start)
     AND newer.revision>s.revision
     AND security.ppa_visible_at(catalog,newer.publication_order,newer.effective_at,context,at_time))
 THEN RAISE EXCEPTION 'accounting_policy_invalid';END IF;

 IF s.capacity_charge>0 OR s.injection_charge>0 OR s.withdrawal_charge>0 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;
 cap_fee=accounting.round_half_to_even(-s.capacity_charge,ledger.minor_units);
 inj_fee=accounting.round_half_to_even(-s.injection_charge,ledger.minor_units);
 wd_fee=accounting.round_half_to_even(-s.withdrawal_charge,ledger.minor_units);
 IF cap_fee<>-s.capacity_charge OR inj_fee<>-s.injection_charge OR wd_fee<>-s.withdrawal_charge
 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;
 fee_amt=trim_scale(cap_fee+inj_fee+wd_fee);
 IF fee_amt<=0 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 -- Split debits according to approved book policies and already-booked WACOG injection clearing.
 j_lines='[]'::jsonb;
 IF cap_fee>0 THEN
  IF pol.storage_capacity_fee_policy<>'expense_as_incurred_v1' THEN RAISE EXCEPTION 'accounting_policy_invalid';END IF;
  j_lines=j_lines||jsonb_build_array(jsonb_build_object(
   'accountRole','storage_fee_expense','side','debit','amount',cap_fee::text,
   'memo','Accrue unbilled monthly storage capacity demand fee'));
 END IF;
 IF inj_fee>0 THEN
  SELECT coalesce(sum(e.injection_fee_cost),0) INTO booked_inj_fee
   FROM accounting.gas_wacog_events e
   JOIN trading.gas_storage_owned_transfers ot ON(ot.catalog_id,ot.id)=(e.catalog_id,e.transfer_id)
   JOIN trading.gas_storage_days gd ON(gd.catalog_id,gd.instrument_id,gd.ordinal)=(ot.catalog_id,ot.instrument_id,ot.ordinal)
   WHERE e.catalog_id=catalog AND e.book_id=p_book_id AND e.event_kind='injection_capitalization'
    AND ot.instrument_id=s.instrument_id AND date_trunc('month',gd.gas_day)::date=s.month_start
    AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,at_time);
  IF booked_inj_fee>inj_fee THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;
  IF pol.injection_fee_policy='capitalize_into_inventory_v1' THEN
   IF booked_inj_fee<>inj_fee THEN RAISE EXCEPTION 'accounting_policy_invalid';END IF;
   j_lines=j_lines||jsonb_build_array(jsonb_build_object(
    'accountRole','inventory_clearing_payable','side','debit','amount',inj_fee::text,
    'memo','Reclassify capitalized storage injection fees to unbilled operator accrual'));
  ELSE
   IF booked_inj_fee>0 THEN
    j_lines=j_lines||jsonb_build_array(jsonb_build_object(
     'accountRole','inventory_clearing_payable','side','debit','amount',trim_scale(booked_inj_fee)::text,
     'memo','Reclassify booked storage injection fees to unbilled operator accrual'));
   END IF;
   unbooked_inj_fee=trim_scale(inj_fee-booked_inj_fee);
   IF unbooked_inj_fee>0 THEN
    j_lines=j_lines||jsonb_build_array(jsonb_build_object(
     'accountRole','storage_fee_expense','side','debit','amount',unbooked_inj_fee::text,
     'memo','Accrue unbilled monthly storage injection fees'));
   END IF;
  END IF;
 END IF;
 IF wd_fee>0 THEN
  IF pol.withdrawal_fee_policy='cogs_on_withdrawal_v1' THEN
   j_lines=j_lines||jsonb_build_array(jsonb_build_object(
    'accountRole','cogs_expense','side','debit','amount',wd_fee::text,
    'memo','Accrue monthly storage withdrawal fees to COGS'));
  ELSE
   j_lines=j_lines||jsonb_build_array(jsonb_build_object(
    'accountRole','storage_fee_expense','side','debit','amount',wd_fee::text,
    'memo','Accrue unbilled monthly storage withdrawal fees'));
  END IF;
 END IF;
 j_lines=j_lines||jsonb_build_array(jsonb_build_object(
  'accountRole','unbilled_accrual_liability','side','credit','amount',fee_amt::text,
  'memo','Unbilled storage service fee accrual liability'));

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing FROM accounting.gas_storage_accruals a
  WHERE(a.catalog_id,a.book_id,a.settlement_id)=(catalog,p_book_id,s.id);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash
   OR NOT security.ppa_visible_at(catalog,existing.publication_order,existing.effective_at,context,at_time)
  THEN RAISE EXCEPTION 'accounting_accrual_duplicate';END IF;
  acc_id=existing.id;changed=false;
  outcome=jsonb_build_object('accrualId',acc_id,'bookId',p_book_id,'settlementId',s.id,
   'accruedAmount',trim_scale(existing.accrued_amount)::text,'journalBatchId',existing.journal_batch_id,'changed',false);
 ELSE
  SELECT * INTO STRICT j_res FROM accounting.post_balanced_journal_batch(
   catalog,p_book_id,p_month,'gas','storage_fee_accrual','Accrue monthly commercial gas storage service fees',
   ev_text,j_lines,actor,pub,at_time,context);
  acc_id=gen_random_uuid();
  INSERT INTO accounting.gas_storage_accruals VALUES(
   catalog,acc_id,p_book_id,s.id,p_month,fee_amt,j_res.batch_id,ev_text,actor,pub,at_time,f_hash);
  changed=true;
  outcome=jsonb_build_object('accrualId',acc_id,'bookId',p_book_id,'settlementId',s.id,
   'accruedAmount',trim_scale(fee_amt)::text,'journalBatchId',j_res.batch_id,'changed',true);
 END IF;

 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'storage_fee_accrual',ARRAY['PostAccountingJournals','ReadGasOwnedHoldings','ReadSettlementStatements'],f_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
END$$;

-- Clear a month-end storage fee accrual to Accounts Payable upon an approved D607 operator invoice match.
CREATE FUNCTION security.clear_gas_storage_fee_accrual(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['accrualId','receivedMatchId','periodMonth','evidence'];
 p_accrual_id uuid;p_match_id uuid;p_month date;ev_text text;
 acc accounting.gas_storage_accruals;ledger accounting.book_ledgers;
 m settlement_data.received_document_gas_storage_matches;m_status text;m_head_status text;
 inv_payable numeric;var_amt numeric;existing accounting.gas_storage_accrual_clearings;
 canonical jsonb;f_hash bytea;prior accounting.journal_commands;
 pub integer;clr_id uuid;j_res record;j_lines jsonb;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'PostAccountingJournals');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(deadline,security.authority_until('ReadSettlementStatements'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'accrualId')<>'string' OR jsonb_typeof(body->'receivedMatchId')<>'string'
  OR jsonb_typeof(body->'periodMonth')<>'string' OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 p_accrual_id=settlement_data.parse_non_empty_uuid(body->>'accrualId','accounting_accrual_input');
 p_match_id=settlement_data.parse_non_empty_uuid(body->>'receivedMatchId','accounting_accrual_input');
 p_month=settlement_data.parse_iso_date(body->>'periodMonth','accounting_accrual_input');
 ev_text=btrim(body->>'evidence');
 IF extract(day FROM p_month)<>1 OR length(ev_text) NOT BETWEEN 1 AND 500 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 canonical=jsonb_build_object('op','storage_fee_clearing_v1','accrualId',p_accrual_id,'receivedMatchId',p_match_id,
  'periodMonth',p_month,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'storage_fee_clearing' OR prior.command_hash<>f_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT * INTO acc FROM accounting.gas_storage_accruals a
  WHERE(a.catalog_id,a.id)=(catalog,p_accrual_id)
   AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time);
 IF acc.id IS NULL THEN RAISE EXCEPTION 'accounting_source_unavailable';END IF;
 SELECT * INTO STRICT ledger FROM accounting.book_ledgers l WHERE(l.catalog_id,l.book_id)=(catalog,acc.book_id);

 SELECT * INTO m FROM settlement_data.received_document_gas_storage_matches rm
  WHERE(rm.catalog_id,rm.id,rm.settlement_id)=(catalog,p_match_id,acc.settlement_id)
   AND security.ppa_visible_at(catalog,rm.publication_order,rm.effective_at,context,at_time);
 IF m.id IS NULL THEN RAISE EXCEPTION 'accounting_source_unavailable';END IF;

 -- Require approved status at BOTH (context, at_time) AND current catalog head so a backdated
 -- at_time cannot clear AP against an operator invoice match subsequently disputed or rejected.
 m_status=settlement_data.received_match_current_status(catalog,m.received_document_id,'gas_storage',m.id,m.initial_status,context,at_time);
 m_head_status=settlement_data.received_match_current_status(catalog,m.received_document_id,'gas_storage',m.id,m.initial_status,NULL,NULL);
 IF m_status NOT IN('matched','variance_accepted') OR m_head_status NOT IN('matched','variance_accepted')
 THEN RAISE EXCEPTION 'accounting_match_not_approved';END IF;
 IF m.invoiced_amount>=0 THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;

 inv_payable=accounting.round_half_to_even(abs(m.invoiced_amount),ledger.minor_units);
 IF inv_payable<>abs(m.invoiced_amount) THEN RAISE EXCEPTION 'accounting_accrual_input';END IF;
 var_amt=trim_scale(inv_payable-acc.accrued_amount);

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing FROM accounting.gas_storage_accrual_clearings c WHERE(c.catalog_id,c.accrual_id)=(catalog,acc.id);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash
   OR NOT security.ppa_visible_at(catalog,existing.publication_order,existing.effective_at,context,at_time)
  THEN RAISE EXCEPTION 'accounting_accrual_already_cleared';END IF;
  clr_id=existing.id;changed=false;
  outcome=jsonb_build_object('clearingId',clr_id,'accrualId',acc.id,'receivedMatchId',m.id,
   'accruedAmount',trim_scale(existing.accrued_amount)::text,'invoicedPayable',trim_scale(existing.invoiced_payable)::text,
   'varianceAmount',trim_scale(existing.variance_amount)::text,'journalBatchId',existing.journal_batch_id,'changed',false);
 ELSE
  j_lines=jsonb_build_array(
   jsonb_build_object('accountRole','unbilled_accrual_liability','side','debit','amount',trim_scale(acc.accrued_amount)::text,'memo','Clear month-end unbilled storage fee accrual'));
  IF var_amt>0 THEN
   j_lines=j_lines||jsonb_build_array(
    jsonb_build_object('accountRole','storage_fee_variance','side','debit','amount',var_amt::text,'memo','Unfavorable accepted operator invoice fee variance'));
  ELSIF var_amt<0 THEN
   j_lines=j_lines||jsonb_build_array(
    jsonb_build_object('accountRole','storage_fee_variance','side','credit','amount',abs(var_amt)::text,'memo','Favorable accepted operator invoice fee variance'));
  END IF;
  j_lines=j_lines||jsonb_build_array(
   jsonb_build_object('accountRole','accounts_payable','side','credit','amount',inv_payable::text,'memo','Recognize matched operator storage invoice payable'));

  SELECT * INTO STRICT j_res FROM accounting.post_balanced_journal_batch(
   catalog,acc.book_id,p_month,'gas','storage_fee_ap_clearing','Clear unbilled storage fee accrual against matched operator invoice',
   ev_text,j_lines,actor,pub,at_time,context);
  clr_id=gen_random_uuid();
  INSERT INTO accounting.gas_storage_accrual_clearings VALUES(
   catalog,clr_id,acc.book_id,acc.id,m.id,p_month,acc.accrued_amount,inv_payable,var_amt,j_res.batch_id,ev_text,actor,pub,at_time,f_hash);
  changed=true;
  outcome=jsonb_build_object('clearingId',clr_id,'accrualId',acc.id,'receivedMatchId',m.id,
   'accruedAmount',trim_scale(acc.accrued_amount)::text,'invoicedPayable',inv_payable::text,
   'varianceAmount',var_amt::text,'journalBatchId',j_res.batch_id,'changed',true);
 END IF;

 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'storage_fee_clearing',ARRAY['PostAccountingJournals','ReadSettlementStatements'],f_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'PostAccountingJournals',deadline);
 IF security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
END$$;

-- D375-visible read of gas WACOG inventory cost pools, events, and storage fee accruals/clearings.
CREATE FUNCTION security.read_gas_wacog_accounting(
 catalog uuid,context uuid,as_of timestamptz,p_book_id uuid DEFAULT NULL,working_context boolean DEFAULT NULL) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;pools_json jsonb;accruals_json jsonb;in_pilot boolean;editable boolean;BEGIN
 deadline=accounting.require_ledger_reader(catalog);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(deadline,security.authority_until('ReadGasOwnedHoldings'),security.authority_until('ReadSettlementStatements'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 IF context IS NULL OR as_of IS NULL OR NOT isfinite(as_of) OR as_of<timestamptz '0001-01-01 00:00:00+00'
 THEN RAISE EXCEPTION 'accounting_input';END IF;
 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'poolId',p.id,'bookId',p.book_id,'bookCode',l.code,'ownedAccountId',p.owned_account_id,'ownedAccountCode',oa.code,
   'currency',l.currency_code,'quantityCode',oa.quantity_code,
   'currentQuantity',coalesce((SELECT trim_scale(e.quantity_after)::text FROM accounting.gas_wacog_events e
     WHERE(e.catalog_id,e.pool_id)=(p.catalog_id,p.id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of)
     ORDER BY e.ordinal DESC LIMIT 1),'0'),
   'currentCostPool',coalesce((SELECT trim_scale(e.cost_pool_after)::text FROM accounting.gas_wacog_events e
     WHERE(e.catalog_id,e.pool_id)=(p.catalog_id,p.id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of)
     ORDER BY e.ordinal DESC LIMIT 1),'0'),
   'currentUnitWacog',(SELECT CASE WHEN e.unit_wacog_after IS NOT NULL THEN trim_scale(e.unit_wacog_after)::text END FROM accounting.gas_wacog_events e
     WHERE(e.catalog_id,e.pool_id)=(p.catalog_id,p.id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of)
     ORDER BY e.ordinal DESC LIMIT 1),
   'events',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'eventId',e.id,'ordinal',e.ordinal,'eventKind',e.event_kind,'periodMonth',e.period_month,
     'transferId',e.transfer_id,'lotId',e.lot_id,'grossQuantity',trim_scale(e.gross_quantity)::text,
     'fuelQuantity',trim_scale(e.fuel_quantity)::text,'netQuantity',trim_scale(e.net_quantity)::text,
     'quantityAfter',trim_scale(e.quantity_after)::text,'capitalizedCost',trim_scale(e.capitalized_cost)::text,
     'expensedFuelCost',trim_scale(e.expensed_fuel_cost)::text,'expensedFeeCost',trim_scale(e.expensed_fee_cost)::text,
     'relievedCogsCost',trim_scale(e.relieved_cogs_cost)::text,'costPoolAfter',trim_scale(e.cost_pool_after)::text,
     'unitWacogAfter',CASE WHEN e.unit_wacog_after IS NOT NULL THEN trim_scale(e.unit_wacog_after)::text END,
     'journalBatchId',e.journal_batch_id,'evidence',e.evidence,'effectiveAt',settlement_data.instant_text(e.effective_at))
     ORDER BY e.ordinal),'[]') FROM accounting.gas_wacog_events e
     WHERE(e.catalog_id,e.pool_id)=(p.catalog_id,p.id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of)))
   ORDER BY l.code,oa.code),'[]') INTO pools_json
 FROM accounting.gas_wacog_pools p
 JOIN accounting.book_ledgers l ON(l.catalog_id,l.book_id)=(p.catalog_id,p.book_id)
 JOIN trading.gas_owned_accounts oa ON(oa.catalog_id,oa.id)=(p.catalog_id,p.owned_account_id)
 WHERE p.catalog_id=catalog AND (p_book_id IS NULL OR p.book_id=p_book_id)
  AND security.ppa_visible_at(catalog,p.publication_order,p.effective_at,context,as_of);

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'accrualId',a.id,'bookId',a.book_id,'bookCode',l.code,'settlementId',a.settlement_id,
   'periodMonth',a.period_month,'currency',l.currency_code,'accruedAmount',trim_scale(a.accrued_amount)::text,
   'journalBatchId',a.journal_batch_id,'evidence',a.evidence,'effectiveAt',settlement_data.instant_text(a.effective_at),
   'clearing',(SELECT jsonb_build_object(
     'clearingId',c.id,'receivedMatchId',c.received_match_id,'periodMonth',c.period_month,
     'invoicedPayable',trim_scale(c.invoiced_payable)::text,'varianceAmount',trim_scale(c.variance_amount)::text,
     'journalBatchId',c.journal_batch_id,'evidence',c.evidence,'effectiveAt',settlement_data.instant_text(c.effective_at))
     FROM accounting.gas_storage_accrual_clearings c
     WHERE(c.catalog_id,c.accrual_id)=(a.catalog_id,a.id)
      AND security.ppa_visible_at(catalog,c.publication_order,c.effective_at,context,as_of)))
   ORDER BY a.period_month DESC,a.effective_at DESC,a.id),'[]') INTO accruals_json
 FROM accounting.gas_storage_accruals a
 JOIN accounting.book_ledgers l ON(l.catalog_id,l.book_id)=(a.catalog_id,a.book_id)
 WHERE a.catalog_id=catalog AND (p_book_id IS NULL OR a.book_id=p_book_id)
  AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,as_of);

 in_pilot=EXISTS(SELECT 1 FROM security.request_contexts q JOIN automation.pilot_run_contexts b ON b.context_id=q.id
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp());
 editable=coalesce(working_context,security.current_write_context()) AND NOT in_pilot;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 PERFORM accounting.require_ledger_reader(catalog);
 IF security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN jsonb_build_object(
  'pools',pools_json,'accruals',accruals_json,
  'canPost',security.trading_access(catalog,'PostAccountingJournals') AND editable);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.register_gas_wacog_pool(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.record_gas_wacog_event(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.record_gas_storage_fee_accrual(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.clear_gas_storage_fee_accrual(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.read_gas_wacog_accounting(uuid,uuid,timestamptz,uuid,boolean)']::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION
 security.register_gas_wacog_pool(uuid,uuid,jsonb,timestamptz,uuid),
 security.record_gas_wacog_event(uuid,uuid,jsonb,timestamptz,uuid),
 security.record_gas_storage_fee_accrual(uuid,uuid,jsonb,timestamptz,uuid),
 security.clear_gas_storage_fee_accrual(uuid,uuid,jsonb,timestamptz,uuid),
 security.read_gas_wacog_accounting(uuid,uuid,timestamptz,uuid,boolean)
 TO openetrm_runtime;
COMMIT;
