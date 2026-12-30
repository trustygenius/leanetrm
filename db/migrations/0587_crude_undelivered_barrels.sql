-- module: crude
-- What happens to barrels still undelivered when a crude delivery window ends (D658).
-- A receipt was only possible inside the booked window, so a short or late delivery could never be finished: the open
-- barrels stayed open for good. Two recorded facts now finish them. A release says that both sides agreed to end the
-- obligation for barrels not yet delivered, without compensation. A late receipt names the agreement to accept barrels
-- after the window. The booked quantity and window stay as they were.
--
-- Released, received and planned barrels draw on the same open quantity, so none can use a barrel another has used. A
-- parcel plan therefore holds its barrels until the plan is released, and a release leaves fewer barrels to plan. A
-- corrected release is a new revision under its own business key, down to zero when it should not have been recorded.
--
-- Existing receipts, sales, invoices and payments do not change.
-- Current consumers: CrudeReleaseStore, the crude operations reads and the value of started crude trades.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.crude_operational_events DROP CONSTRAINT crude_operational_events_kind_check;
ALTER TABLE trading.crude_operational_events ADD CONSTRAINT crude_operational_events_kind_check CHECK(kind IN(
 'receipt','allocation','dispatch','invoice','payment','payment_reversal','invoice_void','determination','document','indexed_payment','credit_application','release'));
ALTER TABLE trading.crude_receipts ADD COLUMN late_acceptance text CHECK(length(btrim(late_acceptance)) BETWEEN 1 AND 500);

CREATE TABLE trading.crude_releases (
 catalog_id uuid NOT NULL,id uuid NOT NULL,trade_id uuid NOT NULL,revision integer NOT NULL CHECK(revision>0),previous_id uuid,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>=0),policy text NOT NULL CHECK(policy='crude_release_without_compensation_v1'),
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,id,trade_id),UNIQUE(catalog_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),CHECK(revision>1 OR quantity>0),
 FOREIGN KEY(catalog_id,id,trade_id) REFERENCES trading.crude_operational_events(catalog_id,id,trade_id),
 FOREIGN KEY(catalog_id,previous_id,trade_id) REFERENCES trading.crude_releases(catalog_id,id,trade_id)
);
CREATE INDEX crude_releases_trade ON trading.crude_releases(catalog_id,trade_id);
ALTER TABLE trading.crude_releases ENABLE ROW LEVEL SECURITY;
ALTER TABLE trading.crude_releases FORCE ROW LEVEL SECURITY;
CREATE POLICY owner_access ON trading.crude_releases TO openetrm_security_owner USING(true) WITH CHECK(true);
GRANT SELECT,INSERT ON trading.crude_releases TO openetrm_security_owner;
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.crude_releases FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

-- Barrels of one trade that nobody will deliver any more: now, or as one context knows them.
CREATE FUNCTION trading.crude_released(catalog uuid,trade uuid,context uuid DEFAULT NULL,as_of timestamptz DEFAULT NULL,include_current_xact boolean DEFAULT false) RETURNS numeric
LANGUAGE sql STABLE SET search_path=pg_catalog AS $function$
 WITH known AS(SELECT l.id,l.previous_id,l.quantity FROM trading.crude_releases l JOIN trading.crude_operational_events e USING(catalog_id,id,trade_id)
  WHERE(l.catalog_id,l.trade_id)=(catalog,trade)
  AND(context IS NULL OR(trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of)))
 SELECT coalesce(sum(k.quantity),0) FROM known k WHERE NOT EXISTS(SELECT 1 FROM known y WHERE y.previous_id=k.id)
