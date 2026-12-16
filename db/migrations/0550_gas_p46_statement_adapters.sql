-- module: gas
-- D606: Gas module P46 statement and document adapters for physical_gas and
-- gas_storage. Adds typed counterparty_document_gas_storage_settlements and
-- counterparty_document_gas_storage_lines child tables, D375-visible storage
-- statement trade reads, and registers both products in settlement_data.statement_products.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;

-- A posted commercial gas storage monthly settlement revision is on at most one
-- counterparty document in its direction.
CREATE TABLE settlement_data.counterparty_document_gas_storage_settlements(
 catalog_id uuid NOT NULL,
 document_id uuid NOT NULL,
 settlement_id uuid NOT NULL,
 direction integer NOT NULL CHECK(direction IN(-1,1)),
 PRIMARY KEY(catalog_id,document_id,settlement_id,direction),
 UNIQUE(catalog_id,settlement_id,direction),
 FOREIGN KEY(catalog_id,document_id) REFERENCES settlement_data.counterparty_documents(catalog_id,id),
 FOREIGN KEY(catalog_id,settlement_id) REFERENCES trading.gas_storage_settlements(catalog_id,id)
);
CREATE TABLE settlement_data.counterparty_document_gas_storage_lines(
 catalog_id uuid NOT NULL,
 document_id uuid NOT NULL,
 settlement_id uuid NOT NULL,
 direction integer NOT NULL,
 due_at ref_data.instant NOT NULL,
 due_group text NOT NULL,
 amount ref_data.exact_number NOT NULL,
 PRIMARY KEY(catalog_id,document_id,settlement_id,direction,due_at),
 FOREIGN KEY(catalog_id,document_id,settlement_id,direction)
  REFERENCES settlement_data.counterparty_document_gas_storage_settlements(catalog_id,document_id,settlement_id,direction),
 FOREIGN KEY(catalog_id,document_id,due_group)
  REFERENCES settlement_data.counterparty_document_due_rows(catalog_id,document_id,due_group)
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'settlement_data.counterparty_document_gas_storage_settlements',
  'settlement_data.counterparty_document_gas_storage_lines'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('CREATE TRIGGER new_document_child BEFORE INSERT ON %s FOR EACH ROW EXECUTE FUNCTION settlement_data.require_new_document_child()',t);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- Immutable direction of a commercial gas storage monthly settlement series:
-- service-fee-only leases are always payable (-1); bundled settlements anchor
-- direction to revision 1's net sign (>0 receive, <=0 pay) so later adjustment
-- revisions stay on the same side as a supplemental invoice or credit note.
CREATE FUNCTION settlement_data.gas_storage_settlement_direction(catalog uuid,instrument uuid,month date) RETURNS integer
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT CASE
  WHEN r1.convention='gas_storage_monthly_service_fees_v1' THEN -1
  WHEN r1.net>0 THEN 1
  ELSE -1
 END
 FROM trading.gas_storage_settlements r1
 WHERE(r1.catalog_id,r1.instrument_id,r1.month_start,r1.revision)=(catalog,instrument,month,1)
$$;

-- Shared internal helper computing visible commercial gas storage trades for a
-- delivery month without materializing party/agreement/terms lookup envelopes.
CREATE FUNCTION settlement_data.gas_storage_trades_for_month(
 catalog uuid,context uuid,as_of timestamptz,delivery_month date,entity uuid,party uuid) RETURNS jsonb
 LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE month_end date=(delivery_month+interval '1 month')::date;trades jsonb='[]';rec record;
 settlements_json jsonb;latest_settlement trading.gas_storage_settlements;latest_actual trading.gas_storage_actuals;
 posted_actual trading.gas_storage_actuals;trade_state text;trade_refusal text;has_delta boolean;has_precision_err boolean;BEGIN
 FOR rec IN
  SELECT h.trade_id,h.revision,h.instrument_id,h.legal_entity_id,h.counterparty_id,
   c.reference_catalog_id,c.reference_revision_id,c.currency_code,
   security.settlement_agreement_code(catalog,h.trade_id,h.revision,context,as_of) AS agreement_code
  FROM(
   SELECT DISTINCT ON(r.trade_id) r.* FROM trading.gas_storage_trade_revisions r
   WHERE r.catalog_id=catalog AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,as_of)
   ORDER BY r.trade_id,r.revision DESC)h
  JOIN trading.gas_storage_contracts c ON(c.catalog_id,c.instrument_id)=(h.catalog_id,h.instrument_id)
  WHERE(entity IS NULL OR h.legal_entity_id=entity) AND(party IS NULL OR h.counterparty_id=party)
   AND((c.term_from<month_end AND c.term_to>delivery_month)
    OR EXISTS(SELECT FROM trading.gas_storage_settlements s
     WHERE(s.catalog_id,s.instrument_id,s.month_start)=(catalog,h.instrument_id,delivery_month)
      AND security.ppa_visible_at(catalog,s.publication_order,s.effective_at,context,as_of)))
  ORDER BY h.trade_id LOOP
  IF jsonb_array_length(trades)>=256 THEN RAISE EXCEPTION 'settlement_statement_limit';END IF;

  SELECT EXISTS(SELECT FROM trading.gas_storage_settlements s
   WHERE(s.catalog_id,s.instrument_id,s.month_start)=(catalog,rec.instrument_id,delivery_month)
    AND security.ppa_visible_at(catalog,s.publication_order,s.effective_at,context,as_of)
    AND NOT settlement_data.fits_exact_number(s.adjustment)) INTO has_precision_err;

  IF has_precision_err THEN
   settlements_json='[]'::jsonb;
   trade_state='refused';
   trade_refusal='settlement_amount_precision';
  ELSE
   trade_refusal=NULL;
   SELECT coalesce(jsonb_agg(jsonb_build_object(
     'id',s.id,'revision',s.revision,'actual_revision',s.actual_revision,'convention',s.convention,
     'payment_at',settlement_data.instant_text(s.payment_at),'net',trim_scale(s.net)::text,'adjustment',trim_scale(s.adjustment)::text,
     'direction',settlement_data.gas_storage_settlement_direction(s.catalog_id,s.instrument_id,s.month_start)) ORDER BY s.revision),'[]')
   INTO settlements_json
   FROM trading.gas_storage_settlements s
   WHERE(s.catalog_id,s.instrument_id,s.month_start)=(catalog,rec.instrument_id,delivery_month)
    AND security.ppa_visible_at(catalog,s.publication_order,s.effective_at,context,as_of);

   SELECT * INTO latest_settlement FROM trading.gas_storage_settlements s
   WHERE(s.catalog_id,s.instrument_id,s.month_start)=(catalog,rec.instrument_id,delivery_month)
    AND security.ppa_visible_at(catalog,s.publication_order,s.effective_at,context,as_of)
   ORDER BY s.revision DESC LIMIT 1;

   IF latest_settlement.id IS NULL THEN
    trade_state='incomplete';
   ELSE
    SELECT * INTO latest_actual FROM trading.gas_storage_actuals a
    WHERE(a.catalog_id,a.instrument_id)=(catalog,rec.instrument_id)
     AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,as_of)
    ORDER BY a.revision DESC LIMIT 1;
    has_delta=false;
    IF latest_actual.id IS NOT NULL AND latest_actual.revision>latest_settlement.actual_revision THEN
     SELECT * INTO posted_actual FROM trading.gas_storage_actuals a
     WHERE(a.catalog_id,a.instrument_id,a.revision)=(catalog,rec.instrument_id,latest_settlement.actual_revision);
     -- Prior-month bundled prices never affect this month's settlement; compare
     -- volume/balance strictly before delivery_month and prices only within delivery_month.
     has_delta=(latest_actual.opening,latest_actual.convention) IS DISTINCT FROM (posted_actual.opening,posted_actual.convention)
      OR EXISTS(
       SELECT FROM trading.gas_storage_days d
       LEFT JOIN trading.gas_storage_actual_days cur ON(cur.catalog_id,cur.instrument_id,cur.revision,cur.ordinal)=(d.catalog_id,d.instrument_id,latest_actual.revision,d.ordinal)
       LEFT JOIN trading.gas_storage_actual_days old ON(old.catalog_id,old.instrument_id,old.revision,old.ordinal)=(d.catalog_id,d.instrument_id,posted_actual.revision,d.ordinal)
       WHERE(d.catalog_id,d.instrument_id)=(catalog,rec.instrument_id) AND d.gas_day<month_end
        AND((cur.injection,cur.withdrawal,cur.closing) IS DISTINCT FROM(old.injection,old.withdrawal,old.closing)
         OR (d.gas_day>=delivery_month AND(cur.injection_price,cur.withdrawal_price) IS DISTINCT FROM(old.injection_price,old.withdrawal_price))));
    END IF;
    trade_state=CASE WHEN has_delta THEN 'adjustment_ready' ELSE 'issued' END;
   END IF;
  END IF;

  trades=trades||jsonb_build_array(jsonb_build_object(
   'trade_id',rec.trade_id,'revision',rec.revision,'instrument_id',rec.instrument_id,
   'legal_entity_id',rec.legal_entity_id,'counterparty_id',rec.counterparty_id,
   'agreement_code',rec.agreement_code,'reference_catalog_id',rec.reference_catalog_id,
   'reference_revision_id',rec.reference_revision_id,'currency_code',rec.currency_code,
   'state',trade_state,'refusal',trade_refusal,'settlements',settlements_json));
 END LOOP;
 RETURN trades;
