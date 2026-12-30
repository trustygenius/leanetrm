-- module: core
-- A change to a booked trade can wait for a second person (D654). Until now one person holding Amend trades could book a
-- trade and change its price, quantity or counterparty afterwards.
--
-- The rule is one workspace setting among the operating policies, off for every workspace until an access administrator
-- turns it on. While it is on, a later version of a trade commits only if another person approved that exact change: the
-- trade, the version it replaces, the terms, the effective time and the reason. This migration covers futures and swaps;
-- the modules that own other kinds of trade join it in 0582 and 0583.
-- The check runs at commit, over the rows the change saved, so it covers every function that writes a later version and
-- the application can save a change, read what it would do and take it back.
--
-- An approval is for one request, whose identity a trade's versions hold once, so it is used once and with its effect.
-- Changes of the trader or the memo alone need none, nor do changes within the hours the workspace leaves free.
-- Current consumers: the tables of trade versions, security.operating_policy_directory and security.save_operating_policy.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

INSERT INTO security.permissions VALUES('ApproveTradeChanges');
INSERT INTO security.roles VALUES(gen_random_uuid(),'trade_change_approver','Trade change approver');
INSERT INTO security.role_permissions SELECT id,p FROM security.roles
 CROSS JOIN unnest(ARRAY['ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings','ApproveTradeChanges'])p
 WHERE code='trade_change_approver';
-- The role is opt-in; no existing principal receives it.

-- The four functions of the operating policies are rewritten in place, and only as the text this migration was written against.
DO $upgrade$
DECLARE spec record;source text;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.operating_policy_fields(text)','01ef99508d75e01a7a1d9921ff431f06',
   $needle$"min":1,"max":24,"initial":24}]'::jsonb END;$needle$,
   $change$"min":1,"max":24,"initial":24}]'::jsonb
 WHEN 'trade_changes' THEN '[
 {"key":"secondPerson","label":"A second person approves changes to booked trades","min":0,"max":1,"initial":0,"choice":true},
 {"key":"freeHours","label":"Hours after booking when a change needs no approval","min":0,"max":720,"initial":0}]'::jsonb END;$change$),
  ('security.operating_policy_directory()','cbb6949ec06636586854272bb22ab981',$needle$ARRAY['assistant','access']$needle$,$change$ARRAY['assistant','access','trade_changes']$change$),
  ('security.save_operating_policy(text,uuid,integer,jsonb)','98edefcb834f42752c463b09a7c08019',$needle$WHEN 'access' THEN 'ManageAccess' END$needle$,$change$WHEN 'access' THEN 'ManageAccess' WHEN 'trade_changes' THEN 'ManageAccess' END$change$),
  ('security.initialize_operating_policies(uuid,uuid)','07325ee741d40efbd7ff317e8f088478',$needle$ARRAY['assistant','access']$needle$,$change$ARRAY['assistant','access','trade_changes']$change$)
 )v(signature,source_hash,needle,change) LOOP
  SELECT pg_get_functiondef(p.oid) INTO source FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature)
   AND md5(p.prosrc)=spec.source_hash AND p.proowner='openetrm_security_owner'::regrole;
  IF NOT FOUND OR length(source)-length(replace(source,spec.needle,''))<>length(spec.needle)
  THEN RAISE EXCEPTION 'trade_change_approval: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
  EXECUTE replace(source,spec.needle,spec.change);
 END LOOP;
END$upgrade$;
-- Every existing workspace gets the setting, off.
DO $$DECLARE w record;BEGIN
 FOR w IN SELECT tenant_id,id FROM security.workspaces LOOP PERFORM security.initialize_operating_policies(w.tenant_id,w.id);END LOOP;
END$$;