$function$;
-- Barrels of one trade that were received, that a sale has been promised from store or on receipt, or that a parcel plan
-- in force still has to move. A fulfilled plan line is already one of the first two.
CREATE FUNCTION trading.crude_committed(catalog uuid,trade uuid) RETURNS numeric
LANGUAGE sql STABLE SET search_path=pg_catalog AS $function$
 SELECT coalesce((SELECT sum(r.quantity) FROM trading.crude_receipts r WHERE r.catalog_id=catalog AND(r.trade_id=trade OR r.sale_trade_id=trade)
  AND NOT EXISTS(SELECT 1 FROM trading.crude_receipts y WHERE(y.catalog_id,y.previous_id)=(r.catalog_id,r.id))),0)
 +coalesce((SELECT sum(a.quantity) FROM trading.crude_inventory_allocations a WHERE(a.catalog_id,a.sale_trade_id)=(catalog,trade)),0)
 +coalesce((SELECT sum(l.quantity) FROM trading.crude_parcel_allocations l
  JOIN trading.crude_parcel_allocation_plans p ON(p.catalog_id,p.id)=(l.catalog_id,l.plan_id)
  WHERE(l.catalog_id,l.trade_id)=(catalog,trade) AND p.kind='allocate'
  AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_allocation_plans y WHERE(y.catalog_id,y.parcel_id)=(p.catalog_id,p.parcel_id) AND y.revision>p.revision)
  AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_fulfillments f WHERE(f.catalog_id,f.plan_id,f.ordinal)=(l.catalog_id,l.plan_id,l.ordinal))),0)
$function$;
-- Every writer of receipts and reservations passes here, whichever price its trade has.
CREATE FUNCTION trading.guard_crude_released_capacity() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $function$
DECLARE trade uuid;
BEGIN
 FOREACH trade IN ARRAY CASE TG_TABLE_NAME WHEN 'crude_receipts' THEN array_remove(ARRAY[NEW.trade_id,NEW.sale_trade_id],NULL) ELSE ARRAY[NEW.sale_trade_id] END LOOP
  IF EXISTS(SELECT 1 FROM trading.crude_releases l WHERE(l.catalog_id,l.trade_id)=(NEW.catalog_id,trade))
  AND trading.crude_committed(NEW.catalog_id,trade)+trading.crude_released(NEW.catalog_id,trade)>
   (SELECT r.quantity FROM trading.crude_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(NEW.catalog_id,trade) ORDER BY r.revision DESC LIMIT 1)
  THEN RAISE EXCEPTION 'crude_released_capacity';END IF;
 END LOOP;
 RETURN NULL;
END$function$;
CREATE TRIGGER released_capacity AFTER INSERT ON trading.crude_receipts FOR EACH ROW EXECUTE FUNCTION trading.guard_crude_released_capacity();
CREATE TRIGGER released_capacity AFTER INSERT ON trading.crude_inventory_allocations FOR EACH ROW EXECUTE FUNCTION trading.guard_crude_released_capacity();

-- The releases of one trade that the bound view knows. A corrected one stays listed and is no longer in force.
CREATE FUNCTION trading.crude_release_facts(catalog uuid,trade uuid) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog AS $function$
 WITH known AS(SELECT to_jsonb(e)||to_jsonb(l)||jsonb_build_object('quantity',trim_scale(l.quantity)::text) fact,l.id,l.previous_id,e.version
  FROM trading.crude_releases l JOIN trading.crude_operational_events e USING(catalog_id,id,trade_id)
  WHERE(l.catalog_id,l.trade_id)=(catalog,trade) AND security.trading_visible(e.catalog_id,e.publication_order,e.effective_at))
 SELECT coalesce(jsonb_agg(k.fact||jsonb_build_object('in_force',NOT EXISTS(SELECT 1 FROM known y WHERE y.previous_id=k.id)) ORDER BY k.version),'[]'::jsonb) FROM known k
$function$;

