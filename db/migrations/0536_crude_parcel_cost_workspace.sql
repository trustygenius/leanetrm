-- module: crude
-- F5: authorized workspace read for crude parcel cost coverages, choices,
-- dispatch/invoice human references, bounded statements and adjustment bridges.
-- Purely additive; existing F1-F4 write and read contracts remain unchanged.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE FUNCTION security.read_crude_cost_workspace(catalog uuid,parcel uuid DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 deadline timestamptz;
 bound security.request_contexts;
 current_human uuid;
 can_propose boolean;
 can_approve boolean;
 can_enroll boolean;
 can_record boolean;
 coverages jsonb;
 legal_entities jsonb;
 trading_books jsonb;
 currencies jsonb;
 quantity_specs jsonb;
 suppliers jsonb;
 parcel_view jsonb=NULL;
 e trading.crude_parcel_cost_enrollments;
 c accounting.book_coverage_revisions;
 p trading.crude_parcels;
 latest_plan trading.crude_parcel_allocation_plans;
 head accounting.crude_cost_determinations;
 plan_check uuid;
 claim_row record;
 supply_row record;
 supply_count integer;
 split_count integer;
 dispatch_count integer;
 unlinked_res_count integer;
 matching_coverages jsonb;
 dispatches jsonb;
 dispatched_qty numeric;
 active_invoices jsonb;
 claim_suppliers jsonb;
 determination_count integer;
 statements jsonb;
 statements_total integer;
 freight_adjustments jsonb;
 freight_adjustments_total integer;
 receipt_key text;
 purchase_ref text;
 book_name text;
 currency_display text;
 unit_symbol text;
 state_ver integer;
 result jsonb;
BEGIN
 deadline=security.crude_cost_authority(catalog,'ReadParcelCosts');
 bound=trading.crude_parcel_bound(catalog);

 can_propose=security.trading_access(catalog,'ProposeAccountingPolicy') IS TRUE;
 can_approve=security.trading_access(catalog,'ApproveAccountingPolicy') IS TRUE;
 can_enroll=security.trading_access(catalog,'EnrollParcelCosts') IS TRUE;
 can_record=security.trading_access(catalog,'RecordParcelCosts') IS TRUE;

 SELECT CASE
   WHEN pr.kind='human' AND pr.enabled AND can_approve THEN pr.id
   WHEN pr.kind='agent' AND pr.enabled AND can_approve AND bound.delegation_id IS NOT NULL THEN (
    SELECT d.delegator_id FROM security.agent_delegations d
    JOIN security.principals dp ON dp.id=d.delegator_id AND dp.kind='human' AND dp.enabled
    JOIN security.delegation_permissions perm ON perm.delegation_id=d.id AND perm.permission='ApproveAccountingPolicy'
    WHERE (d.id,d.agent_id,d.tenant_id,d.workspace_id)=(bound.delegation_id,bound.actor_id,bound.tenant_id,bound.workspace_id)
     AND NOT d.revoked AND d.granted_from<=clock_timestamp() AND d.granted_to>clock_timestamp()
     AND security.principal_has_permission(d.delegator_id,bound.tenant_id,bound.workspace_id,'CreateDelegations',clock_timestamp()) IS TRUE
     AND security.principal_has_permission(d.delegator_id,bound.tenant_id,bound.workspace_id,'ApproveAccountingPolicy',clock_timestamp()) IS TRUE
   )
   ELSE NULL END
 INTO current_human
 FROM security.principals pr WHERE pr.id=bound.actor_id;

 IF (SELECT count(*) FROM(SELECT 1 FROM accounting.book_coverage_revisions x
   WHERE x.catalog_id=catalog AND x.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
  OR (SELECT count(*) FROM(SELECT DISTINCT le.id FROM trading.legal_entities le
   WHERE le.catalog_id=catalog AND le.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
  OR (SELECT count(*) FROM(SELECT 1 FROM trading.books tb
   WHERE tb.catalog_id=catalog AND tb.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,tb.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
  OR (SELECT count(*) FROM(SELECT 1 FROM ref_data.currencies cur
   WHERE security.reference_access(cur.catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(cur.catalog_id,cur.revision_id) IS TRUE LIMIT 10001) b)>10000
  OR (SELECT count(*) FROM(SELECT 1 FROM ref_data.crude_grades g
   WHERE security.reference_access(g.catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(g.catalog_id,g.revision_id) IS TRUE LIMIT 10001) b)>10000
  OR (SELECT count(*) FROM(SELECT DISTINCT cp.id FROM trading.counterparties cp
   WHERE cp.catalog_id=catalog AND cp.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,cp.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'coverageId',cv.id,
  'coverageRevision',cv.revision,
  'accountingBookId',cv.book_id,
  'profile',cv.profile,
  'evidence',cv.evidence,
  'effectiveAt',to_char(cv.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
  'legalEntityId',b.legal_entity_id,
  'legalEntityRevision',b.legal_entity_revision,
  'legalEntityName',le.name,
  'tradingBookId',cv.trading_book_id,
  'tradingBookName',tb.name,
  'currencyCatalogId',cv.currency_catalog_id,
  'currencyRevisionId',cv.currency_revision_id,
  'currencyCode',cv.currency_code,
  'currencyDisplayCode',cur.display_code,
  'currencyName',cur.name,
  'quantityCatalogId',cv.quantity_catalog_id,
  'quantityRevisionId',cv.quantity_revision_id,
  'quantityCode',cv.quantity_code,
  'unitSymbol',u.symbol,
  'proposerActorId',cv.actor_id,
  'proposerHumanId',cv.human_id,
  'proposerName',coalesce(pm.display_name,'Workspace member'),
  'status',CASE WHEN w.id IS NOT NULL THEN 'withdrawn' WHEN a.id IS NOT NULL THEN 'accepted' ELSE 'proposed' END,
  'canAccept',a.id IS NULL AND w.id IS NULL AND current_human IS NOT NULL AND bound.actor_id<>cv.actor_id AND current_human<>cv.human_id,
  'acceptance',CASE WHEN a.id IS NOT NULL THEN jsonb_build_object(
   'id',a.id,'actorId',a.actor_id,'humanId',a.human_id,
   'approverName',coalesce(am.display_name,'Workspace member'),
   'effectiveAt',to_char(a.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
  ) END,
  'withdrawal',CASE WHEN w.id IS NOT NULL THEN jsonb_build_object(
   'id',w.id,'effectiveAt',to_char(w.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
  ) END
 ) ORDER BY cv.effective_at DESC,cv.id),'[]') INTO coverages
 FROM accounting.book_coverage_revisions cv
 JOIN accounting.books b ON(b.catalog_id,b.id)=(cv.catalog_id,cv.book_id)
 JOIN trading.legal_entities le ON(le.catalog_id,le.id,le.revision)=(catalog,b.legal_entity_id,b.legal_entity_revision)
  AND le.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false)
 JOIN trading.books tb ON(tb.catalog_id,tb.id)=(catalog,cv.trading_book_id)
  AND tb.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,tb.publication_order,bound.market_context_id,false)
 JOIN ref_data.currencies cur ON(cur.catalog_id,cur.revision_id,cur.code)=(cv.currency_catalog_id,cv.currency_revision_id,cv.currency_code)
 JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(cv.quantity_catalog_id,cv.quantity_revision_id,cv.quantity_code)
 JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
 LEFT JOIN accounting.book_coverage_acceptances a ON(a.catalog_id,a.coverage_id)=(catalog,cv.id)
  AND a.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,a.publication_order,bound.market_context_id,false)
 LEFT JOIN accounting.book_coverage_withdrawals w ON(w.catalog_id,w.coverage_id)=(catalog,cv.id)
  AND w.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,w.publication_order,bound.market_context_id,false)
 LEFT JOIN security.workspace_memberships pm ON(pm.tenant_id,pm.workspace_id,pm.principal_id)=(bound.tenant_id,bound.workspace_id,cv.human_id)
 LEFT JOIN security.workspace_memberships am ON(am.tenant_id,am.workspace_id,am.principal_id)=(bound.tenant_id,bound.workspace_id,a.human_id)
 WHERE cv.catalog_id=catalog AND cv.effective_at<=bound.trading_as_of
  AND trading.crude_parcel_known(catalog,cv.publication_order,bound.market_context_id,false)
  AND security.reference_access(cv.currency_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(cv.currency_catalog_id,cv.currency_revision_id) IS TRUE
  AND security.reference_access(cv.quantity_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(cv.quantity_catalog_id,cv.quantity_revision_id) IS TRUE;

 SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'revision',x.revision,'name',x.name) ORDER BY x.name,x.id),'[]') INTO legal_entities
 FROM(
  SELECT DISTINCT ON(le.id) le.id,le.revision,le.name FROM trading.legal_entities le
  WHERE le.catalog_id=catalog AND le.effective_at<=bound.trading_as_of
   AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false)
  ORDER BY le.id,le.revision DESC
 ) x;

 SELECT coalesce(jsonb_agg(jsonb_build_object('id',tb.id,'name',tb.name) ORDER BY tb.name,tb.id),'[]') INTO trading_books
 FROM trading.books tb
 WHERE tb.catalog_id=catalog AND tb.effective_at<=bound.trading_as_of
  AND trading.crude_parcel_known(catalog,tb.publication_order,bound.market_context_id,false);

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'catalogId',cur.catalog_id,'revisionId',cur.revision_id,'code',cur.code,
  'displayCode',cur.display_code,'name',cur.name,'minorUnits',cur.display_minor_units
 ) ORDER BY cur.display_code,cur.code,cur.catalog_id,cur.revision_id),'[]') INTO currencies
 FROM ref_data.currencies cur
 WHERE security.reference_access(cur.catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(cur.catalog_id,cur.revision_id) IS TRUE;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'catalogId',q.catalog_id,'revisionId',q.revision_id,'code',q.quantity_code,
  'unitCode',q.unit_code,'unitSymbol',q.symbol,'label',q.grade_names
 ) ORDER BY q.symbol,q.quantity_code,q.catalog_id,q.revision_id),'[]') INTO quantity_specs
 FROM(
  SELECT g.catalog_id,g.revision_id,g.quantity_code,qs.unit_code,u.symbol,
   string_agg(DISTINCT g.name,', ' ORDER BY g.name) AS grade_names
  FROM ref_data.crude_grades g
  JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(g.catalog_id,g.revision_id,g.quantity_code)
  JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
  WHERE security.reference_access(g.catalog_id,'ReadMarketData') IS TRUE
   AND security.reference_version_visible(g.catalog_id,g.revision_id) IS TRUE
  GROUP BY g.catalog_id,g.revision_id,g.quantity_code,qs.unit_code,u.symbol
 ) q;

 SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'revision',x.revision,'name',x.name) ORDER BY x.name,x.id),'[]') INTO suppliers
 FROM(
  SELECT DISTINCT ON(cp.id) cp.id,cp.revision,cp.name FROM trading.counterparties cp
  WHERE cp.catalog_id=catalog AND cp.effective_at<=bound.trading_as_of
   AND trading.crude_parcel_known(catalog,cp.publication_order,bound.market_context_id,false)
  ORDER BY cp.id,cp.revision DESC
 ) x;

 IF parcel IS NOT NULL THEN
  PERFORM accounting.require_crude_cost_parcel_access(catalog,parcel,false);
  SELECT * INTO STRICT p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,parcel);
  state_ver=trading.crude_parcel_state_version(catalog,parcel,bound.market_context_id,bound.trading_as_of,false);
  SELECT * INTO e FROM trading.crude_parcel_cost_enrollments x WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel)
   AND x.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,false);

  IF e.id IS NULL THEN
   SELECT * INTO latest_plan FROM trading.crude_parcel_allocation_plans x
   WHERE(x.catalog_id,x.parcel_id)=(catalog,parcel) AND x.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,false)
   ORDER BY x.revision DESC LIMIT 1;

   IF latest_plan.id IS NOT NULL THEN
    PERFORM accounting.require_parcel_finance_sources(catalog,parcel,latest_plan.id);
   END IF;

   SELECT count(*) INTO split_count FROM trading.crude_parcel_splits sp
   WHERE(sp.catalog_id,sp.parent_parcel_id)=(catalog,parcel) AND sp.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,sp.publication_order,bound.market_context_id,false);

   IF p.parent_parcel_id IS NOT NULL OR split_count>0 THEN
    parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
     'enrollmentCandidate',jsonb_build_object('eligible',false,'reason','Split parent or daughter parcels are outside the first operational cost profile.'));
   ELSIF latest_plan.id IS NULL OR latest_plan.kind<>'allocate' THEN
    parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
     'enrollmentCandidate',jsonb_build_object('eligible',false,'reason','Record an active parcel allocation plan fulfilled by one whole owned receipt before enrolling.'));
   ELSE
    SELECT count(*) INTO supply_count FROM trading.crude_parcel_allocations a
    WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,latest_plan.id,'supply');

    SELECT a.ordinal AS supply_ordinal,f.native_event_id AS receipt_id,v.business_key AS receipt_key,
     r.trade_id AS purchase_trade_id,r.quantity AS receipt_quantity,ctr.quantity AS trade_quantity,
     ctr.direction AS trade_direction,ctr.legal_entity_id AS trade_le_id,ctr.legal_entity_revision AS trade_le_rev,
     r.disposition,r.title_transferred,
     ctr.book_id AS trading_book_id,tb.name AS trading_book_name,
     i.profile AS instrument_profile,i.fixed_price,i.consideration_direction,i.handling_fee,
     quote.multiplier AS quote_multiplier,quote.catalog_id AS quote_cur_cat,quote.revision_id AS quote_cur_rev,quote.currency_code AS quote_cur_code,
     EXISTS(SELECT 1 FROM trading.crude_receipts sr JOIN trading.crude_operational_events sv ON(sv.catalog_id,sv.id)=(sr.catalog_id,sr.id)
      WHERE(sr.catalog_id,sr.previous_id)=(catalog,r.id) AND sv.effective_at<=bound.trading_as_of
       AND trading.crude_parcel_known(catalog,sv.publication_order,bound.market_context_id,false)) AS superseded,
     coalesce((SELECT 'TR-'||lpad(tr.reference_number::text,6,'0') FROM trading.trade_references tr WHERE(tr.catalog_id,tr.trade_id)=(catalog,r.trade_id)),r.trade_id::text) AS purchase_ref,
     u.symbol AS unit_symbol
    INTO supply_row
    FROM trading.crude_parcel_allocations a
    JOIN trading.crude_parcel_fulfillments f ON(f.catalog_id,f.plan_id,f.ordinal)=(a.catalog_id,a.plan_id,a.ordinal)
     AND f.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,f.publication_order,bound.market_context_id,false)
    JOIN trading.crude_receipts r ON(r.catalog_id,r.id)=(catalog,f.native_event_id)
    JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(catalog,r.id)
     AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false)
    JOIN trading.crude_trade_revisions ctr ON(ctr.catalog_id,ctr.trade_id,ctr.revision)=(catalog,r.trade_id,1)
    JOIN trading.books tb ON(tb.catalog_id,tb.id)=(catalog,ctr.book_id)
     AND tb.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,tb.publication_order,bound.market_context_id,false)
    JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(catalog,ctr.instrument_id)
    JOIN market_data.crude_valuation_assignments va ON(va.catalog_id,va.revision_id,va.code)=(catalog,i.definition_revision_id,i.assignment_code)
    JOIN market_data.curves curve ON(curve.catalog_id,curve.revision_id,curve.code)=(catalog,i.definition_revision_id,va.curve_code)
    JOIN ref_data.quote_specifications quote ON(quote.catalog_id,quote.revision_id,quote.code)=(va.reference_catalog_id,va.reference_revision_id,curve.quote_code)
    JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.quantity_code)
    JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
    WHERE(a.catalog_id,a.plan_id,a.allocation_role)=(catalog,latest_plan.id,'supply')
    ORDER BY a.ordinal LIMIT 1;

    IF supply_count<>1 OR supply_row.receipt_id IS NULL THEN
     parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
      'enrollmentCandidate',jsonb_build_object('eligible',false,'reason','Fulfill exactly one whole supply line with a native owned receipt before enrolling.'));
    ELSIF supply_row.disposition<>'owned_inventory' OR NOT supply_row.title_transferred THEN
     parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
      'enrollmentCandidate',jsonb_build_object('eligible',false,'reason','Cost enrollment requires a title-confirmed owned-inventory receipt.'));
    ELSIF supply_row.superseded OR supply_row.receipt_quantity<>supply_row.trade_quantity OR supply_row.trade_direction<>1
     OR supply_row.instrument_profile<>'physical_crude_standard_volume_v1' OR supply_row.fixed_price<=0
     OR supply_row.consideration_direction<>-1 OR supply_row.handling_fee IS NOT NULL OR supply_row.quote_multiplier<>1 THEN
     parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
      'enrollmentCandidate',jsonb_build_object('eligible',false,'reason','Cost enrollment requires one unsuperseded whole fixed-price purchase receipt with unit quote multiplier and no handling fee.'));
    ELSE
     SELECT count(*) INTO dispatch_count FROM trading.crude_dispatches d
     JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(d.catalog_id,d.id)
     WHERE(d.catalog_id,d.receipt_id)=(catalog,supply_row.receipt_id)
      AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false);

     SELECT count(*) INTO unlinked_res_count FROM trading.crude_inventory_allocations ia
     JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(ia.catalog_id,ia.id)
     WHERE(ia.catalog_id,ia.receipt_id)=(catalog,supply_row.receipt_id)
      AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false)
      AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_fulfillments pf
       WHERE(pf.catalog_id,pf.plan_id,pf.native_event_id)=(catalog,latest_plan.id,ia.id)
        AND pf.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,pf.publication_order,bound.market_context_id,false));

     SELECT coalesce(jsonb_agg(cv.id ORDER BY cv.effective_at DESC,cv.id),'[]') INTO matching_coverages
     FROM accounting.book_coverage_revisions cv
     JOIN accounting.books b ON(b.catalog_id,b.id)=(cv.catalog_id,cv.book_id)
     JOIN accounting.book_coverage_acceptances a ON(a.catalog_id,a.coverage_id)=(catalog,cv.id)
      AND a.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,a.publication_order,bound.market_context_id,false)
     WHERE cv.catalog_id=catalog AND cv.effective_at<=bound.trading_as_of
      AND trading.crude_parcel_known(catalog,cv.publication_order,bound.market_context_id,false)
      AND security.reference_access(cv.currency_catalog_id,'ReadMarketData') IS TRUE
      AND security.reference_version_visible(cv.currency_catalog_id,cv.currency_revision_id) IS TRUE
      AND security.reference_access(cv.quantity_catalog_id,'ReadMarketData') IS TRUE
      AND security.reference_version_visible(cv.quantity_catalog_id,cv.quantity_revision_id) IS TRUE
      AND (b.legal_entity_id,b.legal_entity_revision)=(p.legal_entity_id,p.legal_entity_revision)
      AND (b.legal_entity_id,b.legal_entity_revision)=(supply_row.trade_le_id,supply_row.trade_le_rev)
      AND cv.trading_book_id=supply_row.trading_book_id
      AND (cv.currency_catalog_id,cv.currency_revision_id,cv.currency_code)=(supply_row.quote_cur_cat,supply_row.quote_cur_rev,supply_row.quote_cur_code)
      AND (cv.quantity_catalog_id,cv.quantity_revision_id,cv.quantity_code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.quantity_code)
      AND NOT EXISTS(SELECT 1 FROM accounting.book_coverage_withdrawals w WHERE(w.catalog_id,w.coverage_id)=(catalog,cv.id)
       AND w.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,w.publication_order,bound.market_context_id,false));

     parcel_view=jsonb_build_object('enrolled',false,'stateVersion',state_ver,
      'enrollmentCandidate',jsonb_build_object(
       'eligible',dispatch_count=0 AND unlinked_res_count=0 AND jsonb_array_length(matching_coverages)>0,
       'reason',CASE
        WHEN dispatch_count>0 THEN 'Preexisting dispatches are already recorded on this receipt; enroll before the first dispatch.'
        WHEN unlinked_res_count>0 THEN 'Link all existing native reservations into the active parcel allocation plan before enrolling.'
        WHEN jsonb_array_length(matching_coverages)=0 THEN 'Accept an accounting book coverage for this legal entity, trading book, currency and quantity basis before enrolling.'
        ELSE NULL END,
       'planId',latest_plan.id,
       'supplyOrdinal',supply_row.supply_ordinal,
       'receiptId',supply_row.receipt_id,
       'receiptKey',supply_row.receipt_key,
       'purchaseTradeId',supply_row.purchase_trade_id,
       'purchaseTradeReference',supply_row.purchase_ref,
       'tradingBookId',supply_row.trading_book_id,
       'tradingBookName',supply_row.trading_book_name,
       'quantity',trim_scale(supply_row.receipt_quantity)::text,
       'unitSymbol',supply_row.unit_symbol,
       'matchingCoverageIds',matching_coverages
      ));
    END IF;
   END IF;
  ELSE
   PERFORM accounting.require_coverage_sources(catalog,e.coverage_id);
   PERFORM accounting.require_parcel_finance_sources(catalog,parcel,e.plan_id);
   SELECT * INTO STRICT c FROM accounting.book_coverage_revisions x WHERE(x.catalog_id,x.id)=(catalog,e.coverage_id);
   FOR plan_check IN SELECT DISTINCT d.plan_id FROM accounting.crude_cost_determinations d
    WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND d.plan_id<>e.plan_id
     AND d.effective_at<=bound.trading_as_of
     AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false)
   LOOP
    PERFORM accounting.require_parcel_finance_sources(catalog,parcel,plan_check);
   END LOOP;
   FOR claim_row IN SELECT DISTINCT l.supplier_id,l.supplier_revision FROM accounting.crude_freight_claims l
    WHERE(l.catalog_id,l.enrollment_id)=(catalog,e.id)
     AND EXISTS(SELECT 1 FROM accounting.crude_freight_revisions r
      WHERE(r.catalog_id,r.claim_id)=(l.catalog_id,l.id)
       AND r.effective_at<=bound.trading_as_of
       AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,false))
   LOOP
    PERFORM accounting.crude_cost_supplier(catalog,claim_row.supplier_id,claim_row.supplier_revision,false);
   END LOOP;

   IF (SELECT count(*) FROM(SELECT 1 FROM trading.crude_parcel_cost_dispatches d
     JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(d.catalog_id,d.dispatch_id)
     WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND v.effective_at<=bound.trading_as_of
      AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
    OR (SELECT count(*) FROM(SELECT 1 FROM trading.crude_invoices i
     JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(i.catalog_id,i.id)
     WHERE(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(catalog,e.receipt_id,e.purchase_trade_id,1)
      AND v.effective_at<=bound.trading_as_of
      AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false) LIMIT 10001) b)>10000
   THEN RAISE EXCEPTION 'crude_cost_budget';END IF;

   SELECT v.business_key INTO STRICT receipt_key FROM trading.crude_operational_events v WHERE(v.catalog_id,v.id)=(catalog,e.receipt_id);
   SELECT coalesce((SELECT 'TR-'||lpad(tr.reference_number::text,6,'0') FROM trading.trade_references tr WHERE(tr.catalog_id,tr.trade_id)=(catalog,e.purchase_trade_id)),e.purchase_trade_id::text) INTO purchase_ref;
   SELECT tb.name INTO STRICT book_name FROM trading.books tb WHERE(tb.catalog_id,tb.id)=(catalog,e.trading_book_id);
   SELECT cur.display_code INTO STRICT currency_display FROM ref_data.currencies cur WHERE(cur.catalog_id,cur.revision_id,cur.code)=(c.currency_catalog_id,c.currency_revision_id,c.currency_code);
   SELECT u.symbol INTO STRICT unit_symbol FROM ref_data.quantity_specifications qs JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
   WHERE(qs.catalog_id,qs.revision_id,qs.code)=(c.quantity_catalog_id,c.quantity_revision_id,c.quantity_code);

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'dispatchId',d.dispatch_id,'ordinal',d.ordinal,'businessKey',v.business_key,
    'saleTradeId',d.sale_trade_id,'saleRevision',d.sale_revision,
    'saleTradeReference',coalesce((SELECT 'TR-'||lpad(tr.reference_number::text,6,'0') FROM trading.trade_references tr WHERE(tr.catalog_id,tr.trade_id)=(catalog,d.sale_trade_id)),d.sale_trade_id::text),
    'quantity',trim_scale(n.quantity)::text,
    'effectiveAt',to_char(v.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
   ) ORDER BY d.ordinal),'[]'),coalesce(sum(n.quantity),0)
   INTO dispatches,dispatched_qty
   FROM trading.crude_parcel_cost_dispatches d
   JOIN trading.crude_dispatches n ON(n.catalog_id,n.id)=(d.catalog_id,d.dispatch_id)
   JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(d.catalog_id,d.dispatch_id)
   WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND v.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false);

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'invoiceId',i.id,'businessKey',v.business_key,'amount',trim_scale(i.amount)::text,
    'direction',i.direction,'currencyCode',i.currency_code,'currencyDisplayCode',coalesce(icur.display_code,upper(i.currency_code)),
    'effectiveAt',to_char(v.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'dueDate',to_char(i.due_at AT TIME ZONE 'UTC','YYYY-MM-DD')
   ) ORDER BY i.ordinal),'[]') INTO active_invoices
   FROM trading.crude_invoices i
   JOIN trading.crude_operational_events v ON(v.catalog_id,v.id)=(i.catalog_id,i.id)
   LEFT JOIN ref_data.currencies icur ON(icur.catalog_id,icur.revision_id,icur.code)=(i.reference_catalog_id,i.reference_revision_id,i.currency_code)
    AND security.reference_access(icur.catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(icur.catalog_id,icur.revision_id) IS TRUE
   WHERE(i.catalog_id,i.receipt_id,i.trade_id,i.slot)=(catalog,e.receipt_id,e.purchase_trade_id,1)
    AND v.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,v.publication_order,bound.market_context_id,false)
    AND NOT EXISTS(SELECT 1 FROM trading.crude_invoice_voids w
     JOIN trading.crude_operational_events wv ON(wv.catalog_id,wv.id)=(w.catalog_id,w.id)
     WHERE(w.catalog_id,w.invoice_id)=(catalog,i.id) AND wv.effective_at<=bound.trading_as_of
      AND trading.crude_parcel_known(catalog,wv.publication_order,bound.market_context_id,false));

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'supplierId',l.supplier_id,'supplierRevision',l.supplier_revision,'name',cp.name
   ) ORDER BY l.supplier_id,l.supplier_revision),'[]') INTO claim_suppliers
   FROM(SELECT DISTINCT l.supplier_id,l.supplier_revision FROM accounting.crude_freight_claims l
    WHERE(l.catalog_id,l.enrollment_id)=(catalog,e.id)
     AND EXISTS(SELECT 1 FROM accounting.crude_freight_revisions r
      WHERE(r.catalog_id,r.claim_id)=(l.catalog_id,l.id)
       AND r.effective_at<=bound.trading_as_of
       AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,false))) l
   JOIN trading.counterparties cp ON(cp.catalog_id,cp.id,cp.revision)=(catalog,l.supplier_id,l.supplier_revision);

   SELECT count(*) INTO determination_count FROM accounting.crude_cost_determinations d
   WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND d.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false);

   SELECT count(*) INTO statements_total
   FROM accounting.crude_cost_statements s
   JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(s.catalog_id,s.determination_id)
   WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id)
    AND s.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,s.publication_order,bound.market_context_id,false)
    AND d.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false);

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'statementId',x.statement_id,'determinationId',x.determination_id,'determinationRevision',x.determination_revision,
    'complete',x.complete,'total',x.total,'remainingCost',x.remaining_cost,'evidence',x.evidence,
    'effectiveAt',x.effective_at,'sourceKnownAt',x.source_known_at,'statementKnownAt',x.statement_known_at,
    'hasFreightAdjustment',x.has_adj
   ) ORDER BY x.determination_revision DESC,x.raw_eff DESC,x.statement_id),'[]') INTO statements
   FROM(
    SELECT s.id AS statement_id,d.id AS determination_id,d.revision AS determination_revision,
     (d.result->>'complete')::boolean AS complete,d.result->>'total' AS total,d.result->>'remainingCost' AS remaining_cost,
     s.evidence,s.effective_at AS raw_eff,
     to_char(d.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"') AS effective_at,
     to_char(d.source_known_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"') AS source_known_at,
     to_char(sk.known_from AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"') AS statement_known_at,
     EXISTS(SELECT 1 FROM accounting.crude_freight_adjustments fa WHERE(fa.catalog_id,fa.determination_id)=(catalog,d.id)) AS has_adj
    FROM accounting.crude_cost_statements s
    JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(s.catalog_id,s.determination_id)
    LEFT JOIN trading.knowledge_receipts sk ON(sk.catalog_id,sk.publication_order)=(s.catalog_id,s.publication_order)
    WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id)
     AND s.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,s.publication_order,bound.market_context_id,false)
     AND d.effective_at<=bound.trading_as_of AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false)
    ORDER BY d.revision DESC,s.effective_at DESC,s.id LIMIT 200
   ) x;

   SELECT * INTO head FROM accounting.crude_cost_determinations d
   WHERE(d.catalog_id,d.enrollment_id)=(catalog,e.id) AND d.effective_at<=bound.trading_as_of
    AND trading.crude_parcel_known(catalog,d.publication_order,bound.market_context_id,false)
   ORDER BY d.revision DESC LIMIT 1;

   IF head.id IS NOT NULL THEN
    SELECT count(*) INTO freight_adjustments_total
    FROM accounting.crude_freight_adjustments a
    JOIN accounting.crude_cost_determinations ad ON(ad.catalog_id,ad.id)=(a.catalog_id,a.determination_id)
    WHERE(a.catalog_id,a.enrollment_id)=(catalog,e.id)
     AND ad.revision<=head.revision AND ad.effective_at<=head.effective_at AND ad.publication_order<=head.publication_order;

    SELECT coalesce(jsonb_agg(x.entry ORDER BY x.rev),'[]') INTO freight_adjustments
    FROM(
     SELECT ad.revision AS rev,jsonb_build_object(
      'determinationId',a.determination_id,'determinationRevision',ad.revision,'componentId',a.claim_id,
      'claimKey',l.claim_key,'serviceKey',l.service_key,'supplierId',l.supplier_id,'supplierRevision',l.supplier_revision,
      'serviceFrom',to_char(l.service_from AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'serviceTo',to_char(l.service_to AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'previousRevisionId',a.previous_revision_id,'revisionId',a.revision_id,
      'previousRevision',prev.revision,'revision',repl.revision,
      'previousState',prev.state,'state',repl.state,'cause',repl.cause,'reason',repl.reason,
      'documentKey',repl.document_key,'documentRevision',repl.document_revision,'lineKey',repl.line_key,
      'documentDate',to_char(repl.document_date,'YYYY-MM-DD'),
      'effectiveAt',to_char(a.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'knownAt',to_char(k.known_from AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'previousAmount',trim_scale(a.previous_amount)::text,'amount',trim_scale(a.replacement_amount)::text,'total',trim_scale(a.total_delta)::text,
      'dispatchedDelta',trim_scale(a.total_delta-a.remaining_cost_delta)::text,
      'previousRemainingCost',trim_scale(a.previous_remaining_cost)::text,'remainingCost',trim_scale(a.replacement_remaining_cost)::text,
      'remainingCostDelta',trim_scale(a.remaining_cost_delta)::text
     ) AS entry
     FROM accounting.crude_freight_adjustments a
     JOIN accounting.crude_cost_determinations ad ON(ad.catalog_id,ad.id)=(a.catalog_id,a.determination_id)
     JOIN accounting.crude_freight_claims l ON(l.catalog_id,l.id)=(a.catalog_id,a.claim_id)
     JOIN accounting.crude_freight_revisions prev ON(prev.catalog_id,prev.id)=(a.catalog_id,a.previous_revision_id)
     JOIN accounting.crude_freight_revisions repl ON(repl.catalog_id,repl.id)=(a.catalog_id,a.revision_id)
     LEFT JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(a.catalog_id,a.publication_order)
     WHERE(a.catalog_id,a.enrollment_id)=(catalog,e.id)
      AND ad.revision<=head.revision AND ad.effective_at<=head.effective_at AND ad.publication_order<=head.publication_order
     ORDER BY ad.revision DESC LIMIT 200
    ) x;
   ELSE
    freight_adjustments_total=0;
    freight_adjustments='[]'::jsonb;
   END IF;

   parcel_view=jsonb_build_object(
    'enrolled',true,'stateVersion',state_ver,
    'enrollmentId',e.id,'coverageId',e.coverage_id,'accountingBookId',e.accounting_book_id,
    'receiptId',e.receipt_id,'receiptKey',receipt_key,
    'purchaseTradeId',e.purchase_trade_id,'purchaseTradeReference',purchase_ref,
    'tradingBookId',e.trading_book_id,'tradingBookName',book_name,
    'currencyCode',c.currency_code,'currencyDisplayCode',currency_display,'unitSymbol',unit_symbol,
    'receiptQuantity',trim_scale(e.quantity)::text,'dispatchedQuantity',trim_scale(dispatched_qty)::text,
    'enrolledAt',to_char(e.effective_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'dispatches',dispatches,'activeInvoices',active_invoices,'claimSuppliers',claim_suppliers,
    'determinationCount',determination_count,
    'statementsTotal',statements_total,'statementsHasMore',statements_total>200,'statements',statements,
    'freightAdjustmentsTotal',freight_adjustments_total,'freightAdjustmentsHasMore',freight_adjustments_total>200,'freightAdjustments',freight_adjustments
   );
  END IF;
 END IF;

 result=jsonb_build_object(
  'capabilities',jsonb_build_object(
   'proposeBook',can_propose,'approveBook',can_approve,'enroll',can_enroll,'recordCosts',can_record
  ),
  'coverages',coverages,
  'choices',jsonb_build_object(
   'legalEntities',legal_entities,
   'tradingBooks',trading_books,
   'currencies',currencies,
   'quantitySpecifications',quantity_specs,
   'suppliers',suppliers
  ),
  'parcel',parcel_view
 );
 IF octet_length(result::text)>16777216 THEN RAISE EXCEPTION 'crude_cost_budget';END IF;
 PERFORM security.require_crude_cost_commit(catalog,'ReadParcelCosts',deadline);
 RETURN result;
END$$;

ALTER FUNCTION security.read_crude_cost_workspace(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_crude_cost_workspace(uuid,uuid) FROM PUBLIC,openetrm_runtime;
GRANT EXECUTE ON FUNCTION security.read_crude_cost_workspace(uuid,uuid) TO openetrm_runtime;
COMMIT;