-- One saved version of a trade, whatever its kind. The terms are what it agreed, without what only identifies the request
-- that saved it, the version it replaces or the view it was entered on. `starts` is the first moment they hold for, where a
-- version keeps earlier terms before it, and null where it states the whole trade.
CREATE TYPE security.trade_version AS(trade_id uuid,version integer,effective_at timestamptz,actor_id uuid,reason text,publication_order integer,starts timestamptz,terms jsonb);
-- Who reads the versions of each kind of trade. The module that owns a kind's tables adds its function here, and the
-- constraint second_person to its table. A function takes the catalog, the trade or the operation that saved one version,
-- and the versions whose terms are wanted.
CREATE TABLE security.trade_version_readers(product text PRIMARY KEY CHECK(product~'^[a-z][a-z_]*$'),reader text NOT NULL UNIQUE CHECK(reader~'^[a-z_]+[.][a-z_]+$'));
CREATE FUNCTION security.futures_trade_versions(catalog uuid,trade uuid,operation uuid,described integer[]) RETURNS SETOF security.trade_version
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT r.trade_id,r.revision::integer,r.effective_at::timestamptz,r.actor_id,r.reason,r.publication_order::integer,NULL::timestamptz,CASE WHEN r.revision=ANY(described) THEN jsonb_strip_nulls(jsonb_build_object(
  'product','futures','bookId',r.book_id,'curve',m.curve_code,'contractId',m.contract_id,'lots',trim_scale(r.lots::numeric),
  'executionPrice',trim_scale(r.execution_price::numeric),'executedAt',settlement_data.instant_text(r.execution_at),'tradeDate',r.trade_date,
  'legalEntityId',r.legal_entity_id,'legalEntityRevision',r.legal_entity_revision,'counterpartyId',r.counterparty_id,'counterpartyRevision',r.counterparty_revision,
  'clearingBrokerId',b.clearing_broker_id,'clearingBrokerRevision',b.clearing_broker_revision,'executingBrokerId',b.executing_broker_id,
  'executingBrokerRevision',b.executing_broker_revision,'positionEffect',b.position_effect,'traderId',r.trader_id,'traderRevision',r.trader_revision,'memo',r.memo)) END
 FROM trading.trade_revisions r JOIN trading.futures_revision_markets m USING(catalog_id,trade_id,revision) LEFT JOIN trading.execution_brokers b USING(catalog_id,trade_id,revision)
 WHERE r.catalog_id=catalog AND r.trade_id=coalesce(trade,(SELECT x.trade_id FROM trading.trade_revisions x WHERE(x.catalog_id,x.operation_id)=(catalog,operation)))
  AND(operation IS NULL OR r.operation_id=operation)
$$;
CREATE FUNCTION security.swap_trade_versions(catalog uuid,trade uuid,operation uuid,described integer[]) RETURNS SETOF security.trade_version
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT r.trade_id,r.revision::integer,r.effective_at::timestamptz,r.actor_id,r.reason,r.publication_order::integer,NULL::timestamptz,CASE WHEN r.revision=ANY(described) THEN jsonb_strip_nulls(
  (CASE WHEN r.request?'body' THEN r.request->'body' ELSE r.request END)-ARRAY['booking','operationId','snapshotId','trade','tradeId','expected','expectedRevision','valuation','effective','effectiveAt','reason','implementation','schema','sideFixings','knowledgeMode']
   ||jsonb_build_object('product','swap','legalEntityId',r.legal_entity_id,'legalEntityRevision',r.legal_entity_revision,
    'counterpartyId',r.counterparty_id,'counterpartyRevision',r.counterparty_revision,'traderId',r.trader_id,'traderRevision',r.trader_revision,'memo',r.memo)) END
 FROM trading.swap_trade_revisions r
 WHERE r.catalog_id=catalog AND r.trade_id=coalesce(trade,(SELECT x.trade_id FROM trading.swap_trade_revisions x WHERE(x.catalog_id,x.operation_id)=(catalog,operation)))
  AND(operation IS NULL OR r.operation_id=operation)
$$;
INSERT INTO security.trade_version_readers VALUES('futures','security.futures_trade_versions'),('swap','security.swap_trade_versions');

