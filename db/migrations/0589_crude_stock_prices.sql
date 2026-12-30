-- module: crude
-- The published price that values the barrels one book has in store at one tank (D658).
-- Accepted barrels are worth a market price, but nothing said which one: the purchase's own price month can end while
-- the oil is still in the tank. A person who runs valuations now names the price for each book, grade and custody point.
--
-- A price can only be one already published for that exact grade and custody point, and one of its contracts that has not
-- expired. It holds until someone names another. It expires with its contract or when its published definition ends,
-- whichever comes first; an expired price values nothing and never rolls forward. Each choice is a new revision with its
-- own effective and knowledge time, so an earlier view keeps the price it had. A choice keeps the barrels that were in
-- store at the close it was made on, and the value change it caused there, apart from any price move.
--
-- Existing receipts, trades and their valuations before delivery do not change.
-- Current consumers: CrudeStockPriceStore, for the Blotter, portfolio risk and the barrels in store.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.crude_stock_prices (
 catalog_id uuid NOT NULL,id uuid NOT NULL,book_id uuid NOT NULL,delivery_catalog_id uuid NOT NULL,
 grade_code ref_data.code NOT NULL,facility_code ref_data.code NOT NULL,custody_point_code ref_data.code NOT NULL,
 revision integer NOT NULL CHECK(revision>0),previous_id uuid,
 definition_revision_id uuid NOT NULL,assignment_code ref_data.code NOT NULL,contract_id uuid NOT NULL,
 effective_at ref_data.instant NOT NULL,evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500),
 measured_at ref_data.instant NOT NULL,quantity ref_data.exact_number NOT NULL CHECK(quantity>=0),price_basis_change numeric,
 context_id uuid NOT NULL,actor_id uuid NOT NULL REFERENCES security.principals(id),chosen_by text NOT NULL,publication_order integer NOT NULL,
 input_business_on date,input_known_at timestamptz,input_system_id text,input_timeline integer,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,delivery_catalog_id,grade_code,facility_code,custody_point_code,revision),
 CHECK((revision=1)=(previous_id IS NULL)),CHECK(price_basis_change IS NULL OR previous_id IS NOT NULL),CHECK(effective_at<=measured_at),
 CHECK(input_business_on IS NOT NULL AND input_known_at IS NOT NULL AND input_system_id IS NOT NULL AND input_timeline IS NOT NULL
  AND isfinite(input_business_on) AND isfinite(input_known_at) AND input_timeline>0
  AND context_id=security.workspace_context_id(catalog_id,input_business_on,input_known_at)),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,previous_id) REFERENCES trading.crude_stock_prices(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id,assignment_code) REFERENCES market_data.crude_valuation_assignments(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,definition_revision_id,contract_id) REFERENCES market_data.contracts(catalog_id,revision_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
-- A retried command receives its first outcome.
CREATE TABLE trading.crude_stock_price_commands (
 catalog_id uuid NOT NULL,operation_id uuid NOT NULL,price_id uuid NOT NULL,actor_id uuid NOT NULL REFERENCES security.principals(id),
 request jsonb NOT NULL CHECK(pg_column_size(request)<=16384),outcome jsonb NOT NULL,
 PRIMARY KEY(catalog_id,operation_id),FOREIGN KEY(catalog_id,price_id) REFERENCES trading.crude_stock_prices(catalog_id,id)
);
DO $$DECLARE table_name text;BEGIN
 FOREACH table_name IN ARRAY ARRAY['crude_stock_prices','crude_stock_price_commands'] LOOP
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',table_name);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',table_name);
  EXECUTE format('CREATE POLICY owner_access ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',table_name);
  EXECUTE format('GRANT SELECT,INSERT ON trading.%I TO openetrm_security_owner',table_name);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',table_name);
 END LOOP;
END$$;
CREATE TRIGGER aaa_input_read_inputs BEFORE INSERT OR UPDATE OF context_id,input_business_on,input_known_at,input_system_id,input_timeline
 ON trading.crude_stock_prices FOR EACH ROW EXECUTE FUNCTION security.record_owner_read_inputs('catalog_id','context_id','input');

-- When one published price stops: with its contract, or at the end of the day before its definition ends.
CREATE FUNCTION market_data.crude_price_expiry(catalog uuid,definition uuid,contract uuid) RETURNS timestamptz
LANGUAGE sql STABLE SET search_path=pg_catalog AS $function$
 SELECT least(k.expiry_at,d.effective_to::timestamp AT TIME ZONE 'UTC') FROM market_data.contracts k
  JOIN market_data.revision_periods d ON(d.catalog_id,d.revision_id)=(k.catalog_id,k.revision_id)
  WHERE(k.catalog_id,k.revision_id,k.id)=(catalog,definition,contract)