END$$;

-- Commercial gas storage trades active in the delivery month at the selected
-- business time and knowledge cutoff, with their admitted agreement, visible
-- posted monthly settlements, pending-adjustment state, parties and terms.
CREATE FUNCTION security.read_settlement_gas_storage_trades(catalog uuid,context uuid,as_of timestamptz,delivery_month date,entity uuid,party uuid) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE until_at timestamptz;trades jsonb;codes text[];result jsonb;BEGIN
 IF security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE OR security.trading_access(catalog,'ReadTradeParties') IS NOT TRUE
  THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 IF delivery_month IS NULL OR NOT isfinite(delivery_month) OR extract(day FROM delivery_month)<>1 OR context IS NULL OR as_of IS NULL OR NOT isfinite(as_of)
  THEN RAISE EXCEPTION 'settlement_statement_input';END IF;
 until_at=least(settlement_data.futures_margin_preview_authority(catalog),security.authority_until('ReadSettlementStatements'),
  security.authority_until('ReadTradeParties'));
 trades=settlement_data.gas_storage_trades_for_month(catalog,context,as_of,delivery_month,entity,party);
 SELECT array_agg(DISTINCT t->>'agreement_code') INTO codes FROM jsonb_array_elements(trades) t WHERE t->>'agreement_code' IS NOT NULL;
 result=jsonb_build_object('trades',trades,
  'parties',jsonb_build_object(
   'entities',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'code',p.code,'name',p.name,'revision',p.revision) ORDER BY p.name),'[]') FROM(
    SELECT DISTINCT ON(e.id) e.* FROM trading.legal_entities e WHERE e.catalog_id=catalog
     AND e.id IN(SELECT (t->>'legal_entity_id')::uuid FROM jsonb_array_elements(trades) t)
     AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of) ORDER BY e.id,e.revision DESC)p),
   'counterparties',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'code',p.code,'name',p.name,'revision',p.revision) ORDER BY p.name),'[]') FROM(
    SELECT DISTINCT ON(e.id) e.* FROM trading.counterparties e WHERE e.catalog_id=catalog
     AND e.id IN(SELECT (t->>'counterparty_id')::uuid FROM jsonb_array_elements(trades) t)
     AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,as_of) ORDER BY e.id,e.revision DESC)p)),
  'agreements',(SELECT coalesce(jsonb_agg(jsonb_build_object('code',a.code,'name',a.name,'revision',a.revision) ORDER BY a.code),'[]') FROM(
   SELECT DISTINCT ON(a.code) a.* FROM desk.agreements a WHERE a.catalog_id=catalog AND a.code=ANY(coalesce(codes,'{}'))
    AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,as_of) ORDER BY a.code,a.revision DESC)a),
  'terms',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',t.id,'agreement_code',t.agreement_code,'revision',t.revision,'effective_month',t.effective_month,
    'procedure',t.procedure,'due_grouping',t.due_grouping,'products',to_jsonb(t.products),'tax_treatment',t.tax_treatment,
    'clock_catalog_id',t.clock_catalog_id,'clock_revision_id',t.clock_revision_id,'clock_code',t.clock_code) ORDER BY t.agreement_code,t.revision),'[]')
   FROM desk.settlement_terms t WHERE t.catalog_id=catalog AND t.agreement_code=ANY(coalesce(codes,'{}'))
    AND security.ppa_visible_at(catalog,t.publication_order,as_of,context,as_of)));
 PERFORM lifecycle.require_read(catalog,until_at);
 IF security.trading_access(catalog,'ReadSettlementStatements') IS NOT TRUE OR security.trading_access(catalog,'ReadTradeParties') IS NOT TRUE
  THEN RAISE EXCEPTION 'settlement_denied' USING ERRCODE='42501';END IF;
 RETURN result;
