-- module: power
-- One signed statement amount per resource day and item, in the booked currency.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.iso_generation_requests DROP CONSTRAINT iso_generation_requests_kind_check,
 ADD CONSTRAINT iso_generation_requests_kind_check
 CHECK(kind IN('book','award','instruction','available','meter','determine','operator_amount'));

CREATE TABLE settlement_data.iso_generation_operator_amounts(
 catalog_id uuid NOT NULL, id uuid NOT NULL, trade_id uuid NOT NULL, revision integer NOT NULL,
 operating_date date NOT NULL CHECK(isfinite(operating_date)),
 item text NOT NULL CHECK(item IN('uplift','make_whole')),
 sequence_no integer NOT NULL CHECK(sequence_no>0),
 amount numeric NOT NULL CHECK(abs(amount)<1e24 AND scale(amount)<=18),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 recorded_at ref_data.instant NOT NULL, publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,trade_id,revision,operating_date,item,sequence_no),
 FOREIGN KEY(catalog_id,trade_id,revision) REFERENCES trading.iso_generation_trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
ALTER TABLE settlement_data.iso_generation_operator_amounts OWNER TO openetrm_security_owner;
ALTER TABLE settlement_data.iso_generation_operator_amounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE settlement_data.iso_generation_operator_amounts FORCE ROW LEVEL SECURITY;
CREATE POLICY private_storage ON settlement_data.iso_generation_operator_amounts FOR SELECT TO openetrm_runtime USING(false);
CREATE POLICY owner_access ON settlement_data.iso_generation_operator_amounts FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true);
REVOKE ALL ON settlement_data.iso_generation_operator_amounts FROM PUBLIC;
GRANT SELECT ON settlement_data.iso_generation_operator_amounts TO openetrm_runtime;
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON settlement_data.iso_generation_operator_amounts
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION security.iso_generation_operator_replay(catalog uuid,req uuid,digest text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid; prior trading.iso_generation_requests;
BEGIN
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 IF req IS NULL OR req='00000000-0000-0000-0000-000000000000' OR digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
 THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 SELECT * INTO prior FROM trading.iso_generation_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF prior.kind<>'operator_amount' OR prior.command_hash<>digest THEN RAISE EXCEPTION 'iso_generation_request_conflict';END IF;
 IF jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',prior.trade_id,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION security.iso_generation_operator_amount(catalog uuid,req uuid,digest text,trade uuid,
 op_day date,charge text,stated numeric) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; result jsonb; rev integer; pub integer; current_head settlement_data.iso_generation_operator_amounts;
BEGIN
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.iso_generation_operator_replay(catalog,req,digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT t.revision INTO rev FROM trading.iso_generation_trade_revisions t
 JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
 JOIN ref_data.iso_markets m ON(m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code)
 WHERE(t.catalog_id,t.trade_id)=(catalog,trade) AND op_day>=i.delivery_from AND op_day<i.delivery_to
 AND security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,op_day+1)<=clock_timestamp();
 IF rev IS NULL OR charge IS NULL OR charge NOT IN('uplift','make_whole') OR stated IS NULL
    OR abs(stated)>=1e24 OR scale(stated)>18 THEN RAISE EXCEPTION 'iso_generation_operator';END IF;
 SELECT * INTO current_head FROM settlement_data.iso_generation_operator_amounts a
 WHERE(a.catalog_id,a.trade_id,a.revision,a.operating_date,a.item)=(catalog,trade,rev,op_day,charge)
 ORDER BY a.sequence_no DESC LIMIT 1;
 IF current_head.amount IS DISTINCT FROM stated THEN
  SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
  INSERT INTO settlement_data.iso_generation_operator_amounts VALUES(catalog,gen_random_uuid(),trade,rev,op_day,
   charge,coalesce(current_head.sequence_no,0)+1,stated,actor,clock_timestamp(),pub) RETURNING * INTO current_head;
 END IF;
 result:=jsonb_build_object('id',current_head.id,'tradeId',trade,'operatingDate',op_day,'kind',charge,
  'revision',current_head.sequence_no,'amount',trim_scale(current_head.amount)::text,'recordedAt',current_head.recorded_at);
 INSERT INTO trading.iso_generation_requests VALUES(catalog,actor,req,trade,rev,'operator_amount',digest,NULL,NULL,result,clock_timestamp());
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 RETURN result;
END$$;

-- The publication receipt, not the cutoff used to calculate a day, tells
-- when a report could first know it. Rank before checking for a gap so a
-- withdrawal can never silently reinstate an earlier amount.
CREATE FUNCTION security.iso_generation_accounting(catalog uuid,trade uuid,binding uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE rev integer; result jsonb;
BEGIN
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT t.revision INTO rev FROM trading.iso_generation_trade_revisions t
 WHERE (t.catalog_id,t.trade_id,t.binding_id)=(catalog,trade,binding);
 IF rev IS NULL THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 WITH entries AS (
  SELECT d.id,d.operating_date,'energy' AS item,d.sequence_no,d.publication_order,
   CASE WHEN (d.totals->>'gaps')::int=0 THEN d.totals->>'net' END AS amount
  FROM settlement_data.iso_generation_determinations d
  WHERE(d.catalog_id,d.trade_id,d.binding_id)=(catalog,trade,binding)
  UNION ALL
  SELECT a.id,a.operating_date,a.item,a.sequence_no,a.publication_order,trim_scale(a.amount)::text
  FROM settlement_data.iso_generation_operator_amounts a
  WHERE(a.catalog_id,a.trade_id,a.revision)=(catalog,trade,rev)
 ), latest AS (
  SELECT DISTINCT ON(e.operating_date,e.item) e.operating_date,e.item,e.sequence_no,e.amount,k.known_from,
   first_value(e.id) OVER(PARTITION BY e.operating_date,e.item ORDER BY e.sequence_no) AS allocation
  FROM entries e JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(catalog,e.publication_order)
  WHERE security.iso_ftr_visible(catalog,e.publication_order)
  ORDER BY e.operating_date,e.item,k.known_from DESC,e.sequence_no DESC
 )
 SELECT coalesce(jsonb_agg(to_jsonb(l) ORDER BY l.operating_date,l.item),'[]') INTO result FROM latest l;
 RETURN result;
END$$;

DO $access$
DECLARE f regprocedure;
BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.iso_generation_operator_replay(uuid,uuid,text)'::regprocedure,
  'security.iso_generation_operator_amount(uuid,uuid,text,uuid,date,text,numeric)'::regprocedure,
  'security.iso_generation_accounting(uuid,uuid,uuid)'::regprocedure
 ] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
  EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f);
 END LOOP;
END$access$;
COMMIT;
