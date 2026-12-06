-- D543: a later exchange revision of an already-booked execution stream is reported for review, and an amended revision
-- is applied to the booked futures trade through the native amendment in one transaction. A revision that changes no
-- booked term is acknowledged without a new trade revision. Cancellations and busts stay reported until a booked trade can
-- be cancelled (trade statuses step 2).
-- Current consumers: ExchangeIntakeStore.AmendExecution, the Executions tab of Exchange intake and
-- tools/check_exchange_amendments.py.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE market_data.exchange_intake_requests DROP CONSTRAINT exchange_intake_requests_kind_check,
 ADD CONSTRAINT exchange_intake_requests_kind_check
 CHECK(kind IN('mapping','settlements','promote','clearing_statements','executions','account_mapping','execution_book','execution_amend'));

CREATE TABLE market_data.exchange_execution_amendments(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 staged_execution_id uuid NOT NULL,
 provider_code text NOT NULL,
 exchange_code text NOT NULL,
 execution_id text NOT NULL,
 revision_number integer NOT NULL CHECK(revision_number>1),
 booking_id uuid NOT NULL,
 account_mapping_id uuid NOT NULL,
 definition_revision_id uuid NOT NULL,
 curve_code ref_data.code NOT NULL,
 contract_id uuid NOT NULL,
 book_id uuid NOT NULL,
 trade_id uuid NOT NULL,
 trade_revision integer NOT NULL CHECK(trade_revision>=1),
 -- An official trade only: the record class of trades (D542) is part of the reference.
 official boolean NOT NULL DEFAULT true CHECK(official),
 outcome text NOT NULL CHECK(outcome IN('amended','unchanged')),
 signed_lots ref_data.exact_number NOT NULL CHECK(signed_lots<>0 AND signed_lots=trunc(signed_lots)),
 execution_price ref_data.exact_number NOT NULL,
 reason text NOT NULL CHECK(reason=btrim(reason) AND length(reason) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,staged_execution_id),
 UNIQUE(catalog_id,provider_code,exchange_code,execution_id,revision_number),
 FOREIGN KEY(catalog_id,staged_execution_id) REFERENCES market_data.exchange_execution_revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,provider_code,exchange_code,execution_id,revision_number)
  REFERENCES market_data.exchange_execution_revisions(catalog_id,provider_code,exchange_code,execution_id,revision_number),
 FOREIGN KEY(catalog_id,booking_id) REFERENCES market_data.exchange_execution_bookings(catalog_id,id),
 FOREIGN KEY(catalog_id,account_mapping_id) REFERENCES market_data.exchange_account_mappings(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id,curve_code,contract_id) REFERENCES market_data.curve_members(catalog_id,revision_id,curve_code,contract_id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,trade_id,trade_revision) REFERENCES trading_ledger.trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading_ledger.trades(catalog_id,id,official),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
ALTER TABLE market_data.exchange_execution_amendments OWNER TO openetrm_security_owner;
ALTER TABLE market_data.exchange_execution_amendments ENABLE ROW LEVEL SECURITY;
ALTER TABLE market_data.exchange_execution_amendments FORCE ROW LEVEL SECURITY;
CREATE POLICY private_storage ON market_data.exchange_execution_amendments FOR SELECT TO openetrm_runtime USING(false);
REVOKE ALL ON market_data.exchange_execution_amendments FROM PUBLIC;
GRANT SELECT ON market_data.exchange_execution_amendments TO openetrm_runtime;
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.exchange_execution_amendments
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

-- Whether a record published at `ordinal` is visible to a read bounded by `ceiling` and, when pinned, by `known_at`.
CREATE FUNCTION market_data.exchange_stp_known(catalog uuid,ordinal integer,ceiling integer,pinned boolean,known_at timestamptz)
RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT ordinal<=ceiling AND(NOT pinned OR EXISTS(SELECT 1 FROM trading.knowledge_receipts k
  WHERE(k.catalog_id,k.publication_order)=(catalog,ordinal) AND k.known_from<=known_at));