END$$;

-- =============================================================================
-- P46 adapter 1: physical_gas
-- =============================================================================
CREATE FUNCTION settlement_data.p46_physical_gas_assemble(
 catalog uuid,context uuid,as_of timestamptz,scope_code text,scope_month date,
 entity_ref uuid,party_ref uuid,ref_catalog uuid,ref_revision uuid,ref_code text,
 doc_kind text,has_prior boolean,terms desk.settlement_terms) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE month_end date=(scope_month+interval '1 month')::date;
 heads jsonb;active_heads jsonb;members jsonb;facts jsonb;lines jsonb='[]';excluded jsonb='[]';
 trade_count integer;has_unresolved boolean;has_spanning boolean;has_scope_activity boolean;
 has_incomplete boolean;has_currency_mismatch boolean;currency_revs jsonb;coverage_keys jsonb='[]';BEGIN
 SELECT coalesce(jsonb_agg(jsonb_build_object('trade_id',r.trade_id,'instrument_id',r.instrument_id,'code',t->>'agreement_code')),'[]') INTO heads
 FROM jsonb_array_elements(security.read_settlement_gas_trades(catalog,context,as_of,scope_month,entity_ref,party_ref)->'trades') t
 JOIN trading.gas_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(catalog,(t->>'trade_id')::uuid,(t->>'revision')::integer);
 trade_count=jsonb_array_length(heads);
 -- Align active-trade selection with PhysicalGasSettlementStatementSource:
 -- a trade whose latest revision moved delivery out of scope_month and has no
 -- visible determinations or bills in scope_month is not active in scope_month.
 SELECT coalesce(jsonb_agg(h),'[]') INTO active_heads
 FROM jsonb_array_elements(heads) h
 WHERE EXISTS(SELECT FROM trading.gas_component_terms m
   WHERE(m.catalog_id,m.instrument_id)=(catalog,(h->>'instrument_id')::uuid)
    AND m.delivery_from<month_end AND m.delivery_to>scope_month)
  OR EXISTS(SELECT FROM trading.gas_cash_determinations d
   WHERE(d.catalog_id,d.trade_id)=(catalog,(h->>'trade_id')::uuid) AND d.day>=scope_month AND d.day<month_end
    AND security.ppa_visible_at(catalog,d.publication_order,d.effective_at,context,as_of))
  OR EXISTS(SELECT FROM trading.gas_bills b
   WHERE(b.catalog_id,b.trade_id,b.month)=(catalog,(h->>'trade_id')::uuid,scope_month)
    AND security.ppa_visible_at(catalog,b.publication_order,b.effective_at,context,as_of));

 SELECT coalesce(jsonb_agg(h),'[]') INTO members FROM jsonb_array_elements(active_heads) h WHERE h->>'code'=scope_code;
 SELECT coalesce(jsonb_agg(jsonb_build_object('bill_id',b.id,'trade_id',b.trade_id,'bill_ordinal',b.ordinal,'direction',m.direction,'due_at',d.due_at,
   'amount',l.amount,'reference_catalog_id',d.reference_catalog_id,'reference_revision_id',d.reference_revision_id,'currency_code',d.currency_code,
   'code',security.settlement_agreement_code(catalog,d.trade_id,d.trade_revision,context,as_of))),'[]') INTO facts
 FROM trading.gas_bills b JOIN trading.gas_bill_lines l ON(l.catalog_id,l.bill_id)=(b.catalog_id,b.id)
 JOIN trading.gas_cash_determinations d ON(d.catalog_id,d.id)=(l.catalog_id,l.determination_id)
 JOIN trading.gas_component_terms m ON(m.catalog_id,m.instrument_id,m.slot)=(d.catalog_id,d.instrument_id,d.cash_slot)
 WHERE b.catalog_id=catalog AND b.month=scope_month AND b.trade_id IN(SELECT h.trade_id FROM jsonb_to_recordset(active_heads) h(trade_id uuid))
  AND security.ppa_visible_at(catalog,b.publication_order,b.effective_at,context,as_of);

 has_scope_activity=(jsonb_array_length(members)>0)
  OR EXISTS(SELECT FROM jsonb_to_recordset(facts) f(code text) WHERE f.code=scope_code);
 has_unresolved=EXISTS(SELECT FROM jsonb_to_recordset(active_heads) h(code text) WHERE h.code IS NULL)
  OR EXISTS(SELECT FROM jsonb_to_recordset(facts) f(code text) WHERE f.code IS NULL);
 has_spanning=EXISTS(SELECT FROM jsonb_to_recordset(facts) f(trade_id uuid,code text)
  JOIN jsonb_to_recordset(active_heads) h(trade_id uuid,code text) USING(trade_id)
  WHERE scope_code IN(f.code,h.code) AND f.code<>h.code);
 has_incomplete=(NOT has_prior) AND EXISTS(SELECT FROM jsonb_to_recordset(members) h(trade_id uuid) WHERE NOT EXISTS(
   SELECT FROM trading.gas_bills b WHERE(b.catalog_id,b.trade_id,b.month)=(catalog,h.trade_id,scope_month)
    AND security.ppa_visible_at(catalog,b.publication_order,b.effective_at,context,as_of)));
 has_currency_mismatch=EXISTS(SELECT FROM jsonb_to_recordset(facts) f(code text,reference_catalog_id uuid,reference_revision_id uuid,currency_code text)
  WHERE f.code=scope_code AND f.currency_code=ref_code AND(f.reference_catalog_id,f.reference_revision_id)<>(ref_catalog,ref_revision));
 SELECT coalesce(jsonb_agg(DISTINCT f.reference_catalog_id||'/'||f.reference_revision_id),'[]') INTO currency_revs
 FROM jsonb_to_recordset(facts) f(code text,reference_catalog_id uuid,reference_revision_id uuid,currency_code text)
 WHERE f.code=scope_code AND f.currency_code=ref_code;

 IF terms.id IS NOT NULL AND doc_kind IS NOT NULL AND 'physical_gas'=ANY(terms.products) THEN
  SELECT coalesce(jsonb_agg(jsonb_build_object(
    'product','physical_gas','trade_id',x.trade_id,'bill_id',x.bill_id,'bill_ordinal',x.bill_ordinal,'direction',x.direction,'due_at',x.due_at,
    'due_group',settlement_data.counterparty_due_group(terms,x.due_at),'amount',x.amount,
    'source_label',CASE x.bill_ordinal WHEN 1 THEN 'Monthly bill' ELSE 'Adjustment note '||(x.bill_ordinal-1) END)),'[]') INTO lines FROM(
   SELECT f.trade_id,f.bill_id,f.bill_ordinal,f.direction,f.due_at,sum(f.amount) amount
   FROM jsonb_to_recordset(facts) f(bill_id uuid,trade_id uuid,bill_ordinal integer,direction integer,due_at timestamptz,amount numeric,
    reference_catalog_id uuid,reference_revision_id uuid,currency_code text,code text)
   WHERE f.code=scope_code AND(f.reference_catalog_id,f.reference_revision_id,f.currency_code)=(ref_catalog,ref_revision,ref_code)
    AND(doc_kind='net_statement' OR f.direction=1)
    AND NOT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_bills g WHERE(g.catalog_id,g.bill_id,g.direction)=(catalog,f.bill_id,f.direction))
   GROUP BY f.trade_id,f.bill_id,f.bill_ordinal,f.direction,f.due_at)x;
  SELECT coalesce(jsonb_agg(DISTINCT l.bill_id||'/'||l.direction),'[]') INTO coverage_keys
  FROM jsonb_to_recordset(lines) l(bill_id uuid,direction integer);
  SELECT coalesce(jsonb_agg(jsonb_build_object('trade_id',h.trade_id,'cash_slot',x.slot,'code',x.code,'reason',x.reason)),'[]') INTO excluded
  FROM jsonb_to_recordset(members) h(trade_id uuid,instrument_id uuid) CROSS JOIN LATERAL security.gas_bill_payments(catalog,h.instrument_id) x WHERE x.reason IS NOT NULL;
 END IF;

 RETURN jsonb_build_object('tradeCount',trade_count,'hasScopeActivity',has_scope_activity,'hasUnresolved',has_unresolved,
  'hasSpanning',has_spanning,'hasIncompleteOriginal',has_incomplete,'hasCurrencyMismatch',has_currency_mismatch,
  'hasPrecisionError',false,'currencyRevisions',currency_revs,'lines',lines,'excluded',excluded,'coverageKeys',coverage_keys);