CREATE FUNCTION security.record_crude_release(catalog uuid,body jsonb,as_of timestamptz,context uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $function$
DECLARE names constant text[]=ARRAY['context','tradeId','expectedRevision','expectedVersion','operationId','businessKey','profile','effectiveAt','evidence','quantity','policy'];
 trade uuid=(body->>'tradeId')::uuid;operation uuid=(body->>'operationId')::uuid;at_time timestamptz;qty numeric;
 h trading.crude_trade_revisions;i trading.crude_instruments;prior trading.crude_releases;prior_event trading.crude_operational_events;
 version integer;publication integer;actor uuid;identity uuid=gen_random_uuid();payload jsonb=body||jsonb_build_object('commandKind','release');outcome jsonb;
BEGIN
 PERFORM security.require_crude_lifecycle(catalog,trade,true);PERFORM security.lock_workspace(730849102,catalog);PERFORM security.require_crude_lifecycle(catalog,trade,true);
 IF pg_column_size(body)>16384 OR jsonb_typeof(body)<>'object' OR NOT body?&names OR EXISTS(SELECT 1 FROM jsonb_object_keys(body) k WHERE NOT k=ANY(names))
 OR body#>>'{context,knowledgeMode}' IS DISTINCT FROM 'current' OR body#>>'{context,contextId}' IS NOT NULL
 OR body#>>'{context,convention}' IS DISTINCT FROM 'physical_crude_fixed_volume_v1' OR body->>'policy' IS DISTINCT FROM 'crude_release_without_compensation_v1'
 OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR jsonb_typeof(body->'expectedVersion') IS DISTINCT FROM 'number'
 OR body->>'effectiveAt' IS NULL OR body->>'effectiveAt' !~ '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,6})?Z$'
 OR body->>'quantity' IS NULL OR body->>'quantity' !~ '^\d+(\.\d+)?$' OR coalesce(length(btrim(body->>'businessKey')),0) NOT BETWEEN 1 AND 128 OR coalesce(length(btrim(body->>'evidence')),0) NOT BETWEEN 1 AND 500
 OR operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid OR as_of IS NULL
 OR NOT EXISTS(SELECT 1 FROM security.operation_knowledge t JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
  WHERE(t.catalog_id,t.id,t.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'crude_release_input';END IF;
 at_time=(body->>'effectiveAt')::timestamptz;qty=(body->>'quantity')::numeric;
 outcome=security.crude_lifecycle_status(catalog,operation,payload);IF outcome?'eventId' THEN RETURN outcome;END IF;
 outcome=NULL;
 SELECT * INTO h FROM trading.crude_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(catalog,trade) ORDER BY r.revision DESC LIMIT 1;
 SELECT * INTO i FROM trading.crude_instruments t WHERE(t.catalog_id,t.instrument_id)=(catalog,h.instrument_id);
 IF body->>'profile' IS DISTINCT FROM(CASE WHEN i.profile='physical_crude_monthly_assessment_v1' THEN 'crude_indexed_receipt_cash_v1'
  WHEN h.direction=-1 THEN 'physical_crude_sale_cash_v1' ELSE 'physical_crude_receipt_cash_v1' END)
 THEN RAISE EXCEPTION 'crude_lifecycle_profile';END IF;
 -- A trade whose terms the delivery records do not support takes no receipt, so it takes no release either.
 IF i.handling_fee<0 OR(i.profile<>'physical_crude_monthly_assessment_v1' AND(i.consideration_direction IS DISTINCT FROM -h.direction OR coalesce(i.fixed_price,0)<=0))
 THEN RAISE EXCEPTION 'crude_lifecycle_profile';END IF;
 IF h.revision IS DISTINCT FROM(body->>'expectedRevision')::integer THEN RAISE EXCEPTION 'crude_conflict';END IF;
 IF qty IS NULL OR qty<0 OR qty>=1e24 OR scale(trim_scale(qty))>18 OR at_time>as_of OR at_time<i.delivery_from OR at_time<h.effective_at
 THEN RAISE EXCEPTION 'crude_release_input';END IF;
 PERFORM security.require_crude_trade_context(catalog,trade,h.revision,context,at_time);
 SELECT coalesce(max(e.version),0) INTO version FROM trading.crude_operational_events e WHERE(e.catalog_id,e.trade_id)=(catalog,trade);
 SELECT * INTO prior_event FROM trading.crude_operational_events e
  WHERE(e.catalog_id,e.trade_id,e.kind,e.business_key)=(catalog,trade,'release',btrim(body->>'businessKey')) ORDER BY e.version DESC LIMIT 1;
 IF prior_event.id IS NOT NULL THEN
  SELECT * INTO prior FROM trading.crude_releases l WHERE(l.catalog_id,l.id)=(catalog,prior_event.id);
  IF(prior.quantity,prior_event.effective_at,prior_event.evidence)=(qty,at_time,btrim(body->>'evidence')) THEN
   outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'eventId',prior.id,'version',prior_event.version,'unchanged',true);
  END IF;
 END IF;
 IF outcome IS NULL THEN
  IF version IS DISTINCT FROM(body->>'expectedVersion')::integer THEN RAISE EXCEPTION 'crude_conflict';END IF;
  IF prior.id IS NULL AND qty=0 THEN RAISE EXCEPTION 'crude_release_input';END IF;
  IF EXISTS(SELECT 1 FROM trading.crude_operational_events e WHERE(e.catalog_id,e.trade_id)=(catalog,trade) AND e.effective_at>at_time) THEN RAISE EXCEPTION 'crude_backdated_unsupported';END IF;
  IF version>=10000 THEN RAISE EXCEPTION 'crude_lifecycle_limit';END IF;
  IF trading.crude_committed(catalog,trade)+trading.crude_released(catalog,trade)-coalesce(prior.quantity,0)+qty>h.quantity THEN RAISE EXCEPTION 'crude_released_capacity';END IF;
  SELECT coalesce(max(p.publication_order),0)+1 INTO publication FROM trading.publications p WHERE p.catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
  SELECT c.actor_id INTO STRICT actor FROM security.request_contexts c
   WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
  INSERT INTO trading.crude_operational_events VALUES(catalog,identity,trade,h.revision,version+1,'release',btrim(body->>'businessKey'),body->>'profile',
   at_time,btrim(body->>'evidence'),context,actor,publication,prior.id);
  INSERT INTO trading.crude_releases VALUES(catalog,identity,trade,coalesce(prior.revision,0)+1,prior.id,qty,body->>'policy');
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'eventId',identity,'version',version+1,'unchanged',false);
 END IF;
 SELECT c.actor_id INTO STRICT actor FROM security.request_contexts c
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 INSERT INTO trading.crude_lifecycle_commands VALUES(catalog,operation,trade,actor,payload,outcome);
 PERFORM security.require_crude_lifecycle(catalog,trade,true);RETURN outcome;
END$function$;

-- A receipt inside the window needs no agreement, and one after it always names the agreement. The two receipt writers and
-- the two reads change only there. A parcel plan leaves out released barrels as it leaves out received ones.
DO $upgrade$
DECLARE change record;source text;
BEGIN
 FOR change IN SELECT * FROM(VALUES
  ('security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)',
   $q$WHEN 'receipt' THEN ARRAY['quantity','titleTransferred','disposition','saleTradeId','saleRevision','parcelAllocations']$q$,
   $q$WHEN 'receipt' THEN ARRAY['quantity','titleTransferred','disposition','saleTradeId','saleRevision','parcelAllocations','lateAcceptance']$q$),
  ('security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)',
   $q$OR at_time<i.delivery_from OR at_time>=i.delivery_to THEN RAISE EXCEPTION 'crude_receipt_input'$q$,
   $q$OR at_time<i.delivery_from OR NOT trading.crude_receipt_timely(body,at_time,i.delivery_to) THEN RAISE EXCEPTION 'crude_receipt_input'$q$),
  ('security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)',
   $q$true,body->>'disposition',(body->>'saleTradeId')::uuid,(body->>'saleRevision')::integer);$q$,
   $q$true,body->>'disposition',(body->>'saleTradeId')::uuid,(body->>'saleRevision')::integer,btrim(body->>'lateAcceptance'));$q$),
  ('trading.crude_indexed_candidate(uuid,text,jsonb,timestamptz,uuid)',
   $q$'profile','effectiveAt','evidence','previewHash']))$q$,
   $q$'profile','effectiveAt','evidence','previewHash']||CASE WHEN command_kind='receipt' THEN ARRAY['lateAcceptance'] ELSE '{}'::text[] END))$q$),
  ('trading.crude_indexed_candidate(uuid,text,jsonb,timestamptz,uuid)',
   $q$OR at_time<i.delivery_from OR at_time>=i.delivery_to THEN RAISE EXCEPTION 'crude_receipt_input'$q$,
   $q$OR at_time<i.delivery_from OR NOT trading.crude_receipt_timely(body,at_time,i.delivery_to) THEN RAISE EXCEPTION 'crude_receipt_input'$q$),
  ('trading.crude_indexed_candidate(uuid,text,jsonb,timestamptz,uuid)',
   $q$WHERE(x.catalog_id,x.id)=(catalog,prior.id)),0)+1);
 ELSIF command_kind IN('determination','fee_invoice') THEN$q$,
   $q$WHERE(x.catalog_id,x.id)=(catalog,prior.id)),0)+1)||jsonb_strip_nulls(jsonb_build_object('lateAcceptance',btrim(body->>'lateAcceptance')));
 ELSIF command_kind IN('determination','fee_invoice') THEN$q$),
  ('security.record_crude_indexed_cash(uuid,text,jsonb,timestamptz,uuid)',
   $q$(data->>'quantity')::numeric,true,'owned_inventory',NULL,NULL);$q$,
   $q$(data->>'quantity')::numeric,true,'owned_inventory',NULL,NULL,data->>'lateAcceptance');$q$),
  ('security.read_crude_lifecycle(uuid,uuid)',
   $q$PERFORM security.require_crude_lifecycle(catalog,trade,false);RETURN result;$q$,
   $q$PERFORM security.require_crude_lifecycle(catalog,trade,false);RETURN result||jsonb_build_object('releases',trading.crude_release_facts(catalog,trade));$q$),
  ('security.read_crude_indexed_cash(uuid,uuid)',
   $q$THEN RAISE EXCEPTION 'crude_indexed_denied' USING ERRCODE='42501';END IF;
 RETURN result;$q$,
   $q$THEN RAISE EXCEPTION 'crude_indexed_denied' USING ERRCODE='42501';END IF;
 RETURN result||jsonb_build_object('releases',trading.crude_release_facts(catalog,trade));$q$),
  ('trading.crude_parcel_trade_other_allocated(uuid,uuid,integer,integer,uuid,uuid,timestamptz,boolean,boolean)',
   $q$RETURN parcel_used+legacy_used-$q$,
   $q$RETURN parcel_used+legacy_used+trading.crude_released(catalog,trade,context,as_of,include_current_xact)-$q$)
 ) c(signature,needle,replacement) LOOP
  source=pg_get_functiondef(change.signature::regprocedure);
  IF length(source)-length(replace(source,change.needle,''))<>length(change.needle)
  THEN RAISE EXCEPTION 'crude_undelivered_barrels: unexpected helper %',change.signature USING ERRCODE='55000';END IF;
  EXECUTE replace(source,change.needle,change.replacement);
 END LOOP;