$$;

-- The attention a visible execution revision needs: the latest visible revision of a booked stream that is newer than
-- the latest revision booked or applied needs an amendment or, when it cancels or busts the execution, a cancellation.
CREATE FUNCTION market_data.exchange_execution_follow_up(catalog uuid,e market_data.exchange_execution_revisions,
 ceiling integer,pinned boolean,known_at timestamptz) RETURNS text
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN e.status IN('Cancelled','Bust') THEN 'Cancellation' ELSE 'Amendment' END
 WHERE NOT EXISTS(SELECT 1 FROM market_data.exchange_execution_revisions n
   WHERE(n.catalog_id,n.provider_code,n.exchange_code,n.execution_id)=(catalog,e.provider_code,e.exchange_code,e.execution_id)
    AND n.revision_number>e.revision_number AND market_data.exchange_stp_known(catalog,n.publication_order,ceiling,pinned,known_at))
  AND e.revision_number>(SELECT max(handled.revision_number) FROM(
   SELECT s.revision_number FROM market_data.exchange_execution_bookings b
   JOIN market_data.exchange_execution_revisions s ON(s.catalog_id,s.id)=(b.catalog_id,b.staged_execution_id)
   WHERE(b.catalog_id,b.provider_code,b.exchange_code,b.execution_id)=(catalog,e.provider_code,e.exchange_code,e.execution_id)
    AND market_data.exchange_stp_known(catalog,b.publication_order,ceiling,pinned,known_at)
   UNION ALL
   SELECT a.revision_number FROM market_data.exchange_execution_amendments a
   WHERE(a.catalog_id,a.provider_code,a.exchange_code,a.execution_id)=(catalog,e.provider_code,e.exchange_code,e.execution_id)
    AND market_data.exchange_stp_known(catalog,a.publication_order,ceiling,pinned,known_at))handled);
$$;

CREATE FUNCTION market_data.exchange_execution_follow_up_count(catalog uuid,ceiling integer,pinned boolean,known_at timestamptz)
RETURNS integer LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT count(*)::integer FROM market_data.exchange_execution_revisions e
 WHERE e.catalog_id=catalog AND market_data.exchange_stp_known(catalog,e.publication_order,ceiling,pinned,known_at)
  AND market_data.exchange_execution_follow_up(catalog,e,ceiling,pinned,known_at) IS NOT NULL;
$$;

CREATE FUNCTION market_data.exchange_execution_amendment(catalog uuid,staged uuid,ceiling integer,pinned boolean,known_at timestamptz)
RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('id',a.id,'outcome',a.outcome,'tradeId',a.trade_id,'tradeRevision',a.trade_revision,
  'bookId',a.book_id,'bookName',b.name,'signedLots',trim_scale(a.signed_lots)::text,
  'executionPrice',trim_scale(a.execution_price)::text,'reason',a.reason,'publicationOrder',a.publication_order)
 FROM market_data.exchange_execution_amendments a JOIN trading.books b ON(b.catalog_id,b.id)=(a.catalog_id,a.book_id)
 WHERE(a.catalog_id,a.staged_execution_id)=(catalog,staged)
  AND market_data.exchange_stp_known(catalog,a.publication_order,ceiling,pinned,known_at);
$$;

-- The checks every amendment command repeats, and the booked trade's terms as of `base` (its latest revision when NULL).
-- `unchanged` is true when the revision's terms, and any memo the person gave, equal those of that trade revision.
-- `recordedRevision` is the trade revision the booking or the latest receipt of the stream recorded: a prepared
-- amendment requires the trade to be unchanged since then, so a manual amendment is never silently reverted.
CREATE FUNCTION market_data.exchange_amendment_plan(catalog uuid,body jsonb,base integer) RETURNS jsonb
LANGUAGE plpgsql STABLE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE staged market_data.exchange_execution_revisions;booked market_data.exchange_execution_revisions;
 bk market_data.exchange_execution_bookings;acct_map market_data.exchange_account_mappings;
 tr trading.trade_revisions;fm trading.futures_revision_markets;eb trading.execution_brokers;
 def_rev uuid;curve text;c_id uuid;memo_norm text;head integer;latest integer;recorded integer;signed ref_data.exact_number;position text;
 q_curr_code text;q_curr_display text;q_multiplier ref_data.exact_number;u_code text;u_symbol text;