END$$;

CREATE FUNCTION settlement_data.p46_physical_gas_persist(catalog uuid,doc_id uuid,lines jsonb) RETURNS void
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$BEGIN
 INSERT INTO settlement_data.counterparty_document_gas_bills
  SELECT DISTINCT catalog,doc_id,l.bill_id,l.direction
  FROM jsonb_to_recordset(lines) l(product text,bill_id uuid,direction integer)
  WHERE l.product='physical_gas';
 INSERT INTO settlement_data.counterparty_document_gas_lines
  SELECT catalog,doc_id,l.bill_id,l.direction,l.due_at,l.due_group,l.amount
  FROM jsonb_to_recordset(lines) l(product text,bill_id uuid,direction integer,due_at timestamptz,due_group text,amount numeric)
  WHERE l.product='physical_gas';
END$$;

CREATE FUNCTION settlement_data.p46_physical_gas_view_lines(catalog uuid,doc_id uuid) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'product','physical_gas','trade_id',b.trade_id,'bill_id',l.bill_id,'bill_ordinal',b.ordinal,'direction',l.direction,
   'due_at',l.due_at,'due_group',l.due_group,'amount',l.amount,
   'source_label',CASE b.ordinal WHEN 1 THEN 'Monthly bill' ELSE 'Adjustment note '||(b.ordinal-1) END)),'[]')
 FROM settlement_data.counterparty_document_gas_lines l
 JOIN trading.gas_bills b ON(b.catalog_id,b.id)=(l.catalog_id,l.bill_id)
 WHERE(l.catalog_id,l.document_id)=(catalog,doc_id)