$function$;

CREATE FUNCTION security.crude_stock_price_status(catalog uuid,operation uuid,payload jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $function$
DECLARE old trading.crude_stock_price_commands;actor uuid;
BEGIN
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.trading_access(catalog,'RunValuation') IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_stock_price_denied' USING ERRCODE='42501';END IF;
 SELECT actor_id INTO actor FROM security.request_contexts
  WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 SELECT * INTO old FROM trading.crude_stock_price_commands WHERE(catalog_id,operation_id)=(catalog,operation);
 IF NOT FOUND OR(old.actor_id IS DISTINCT FROM actor AND payload IS NULL) THEN RETURN jsonb_build_object('found',false);END IF;
 IF old.actor_id IS DISTINCT FROM actor OR(payload IS NOT NULL AND old.request IS DISTINCT FROM payload)
 THEN RAISE EXCEPTION 'crude_stock_price_conflict';END IF;
 RETURN old.outcome;
END$function$;

-- The caller supplies the barrels in store and the value change, both measured at the selected close. The person saw that
-- quantity, so a receipt or dispatch recorded since then refuses the choice instead of keeping a figure nobody saw.
CREATE FUNCTION security.record_crude_stock_price(catalog uuid,body jsonb,as_of timestamptz,context uuid,stored numeric,change numeric) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $function$
DECLARE names constant text[]=ARRAY['context','operationId','bookId','deliveryCatalogId','gradeCode','facilityCode','custodyPointCode',
  'definitionRevisionId','assignmentCode','contractId','effectiveAt','expectedPreviousId','expectedQuantity','evidence'];
 operation uuid;book uuid;place uuid;definition uuid;contract uuid;at_time timestamptz;applies date;expires timestamptz;
 head trading.crude_stock_prices;outcome jsonb;actor uuid;person text;publication integer;identity uuid=gen_random_uuid();
BEGIN
 outcome=security.crude_stock_price_status(catalog,(body->>'operationId')::uuid,body);
 IF outcome?'priceId' THEN RETURN outcome;END IF;
 IF NOT security.current_write_context() THEN RAISE EXCEPTION 'historical_read_only';END IF;
 PERFORM security.lock_workspace(730849102,catalog);
 outcome=security.crude_stock_price_status(catalog,(body->>'operationId')::uuid,body);
 IF outcome?'priceId' THEN RETURN outcome;END IF;
 IF pg_column_size(body)>16384 OR jsonb_typeof(body)<>'object' OR NOT body?&names OR EXISTS(SELECT 1 FROM jsonb_object_keys(body) k WHERE NOT k=ANY(names))
 OR body#>>'{context,knowledgeMode}' IS DISTINCT FROM 'current' OR body#>>'{context,contextId}' IS NOT NULL
 OR body->>'effectiveAt' IS NULL OR body->>'effectiveAt' !~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,6})?Z$'
 OR body->>'expectedQuantity' IS NULL OR body->>'expectedQuantity' !~ '^\d+(\.\d+)?$'
 OR body->>'evidence' IS NULL OR length(btrim(body->>'evidence')) NOT BETWEEN 1 AND 500 OR as_of IS NULL
 OR stored IS NULL OR stored<0 OR NOT EXISTS(SELECT 1 FROM security.operation_knowledge t JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
  WHERE(t.catalog_id,t.id,t.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'crude_stock_price_input';END IF;
 operation=(body->>'operationId')::uuid;book=(body->>'bookId')::uuid;place=(body->>'deliveryCatalogId')::uuid;at_time=(body->>'effectiveAt')::timestamptz;
 definition=(body->>'definitionRevisionId')::uuid;contract=(body->>'contractId')::uuid;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
 OR NOT EXISTS(SELECT 1 FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,book)) THEN RAISE EXCEPTION 'crude_stock_price_input';END IF;
 -- The price must already be published for this exact grade and custody point, and its contract must belong to that price.
 SELECT d.effective_from,market_data.crude_price_expiry(catalog,definition,contract) INTO applies,expires FROM market_data.crude_valuation_assignments a
  JOIN market_data.curve_members m ON(m.catalog_id,m.revision_id,m.curve_code)=(a.catalog_id,a.revision_id,a.curve_code)
  JOIN market_data.revision_periods d ON(d.catalog_id,d.revision_id)=(a.catalog_id,a.revision_id)
  WHERE(a.catalog_id,a.revision_id,a.code,m.contract_id)=(catalog,definition,body->>'assignmentCode',contract)
  AND(a.delivery_catalog_id,a.grade_code,a.facility_code,a.custody_point_code)=(place,body->>'gradeCode',body->>'facilityCode',body->>'custodyPointCode')
  AND security.reference_access(a.reference_catalog_id,'ReadMarketData') AND(a.setup_id IS NULL OR security.crude_setup_visible(catalog,a.setup_id));
 IF NOT FOUND THEN RAISE EXCEPTION 'crude_stock_price_source';END IF;
 IF expires<=as_of THEN RAISE EXCEPTION 'crude_stock_price_expired';END IF;
 IF at_time>as_of OR(at_time AT TIME ZONE 'UTC')::date<applies THEN RAISE EXCEPTION 'crude_stock_price_start';END IF;
 SELECT * INTO head FROM trading.crude_stock_prices p WHERE(p.catalog_id,p.book_id,p.delivery_catalog_id,p.grade_code,p.facility_code,p.custody_point_code)
  =(catalog,book,place,body->>'gradeCode',body->>'facilityCode',body->>'custodyPointCode') ORDER BY p.revision DESC LIMIT 1;
 SELECT c.actor_id,m.display_name INTO STRICT actor,person FROM security.request_contexts c
  JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(c.tenant_id,c.workspace_id,c.actor_id)
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF head.id IS NOT NULL AND(head.definition_revision_id,head.assignment_code,head.contract_id,head.effective_at,head.evidence)
  =(definition,body->>'assignmentCode',contract,at_time,btrim(body->>'evidence')) THEN
  outcome=jsonb_build_object('operationId',operation,'priceId',head.id,'revision',head.revision,'unchanged',true);
 ELSE
  -- A close before the current choice does not show that choice, so reloading there could never clear a conflict.
  IF at_time<head.effective_at THEN RAISE EXCEPTION 'crude_stock_price_backdated';END IF;
  IF head.id IS DISTINCT FROM(body->>'expectedPreviousId')::uuid THEN RAISE EXCEPTION 'crude_stock_price_conflict';END IF;
  IF stored<>(body->>'expectedQuantity')::numeric OR EXISTS(SELECT 1 FROM trading.crude_operational_events e
   JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(e.catalog_id,context)
   JOIN trading.crude_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(e.catalog_id,e.trade_id,e.trade_revision)
   JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
   JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
   WHERE e.catalog_id=catalog AND e.publication_order>x.known_through AND e.kind IN('receipt','dispatch') AND e.effective_at<=as_of AND r.book_id=book
   AND(a.delivery_catalog_id,a.grade_code,a.facility_code,a.custody_point_code)=(place,body->>'gradeCode',body->>'facilityCode',body->>'custodyPointCode'))
  THEN RAISE EXCEPTION 'crude_stock_price_moved';END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
  INSERT INTO trading.crude_stock_prices(catalog_id,id,book_id,delivery_catalog_id,grade_code,facility_code,custody_point_code,revision,previous_id,
   definition_revision_id,assignment_code,contract_id,effective_at,evidence,measured_at,quantity,price_basis_change,context_id,actor_id,chosen_by,publication_order)
  VALUES(catalog,identity,book,place,body->>'gradeCode',body->>'facilityCode',body->>'custodyPointCode',coalesce(head.revision,0)+1,head.id,
   definition,body->>'assignmentCode',contract,at_time,btrim(body->>'evidence'),as_of,stored,CASE WHEN head.id IS NOT NULL THEN change END,context,actor,person,publication);
  outcome=jsonb_build_object('operationId',operation,'priceId',identity,'revision',coalesce(head.revision,0)+1,'unchanged',false);
 END IF;
 INSERT INTO trading.crude_stock_price_commands VALUES(catalog,operation,(outcome->>'priceId')::uuid,actor,body,outcome);
 IF security.trading_access(catalog,'RunValuation') IS NOT TRUE THEN RAISE EXCEPTION 'crude_stock_price_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
END$function$;

-- Every price named for these books that the bound view knows, newest last. The newest one of a place values its barrels.
-- A choice stays readable after its published definition ends: it then shows as expired, so that somebody can name the next.
CREATE FUNCTION security.read_crude_stock_prices(catalog uuid,books uuid[]) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $function$
DECLARE result jsonb;context uuid;complete boolean;
BEGIN
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 OR(pg_has_role(session_user,'openetrm_risk_worker','MEMBER') AND NOT risk.worker_read())
 THEN RAISE EXCEPTION 'No crude stock price authority' USING ERRCODE='42501';END IF;
 IF books IS NULL OR array_position(books,NULL) IS NOT NULL THEN RAISE EXCEPTION 'crude_stock_price_input';END IF;
 SELECT c.market_context_id INTO context FROM security.request_contexts c
 JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(c.market_catalog_id,c.market_context_id)
 JOIN security.operation_trading h ON(h.catalog_id,h.context_id)=(t.catalog_id,t.id)
 WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
 AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
 PERFORM security.require_trading_history(catalog,context);
 WITH known AS MATERIALIZED(
  SELECT p.* FROM trading.crude_stock_prices p WHERE p.catalog_id=catalog AND p.book_id=ANY(books)
  AND security.trading_visible(p.catalog_id,p.publication_order,p.effective_at)
 ), sources AS(
  SELECT p.id,a.reference_catalog_id,a.reference_revision_id,a.setup_id,a.curve_code,v.name curve_name,q.quantity_code,q.currency_code,
   k.delivery_from,k.delivery_to,market_data.crude_price_expiry(p.catalog_id,p.definition_revision_id,p.contract_id) expiry_at FROM known p
  JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(p.catalog_id,p.definition_revision_id,p.assignment_code)
  JOIN market_data.curves v ON(v.catalog_id,v.revision_id,v.code)=(a.catalog_id,a.revision_id,a.curve_code)
  JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(a.reference_catalog_id,a.reference_revision_id,v.quote_code)
  JOIN market_data.contracts k ON(k.catalog_id,k.revision_id,k.id)=(p.catalog_id,p.definition_revision_id,p.contract_id)
  WHERE security.reference_access(a.reference_catalog_id,'ReadMarketData') AND security.reference_access(a.delivery_catalog_id,'ReadMarketData')
 )
 SELECT(SELECT count(*) FROM known)=(SELECT count(*) FROM sources),
  coalesce((SELECT jsonb_agg((to_jsonb(p)-ARRAY['context_id','input_business_on','input_known_at','input_system_id','input_timeline','actor_id'])
   ||to_jsonb(s)||jsonb_build_object('quantity',trim_scale(p.quantity)::text,'price_basis_change',trim_scale(p.price_basis_change)::text)
   ORDER BY p.publication_order) FROM known p JOIN sources s ON s.id=p.id),'[]'::jsonb)
 INTO complete,result;
 IF complete IS NOT TRUE THEN RAISE EXCEPTION 'No complete visible crude stock price sources' USING ERRCODE='42501';END IF;
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 OR(pg_has_role(session_user,'openetrm_risk_worker','MEMBER') AND NOT risk.worker_read())
 THEN RAISE EXCEPTION 'Crude stock price authority expired' USING ERRCODE='42501';END IF;
 RETURN result;
END$function$;

ALTER FUNCTION market_data.crude_price_expiry(uuid,uuid,uuid) OWNER TO openetrm_security_owner;
ALTER FUNCTION security.crude_stock_price_status(uuid,uuid,jsonb) OWNER TO openetrm_security_owner;
ALTER FUNCTION security.record_crude_stock_price(uuid,jsonb,timestamptz,uuid,numeric,numeric) OWNER TO openetrm_security_owner;
ALTER FUNCTION security.read_crude_stock_prices(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.crude_price_expiry(uuid,uuid,uuid),security.crude_stock_price_status(uuid,uuid,jsonb),security.record_crude_stock_price(uuid,jsonb,timestamptz,uuid,numeric,numeric),
 security.read_crude_stock_prices(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.crude_price_expiry(uuid,uuid,uuid),security.crude_stock_price_status(uuid,uuid,jsonb),security.record_crude_stock_price(uuid,jsonb,timestamptz,uuid,numeric,numeric) TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION security.read_crude_stock_prices(uuid,uuid[]) TO openetrm_runtime,openetrm_risk_worker;

-- The page that shows the barrels and their prices is reported to the assistant like the other operating pages.
INSERT INTO assistant.prompt_panel_scopes(panel_kind,module_code) VALUES('crude_inventory','crude');
COMMIT;