-- The versions of one trade, or those an operation saved. The agreement a version was admitted under is chosen beside its
-- request, so it is added to the terms here with its revision, as each revision is a record of its own under one name. A
-- version without an agreement of its own keeps the one before.
CREATE FUNCTION security.trade_versions(catalog uuid,trade uuid,operation uuid,described integer[]) RETURNS SETOF security.trade_version
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE source text;
BEGIN
 FOR source IN SELECT r.reader FROM security.trade_version_readers r ORDER BY r.product LOOP
  RETURN QUERY EXECUTE format('SELECT v.trade_id,v.version,v.effective_at,v.actor_id,v.reason,v.publication_order,v.starts,v.terms||coalesce((
   SELECT jsonb_build_object(''agreementId'',a.agreement_id,''agreementRevision'',g.revision) FROM desk.admissions a
    JOIN desk.agreements g ON(g.catalog_id,g.id)=(a.catalog_id,a.agreement_id) WHERE(a.catalog_id,a.trade_id)=($1,v.trade_id) AND a.revision<=v.version
   ORDER BY a.revision DESC LIMIT 1),''{}'') FROM %s($1,$2,$3,$4) v',source) USING catalog,trade,operation,described;
 END LOOP;
END$$;
CREATE FUNCTION security.latest_trade_version(catalog uuid,trade uuid) RETURNS integer
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$SELECT max(v.version) FROM security.trade_versions(catalog,trade,NULL,'{}') v$$;

-- Every single value inside a document, with the keys and positions that lead to it.
CREATE FUNCTION security.document_values(document jsonb) RETURNS TABLE(path text[],value jsonb)
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 WITH RECURSIVE node(path,value) AS(
  SELECT '{}'::text[],document
  UNION ALL
  SELECT n.path||e.key,e.value FROM node n CROSS JOIN LATERAL(
   SELECT x.key,x.value FROM jsonb_each(CASE jsonb_typeof(n.value) WHEN 'object' THEN n.value ELSE '{}' END)x
   UNION ALL SELECT(y.position-1)::text,y.value FROM jsonb_array_elements(CASE jsonb_typeof(n.value) WHEN 'array' THEN n.value ELSE '[]' END) WITH ORDINALITY y(value,position))e
 )
 SELECT n.path,n.value FROM node n WHERE jsonb_typeof(n.value) NOT IN('object','array')