END$upgrade$;
CREATE FUNCTION trading.crude_receipt_timely(body jsonb,at_time timestamptz,window_end timestamptz) RETURNS boolean
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $function$
 SELECT CASE WHEN at_time<window_end THEN NOT body?'lateAcceptance'
  ELSE coalesce(jsonb_typeof(body->'lateAcceptance')='string' AND length(btrim(body->>'lateAcceptance')) BETWEEN 1 AND 500,false) END
$function$;

ALTER FUNCTION trading.crude_released(uuid,uuid,uuid,timestamptz,boolean) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.crude_committed(uuid,uuid) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.guard_crude_released_capacity() OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.crude_release_facts(uuid,uuid) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.crude_receipt_timely(jsonb,timestamptz,timestamptz) OWNER TO openetrm_security_owner;
ALTER FUNCTION security.record_crude_release(uuid,jsonb,timestamptz,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.crude_released(uuid,uuid,uuid,timestamptz,boolean),trading.crude_committed(uuid,uuid),trading.guard_crude_released_capacity(),
 trading.crude_release_facts(uuid,uuid),trading.crude_receipt_timely(jsonb,timestamptz,timestamptz),security.record_crude_release(uuid,jsonb,timestamptz,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.record_crude_release(uuid,jsonb,timestamptz,uuid) TO openetrm_runtime;
COMMIT;