BEGIN
 def_rev=(body->>'definitionRevisionId')::uuid;curve=body->>'curveCode';c_id=(body->>'contractId')::uuid;
 memo_norm=NULLIF(btrim(coalesce(body->>'memo','')),'');
 SELECT * INTO staged FROM market_data.exchange_execution_revisions e WHERE(e.catalog_id,e.id)=(catalog,(body->>'stagedExecutionId')::uuid);
 IF staged.id IS NULL OR NOT market_data.exchange_intake_visible(catalog,staged.publication_order) THEN
  RAISE EXCEPTION 'exchange_execution_missing' USING ERRCODE='22023';
 END IF;
 IF staged.instrument_kind<>'Future' THEN RAISE EXCEPTION 'exchange_stp_unsupported_kind' USING ERRCODE='22023';END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_revisions n
  WHERE(n.catalog_id,n.provider_code,n.exchange_code,n.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)
   AND n.revision_number>staged.revision_number) THEN
  RAISE EXCEPTION 'exchange_execution_superseded' USING ERRCODE='40001';
 END IF;
 SELECT * INTO bk FROM market_data.exchange_execution_bookings b
 WHERE(b.catalog_id,b.provider_code,b.exchange_code,b.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id);
 IF bk.id IS NULL THEN RAISE EXCEPTION 'exchange_execution_not_booked' USING ERRCODE='40001';END IF;
 SELECT * INTO booked FROM market_data.exchange_execution_revisions e WHERE(e.catalog_id,e.id)=(catalog,bk.staged_execution_id);
 IF staged.revision_number<=booked.revision_number THEN RAISE EXCEPTION 'exchange_execution_already_booked' USING ERRCODE='40001';END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_amendments a
  WHERE(a.catalog_id,a.provider_code,a.exchange_code,a.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)
   AND a.revision_number>=staged.revision_number) THEN
  RAISE EXCEPTION 'exchange_execution_already_amended' USING ERRCODE='40001';
 END IF;
 IF staged.status NOT IN('New','Amended') THEN RAISE EXCEPTION 'exchange_stp_cancelled' USING ERRCODE='22023';END IF;
 IF staged.quantity_lots<>trunc(staged.quantity_lots) OR staged.quantity_lots>100000 THEN
  RAISE EXCEPTION 'exchange_stp_lots' USING ERRCODE='22023';
 END IF;
 -- The native amendment keeps the trade's execution instant, trade date and contract; a revision that moves the trade
 -- date or changes the instrument, product, contract or month cannot be applied. The exchange's transaction time of a
 -- correction is not applied.
 IF (staged.trade_date,staged.instrument_kind,staged.product_code,staged.contract_code,staged.maturity_period)
  IS DISTINCT FROM (booked.trade_date,booked.instrument_kind,booked.product_code,booked.contract_code,booked.maturity_period) THEN
  RAISE EXCEPTION 'exchange_stp_amend_unsupported' USING ERRCODE='22023';
 END IF;
 IF (def_rev,curve,c_id) IS DISTINCT FROM (bk.definition_revision_id,bk.curve_code::text,bk.contract_id) THEN
  RAISE EXCEPTION 'exchange_amend_contract' USING ERRCODE='22023';
 END IF;
 SELECT * INTO acct_map FROM market_data.exchange_account_mappings m WHERE(m.catalog_id,m.id)=(catalog,(body->>'accountMappingId')::uuid);
 IF acct_map.id IS NULL OR NOT market_data.exchange_intake_visible(catalog,acct_map.publication_order)
  OR(acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   IS DISTINCT FROM(staged.provider_code,staged.exchange_code,staged.clearing_house_code,staged.clearing_firm_code,staged.account_code) THEN
  RAISE EXCEPTION 'exchange_account_mapping_mismatch' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_account_mappings n
  WHERE(n.catalog_id,n.provider_code,n.exchange_code,n.clearing_house_code,n.clearing_firm_code,n.account_code)=
   (catalog,acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   AND n.revision>acct_map.revision) THEN
  RAISE EXCEPTION 'exchange_account_mapping_stale' USING ERRCODE='40001';
 END IF;
 IF NOT security.custom_curve_source_visible(catalog,def_rev) THEN RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';END IF;
 SELECT c.code,c.display_code,q.multiplier,u.code,u.symbol INTO q_curr_code,q_curr_display,q_multiplier,u_code,u_symbol
 FROM market_data.curve_members cm
 JOIN market_data.curves cv ON(cv.catalog_id,cv.revision_id,cv.code)=(cm.catalog_id,cm.revision_id,cm.curve_code)
 JOIN market_data.contracts ct ON(ct.catalog_id,ct.revision_id,ct.id)=(cm.catalog_id,cm.revision_id,cm.contract_id)
 JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(cv.reference_catalog_id,cv.reference_revision_id,cv.quote_code)
 JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code)
 JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(q.catalog_id,q.revision_id,q.quantity_code)
 JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
 WHERE(cm.catalog_id,cm.revision_id,cm.curve_code,cm.contract_id)=(catalog,def_rev,curve,c_id) AND ct.kind='future' AND cv.rule='direct';
 IF q_curr_code IS NULL THEN RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';END IF;
 IF upper(q_curr_code) IS DISTINCT FROM staged.currency_code AND upper(q_curr_display) IS DISTINCT FROM staged.currency_code THEN
  RAISE EXCEPTION 'exchange_stp_currency' USING ERRCODE='22023';
 END IF;
 IF q_multiplier IS DISTINCT FROM 1 OR NOT(lower(staged.price_unit_code) IN(lower(u_code),lower(u_symbol))
   OR(u_code,lower(staged.price_unit_code)) IN(('mmbtu_it','mmbtu'),('petroleum_barrel','bbl'),('megawatt_hour','mwh'))) THEN
  RAISE EXCEPTION 'exchange_stp_unit' USING ERRCODE='22023';
 END IF;
 SELECT max(r.revision) INTO latest FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id)=(catalog,bk.trade_id);
 SELECT coalesce(max(a.trade_revision),bk.trade_revision) INTO recorded FROM market_data.exchange_execution_amendments a
 WHERE(a.catalog_id,a.provider_code,a.exchange_code,a.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id);
 IF base IS NULL AND latest IS DISTINCT FROM recorded THEN RAISE EXCEPTION 'exchange_amend_trade_changed' USING ERRCODE='40001';END IF;
 head=coalesce(base,latest);
 SELECT * INTO tr FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id,r.revision)=(catalog,bk.trade_id,head);
 SELECT * INTO fm FROM trading.futures_revision_markets m WHERE(m.catalog_id,m.trade_id,m.revision)=(catalog,bk.trade_id,head);
 SELECT * INTO eb FROM trading.execution_brokers b WHERE(b.catalog_id,b.trade_id,b.revision)=(catalog,bk.trade_id,head);
 IF tr.trade_id IS NULL OR fm.trade_id IS NULL OR eb.trade_id IS NULL THEN
  RAISE EXCEPTION 'exchange_amend_trade' USING ERRCODE='22023';
 END IF;
 signed=CASE WHEN staged.side='Buy' THEN staged.quantity_lots ELSE -staged.quantity_lots END;
 position=CASE staged.position_effect WHEN 'Open' THEN 'open' WHEN 'Close' THEN 'close' END;
 RETURN jsonb_build_object(
  'tradeId',bk.trade_id,'baseRevision',head,'recordedRevision',recorded,'latestRevision',latest,'bookingId',bk.id,'revisionNumber',staged.revision_number,
  'providerCode',staged.provider_code,'exchangeCode',staged.exchange_code,'executionId',staged.execution_id,
  'signedLots',trim_scale(signed)::text,'executionPrice',trim_scale(staged.execution_price)::text,'positionEffect',position,
  'memo',coalesce(memo_norm,'STP '||staged.provider_code||'/'||staged.exchange_code||' '||staged.execution_id||' rev '||
   staged.revision_number::text||' ('||staged.clearing_firm_code||'/'||staged.account_code||')'),
  'bookId',acct_map.book_id,'legalEntityId',acct_map.legal_entity_id,'legalEntityRevision',acct_map.legal_entity_revision,
  'counterpartyId',acct_map.counterparty_id,'counterpartyRevision',acct_map.counterparty_revision,
  'clearingBrokerId',acct_map.clearing_broker_id,'clearingBrokerRevision',acct_map.clearing_broker_revision,
  'executingBrokerId',acct_map.executing_broker_id,'executingBrokerRevision',acct_map.executing_broker_revision,
  'unchanged',(tr.book_id,tr.lots,tr.execution_price,tr.legal_entity_id,tr.legal_entity_revision,tr.counterparty_id,tr.counterparty_revision,
    eb.clearing_broker_id,eb.clearing_broker_revision,eb.executing_broker_id,eb.executing_broker_revision,eb.position_effect,
    fm.definition_revision_id,fm.curve_code,fm.contract_id)
   IS NOT DISTINCT FROM(acct_map.book_id,signed,staged.execution_price,acct_map.legal_entity_id,acct_map.legal_entity_revision,
    acct_map.counterparty_id,acct_map.counterparty_revision,acct_map.clearing_broker_id,acct_map.clearing_broker_revision,
    acct_map.executing_broker_id,acct_map.executing_broker_revision,position,def_rev,curve,c_id)
   AND(memo_norm IS NULL OR tr.memo IS NOT DISTINCT FROM memo_norm),
  'memoMatches',tr.memo IS NOT DISTINCT FROM coalesce(memo_norm,'STP '||staged.provider_code||'/'||staged.exchange_code||' '||
   staged.execution_id||' rev '||staged.revision_number::text||' ('||staged.clearing_firm_code||'/'||staged.account_code||')'));