$$;

CREATE FUNCTION settlement_data.p46_physical_gas_verify(d settlement_data.counterparty_documents,terms desk.settlement_terms) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE has_rows boolean;lines jsonb;keys jsonb;BEGIN
 SELECT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_bills g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id)) INTO has_rows;
 IF NOT has_rows THEN
  IF EXISTS(SELECT FROM settlement_data.counterparty_document_gas_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id))
   THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
  RETURN jsonb_build_object('lines','[]'::jsonb,'coverageKeys','[]'::jsonb);
 END IF;
 IF NOT ('physical_gas'=ANY(terms.products))
  OR d.kind='invoice' AND EXISTS(SELECT FROM settlement_data.counterparty_document_gas_bills g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id) AND g.direction<>1)
  OR EXISTS(SELECT FROM(
    SELECT g.bill_id,g.direction,det.due_at,sum(bl.amount) amount FROM settlement_data.counterparty_document_gas_bills g
    JOIN trading.gas_bills b ON(b.catalog_id,b.id)=(g.catalog_id,g.bill_id)
    JOIN trading.gas_bill_lines bl ON(bl.catalog_id,bl.bill_id)=(b.catalog_id,b.id)
    JOIN trading.gas_cash_determinations det ON(det.catalog_id,det.id)=(bl.catalog_id,bl.determination_id)
    JOIN trading.gas_trade_revisions tr ON(tr.catalog_id,tr.trade_id,tr.revision)=(det.catalog_id,det.trade_id,det.trade_revision)
    JOIN desk.admissions adm ON(adm.catalog_id,adm.trade_id,adm.revision)=(det.catalog_id,det.trade_id,det.trade_revision)
    JOIN desk.agreements ag ON(ag.catalog_id,ag.id)=(adm.catalog_id,adm.agreement_id)
    JOIN trading.gas_component_terms m ON(m.catalog_id,m.instrument_id,m.slot)=(det.catalog_id,det.instrument_id,det.cash_slot) AND m.direction=g.direction
    WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id) AND b.month=d.month AND b.effective_at<=d.effective_at
     AND ag.code=d.agreement_code
     AND(tr.legal_entity_id,tr.counterparty_id)=(d.legal_entity_id,d.counterparty_id)
     AND(det.reference_catalog_id,det.reference_revision_id,det.currency_code)=(d.reference_catalog_id,d.reference_revision_id,d.currency_code)
    GROUP BY g.bill_id,g.direction,det.due_at)want
   FULL JOIN(SELECT l.bill_id,l.direction,l.due_at,l.amount FROM settlement_data.counterparty_document_gas_lines l
    WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id))have USING(bill_id,direction,due_at)
   WHERE want.amount IS DISTINCT FROM have.amount)
  OR EXISTS(SELECT FROM settlement_data.counterparty_document_gas_bills g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id)
   AND NOT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_lines l WHERE(l.catalog_id,l.document_id,l.bill_id,l.direction)=(g.catalog_id,g.document_id,g.bill_id,g.direction)))
  OR EXISTS(SELECT FROM settlement_data.counterparty_document_gas_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id)
   AND l.due_group IS DISTINCT FROM settlement_data.counterparty_due_group(terms,l.due_at))
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object('due_group',l.due_group,'direction',l.direction,'amount',l.amount,'due_at',l.due_at)),'[]') INTO lines
 FROM settlement_data.counterparty_document_gas_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id);
 SELECT coalesce(jsonb_agg(g.bill_id||'/'||g.direction),'[]') INTO keys
 FROM settlement_data.counterparty_document_gas_bills g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id);
 RETURN jsonb_build_object('lines',lines,'coverageKeys',keys);