$$;
-- What differs between two versions' terms. The list names at most 200 values and counts the others.
CREATE FUNCTION security.term_differences(earlier jsonb,later jsonb) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 WITH difference AS MATERIALIZED(
  SELECT path,a.value AS earlier_value,b.value AS later_value,row_number() OVER(ORDER BY path) AS place
  FROM security.document_values(earlier) a FULL JOIN security.document_values(later) b USING(path) WHERE a.value IS DISTINCT FROM b.value
 )
 SELECT jsonb_build_object('values',coalesce(jsonb_agg(jsonb_build_object('path',to_jsonb(path),'from',earlier_value#>>'{}','to',later_value#>>'{}') ORDER BY place)
  FILTER(WHERE place<=200),'[]'::jsonb),'others',count(*) FILTER(WHERE place>200)) FROM difference
$$;

-- What a second person has to approve in the change one request saved to one trade, or null if it needs nobody. The values
-- that identify the change are its content; an approval covers all of them exactly. The trade is named, because trades of
-- different kinds can have been saved with the same operation.
CREATE FUNCTION security.trade_change(catalog uuid,trade uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE saved security.trade_version;earlier_start timestamptz;scope security.market_catalog_scopes;setting jsonb;booked timestamptz;earlier jsonb;later jsonb;unchecked constant text[]=ARRAY['traderId','traderRevision','memo'];
BEGIN
 SELECT * INTO STRICT scope FROM security.market_catalog_scopes s WHERE s.catalog_id=catalog;
 setting=(security.operating_policy_current(scope.tenant_id,scope.workspace_id,'trade_changes')).settings;
 IF(setting->>'secondPerson')::integer=0 THEN RETURN NULL;END IF;
 SELECT * INTO saved FROM security.trade_versions(catalog,trade,operation,'{}');
 -- A version that no reader finds cannot be compared, so it is refused.
 IF NOT FOUND THEN RAISE EXCEPTION 'trade_change_terms';END IF;
 IF saved.version=1 THEN RETURN NULL;END IF;
 -- A trade without a recorded booking time counts as booked long ago.
 SELECT f.label_captured_at INTO booked FROM trading.booking_facts f WHERE(f.catalog_id,f.trade_id)=(catalog,saved.trade_id);
 IF booked+make_interval(hours=>(setting->>'freeHours')::integer)>clock_timestamp() THEN RETURN NULL;END IF;
 SELECT(array_agg(v.terms) FILTER(WHERE v.version=saved.version-1))[1],(array_agg(v.terms) FILTER(WHERE v.version=saved.version))[1],
  max(v.starts) FILTER(WHERE v.version=saved.version-1) INTO earlier,later,earlier_start
 FROM security.trade_versions(catalog,saved.trade_id,NULL,ARRAY[saved.version-1,saved.version]) v;
 IF earlier IS NULL OR later IS NULL THEN RAISE EXCEPTION 'trade_change_terms';END IF;
 -- What counts is a value that differs: a list that is empty in one version and absent in the other says the same.
 IF security.term_differences(earlier-unchecked,later-unchecked)=security.term_differences('{}','{}') THEN RETURN NULL;END IF;
 RETURN jsonb_build_object('content',jsonb_build_object('tradeId',saved.trade_id,'baseRevision',saved.version-1,'effectiveAt',settlement_data.instant_text(saved.effective_at),
  'reason',saved.reason,'terms',later),'changes',security.term_differences(earlier,later)
  -- The differences are from the version before. A change that starts earlier than that one replaces older terms as well.
  ||jsonb_build_object('replacesEarlier',coalesce(saved.starts,'-infinity')<coalesce(earlier_start,'-infinity')));
END$$;

-- One change a trader asked to have approved. The content is what the gate compares; the command is what the trader sends again.
CREATE TABLE security.trade_change_proposals(
 catalog_id uuid NOT NULL REFERENCES security.market_catalog_scopes(catalog_id),operation_id uuid NOT NULL,
 trade_id uuid NOT NULL,base_revision integer NOT NULL CHECK(base_revision>0),actor_id uuid NOT NULL REFERENCES security.principals(id),
 content jsonb NOT NULL,changes jsonb NOT NULL,command jsonb NOT NULL,
 proposed_at ref_data.instant NOT NULL,expires_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,operation_id),UNIQUE(catalog_id,operation_id,actor_id),
 CHECK(expires_at>proposed_at),CHECK((content->>'tradeId')::uuid=trade_id AND(content->>'baseRevision')::integer=base_revision),
 CHECK(jsonb_typeof(command->'path')='string' AND jsonb_typeof(command->'body')='object'),
 CHECK(pg_column_size(content)<=1048576 AND pg_column_size(changes)<=1048576 AND pg_column_size(command)<=1048576)
);
CREATE INDEX trade_change_proposals_latest ON security.trade_change_proposals(catalog_id,proposed_at DESC);
-- A proposal is decided once: by another person, or withdrawn by whoever sent it.
CREATE TABLE security.trade_change_decisions(
 catalog_id uuid NOT NULL,operation_id uuid NOT NULL,proposer_id uuid NOT NULL,
 decision text NOT NULL CHECK(decision IN('approved','rejected','withdrawn')),actor_id uuid NOT NULL REFERENCES security.principals(id),
 note text NOT NULL CHECK(note=btrim(note) AND length(note)<=500),decided_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,operation_id),
 FOREIGN KEY(catalog_id,operation_id,proposer_id) REFERENCES security.trade_change_proposals(catalog_id,operation_id,actor_id),
 CHECK((decision='withdrawn')=(actor_id=proposer_id)),CHECK(decision<>'rejected' OR note<>'')
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['trade_version_readers','trade_change_proposals','trade_change_decisions'] LOOP
  EXECUTE format('ALTER TABLE security.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE security.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE security.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY owner_access ON security.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON security.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- Whether an enabled person of the catalog's workspace holds a permission now, whoever is asking.
CREATE FUNCTION security.person_holds(catalog uuid,person uuid,needed text) RETURNS boolean
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT EXISTS(SELECT FROM security.market_catalog_scopes s
  JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(s.tenant_id,s.workspace_id,person) AND m.enabled
  JOIN security.principals p ON p.id=m.principal_id AND p.enabled AND p.kind='human'
  JOIN security.role_grants g ON(g.tenant_id,g.workspace_id,g.principal_id)=(m.tenant_id,m.workspace_id,m.principal_id)
   AND NOT g.revoked AND g.granted_from<=clock_timestamp() AND clock_timestamp()<g.granted_to
  JOIN security.role_permissions r ON r.role_id=g.role_id AND r.permission=needed WHERE s.catalog_id=catalog)
$$;

CREATE FUNCTION security.require_trade_change_approval() RETURNS trigger
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE change jsonb=security.trade_change(NEW.catalog_id,NEW.trade_id,NEW.operation_id);
BEGIN
 IF change IS NOT NULL AND NOT EXISTS(SELECT FROM security.trade_change_proposals p
  JOIN security.trade_change_decisions d USING(catalog_id,operation_id)
  WHERE(p.catalog_id,p.operation_id,p.actor_id)=(NEW.catalog_id,NEW.operation_id,NEW.actor_id) AND p.content=change->'content' AND p.changes=change->'changes'
   AND p.expires_at>clock_timestamp() AND d.decision='approved' AND security.person_holds(p.catalog_id,d.actor_id,'ApproveTradeChanges'))
 THEN RAISE EXCEPTION 'trade_change_needs_approval' USING ERRCODE='P0001';END IF;
 RETURN NULL;
END$$;
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['trade_revisions','swap_trade_revisions'] LOOP
  EXECUTE format('CREATE CONSTRAINT TRIGGER second_person AFTER INSERT ON trading_ledger.%I DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
   WHEN(NEW.official AND NEW.revision>1) EXECUTE FUNCTION security.require_trade_change_approval()',t);
 END LOOP;
END$$;

-- What the change this transaction saved would need approved, for the application to read before it takes the change back.
CREATE FUNCTION security.draft_trade_change(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE trade uuid;
BEGIN
 PERFORM security.presentation_actor();
 IF NOT security.trading_access(catalog,'AmendTrade') THEN RAISE EXCEPTION 'No trade write access' USING ERRCODE='42501';END IF;
 -- A request saved by an earlier transaction is a retry: it has its outcome already.
 SELECT v.trade_id INTO trade FROM security.trade_versions(catalog,NULL,operation,'{}') v JOIN trading.publications p ON(p.catalog_id,p.publication_order)=(catalog,v.publication_order)
  WHERE p.publication_xid=pg_current_xact_id_if_assigned();
 IF NOT FOUND THEN RETURN NULL;END IF;
 RETURN security.trade_change(catalog,trade,operation);
END$$;

-- Where one proposal stands now.
CREATE FUNCTION security.trade_change_state(proposal security.trade_change_proposals,decision security.trade_change_decisions) RETURNS text
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN EXISTS(SELECT FROM security.trade_versions(proposal.catalog_id,proposal.trade_id,proposal.operation_id,'{}')) THEN 'saved'
  WHEN decision.decision IN('rejected','withdrawn') THEN decision.decision
  -- Another trade was saved with the operation, so this change cannot be saved with it any more.
  WHEN EXISTS(SELECT FROM security.trade_versions(proposal.catalog_id,NULL,proposal.operation_id,'{}'))
   OR EXISTS(SELECT FROM trading.trades t WHERE(t.catalog_id,t.operation_id)=(proposal.catalog_id,proposal.operation_id)) THEN 'request_used'
  WHEN security.latest_trade_version(proposal.catalog_id,proposal.trade_id) IS DISTINCT FROM proposal.base_revision THEN 'out_of_date'
  WHEN proposal.expires_at<=clock_timestamp() THEN 'expired'
  WHEN decision.decision='approved' AND NOT security.person_holds(proposal.catalog_id,decision.actor_id,'ApproveTradeChanges') THEN 'approver_left'
  WHEN decision.decision='approved' THEN 'approved' ELSE 'waiting' END
$$;

-- Asks for approval of one change. What it says is taken from the application and proves nothing by itself: the gate
-- computes the change and its list again when it is saved, and refuses one that differs from what was approved in any value.
CREATE FUNCTION security.propose_trade_change(catalog uuid,operation uuid,change jsonb,command jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts=security.presentation_actor();earlier security.trade_change_proposals;decided security.trade_change_decisions;state text;trade uuid;base integer;n timestamptz;
BEGIN
 IF NOT security.trading_access(catalog,'ReadTrades') OR NOT security.trading_access(catalog,'AmendTrade') THEN RAISE EXCEPTION 'No trade write access' USING ERRCODE='42501';END IF;
 IF NOT security.current_write_context() THEN RAISE EXCEPTION 'historical_read_only';END IF;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' OR jsonb_typeof(change->'content') IS DISTINCT FROM 'object' OR jsonb_typeof(change->'changes') IS DISTINCT FROM 'object'
  OR jsonb_typeof(command->'path') IS DISTINCT FROM 'string' OR jsonb_typeof(command->'body') IS DISTINCT FROM 'object'
  OR pg_column_size(change)>1048576 OR pg_column_size(command)>1048576
  OR pg_input_is_valid(change#>>'{content,tradeId}','uuid') IS NOT TRUE OR pg_input_is_valid(change#>>'{content,baseRevision}','integer') IS NOT TRUE
 THEN RAISE EXCEPTION 'trade_change_input';END IF;
 trade=(change#>>'{content,tradeId}')::uuid;base=(change#>>'{content,baseRevision}')::integer;
 PERFORM security.lock_workspace(730849102,catalog);
 c=security.presentation_actor();
 IF NOT security.trading_access(catalog,'AmendTrade') THEN RAISE EXCEPTION 'Trade write access expired' USING ERRCODE='42501';END IF;
 SELECT * INTO earlier FROM security.trade_change_proposals p WHERE(p.catalog_id,p.operation_id)=(catalog,operation);
 IF FOUND THEN
  IF earlier.actor_id<>c.actor_id OR earlier.content<>change->'content' THEN RAISE EXCEPTION 'trade_change_conflict';END IF;
  SELECT * INTO decided FROM security.trade_change_decisions d WHERE(d.catalog_id,d.operation_id)=(catalog,operation);
  state=security.trade_change_state(earlier,decided);
  IF state NOT IN('waiting','approved') THEN
   RAISE EXCEPTION '%',CASE state WHEN 'expired' THEN 'trade_change_expired' WHEN 'out_of_date' THEN 'trade_change_out_of_date' WHEN 'request_used' THEN 'trade_change_request_used' ELSE 'trade_change_decided' END;
  END IF;
 ELSE
  IF security.latest_trade_version(catalog,trade) IS DISTINCT FROM base THEN RAISE EXCEPTION 'trade_change_out_of_date';END IF;
  n=clock_timestamp();
  INSERT INTO security.trade_change_proposals VALUES(catalog,operation,trade,base,c.actor_id,change->'content',change->'changes',command,n,n+interval '3 days') RETURNING * INTO earlier;
 END IF;
 RETURN jsonb_build_object('operationId',earlier.operation_id,'tradeId',earlier.trade_id,'expiresAt',settlement_data.instant_text(earlier.expires_at),'changes',earlier.changes);
END$$;

CREATE FUNCTION security.decide_trade_change(catalog uuid,operation uuid,outcome text,remark text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts=security.presentation_actor();proposal security.trade_change_proposals;decided security.trade_change_decisions;state text;
BEGIN
 IF NOT security.trading_access(catalog,'ReadTrades') OR outcome IS DISTINCT FROM 'withdrawn' AND NOT security.trading_access(catalog,'ApproveTradeChanges')
 THEN RAISE EXCEPTION 'No access to decide trade changes' USING ERRCODE='42501';END IF;
 IF NOT security.current_write_context() THEN RAISE EXCEPTION 'historical_read_only';END IF;
 IF outcome IS NULL OR outcome NOT IN('approved','rejected','withdrawn') OR remark IS NULL OR length(btrim(remark))>500 OR outcome='rejected' AND btrim(remark)=''
 THEN RAISE EXCEPTION 'trade_change_decision_input';END IF;
 PERFORM security.lock_workspace(730849102,catalog);
 c=security.presentation_actor();
 IF outcome<>'withdrawn' AND NOT security.trading_access(catalog,'ApproveTradeChanges') THEN RAISE EXCEPTION 'Access to decide trade changes expired' USING ERRCODE='42501';END IF;
 SELECT * INTO proposal FROM security.trade_change_proposals p WHERE(p.catalog_id,p.operation_id)=(catalog,operation);
 IF NOT FOUND THEN RAISE EXCEPTION 'trade_change_missing';END IF;
 IF(outcome='withdrawn')<>(proposal.actor_id=c.actor_id) THEN RAISE EXCEPTION 'trade_change_second_person';END IF;
 SELECT * INTO decided FROM security.trade_change_decisions d WHERE(d.catalog_id,d.operation_id)=(catalog,operation);
 IF FOUND THEN
  IF(decided.actor_id,decided.decision,decided.note) IS DISTINCT FROM(c.actor_id,outcome,btrim(remark)) THEN RAISE EXCEPTION 'trade_change_decided';END IF;
 ELSE
  state=security.trade_change_state(proposal,decided);
  IF outcome='approved' AND state<>'waiting' THEN RAISE EXCEPTION '%',CASE state WHEN 'expired' THEN 'trade_change_expired' WHEN 'request_used' THEN 'trade_change_request_used' ELSE 'trade_change_out_of_date' END;END IF;
  INSERT INTO security.trade_change_decisions VALUES(catalog,operation,proposal.actor_id,outcome,c.actor_id,btrim(remark),clock_timestamp()) RETURNING * INTO decided;
 END IF;
 RETURN jsonb_build_object('operationId',operation,'state',security.trade_change_state(proposal,decided));
END$$;

-- The name of a book, party, agreement or contract a change points at.
CREATE FUNCTION security.trade_term_name(catalog uuid,identity uuid) RETURNS text
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT coalesce((SELECT b.name FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,identity)),
  (SELECT e.name FROM trading.legal_entities e WHERE(e.catalog_id,e.id)=(catalog,identity) ORDER BY e.revision DESC LIMIT 1),
  (SELECT p.name FROM trading.counterparties p WHERE(p.catalog_id,p.id)=(catalog,identity) ORDER BY p.revision DESC LIMIT 1),
  (SELECT a.name FROM desk.agreements a WHERE(a.catalog_id,a.id)=(catalog,identity) ORDER BY a.revision DESC LIMIT 1),
  (SELECT t.name FROM trading.traders t WHERE(t.catalog_id,t.id)=(catalog,identity) ORDER BY t.revision DESC LIMIT 1),
  (SELECT to_char(k.delivery_from,'FMMonth YYYY') FROM market_data.contracts k WHERE(k.catalog_id,k.id)=(catalog,identity) LIMIT 1))
$$;

-- Every open proposal and the latest 50 others, for the people who change trades and those who approve it.
CREATE FUNCTION security.trade_change_directory(catalog uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts=security.presentation_actor();scope security.market_catalog_scopes;approves boolean;amends boolean;listed jsonb;
BEGIN
 approves=security.trading_access(catalog,'ApproveTradeChanges');amends=security.trading_access(catalog,'AmendTrade');
 -- The changes name the parties of a trade, so the list needs their permission too.
 IF NOT security.trading_access(catalog,'ReadTrades') OR NOT security.trading_access(catalog,'ReadTradeParties') OR NOT(approves OR amends) THEN RAISE EXCEPTION 'No access to trade changes' USING ERRCODE='42501';END IF;
 SELECT * INTO STRICT scope FROM security.market_catalog_scopes s WHERE s.catalog_id=catalog;
 WITH proposal AS MATERIALIZED(
  SELECT p,d,security.trade_change_state(p,d) AS state FROM(
   SELECT x.* FROM security.trade_change_proposals x WHERE x.catalog_id=catalog AND x.expires_at>clock_timestamp()
   UNION ALL(SELECT x.* FROM security.trade_change_proposals x WHERE x.catalog_id=catalog AND x.expires_at<=clock_timestamp() ORDER BY x.proposed_at DESC,x.operation_id LIMIT 50))p
  LEFT JOIN security.trade_change_decisions d ON(d.catalog_id,d.operation_id)=(p.catalog_id,p.operation_id)
 ),shown AS(
  SELECT x.*,x.state IN('waiting','approved') AS open,row_number() OVER(PARTITION BY x.state IN('waiting','approved') ORDER BY(x.p).proposed_at DESC,(x.p).operation_id) AS place FROM proposal x
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object('operationId',(s.p).operation_id,'tradeId',(s.p).trade_id,
   'tradeReference',(SELECT 'TR-'||lpad(r.reference_number::text,greatest(6,length(r.reference_number::text)),'0') FROM trading.trade_references r WHERE(r.catalog_id,r.trade_id)=(catalog,(s.p).trade_id)),
   'product',(s.p).content#>>'{terms,product}','baseRevision',(s.p).base_revision,'effectiveAt',(s.p).content->>'effectiveAt','reason',(s.p).content->>'reason',
   'changes',(s.p).changes,'names',(SELECT coalesce(jsonb_object_agg(v.value,security.trade_term_name(catalog,v.value::uuid)),'{}'::jsonb)
     FROM(SELECT DISTINCT side.value FROM jsonb_array_elements((s.p).changes->'values') e CROSS JOIN LATERAL(VALUES(e.value->>'from'),(e.value->>'to'))side(value)
      WHERE side.value~'^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$')v),
   'proposedBy',(SELECT m.display_name FROM security.workspace_memberships m WHERE(m.tenant_id,m.workspace_id,m.principal_id)=(scope.tenant_id,scope.workspace_id,(s.p).actor_id)),
   'proposedAt',settlement_data.instant_text((s.p).proposed_at),'expiresAt',settlement_data.instant_text((s.p).expires_at),'state',s.state,
   'mine',(s.p).actor_id=c.actor_id,'decidedBy',(SELECT m.display_name FROM security.workspace_memberships m WHERE(m.tenant_id,m.workspace_id,m.principal_id)=(scope.tenant_id,scope.workspace_id,(s.d).actor_id)),
   'decidedAt',settlement_data.instant_text((s.d).decided_at),'note',(s.d).note,
   'command',CASE WHEN s.state='approved' AND(s.p).actor_id=c.actor_id THEN(s.p).command END) ORDER BY s.open DESC,(s.p).proposed_at DESC,(s.p).operation_id),'[]'::jsonb)
 INTO listed FROM shown s WHERE s.open OR s.place<=50;
 PERFORM security.presentation_actor();
 RETURN jsonb_build_object('canApprove',approves,'canAmend',amends,'policy',(security.operating_policy_current(scope.tenant_id,scope.workspace_id,'trade_changes')).settings,'proposals',listed);
END$$;

DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure AS signature,p.proname FROM pg_proc p WHERE p.pronamespace='security'::regnamespace AND p.proname IN(
  'futures_trade_versions','swap_trade_versions','trade_versions','latest_trade_version','document_values','term_differences','trade_change','person_holds','require_trade_change_approval',
  'draft_trade_change','propose_trade_change','trade_change_state','decide_trade_change','trade_term_name','trade_change_directory') LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
  IF f.proname IN('draft_trade_change','propose_trade_change','decide_trade_change','trade_change_directory') THEN
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f.signature);
  END IF;
 END LOOP;
END$$;
COMMIT;