END$$;

-- The command's identity for D238 replay: the reviewed revision, its target and the stated reason and memo.
CREATE FUNCTION market_data.exchange_amendment_command(catalog uuid,actor uuid,req_id uuid,body jsonb) RETURNS bytea
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE reason text=btrim(coalesce(body->>'reason',''));memo text=NULLIF(btrim(coalesce(body->>'memo','')),'');
BEGIN
 IF actor IS NULL OR req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object'
  OR pg_column_size(body)>16384 OR length(reason) NOT BETWEEN 1 AND 500 OR(memo IS NOT NULL AND length(memo)>4000)
  OR(body->>'stagedExecutionId') IS NULL OR(body->>'accountMappingId') IS NULL OR(body->>'definitionRevisionId') IS NULL
  OR(body->>'curveCode') IS NULL OR(body->>'contractId') IS NULL THEN
  RAISE EXCEPTION 'exchange_amend_input' USING ERRCODE='22023';
 END IF;
 RETURN sha256(convert_to(jsonb_build_object('stagedExecutionId',(body->>'stagedExecutionId')::uuid,
  'accountMappingId',(body->>'accountMappingId')::uuid,'definitionRevisionId',(body->>'definitionRevisionId')::uuid,
  'curveCode',body->>'curveCode','contractId',(body->>'contractId')::uuid,'reason',reason,'memo',memo)::text,'UTF8'));