END$$;

-- =============================================================================
-- P46 adapter 2: gas_storage
-- =============================================================================
CREATE FUNCTION settlement_data.p46_gas_storage_assemble(
 catalog uuid,context uuid,as_of timestamptz,scope_code text,scope_month date,
 entity_ref uuid,party_ref uuid,ref_catalog uuid,ref_revision uuid,ref_code text,
 doc_kind text,has_prior boolean,terms desk.settlement_terms) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE trades jsonb;members jsonb;lines jsonb='[]';coverage_keys jsonb='[]';
 trade_count integer;has_unresolved boolean;has_scope_activity boolean;has_incomplete boolean;
 has_currency_mismatch boolean;has_precision_error boolean;currency_revs jsonb;BEGIN
 trades=settlement_data.gas_storage_trades_for_month(catalog,context,as_of,scope_month,entity_ref,party_ref);
 trade_count=jsonb_array_length(trades);
 SELECT coalesce(jsonb_agg(t),'[]') INTO members FROM jsonb_array_elements(trades) t WHERE t->>'agreement_code'=scope_code;
 has_scope_activity=(jsonb_array_length(members)>0);
 has_unresolved=EXISTS(SELECT FROM jsonb_array_elements(trades) t WHERE t->>'agreement_code' IS NULL);
 has_precision_error=EXISTS(SELECT FROM jsonb_array_elements(members) m WHERE m->>'refusal'='settlement_amount_precision');
 has_incomplete=(NOT has_prior) AND EXISTS(SELECT FROM jsonb_array_elements(members) m WHERE m->>'state'='incomplete');
 -- Inspect currency revisions only on trades with posted settlements, matching CounterpartyStatement.Assess.
 has_currency_mismatch=EXISTS(SELECT FROM jsonb_array_elements(members) m
  WHERE jsonb_array_length(m->'settlements')>0 AND m->>'currency_code'=ref_code
   AND((m->>'reference_catalog_id')::uuid,(m->>'reference_revision_id')::uuid)<>(ref_catalog,ref_revision));
 SELECT coalesce(jsonb_agg(DISTINCT (m->>'reference_catalog_id')||'/'||(m->>'reference_revision_id')),'[]') INTO currency_revs
 FROM jsonb_array_elements(members) m WHERE jsonb_array_length(m->'settlements')>0 AND m->>'currency_code'=ref_code;

 IF terms.id IS NOT NULL AND doc_kind IS NOT NULL AND 'gas_storage'=ANY(terms.products) THEN
  SELECT coalesce(jsonb_agg(jsonb_build_object(
    'product','gas_storage','trade_id',(m->>'trade_id')::uuid,'bill_id',(s->>'id')::uuid,'bill_ordinal',(s->>'revision')::integer,
    'direction',(s->>'direction')::integer,'due_at',(s->>'payment_at')::timestamptz,
    'due_group',settlement_data.counterparty_due_group(terms,(s->>'payment_at')::timestamptz),
    'amount',(s->>'adjustment')::numeric,
    'source_label',CASE (s->>'revision')::integer WHEN 1 THEN 'Storage settlement' ELSE 'Storage adjustment '||((s->>'revision')::integer-1) END)),'[]')
  INTO lines
  FROM jsonb_array_elements(members) m
  CROSS JOIN LATERAL jsonb_array_elements(m->'settlements') s
  WHERE m->>'currency_code'=ref_code
   AND (m->>'reference_catalog_id')::uuid=ref_catalog AND (m->>'reference_revision_id')::uuid=ref_revision
   AND (doc_kind='net_statement' OR (s->>'direction')::integer=1)
   AND NOT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_settlements g
    WHERE(g.catalog_id,g.settlement_id,g.direction)=(catalog,(s->>'id')::uuid,(s->>'direction')::integer));

  SELECT coalesce(jsonb_agg(DISTINCT 'gas_storage/'||l.bill_id||'/'||l.direction),'[]') INTO coverage_keys
  FROM jsonb_to_recordset(lines) l(bill_id uuid,direction integer);
 END IF;

 RETURN jsonb_build_object('tradeCount',trade_count,'hasScopeActivity',has_scope_activity,'hasUnresolved',has_unresolved,
  'hasSpanning',false,'hasIncompleteOriginal',has_incomplete,'hasCurrencyMismatch',has_currency_mismatch,
  'hasPrecisionError',has_precision_error,'currencyRevisions',currency_revs,'lines',lines,'excluded','[]'::jsonb,'coverageKeys',coverage_keys);
