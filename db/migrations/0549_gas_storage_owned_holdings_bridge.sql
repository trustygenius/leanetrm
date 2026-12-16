-- module: gas
-- D605: Commercial gas storage working-gas title bridge to Owned Gas Holdings.
-- Turns reconciled completed storage injections into explicit owned_stock lots
-- (origin_policy = 'gas_storage_injection_v1') that survive lease maturity, and
-- consumes selected working-gas lots on withdrawal with exact zero-division
-- fuel shrinkage (separate physical_loss evidence + consumption) and strict
-- non-negative stock conservation.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.gas_owned_positions
 DROP CONSTRAINT gas_owned_positions_origin_policy_check,
 ADD CONSTRAINT gas_owned_positions_origin_policy_v2_check
 CHECK(origin_policy IN(
  'opening_owned_stock_v1',
  'operator_balance_claim_v1',
  'operator_balance_transfer_v1',
  'title_transfer_loan_v1',
  'physical_futures_delivery_v1',
  'gas_storage_injection_v1'));

CREATE TABLE trading.gas_storage_owned_transfers(
 catalog_id uuid NOT NULL,id uuid NOT NULL,instrument_id uuid NOT NULL,
 actual_revision integer NOT NULL,ordinal integer NOT NULL,account_id uuid NOT NULL,
 direction text NOT NULL CHECK(direction IN('injection','withdrawal')),
 gross_quantity ref_data.exact_number NOT NULL CHECK(gross_quantity>0 AND scale(gross_quantity)<=18),
 net_quantity ref_data.exact_number NOT NULL CHECK(net_quantity>0 AND scale(net_quantity)<=18),
 fuel_quantity ref_data.exact_number NOT NULL CHECK(fuel_quantity>=0 AND scale(fuel_quantity)<=18),
 lot_id uuid NOT NULL,primary_evidence_id uuid NOT NULL,fuel_evidence_id uuid,
 delivery_consumption_id uuid,fuel_consumption_id uuid,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 1024),
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 primary_action text NOT NULL,primary_binding_revision integer NOT NULL,
 fuel_action text,fuel_binding_revision integer,
 CHECK(primary_action=CASE direction WHEN 'injection' THEN 'gas.owned.receive_title' ELSE 'gas.owned.dispatch' END),
 CHECK((fuel_quantity>0)=(fuel_action IS NOT NULL) AND (fuel_quantity>0)=(fuel_binding_revision IS NOT NULL)),
 CHECK(fuel_action='gas.owned.loss'),
 FOREIGN KEY(catalog_id,account_id,primary_action,primary_binding_revision)
  REFERENCES trading.gas_owned_action_bindings(catalog_id,account_id,action,revision),
 FOREIGN KEY(catalog_id,account_id,fuel_action,fuel_binding_revision)
  REFERENCES trading.gas_owned_action_bindings(catalog_id,account_id,action,revision),
 PRIMARY KEY(catalog_id,instrument_id,ordinal),UNIQUE(catalog_id,id),
 CHECK(net_quantity+fuel_quantity=gross_quantity),
 CHECK((fuel_quantity>0)=(fuel_evidence_id IS NOT NULL)),
 CHECK((direction='injection' AND delivery_consumption_id IS NULL AND fuel_consumption_id IS NULL)
  OR(direction='withdrawal' AND delivery_consumption_id IS NOT NULL AND (fuel_quantity>0)=(fuel_consumption_id IS NOT NULL))),
 FOREIGN KEY(catalog_id,instrument_id,actual_revision,ordinal)
  REFERENCES trading.gas_storage_actual_days(catalog_id,instrument_id,revision,ordinal),
 FOREIGN KEY(catalog_id,account_id) REFERENCES trading.gas_owned_accounts(catalog_id,id),
 FOREIGN KEY(catalog_id,lot_id) REFERENCES trading.gas_owned_lots(catalog_id,id),
 FOREIGN KEY(catalog_id,primary_evidence_id) REFERENCES trading.gas_owned_evidence(catalog_id,id),
 FOREIGN KEY(catalog_id,fuel_evidence_id) REFERENCES trading.gas_owned_evidence(catalog_id,id),
 FOREIGN KEY(catalog_id,delivery_consumption_id) REFERENCES trading.gas_owned_consumptions(catalog_id,id),
 FOREIGN KEY(catalog_id,fuel_consumption_id) REFERENCES trading.gas_owned_consumptions(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE trading.gas_storage_owned_transfer_requests(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,command jsonb NOT NULL,outcome jsonb NOT NULL,
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['gas_storage_owned_transfers','gas_storage_owned_transfer_requests'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- Storage-to-Owned-Gas-Holdings transfers require both gas operations read authority and Owned Gas Holdings authority.
-- The risk worker is explicitly excluded.
-- Native quantity rows are seeded before the transfer receipt. Once sealed,
-- neither a second use of its evidence nor an independent revision is valid.
CREATE INDEX storage_primary_evidence ON trading.gas_storage_owned_transfers(catalog_id,primary_evidence_id);
CREATE INDEX storage_fuel_evidence ON trading.gas_storage_owned_transfers(catalog_id,fuel_evidence_id) WHERE fuel_evidence_id IS NOT NULL;
CREATE INDEX storage_lot ON trading.gas_storage_owned_transfers(catalog_id,lot_id) WHERE direction='injection';
CREATE INDEX storage_delivery ON trading.gas_storage_owned_transfers(catalog_id,delivery_consumption_id) WHERE delivery_consumption_id IS NOT NULL;
CREATE INDEX storage_fuel ON trading.gas_storage_owned_transfers(catalog_id,fuel_consumption_id) WHERE fuel_consumption_id IS NOT NULL;

CREATE FUNCTION trading.guard_gas_storage_owned_evidence() RETURNS trigger
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE evidence_id uuid;position_id uuid;consumption_id uuid;BEGIN
 IF TG_TABLE_NAME='gas_owned_evidence' THEN
  evidence_id=NEW.previous_id;
  IF evidence_id IS NULL THEN RETURN NEW;END IF;
 ELSIF TG_TABLE_NAME='gas_owned_position_quantities' THEN
  evidence_id=NEW.evidence_id;position_id=NEW.position_id;
 ELSE
  evidence_id=NEW.evidence_id;consumption_id=NEW.consumption_id;
 END IF;
 IF EXISTS(SELECT 1 FROM trading.gas_storage_owned_transfers t WHERE t.catalog_id=NEW.catalog_id
  AND (evidence_id IN(t.primary_evidence_id,t.fuel_evidence_id)
   OR (t.direction='injection' AND t.lot_id=position_id)
   OR consumption_id IN(t.delivery_consumption_id,t.fuel_consumption_id)))
 THEN RAISE EXCEPTION 'gas_storage_owned_evidence';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER storage_evidence BEFORE INSERT ON trading.gas_owned_evidence
 FOR EACH ROW EXECUTE FUNCTION trading.guard_gas_storage_owned_evidence();
CREATE TRIGGER storage_position BEFORE INSERT ON trading.gas_owned_position_quantities
 FOR EACH ROW EXECUTE FUNCTION trading.guard_gas_storage_owned_evidence();
CREATE TRIGGER storage_consumption BEFORE INSERT ON trading.gas_owned_consumption_quantities
 FOR EACH ROW EXECUTE FUNCTION trading.guard_gas_storage_owned_evidence();

CREATE FUNCTION trading.gas_storage_binding_revision(catalog uuid,account uuid,kind text,context uuid,as_of timestamptz)
 RETURNS integer LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
BEGIN
 -- The native check requires the latest binding and a visible, current
 -- non-automatic policy whose action and execution window match.
 PERFORM trading.require_gas_park_custody_native_policy(catalog,account,kind,context,as_of);
 RETURN (SELECT max(b.revision) FROM trading.gas_owned_action_bindings b
  WHERE(b.catalog_id,b.account_id,b.action)=(catalog,account,kind));
EXCEPTION WHEN raise_exception THEN
 IF SQLERRM IN('gas_custody_policy_changed','lifecycle_action_policy','lifecycle_action_window','lifecycle_automation_policy')
 THEN RAISE EXCEPTION 'gas_storage_owned_policy';END IF;
 RAISE;
END$$;

CREATE FUNCTION security.gas_storage_owned_actor(catalog uuid,writing boolean) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;deadline timestamptz;BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.trading_access(catalog,'ReadGasOperations') IS NOT TRUE
  OR security.trading_access(catalog,'ReadGasOwnedHoldings') IS NOT TRUE
  OR (writing AND security.trading_access(catalog,'RecordGasOwnedHoldings') IS NOT TRUE)
 THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 deadline=least(security.authority_until('ReadMarketData'),security.authority_until('ReadTrades'),
  security.authority_until('ReadGasOperations'),security.authority_until('ReadGasOwnedHoldings'));
 IF writing THEN deadline=least(deadline,security.authority_until('RecordGasOwnedHoldings'));END IF;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 IF writing AND security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 SELECT q.actor_id INTO actor FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

CREATE FUNCTION security.gas_storage_owned_transfer_status(catalog uuid,operation uuid,command_body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior trading.gas_storage_owned_transfer_requests;BEGIN
 actor=security.gas_storage_owned_actor(catalog,false);
 SELECT * INTO prior FROM trading.gas_storage_owned_transfer_requests r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF security.trading_access(catalog,'RecordGasOwnedHoldings') IS NOT TRUE
  OR security.authority_until('RecordGasOwnedHoldings') IS NULL
  OR clock_timestamp()>=security.authority_until('RecordGasOwnedHoldings')
 THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 IF security.current_write_context() IS NOT TRUE
  AND NOT security.trading_visible(catalog,prior.publication_order,prior.effective_at)
 THEN RETURN NULL;END IF;
 IF command_body IS NOT NULL AND prior.command IS DISTINCT FROM command_body
 THEN RAISE EXCEPTION 'gas_storage_request_conflict';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION security.apply_gas_storage_owned_transfer(catalog uuid,body jsonb,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;deadline timestamptz;operation uuid;trade uuid;actuals_id uuid;day_val date;account_id uuid;lot_input uuid;
 effective timestamptz;evidence_text text;prior jsonb;
 fields text[]=ARRAY['operationId','tradeId','actualsId','gasDay','accountId','lotId','effectiveAt','evidence'];
 tr trading.gas_storage_trade_revisions;h trading.gas_storage_contracts;d trading.gas_storage_days;
 act trading.gas_storage_actuals;acc trading.gas_owned_accounts;
 existing trading.gas_storage_owned_transfers;accepted trading.gas_storage_owned_transfers;
 term record;balance numeric;day_opening numeric;day_closing numeric;day_inj numeric;day_wdr numeric;
 primary_kind text;primary_rev integer;fuel_kind text;fuel_rev integer;
 dir text;gross_qty numeric;net_qty numeric;fuel_qty numeric;
 lot_pos trading.gas_owned_positions;lot_row trading.gas_owned_lots;used_qty numeric;reserved_qty numeric;
 publication integer;transfer_id uuid;key_prefix text;primary_ev_id uuid;fuel_ev_id uuid;target_lot_id uuid;
 deliv_cons_id uuid;fuel_cons_id uuid;changed boolean=false;outcome jsonb;
BEGIN
 actor=security.gas_storage_owned_actor(catalog,true);
 deadline=least(security.authority_until('ReadMarketData'),security.authority_until('ReadTrades'),
  security.authority_until('ReadGasOperations'),security.authority_until('ReadGasOwnedHoldings'),
  security.authority_until('RecordGasOwnedHoldings'));
 IF jsonb_typeof(body) IS DISTINCT FROM 'object' OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'operationId')<>'string' OR jsonb_typeof(body->'tradeId')<>'string'
  OR jsonb_typeof(body->'actualsId')<>'string' OR jsonb_typeof(body->'gasDay')<>'string'
  OR jsonb_typeof(body->'accountId')<>'string'
  OR jsonb_typeof(body->'lotId') NOT IN('string','null')
  OR body->>'gasDay' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
  OR jsonb_typeof(body->'evidence')<>'string' OR length(body->>'evidence')>1024 OR body->>'evidence' !~ '[^[:space:]]'
  OR jsonb_typeof(body->'effectiveAt')<>'string'
  OR body->>'effectiveAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?Z$'
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;

 operation=(body->>'operationId')::uuid;trade=(body->>'tradeId')::uuid;actuals_id=(body->>'actualsId')::uuid;
 day_val=(body->>'gasDay')::date;account_id=(body->>'accountId')::uuid;
 lot_input=CASE WHEN body->>'lotId' IS NOT NULL THEN (body->>'lotId')::uuid END;
 effective=(body->>'effectiveAt')::timestamptz;evidence_text=btrim(body->>'evidence');
 IF '00000000-0000-0000-0000-000000000000'::uuid IN(operation,trade,actuals_id,account_id)
  OR (lot_input IS NOT NULL AND lot_input='00000000-0000-0000-0000-000000000000'::uuid)
  OR NOT isfinite(effective) OR effective>clock_timestamp()
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;

 PERFORM pg_advisory_xact_lock(730849102);
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_owned_actor(catalog,true);
 prior=security.gas_storage_owned_transfer_status(catalog,operation,body);
 IF prior IS NOT NULL THEN RETURN prior;END IF;

 SELECT r.* INTO tr FROM trading.gas_storage_trade_revisions r
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade) AND r.effective_at<=effective
  ORDER BY r.revision DESC LIMIT 1;
 IF tr.trade_id IS NULL THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 SELECT s.* INTO STRICT h FROM trading.gas_storage_contracts s WHERE(s.catalog_id,s.instrument_id)=(catalog,tr.instrument_id);
 IF trading.gas_storage_readable(h) IS NOT TRUE THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;

 -- Fold account visibility into selection to avoid missing-vs-unauthorized existence oracles.
 SELECT * INTO acc FROM trading.gas_owned_accounts a
  WHERE(a.catalog_id,a.id)=(catalog,account_id) AND a.effective_at<=effective
   AND a.kind='owned_inventory'
   AND (a.book_id,a.legal_entity_id,a.legal_entity_revision,a.reference_catalog_id,a.reference_revision_id,a.quantity_code,a.currency_code)
    IS NOT DISTINCT FROM(tr.book_id,tr.legal_entity_id,tr.legal_entity_revision,h.reference_catalog_id,h.reference_revision_id,h.quantity_code,h.currency_code)
   AND security.reference_version_visible(a.reference_catalog_id,a.reference_revision_id) IS TRUE
   AND security.market_fact_visible(catalog,a.definition_revision_id,NULL) IS TRUE;
 IF acc.id IS NULL THEN RAISE EXCEPTION 'gas_storage_owned_account';END IF;

 SELECT * INTO d FROM trading.gas_storage_days gd WHERE(gd.catalog_id,gd.instrument_id,gd.gas_day)=(catalog,h.instrument_id,day_val);
 IF d.ordinal IS NULL OR d.ends_at>effective THEN RAISE EXCEPTION 'gas_storage_statement';END IF;

 SELECT * INTO act FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id,a.id)=(catalog,h.instrument_id,actuals_id) AND a.effective_at<=effective;
 IF act.id IS NULL THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());

 SELECT * INTO existing FROM trading.gas_storage_owned_transfers t
  WHERE(t.catalog_id,t.instrument_id,t.ordinal)=(catalog,h.instrument_id,d.ordinal);
 IF FOUND THEN
  IF (existing.actual_revision,existing.account_id,existing.effective_at)=(act.revision,acc.id,effective)
   AND ((existing.direction='injection' AND lot_input IS NULL) OR (existing.direction='withdrawal' AND existing.lot_id=lot_input))
  THEN
   accepted=existing;
   changed=false;
  ELSE
   RAISE EXCEPTION 'gas_storage_owned_already_transferred';
  END IF;
 ELSE
  IF EXISTS(SELECT 1 FROM trading.gas_storage_actuals newer
    WHERE(newer.catalog_id,newer.instrument_id)=(catalog,h.instrument_id) AND newer.revision>act.revision)
    OR trading.gas_storage_first_stale_source(catalog,h.instrument_id,act.revision,false)<=d.ordinal
  THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;

  -- Require breach-free reconciled actuals prefix 0 .. d.ordinal.
  balance=act.opening;
  IF balance<>h.opening_inventory THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;
  FOR term IN SELECT gd.ordinal AS day_ordinal,gd.gas_day,gd.ends_at,x.ordinal AS act_ordinal,
    x.injection,x.withdrawal,x.closing
   FROM trading.gas_storage_days gd
   LEFT JOIN trading.gas_storage_actual_days x
    ON(x.catalog_id,x.instrument_id,x.ordinal,x.revision)=(gd.catalog_id,gd.instrument_id,gd.ordinal,act.revision)
   WHERE(gd.catalog_id,gd.instrument_id)=(catalog,h.instrument_id) AND gd.ordinal<=d.ordinal
   ORDER BY gd.ordinal LOOP
   IF term.act_ordinal IS NULL OR term.ends_at>effective THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;
   IF (term.injection>0 AND term.withdrawal>0)
    OR (balance+term.injection*(1-h.injection_fuel)-term.closing)*(1-h.withdrawal_fuel)<>term.withdrawal
    OR term.closing NOT BETWEEN h.minimum_inventory AND h.maximum_inventory
    OR (term.gas_day=h.term_to-1 AND term.closing NOT BETWEEN h.terminal_minimum AND h.terminal_maximum)
    OR NOT EXISTS(SELECT 1 FROM trading.gas_storage_ratchets b WHERE(b.catalog_id,b.instrument_id)=(catalog,h.instrument_id)
      AND balance>=b.lower_inventory AND (balance<b.upper_inventory OR balance=b.upper_inventory AND balance=h.maximum_inventory)
      AND term.injection<=b.maximum_daily_injection AND term.withdrawal<=b.maximum_daily_withdrawal)
   THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;
   IF term.day_ordinal=d.ordinal THEN
    day_opening=balance;day_closing=term.closing;day_inj=term.injection;day_wdr=term.withdrawal;
   END IF;
   balance=term.closing;
  END LOOP;

  IF day_inj=0 AND day_wdr=0 THEN RAISE EXCEPTION 'gas_storage_owned_idle_day';END IF;

  IF day_inj>0 AND lot_input IS NOT NULL THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  PERFORM trading.require_gas_owned_head(catalog,acc.id,context,effective);
  PERFORM settlement_data.require_futures_margin_source(catalog,context,effective,acc.definition_revision_id);
  primary_kind=CASE WHEN day_inj>0 THEN 'gas.owned.receive_title' ELSE 'gas.owned.dispatch' END;
  primary_rev=trading.gas_storage_binding_revision(catalog,acc.id,primary_kind,context,effective);
  transfer_id=gen_random_uuid();
  -- Include transfer_id fragment so pre-existing manual evidence source_keys cannot collide or DoS transfers.
  key_prefix='gas_storage:'||h.instrument_id::text||':d'||d.ordinal::text||':'||left(transfer_id::text,8);
  primary_ev_id=gen_random_uuid();
  fuel_ev_id=NULL;
  deliv_cons_id=NULL;
  fuel_cons_id=NULL;

  IF day_inj>0 THEN
   dir='injection';
   gross_qty=trim_scale(day_inj);
   net_qty=trim_scale(day_closing-day_opening);
   fuel_qty=trim_scale(gross_qty-net_qty);
   IF net_qty<=0 OR fuel_qty<0 OR net_qty+fuel_qty<>gross_qty THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;

   target_lot_id=gen_random_uuid();
   INSERT INTO trading.gas_owned_evidence VALUES(
    catalog,primary_ev_id,acc.id,key_prefix||':inj',1,NULL,
    'title_receipt',net_qty,effective,evidence_text,actor,publication);
   INSERT INTO trading.gas_owned_positions VALUES(
    catalog,target_lot_id,acc.id,'owned_stock',net_qty,primary_ev_id,'gas_storage_injection_v1',
    acc.definition_revision_id,acc.mark_curve_code,acc.mark_contract_id,NULL,'nominal_mark_v1','owned_stock_v1',
    actor,publication,effective);
   INSERT INTO trading.gas_owned_lots VALUES(catalog,target_lot_id,acc.id,effective,effective);
   IF fuel_qty>0 THEN
    fuel_ev_id=gen_random_uuid();
    INSERT INTO trading.gas_owned_evidence VALUES(
     catalog,fuel_ev_id,acc.id,key_prefix||':inj_fuel',1,NULL,
     'physical_loss',fuel_qty,effective,evidence_text,actor,publication);
   END IF;
  ELSE
   IF lot_input IS NULL THEN RAISE EXCEPTION 'gas_storage_owned_lot';END IF;
   dir='withdrawal';
   gross_qty=trim_scale(day_opening-day_closing);
   net_qty=trim_scale(day_wdr);
   fuel_qty=trim_scale(gross_qty-net_qty);
   IF gross_qty<=0 OR net_qty<=0 OR fuel_qty<0 OR net_qty+fuel_qty<>gross_qty THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;

   -- Query current reconciled quantity views so amended, retracted, or reallocated lots/consumptions are respected.
   SELECT * INTO lot_row FROM trading.gas_owned_lots l WHERE(l.catalog_id,l.id,l.account_id)=(catalog,lot_input,acc.id);
   SELECT * INTO lot_pos FROM trading.gas_owned_positions_current p
    WHERE(p.catalog_id,p.id,p.account_id,p.kind)=(catalog,lot_input,acc.id,'owned_stock');
   IF lot_row.id IS NULL OR lot_pos.id IS NULL OR lot_pos.quantity<=0 OR lot_row.available_at>effective
   THEN RAISE EXCEPTION 'gas_storage_owned_lot';END IF;

   SELECT coalesce(sum(c.quantity),0) INTO used_qty FROM trading.gas_owned_consumptions_current c
    WHERE(c.catalog_id,c.lot_id)=(catalog,lot_input) AND c.quantity>0;
   SELECT coalesce(sum(r.quantity-coalesce((SELECT sum(c.quantity) FROM trading.gas_owned_consumptions_current c
    WHERE(c.catalog_id,c.reservation_id)=(r.catalog_id,r.id) AND c.quantity>0),0)),0) INTO reserved_qty
    FROM trading.gas_owned_reservations r
    WHERE(r.catalog_id,r.lot_id)=(catalog,lot_input)
     AND NOT EXISTS(SELECT 1 FROM trading.gas_owned_releases x WHERE(x.catalog_id,x.reservation_id)=(r.catalog_id,r.id) AND x.effective_at<=effective);
   IF lot_pos.quantity-used_qty-reserved_qty<gross_qty THEN RAISE EXCEPTION 'gas_storage_owned_stock_capacity';END IF;

   PERFORM trading.require_gas_owned_financial_sources(catalog,acc.id,'dispatch',body,context,effective,NULL);
   target_lot_id=lot_input;
   deliv_cons_id=gen_random_uuid();
   INSERT INTO trading.gas_owned_evidence VALUES(
    catalog,primary_ev_id,acc.id,key_prefix||':wdr',1,NULL,
    'physical_delivery',net_qty,effective,evidence_text,actor,publication);
   INSERT INTO trading.gas_owned_consumptions VALUES(
    catalog,deliv_cons_id,target_lot_id,'delivery',net_qty,primary_ev_id,NULL,actor,publication,effective);
   IF fuel_qty>0 THEN
    fuel_ev_id=gen_random_uuid();
    fuel_cons_id=gen_random_uuid();
    INSERT INTO trading.gas_owned_evidence VALUES(
     catalog,fuel_ev_id,acc.id,key_prefix||':wdr_fuel',1,NULL,
     'physical_loss',fuel_qty,effective,evidence_text,actor,publication);
    INSERT INTO trading.gas_owned_consumptions VALUES(
     catalog,fuel_cons_id,target_lot_id,'loss',fuel_qty,fuel_ev_id,NULL,actor,publication,effective);
   END IF;
  END IF;

  IF fuel_qty>0 THEN
   fuel_kind='gas.owned.loss';
   fuel_rev=trading.gas_storage_binding_revision(catalog,acc.id,fuel_kind,context,effective);
  END IF;
  INSERT INTO trading.gas_storage_owned_transfers VALUES(
   catalog,transfer_id,h.instrument_id,act.revision,d.ordinal,acc.id,dir,
   gross_qty,net_qty,fuel_qty,target_lot_id,primary_ev_id,fuel_ev_id,deliv_cons_id,fuel_cons_id,
   actor,evidence_text,publication,effective,primary_kind,primary_rev,fuel_kind,fuel_rev) RETURNING * INTO accepted;

  -- Enforce Owned Gas Holdings conservation/availability triggers immediately before writing request receipt.
  SET CONSTRAINTS trading.owned_integrity IMMEDIATE;
  SET CONSTRAINTS trading.owned_integrity DEFERRED;
  changed=true;
 END IF;

 outcome=jsonb_build_object(
  'operationId',operation,'transferId',accepted.id,'changed',changed,'tradeId',trade,'instrumentId',h.instrument_id,
  'actualsId',act.id,'actualRevision',accepted.actual_revision,'ordinal',accepted.ordinal,'gasDay',d.gas_day,
  'accountId',accepted.account_id,'accountCode',acc.code,'direction',accepted.direction,
  'quantityCode',h.quantity_code,'grossQuantity',trim_scale(accepted.gross_quantity)::text,
  'netQuantity',trim_scale(accepted.net_quantity)::text,'fuelQuantity',trim_scale(accepted.fuel_quantity)::text,
  'lotId',accepted.lot_id,'primaryEvidenceId',accepted.primary_evidence_id,'fuelEvidenceId',accepted.fuel_evidence_id,
  'deliveryConsumptionId',accepted.delivery_consumption_id,'fuelConsumptionId',accepted.fuel_consumption_id,
  'effectiveAt',accepted.effective_at);

 INSERT INTO trading.gas_storage_owned_transfer_requests VALUES(
  catalog,actor,operation,body,outcome,publication,effective);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_owned_actor(catalog,true);
 RETURN outcome;
EXCEPTION
 WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow
  OR numeric_value_out_of_range OR null_value_not_allowed OR check_violation OR foreign_key_violation
  OR invalid_parameter_value
  THEN RAISE EXCEPTION 'gas_storage_input';
END$$;

-- D375-visible read of working-gas title transfers and compatible Owned Gas Holdings inventory accounts/lots.
CREATE FUNCTION security.read_gas_storage_owned_transfers(catalog uuid,trade uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE held jsonb;instrument uuid;tr trading.gas_storage_trade_revisions;h trading.gas_storage_contracts;
 first_stale integer;latest_act trading.gas_storage_actuals;accounts_json jsonb;transfers_json jsonb;unreadable_transfer boolean;BEGIN
 PERFORM security.gas_storage_owned_actor(catalog,false);
 held=security.gas_storage_position_scope(catalog,ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY[trade]);
 IF jsonb_array_length(held)<>1 THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 instrument=(held->0->>'instrument_id')::uuid;
 SELECT * INTO STRICT tr FROM trading.gas_storage_trade_revisions r
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade) ORDER BY r.revision DESC LIMIT 1;
 SELECT * INTO STRICT h FROM trading.gas_storage_contracts s WHERE(s.catalog_id,s.instrument_id)=(catalog,instrument);

 SELECT * INTO latest_act FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument)
   AND security.trading_visible(catalog,a.publication_order,a.effective_at)
  ORDER BY a.revision DESC LIMIT 1;
 first_stale=trading.gas_storage_first_stale_source(catalog,instrument,latest_act.revision,true);

 WITH compat AS MATERIALIZED(
  SELECT a.* FROM trading.gas_owned_accounts a
  WHERE(a.catalog_id,a.kind,a.book_id,a.legal_entity_id,a.legal_entity_revision,
        a.reference_catalog_id,a.reference_revision_id,a.quantity_code,a.currency_code)
      =(catalog,'owned_inventory',tr.book_id,tr.legal_entity_id,tr.legal_entity_revision,
        h.reference_catalog_id,h.reference_revision_id,h.quantity_code,h.currency_code)
   AND security.trading_visible(catalog,a.publication_order,a.effective_at)
   AND security.market_fact_visible(catalog,a.definition_revision_id,NULL) IS TRUE
   AND security.reference_version_visible(a.reference_catalog_id,a.reference_revision_id) IS TRUE
 ), visible_cons AS MATERIALIZED(
  SELECT cq.lot_id,cq.reservation_id,cq.quantity
  FROM trading.gas_owned_consumptions c
  CROSS JOIN LATERAL(
   SELECT x.lot_id,x.reservation_id,x.quantity
   FROM trading.gas_owned_consumption_quantities x
   WHERE(x.catalog_id,x.consumption_id)=(c.catalog_id,c.id)
    AND security.trading_visible(catalog,x.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   ORDER BY x.revision DESC LIMIT 1
  ) cq
  WHERE c.catalog_id=catalog
   AND security.trading_visible(catalog,c.publication_order,c.effective_at)
   AND cq.quantity>0
 ), visible_lots AS MATERIALIZED(
  SELECT p.account_id,p.id AS lot_id,p.origin_policy,pq.quantity,p.effective_at,l.available_at,p.publication_order,
   pq.quantity-coalesce((SELECT sum(vc.quantity) FROM visible_cons vc WHERE vc.lot_id=p.id),0) AS remaining_qty,
   coalesce((SELECT sum(r.quantity-coalesce((SELECT sum(vc.quantity) FROM visible_cons vc WHERE vc.reservation_id=r.id),0))
    FROM trading.gas_owned_reservations r
    WHERE(r.catalog_id,r.lot_id)=(catalog,p.id)
     AND security.trading_visible(catalog,r.publication_order,r.effective_at)
     AND NOT EXISTS(SELECT 1 FROM trading.gas_owned_releases rel
      WHERE(rel.catalog_id,rel.reservation_id)=(r.catalog_id,r.id)
       AND security.trading_visible(catalog,rel.publication_order,rel.effective_at))),0) AS reserved_qty
  FROM trading.gas_owned_positions p
  CROSS JOIN LATERAL(
   SELECT x.quantity FROM trading.gas_owned_position_quantities x
   WHERE(x.catalog_id,x.position_id)=(p.catalog_id,p.id)
    AND security.trading_visible(catalog,x.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   ORDER BY x.revision DESC LIMIT 1
  ) pq
  JOIN trading.gas_owned_lots l ON(l.catalog_id,l.id,l.account_id)=(p.catalog_id,p.id,p.account_id)
  JOIN compat a ON a.id=p.account_id
  WHERE(p.catalog_id,p.kind)=(catalog,'owned_stock')
   AND security.trading_visible(catalog,p.publication_order,p.effective_at)
   AND pq.quantity>0
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'accountId',a.id,'code',a.code,'locationCode',a.location_code,'quantityCode',a.quantity_code,
  'currencyCode',a.currency_code,'markCurveCode',a.mark_curve_code,'effectiveAt',a.effective_at,
  'lots',coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'lotId',vl.lot_id,'originPolicy',vl.origin_policy,
    'quantity',trim_scale(vl.quantity)::text,
    'remainingQuantity',trim_scale(vl.remaining_qty)::text,
    'availableQuantity',CASE WHEN security.trading_visible(catalog,vl.publication_order,vl.available_at)
      THEN trim_scale(greatest(vl.remaining_qty-vl.reserved_qty,0))::text ELSE '0' END,
    'effectiveAt',vl.effective_at,'availableAt',vl.available_at
   ) ORDER BY vl.effective_at,vl.lot_id)
   FROM visible_lots vl WHERE vl.account_id=a.id AND vl.remaining_qty>0
  ),'[]'::jsonb)
 ) ORDER BY a.code),'[]'::jsonb)
 INTO accounts_json FROM compat a;

 -- Per-day delta reconciliation check: normal cumulative daily progression adding later days
 -- does not flag unchanged earlier transferred days; only an actual flow or opening/closing
 -- change on that day (or missing day) flags reconciliationRequired = true.
 WITH vis_transfers AS MATERIALIZED(
  SELECT t.*,gd.gas_day,a.code AS account_code,
   (security.market_fact_visible(catalog,a.definition_revision_id,NULL) IS TRUE
    AND security.reference_version_visible(a.reference_catalog_id,a.reference_revision_id) IS TRUE) AS acct_readable,
   CASE
    WHEN latest_act.id IS NULL THEN true
    WHEN first_stale<=t.ordinal THEN true
    WHEN latest_act.revision=t.actual_revision THEN false
    ELSE (
     curr_d.ordinal IS NULL
     OR curr_d.injection IS DISTINCT FROM orig_d.injection
     OR curr_d.withdrawal IS DISTINCT FROM orig_d.withdrawal
     OR curr_d.closing IS DISTINCT FROM orig_d.closing
     OR coalesce(curr_prev.closing,latest_act.opening) IS DISTINCT FROM coalesce(orig_prev.closing,orig_act.opening)
    )
   END AS day_reconciliation_required
  FROM trading.gas_storage_owned_transfers t
  JOIN trading.gas_storage_days gd ON(gd.catalog_id,gd.instrument_id,gd.ordinal)=(t.catalog_id,t.instrument_id,t.ordinal)
  JOIN trading.gas_owned_accounts a ON(a.catalog_id,a.id)=(t.catalog_id,t.account_id)
  JOIN trading.gas_storage_actuals orig_act ON(orig_act.catalog_id,orig_act.instrument_id,orig_act.revision)=(t.catalog_id,t.instrument_id,t.actual_revision)
  JOIN trading.gas_storage_actual_days orig_d ON(orig_d.catalog_id,orig_d.instrument_id,orig_d.revision,orig_d.ordinal)=(t.catalog_id,t.instrument_id,t.actual_revision,t.ordinal)
  LEFT JOIN trading.gas_storage_actual_days orig_prev ON t.ordinal>0 AND (orig_prev.catalog_id,orig_prev.instrument_id,orig_prev.revision,orig_prev.ordinal)=(t.catalog_id,t.instrument_id,t.actual_revision,t.ordinal-1)
  LEFT JOIN trading.gas_storage_actual_days curr_d ON latest_act.id IS NOT NULL AND (curr_d.catalog_id,curr_d.instrument_id,curr_d.revision,curr_d.ordinal)=(t.catalog_id,t.instrument_id,latest_act.revision,t.ordinal)
  LEFT JOIN trading.gas_storage_actual_days curr_prev ON latest_act.id IS NOT NULL AND t.ordinal>0 AND (curr_prev.catalog_id,curr_prev.instrument_id,curr_prev.revision,curr_prev.ordinal)=(t.catalog_id,t.instrument_id,latest_act.revision,t.ordinal-1)
  WHERE(t.catalog_id,t.instrument_id)=(catalog,instrument)
   AND security.trading_visible(catalog,t.publication_order,t.effective_at)
 )
 SELECT EXISTS(SELECT 1 FROM vis_transfers WHERE acct_readable IS NOT TRUE),
  coalesce(jsonb_agg(jsonb_build_object(
   'transferId',vt.id,'ordinal',vt.ordinal,'gasDay',vt.gas_day,'actualRevision',vt.actual_revision,
   'reconciliationRequired',vt.day_reconciliation_required,
   'accountId',vt.account_id,'accountCode',vt.account_code,'direction',vt.direction,
   'grossQuantity',trim_scale(vt.gross_quantity)::text,'netQuantity',trim_scale(vt.net_quantity)::text,
   'fuelQuantity',trim_scale(vt.fuel_quantity)::text,'lotId',vt.lot_id,
   'primaryEvidenceId',vt.primary_evidence_id,'fuelEvidenceId',vt.fuel_evidence_id,
   'deliveryConsumptionId',vt.delivery_consumption_id,'fuelConsumptionId',vt.fuel_consumption_id,
   'effectiveAt',vt.effective_at,'evidence',vt.evidence,'publicationOrder',vt.publication_order
  ) ORDER BY vt.ordinal),'[]'::jsonb)
 INTO unreadable_transfer,transfers_json FROM vis_transfers vt;

 IF unreadable_transfer THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_owned_actor(catalog,false);
 RETURN jsonb_build_object(
  'tradeId',trade,'instrumentId',instrument,'quantityCode',h.quantity_code,'currencyCode',h.currency_code,
  'firstStaleOrdinal',first_stale,'latestActualsId',latest_act.id,'latestActualsRevision',coalesce(latest_act.revision,0),
  'compatibleAccounts',accounts_json,'transfers',transfers_json);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'trading.guard_gas_storage_owned_evidence()'::regprocedure,
  'trading.gas_storage_binding_revision(uuid,uuid,text,uuid,timestamptz)'::regprocedure,
  'security.gas_storage_owned_actor(uuid,boolean)'::regprocedure,
  'security.gas_storage_owned_transfer_status(uuid,uuid,jsonb)'::regprocedure,
  'security.apply_gas_storage_owned_transfer(uuid,jsonb,uuid)'::regprocedure,
  'security.read_gas_storage_owned_transfers(uuid,uuid)'::regprocedure] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;

GRANT EXECUTE ON FUNCTION
 security.gas_storage_owned_transfer_status(uuid,uuid,jsonb),
 security.apply_gas_storage_owned_transfer(uuid,jsonb,uuid),
 security.read_gas_storage_owned_transfers(uuid,uuid)
 TO openetrm_runtime;
COMMIT;