END$$;

CREATE FUNCTION market_data.replay_exchange_execution_amendment(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid=market_data.exchange_trading_actor(catalog,'AmendTrade');prior market_data.exchange_intake_requests;cmd bytea;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 IF actor IS NULL OR NOT security.current_write_context() THEN RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';END IF;
 cmd=market_data.exchange_amendment_command(catalog,actor,req_id,body);
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF prior.kind<>'execution_amend' OR prior.command_hash<>cmd THEN RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';END IF;
 RETURN prior.outcome||jsonb_build_object('replayed',true);
END$$;

CREATE FUNCTION market_data.prepare_exchange_execution_amendment(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior market_data.exchange_intake_requests;cmd bytea;plan jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=market_data.exchange_trading_actor(catalog,'AmendTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';END IF;
 cmd=market_data.exchange_amendment_command(catalog,actor,req_id,body);
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'execution_amend' OR prior.command_hash<>cmd THEN RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';END IF;
  RETURN jsonb_build_object('replayed',true,'outcome',prior.outcome||jsonb_build_object('replayed',true));
 END IF;
 IF EXISTS(SELECT 1 FROM trading.trades t WHERE(t.catalog_id,t.operation_id)=(catalog,req_id))
  OR EXISTS(SELECT 1 FROM trading.trade_revisions r WHERE(r.catalog_id,r.operation_id)=(catalog,req_id)) THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;
 plan=market_data.exchange_amendment_plan(catalog,body,NULL);
 IF market_data.exchange_trading_actor(catalog,'AmendTrade') IS DISTINCT FROM actor THEN RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';END IF;
 RETURN plan||jsonb_build_object('replayed',false);
END$$;

-- Records the outcome after the native amendment (or none, when nothing changed) in the same transaction. The trade's
-- latest revision must carry the revision's terms: written by this command when amended, already when unchanged.
CREATE FUNCTION market_data.complete_exchange_execution_amendment(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd bytea;plan jsonb;tr trading.trade_revisions;target_revision integer;head integer;
 outcome text;ordinal integer;fresh boolean;receipt uuid=gen_random_uuid();book_name text;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=market_data.exchange_trading_actor(catalog,'AmendTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';END IF;
 cmd=market_data.exchange_amendment_command(catalog,actor,req_id,body);
 IF EXISTS(SELECT 1 FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id)) THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;
 target_revision=(body->>'tradeRevision')::integer;
 plan=market_data.exchange_amendment_plan(catalog,body,target_revision);
 SELECT max(r.revision) INTO head FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id)=(catalog,(plan->>'tradeId')::uuid);
 SELECT * INTO tr FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id,r.revision)=(catalog,(plan->>'tradeId')::uuid,target_revision);
 IF target_revision IS DISTINCT FROM head OR NOT(plan->>'unchanged')::boolean THEN RAISE EXCEPTION 'exchange_amend_input' USING ERRCODE='22023';END IF;
 SELECT p.publication_xid=pg_current_xact_id() INTO fresh FROM trading.publications p WHERE(p.catalog_id,p.publication_order)=(catalog,tr.publication_order);
 IF tr.operation_id=req_id THEN
  -- Written by this command's native amendment, directly on top of the revision the stream last recorded.
  IF tr.event_kind<>'amended' OR tr.actor_id IS DISTINCT FROM actor OR fresh IS NOT TRUE OR NOT(plan->>'memoMatches')::boolean
   OR tr.reason IS DISTINCT FROM btrim(body->>'reason') OR target_revision<>(plan->>'recordedRevision')::integer+1 THEN
   RAISE EXCEPTION 'exchange_amend_input' USING ERRCODE='22023';
  END IF;
  outcome='amended';ordinal=tr.publication_order;
 ELSE
  -- Nothing was written: the revision the stream last recorded already carries the terms.
  IF fresh IS NOT FALSE OR target_revision<>(plan->>'recordedRevision')::integer THEN
   RAISE EXCEPTION 'exchange_amend_input' USING ERRCODE='22023';
  END IF;
  outcome='unchanged';
  SELECT coalesce(max(p.publication_order),0)+1 INTO ordinal FROM trading.publications p WHERE p.catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
 END IF;
 INSERT INTO market_data.exchange_execution_amendments VALUES(catalog,receipt,(body->>'stagedExecutionId')::uuid,
  plan->>'providerCode',plan->>'exchangeCode',plan->>'executionId',(plan->>'revisionNumber')::integer,(plan->>'bookingId')::uuid,
  (body->>'accountMappingId')::uuid,(body->>'definitionRevisionId')::uuid,body->>'curveCode',(body->>'contractId')::uuid,
  (plan->>'bookId')::uuid,(plan->>'tradeId')::uuid,target_revision,true,outcome,(plan->>'signedLots')::numeric,
  (plan->>'executionPrice')::numeric,btrim(body->>'reason'),actor,ordinal);
 IF market_data.exchange_trading_actor(catalog,'AmendTrade') IS DISTINCT FROM actor THEN RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';END IF;
 SELECT b.name INTO book_name FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,(plan->>'bookId')::uuid);
 result=jsonb_build_object('amendmentId',receipt,'outcome',outcome,'stagedExecutionId',(body->>'stagedExecutionId')::uuid,
  'tradeId',(plan->>'tradeId')::uuid,'tradeRevision',target_revision,'bookId',(plan->>'bookId')::uuid,'bookName',book_name,
  'signedLots',plan->>'signedLots','executionPrice',plan->>'executionPrice','publicationOrder',ordinal,'replayed',false);
 INSERT INTO market_data.exchange_intake_requests VALUES(catalog,actor,req_id,'execution_amend',cmd,result);
 RETURN result;
END$$;

-- The Executions read reports, to readers of trades, each row's needed attention, its applied amendment and the count.
DO $patch$DECLARE target regprocedure='market_data.read_exchange_stp(uuid,timestamp with time zone,integer)'::regprocedure;
 definition text=pg_get_functiondef(target);step text[];
BEGIN
 FOREACH step SLICE 1 IN ARRAY ARRAY[
  [$before$      ELSE NULL END) AS row_json$before$,
   $after$      ELSE NULL END,
     'followUp',CASE WHEN can_read_trades THEN market_data.exchange_execution_follow_up(catalog,e,order_ceiling,is_pinned,pinned_known_at) END,
     'amendment',CASE WHEN can_read_trades THEN market_data.exchange_execution_amendment(catalog,e.id,order_ceiling,is_pinned,pinned_known_at) END) AS row_json$after$],
  [$before$'accountMappingCount',total_account_mappings)$before$,
   $after$'accountMappingCount',total_account_mappings,
   'followUpCount',CASE WHEN can_read_trades THEN market_data.exchange_execution_follow_up_count(catalog,order_ceiling,is_pinned,pinned_known_at) ELSE 0 END)$after$]]
 LOOP
  IF(length(definition)-length(replace(definition,step[1],'')))/length(step[1])<>1
  THEN RAISE EXCEPTION 'exchange_execution_amendments_upgrade: unexpected text in %',target USING ERRCODE='55000';END IF;
  definition=replace(definition,step[1],step[2]);
 END LOOP;
 EXECUTE definition;
END$patch$;

DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure signature,p.proname FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
 WHERE n.nspname='market_data' AND p.proname IN('exchange_stp_known','exchange_execution_follow_up','exchange_execution_follow_up_count',
  'exchange_execution_amendment','exchange_amendment_plan','exchange_amendment_command','replay_exchange_execution_amendment',
  'prepare_exchange_execution_amendment','complete_exchange_execution_amendment') LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
  IF f.proname IN('replay_exchange_execution_amendment','prepare_exchange_execution_amendment','complete_exchange_execution_amendment') THEN
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f.signature);
  END IF;
 END LOOP;
END$$;
COMMIT;