END$$;

CREATE FUNCTION settlement_data.p46_gas_storage_persist(catalog uuid,doc_id uuid,lines jsonb) RETURNS void
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$BEGIN
 INSERT INTO settlement_data.counterparty_document_gas_storage_settlements
  SELECT DISTINCT catalog,doc_id,l.bill_id,l.direction
  FROM jsonb_to_recordset(lines) l(product text,bill_id uuid,direction integer)
  WHERE l.product='gas_storage';
 INSERT INTO settlement_data.counterparty_document_gas_storage_lines
  SELECT catalog,doc_id,l.bill_id,l.direction,l.due_at,l.due_group,l.amount
  FROM jsonb_to_recordset(lines) l(product text,bill_id uuid,direction integer,due_at timestamptz,due_group text,amount numeric)
  WHERE l.product='gas_storage';
END$$;

CREATE FUNCTION settlement_data.p46_gas_storage_view_lines(catalog uuid,doc_id uuid) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'product','gas_storage','trade_id',r.trade_id,'bill_id',l.settlement_id,'bill_ordinal',s.revision,'direction',l.direction,
   'due_at',l.due_at,'due_group',l.due_group,'amount',l.amount,
   'source_label',CASE s.revision WHEN 1 THEN 'Storage settlement' ELSE 'Storage adjustment '||(s.revision-1) END)),'[]')
 FROM settlement_data.counterparty_document_gas_storage_lines l
 JOIN trading.gas_storage_settlements s ON(s.catalog_id,s.id)=(l.catalog_id,l.settlement_id)
 JOIN trading.gas_storage_trade_revisions r ON(r.catalog_id,r.instrument_id)=(s.catalog_id,s.instrument_id)
 WHERE(l.catalog_id,l.document_id)=(catalog,doc_id)
$$;

CREATE FUNCTION settlement_data.p46_gas_storage_verify(d settlement_data.counterparty_documents,terms desk.settlement_terms) RETURNS jsonb
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE has_rows boolean;lines jsonb;keys jsonb;BEGIN
 SELECT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_settlements g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id)) INTO has_rows;
 IF NOT has_rows THEN
  IF EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id))
   THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
  RETURN jsonb_build_object('lines','[]'::jsonb,'coverageKeys','[]'::jsonb);
 END IF;
 IF NOT ('gas_storage'=ANY(terms.products))
  OR d.kind='invoice' AND EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_settlements g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id) AND g.direction<>1)
  OR EXISTS(SELECT FROM(
    SELECT g.settlement_id,g.direction,s.payment_at AS due_at,s.adjustment AS amount
    FROM settlement_data.counterparty_document_gas_storage_settlements g
    JOIN trading.gas_storage_settlements s ON(s.catalog_id,s.id)=(g.catalog_id,g.settlement_id)
    JOIN trading.gas_storage_contracts c ON(c.catalog_id,c.instrument_id)=(s.catalog_id,s.instrument_id)
    JOIN trading.gas_storage_trade_revisions tr ON(tr.catalog_id,tr.instrument_id)=(s.catalog_id,s.instrument_id)
    JOIN desk.admissions adm ON(adm.catalog_id,adm.trade_id,adm.revision)=(tr.catalog_id,tr.trade_id,tr.revision)
    JOIN desk.agreements ag ON(ag.catalog_id,ag.id)=(adm.catalog_id,adm.agreement_id)
    WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id) AND s.month_start=d.month AND s.effective_at<=d.effective_at
     AND ag.code=d.agreement_code
     AND(tr.legal_entity_id,tr.counterparty_id)=(d.legal_entity_id,d.counterparty_id)
     AND(c.reference_catalog_id,c.reference_revision_id,c.currency_code)=(d.reference_catalog_id,d.reference_revision_id,d.currency_code)
     AND settlement_data.gas_storage_settlement_direction(s.catalog_id,s.instrument_id,s.month_start)=g.direction)want
   FULL JOIN(SELECT l.settlement_id,l.direction,l.due_at,l.amount FROM settlement_data.counterparty_document_gas_storage_lines l
    WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id))have USING(settlement_id,direction,due_at)
   WHERE want.amount IS DISTINCT FROM have.amount)
  OR EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_settlements g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id)
   AND NOT EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_lines l WHERE(l.catalog_id,l.document_id,l.settlement_id,l.direction)=(g.catalog_id,g.document_id,g.settlement_id,g.direction)))
  OR EXISTS(SELECT FROM settlement_data.counterparty_document_gas_storage_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id)
   AND l.due_group IS DISTINCT FROM settlement_data.counterparty_due_group(terms,l.due_at))
 THEN RAISE EXCEPTION 'settlement_document_integrity';END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object('due_group',l.due_group,'direction',l.direction,'amount',l.amount,'due_at',l.due_at)),'[]') INTO lines
 FROM settlement_data.counterparty_document_gas_storage_lines l WHERE(l.catalog_id,l.document_id)=(d.catalog_id,d.id);
 SELECT coalesce(jsonb_agg('gas_storage/'||g.settlement_id||'/'||g.direction),'[]') INTO keys
 FROM settlement_data.counterparty_document_gas_storage_settlements g WHERE(g.catalog_id,g.document_id)=(d.catalog_id,d.id);
 RETURN jsonb_build_object('lines',lines,'coverageKeys',keys);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'settlement_data.gas_storage_settlement_direction(uuid,uuid,date)',
  'settlement_data.gas_storage_trades_for_month(uuid,uuid,timestamptz,date,uuid,uuid)',
  'security.read_settlement_gas_storage_trades(uuid,uuid,timestamptz,date,uuid,uuid)',
  'settlement_data.p46_physical_gas_assemble(uuid,uuid,timestamptz,text,date,uuid,uuid,uuid,uuid,text,text,boolean,desk.settlement_terms)',
  'settlement_data.p46_physical_gas_persist(uuid,uuid,jsonb)',
  'settlement_data.p46_physical_gas_view_lines(uuid,uuid)',
  'settlement_data.p46_physical_gas_verify(settlement_data.counterparty_documents,desk.settlement_terms)',
  'settlement_data.p46_gas_storage_assemble(uuid,uuid,timestamptz,text,date,uuid,uuid,uuid,uuid,text,text,boolean,desk.settlement_terms)',
  'settlement_data.p46_gas_storage_persist(uuid,uuid,jsonb)',
  'settlement_data.p46_gas_storage_view_lines(uuid,uuid)',
  'settlement_data.p46_gas_storage_verify(settlement_data.counterparty_documents,desk.settlement_terms)'
 ]::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;

INSERT INTO settlement_data.statement_products VALUES
 ('physical_gas','Physical gas',
  'settlement_data.p46_physical_gas_assemble(uuid,uuid,timestamptz,text,date,uuid,uuid,uuid,uuid,text,text,boolean,desk.settlement_terms)',
  'settlement_data.p46_physical_gas_persist(uuid,uuid,jsonb)',
  'settlement_data.p46_physical_gas_view_lines(uuid,uuid)',
  'settlement_data.p46_physical_gas_verify(settlement_data.counterparty_documents,desk.settlement_terms)',
  1),
 ('gas_storage','Gas storage',
  'settlement_data.p46_gas_storage_assemble(uuid,uuid,timestamptz,text,date,uuid,uuid,uuid,uuid,text,text,boolean,desk.settlement_terms)',
  'settlement_data.p46_gas_storage_persist(uuid,uuid,jsonb)',
  'settlement_data.p46_gas_storage_view_lines(uuid,uuid)',
  'settlement_data.p46_gas_storage_verify(settlement_data.counterparty_documents,desk.settlement_terms)',
  2);

GRANT EXECUTE ON FUNCTION security.read_settlement_gas_storage_trades(uuid,uuid,timestamptz,date,uuid,uuid) TO openetrm_runtime;
COMMIT;
