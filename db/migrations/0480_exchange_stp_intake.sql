-- Persisted exchange trade-capture (STP) intake, explicit external account-to-book
-- mappings, and atomic reviewed booking into native trading.trades (D529).
-- Raw STP intake stays staged and never books trades automatically.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);

-- Extend D527 batch intake_kind and request kind CHECK constraints cleanly.
DO $$DECLARE cname text;BEGIN
 SELECT c.conname INTO cname FROM pg_constraint c
 WHERE c.conrelid='market_data.exchange_intake_batches'::regclass
  AND c.contype='c' AND pg_get_constraintdef(c.oid) LIKE '%intake_kind%';
 IF cname IS NOT NULL THEN
  EXECUTE format('ALTER TABLE market_data.exchange_intake_batches DROP CONSTRAINT %I',cname);
 END IF;
 ALTER TABLE market_data.exchange_intake_batches
  ADD CONSTRAINT exchange_intake_batches_intake_kind_check
  CHECK(intake_kind IN('settlements','clearing_statements','trade_executions'));

 SELECT c.conname INTO cname FROM pg_constraint c
 WHERE c.conrelid='market_data.exchange_intake_requests'::regclass
  AND c.contype='c' AND pg_get_constraintdef(c.oid) LIKE '%kind%';
 IF cname IS NOT NULL THEN
  EXECUTE format('ALTER TABLE market_data.exchange_intake_requests DROP CONSTRAINT %I',cname);
 END IF;
 ALTER TABLE market_data.exchange_intake_requests
  ADD CONSTRAINT exchange_intake_requests_kind_check
  CHECK(kind IN('mapping','settlements','promote','clearing_statements','executions','account_mapping','execution_book'));
END$$;

CREATE TABLE market_data.exchange_account_mappings(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 provider_code text NOT NULL CHECK(provider_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 exchange_code text NOT NULL CHECK(exchange_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 clearing_house_code text NOT NULL CHECK(clearing_house_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 clearing_firm_code text NOT NULL CHECK(clearing_firm_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 account_code text NOT NULL CHECK(account_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 1000),
 book_id uuid NOT NULL,
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL CHECK(legal_entity_revision>0),
 counterparty_id uuid NOT NULL,
 counterparty_revision integer NOT NULL CHECK(counterparty_revision>0),
 clearing_broker_id uuid NOT NULL,
 clearing_broker_revision integer NOT NULL CHECK(clearing_broker_revision>0),
 executing_broker_id uuid,
 executing_broker_revision integer CHECK(executing_broker_revision IS NULL OR executing_broker_revision>0),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 CHECK((executing_broker_id IS NULL)=(executing_broker_revision IS NULL)),
 UNIQUE(catalog_id,provider_code,exchange_code,clearing_house_code,clearing_firm_code,account_code,revision),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,counterparty_id,counterparty_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,clearing_broker_id,clearing_broker_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,executing_broker_id,executing_broker_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE market_data.exchange_execution_revisions(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 batch_id uuid NOT NULL,
 provider_code text NOT NULL CHECK(provider_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 exchange_code text NOT NULL CHECK(exchange_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 clearing_house_code text NOT NULL CHECK(clearing_house_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 execution_id text NOT NULL CHECK(execution_id ~ '^[A-Za-z0-9._:-]{1,64}$'),
 revision_number integer NOT NULL CHECK(revision_number BETWEEN 1 AND 10000),
 supersedes_execution_id text CHECK(supersedes_execution_id IS NULL OR supersedes_execution_id ~ '^[A-Za-z0-9._:-]{1,64}$'),
 trade_date date NOT NULL CHECK(isfinite(trade_date) AND trade_date>=DATE '1970-01-01' AND trade_date<=DATE '2100-12-31'),
 executed_at ref_data.instant NOT NULL,
 instrument_kind text NOT NULL CHECK(instrument_kind IN('Future','FuturesOption','ClearedSwap')),
 product_code text NOT NULL CHECK(product_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 contract_code text NOT NULL CHECK(contract_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 maturity_period text NOT NULL CHECK(maturity_period ~ '^[0-9]{4}-[0-9]{2}(-[0-9]{2})?$'),
 option_right text CHECK(option_right IS NULL OR option_right IN('Call','Put')),
 strike_price ref_data.exact_number,
 side text NOT NULL CHECK(side IN('Buy','Sell')),
 quantity_lots ref_data.exact_number NOT NULL CHECK(quantity_lots>0),
 execution_price ref_data.exact_number NOT NULL,
 currency_code text NOT NULL CHECK(currency_code ~ '^[A-Z]{3}$'),
 price_unit_code text NOT NULL CHECK(price_unit_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 position_effect text CHECK(position_effect IS NULL OR position_effect IN('Open','Close')),
 account_code text NOT NULL CHECK(account_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 clearing_firm_code text NOT NULL CHECK(clearing_firm_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 executing_broker_code text CHECK(executing_broker_code IS NULL OR executing_broker_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 counterparty_code text CHECK(counterparty_code IS NULL OR counterparty_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 status text NOT NULL CHECK(status IN('New','Amended','Cancelled','Bust')),
 document_sha256 text NOT NULL CHECK(document_sha256 ~ '^[0-9a-f]{64}$'),
 dedup_key text NOT NULL CHECK(dedup_key ~ '^[0-9a-f]{64}$'),
 economic_payload_sha256 text NOT NULL CHECK(economic_payload_sha256 ~ '^[0-9a-f]{64}$'),
 fact_hash bytea NOT NULL,
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 CHECK((instrument_kind='FuturesOption')=(option_right IS NOT NULL AND strike_price IS NOT NULL)),
 UNIQUE(catalog_id,provider_code,exchange_code,execution_id,revision_number),
 FOREIGN KEY(catalog_id,batch_id) REFERENCES market_data.exchange_intake_batches(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX exchange_execution_revisions_order ON market_data.exchange_execution_revisions(catalog_id,trade_date DESC,executed_at DESC,publication_order DESC,id);

CREATE TABLE market_data.exchange_execution_bookings(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 staged_execution_id uuid NOT NULL,
 provider_code text NOT NULL CHECK(provider_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 exchange_code text NOT NULL CHECK(exchange_code ~ '^[A-Za-z0-9._:-]{1,64}$'),
 execution_id text NOT NULL CHECK(execution_id ~ '^[A-Za-z0-9._:-]{1,64}$'),
 account_mapping_id uuid NOT NULL,
 definition_revision_id uuid NOT NULL,
 curve_code ref_data.code NOT NULL,
 contract_id uuid NOT NULL,
 book_id uuid NOT NULL,
 trade_id uuid NOT NULL,
 trade_revision integer NOT NULL CHECK(trade_revision=1),
 signed_lots ref_data.exact_number NOT NULL CHECK(signed_lots<>0 AND signed_lots=trunc(signed_lots)),
 execution_price ref_data.exact_number NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,staged_execution_id),
 UNIQUE(catalog_id,provider_code,exchange_code,execution_id),
 UNIQUE(catalog_id,trade_id),
 FOREIGN KEY(catalog_id,staged_execution_id) REFERENCES market_data.exchange_execution_revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,account_mapping_id) REFERENCES market_data.exchange_account_mappings(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id,curve_code,contract_id) REFERENCES market_data.curve_members(catalog_id,revision_id,curve_code,contract_id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,trade_id,trade_revision) REFERENCES trading.trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['exchange_account_mappings','exchange_execution_revisions','exchange_execution_bookings'] LOOP
  EXECUTE format('ALTER TABLE market_data.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY private_storage ON market_data.%I FOR SELECT TO openetrm_runtime USING(false)',t);
  EXECUTE format('REVOKE ALL ON market_data.%I FROM PUBLIC',t);
  EXECUTE format('GRANT SELECT ON market_data.%I TO openetrm_runtime',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- Private helpers (owner-only).
CREATE FUNCTION market_data.exchange_trading_actor(catalog uuid,permission text) RETURNS uuid
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT actor_id FROM security.request_contexts
 WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
  AND runtime_login=session_user
  AND security.market_access(catalog,'ReadMarketData')
  AND security.trading_access(catalog,'ReadTrades')
  AND security.trading_access(catalog,permission);
$$;

CREATE FUNCTION market_data.exchange_execution_book_hash(
 staged_id uuid,acct_map_id uuid,def_rev uuid,curve text,c_id uuid,memo_norm text) RETURNS bytea
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT sha256(convert_to(jsonb_build_object(
  'stagedExecutionId',staged_id,'accountMappingId',acct_map_id,
  'definitionRevisionId',def_rev,'curveCode',curve,'contractId',c_id,'memo',memo_norm)::text,'UTF8'));
$$;

-- Filter trade_executions batches in read_exchange_intake so ReadMarketData-only viewers learn nothing about STP trade capture.
CREATE OR REPLACE FUNCTION market_data.read_exchange_intake(catalog uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE working boolean;can_edit boolean;can_read_stp boolean;is_pinned boolean;pinned_through integer;pinned_known_at timestamptz;
 working_ceiling integer;
 total_batches int;total_settlements int;total_promoted int;total_mappings int;total_statements int;
 result jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 working=security.current_write_context();
 can_edit=working AND security.market_access(catalog,'ImportObservations') IS TRUE;
 can_read_stp=(security.trading_access(catalog,'ReadTrades') IS TRUE) OR (security.market_access(catalog,'ImportObservations') IS TRUE);
 SELECT EXISTS(
   SELECT 1 FROM security.request_contexts c
   WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
    AND c.runtime_login=session_user AND c.market_context_id IS NOT NULL) INTO is_pinned;
 IF is_pinned THEN
  SELECT x.known_through,t.known_at INTO pinned_through,pinned_known_at
  FROM security.request_contexts c
  JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(c.market_catalog_id,c.market_context_id)
  JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(x.catalog_id,x.context_id)
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND x.catalog_id=catalog;
  IF pinned_through IS NULL THEN pinned_through=-1; END IF;
  working_ceiling=pinned_through;
 ELSE
  SELECT coalesce(max(p.publication_order),0) INTO working_ceiling FROM trading.publications p WHERE p.catalog_id=catalog;
 END IF;

 SELECT count(*) INTO total_batches FROM market_data.exchange_intake_batches b
  WHERE b.catalog_id=catalog AND b.publication_order<=working_ceiling
   AND (b.intake_kind<>'trade_executions' OR can_read_stp)
   AND (NOT is_pinned OR EXISTS(
    SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,b.publication_order) AND k.known_from<=pinned_known_at));
 SELECT count(*) INTO total_mappings FROM market_data.exchange_contract_mappings m
  WHERE m.catalog_id=catalog AND m.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
   SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,m.publication_order) AND k.known_from<=pinned_known_at));
 SELECT count(*) INTO total_settlements FROM market_data.exchange_settlement_revisions s
  WHERE s.catalog_id=catalog AND s.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
   SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,s.publication_order) AND k.known_from<=pinned_known_at));
 SELECT count(*) INTO total_promoted FROM market_data.exchange_settlement_promotions p
  WHERE p.catalog_id=catalog AND p.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
   SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,p.publication_order) AND k.known_from<=pinned_known_at));
 SELECT count(*) INTO total_statements FROM market_data.exchange_clearing_statements cs
  WHERE cs.catalog_id=catalog AND cs.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
   SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,cs.publication_order) AND k.known_from<=pinned_known_at));

 result=jsonb_build_object(
  'working',working,
  'canEdit',can_edit,
  'workingCeiling',working_ceiling,
  'counts',jsonb_build_object(
   'batchCount',total_batches,'settlementCount',total_settlements,'promotedCount',total_promoted,
   'mappingCount',total_mappings,'clearingStatementCount',total_statements),
  'mappings',(
   SELECT coalesce(jsonb_agg(row_json ORDER BY provider_code,exchange_code,contract_code,maturity_period,revision DESC),'[]')
   FROM (
    SELECT m.provider_code,m.exchange_code,m.contract_code,m.maturity_period,m.revision,
     jsonb_build_object(
      'id',m.id,'providerCode',m.provider_code,'exchangeCode',m.exchange_code,'productCode',m.product_code,
      'contractCode',m.contract_code,'maturityPeriod',m.maturity_period,'instrumentKind',m.instrument_kind,
      'optionRight',m.option_right,'strikePrice',trim_scale(m.strike_price)::text,'revision',m.revision,
      'definitionRevisionId',m.definition_revision_id,'seriesId',m.series_id,
      'referenceCatalogId',m.reference_catalog_id,'referenceRevisionId',m.reference_revision_id,
      'sourceCode',m.source_code,'publicationOrder',m.publication_order) AS row_json
    FROM market_data.exchange_contract_mappings m
    WHERE m.catalog_id=catalog AND m.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,m.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY m.provider_code,m.exchange_code,m.contract_code,m.maturity_period,m.revision DESC LIMIT 500) sub),
  'batches',(
   SELECT coalesce(jsonb_agg(row_json ORDER BY publication_order DESC,id),'[]')
   FROM (
    SELECT b.publication_order,b.id,
     jsonb_build_object(
      'id',b.id,'connectorId',b.connector_id,'providerCode',b.provider_code,'provenanceKind',b.provenance_kind,
      'intakeKind',b.intake_kind,'requestId',b.request_id,
      'startedAtUtc',to_char(b.started_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'completedAtUtc',to_char(b.completed_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'inputSha256',b.input_sha256,'outputSha256',b.output_sha256,'documents',b.evidence_documents,
      'tradingEnabled',b.trading_enabled,'recordCount',b.record_count,'publicationOrder',b.publication_order) AS row_json
    FROM market_data.exchange_intake_batches b
    WHERE b.catalog_id=catalog AND b.publication_order<=working_ceiling
     AND (b.intake_kind<>'trade_executions' OR can_read_stp)
     AND (NOT is_pinned OR EXISTS(
      SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,b.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY b.publication_order DESC,b.id LIMIT 500) sub),
  'settlements',(
   SELECT coalesce(jsonb_agg(row_json ORDER BY business_date DESC,provider_code,exchange_code,contract_code,revision_number DESC,id),'[]')
   FROM (
    SELECT s.business_date,s.provider_code,s.exchange_code,s.contract_code,s.revision_number,s.id,
     jsonb_build_object(
      'id',s.id,'batchId',s.batch_id,'provenanceKind',b.provenance_kind,'connectorId',b.connector_id,
      'providerCode',s.provider_code,'exchangeCode',s.exchange_code,'productCode',s.product_code,
      'contractCode',s.contract_code,'maturityPeriod',s.maturity_period,'instrumentKind',s.instrument_kind,
      'optionRight',s.option_right,'strikePrice',trim_scale(s.strike_price)::text,
      'businessDate',to_char(s.business_date,'YYYY-MM-DD'),
      'observedAtUtc',CASE WHEN s.observed_at IS NULL THEN NULL ELSE to_char(s.observed_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') END,
      'role',s.role,'publicationState',s.publication_state,'revisionNumber',s.revision_number,
      'price',trim_scale(s.price)::text,'currencyCode',s.currency_code,'quoteUnitCode',s.quote_unit_code,
      'volume',trim_scale(s.volume)::text,'openInterest',trim_scale(s.open_interest)::text,'documentSha256',s.document_sha256,
      'publicationOrder',s.publication_order,
      'promotion',(
       SELECT jsonb_build_object(
        'id',p.id,'mappingId',p.mapping_id,'observationId',p.observation_id,
        'definitionRevisionId',p.definition_revision_id,'seriesId',mp.series_id,'sourceCode',mp.source_code,
        'observedAtUtc',to_char(p.observed_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
        'correctsObservationId',p.corrects_observation_id,'publicationOrder',p.publication_order)
       FROM market_data.exchange_settlement_promotions p
       JOIN market_data.exchange_contract_mappings mp ON(mp.catalog_id,mp.id)=(p.catalog_id,p.mapping_id)
       WHERE(p.catalog_id,p.staged_settlement_id)=(s.catalog_id,s.id)
        AND p.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
         SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,p.publication_order) AND k.known_from<=pinned_known_at)))) AS row_json
    FROM market_data.exchange_settlement_revisions s
    JOIN market_data.exchange_intake_batches b ON(b.catalog_id,b.id)=(s.catalog_id,s.batch_id)
    WHERE s.catalog_id=catalog AND s.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,s.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY s.business_date DESC,s.provider_code,s.exchange_code,s.contract_code,s.revision_number DESC,s.id LIMIT 500) sub),
  'clearingStatements',(
   SELECT coalesce(jsonb_agg(row_json ORDER BY business_date DESC,clearing_house_code,account_code,statement_id,revision_number DESC),'[]')
   FROM (
    SELECT cs.business_date,cs.clearing_house_code,cs.account_code,cs.statement_id,cs.revision_number,
     jsonb_build_object(
      'id',cs.id,'batchId',cs.batch_id,'provenanceKind',b.provenance_kind,'connectorId',b.connector_id,
      'statementId',cs.statement_id,'revisionNumber',cs.revision_number,'predecessorStatementId',cs.predecessor_statement_id,
      'clearingHouseCode',cs.clearing_house_code,'clearingFirmCode',cs.clearing_firm_code,'accountCode',cs.account_code,
      'accountClass',cs.account_class,'businessDate',to_char(cs.business_date,'YYYY-MM-DD'),
      'asOfUtc',to_char(cs.as_of_utc,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
      'sourceVersion',cs.source_version,'documentSha256',cs.document_sha256,
      'positions',cs.positions,'requirements',cs.requirements,'publicationOrder',cs.publication_order) AS row_json
    FROM market_data.exchange_clearing_statements cs
    JOIN market_data.exchange_intake_batches b ON(b.catalog_id,b.id)=(cs.catalog_id,cs.batch_id)
    WHERE cs.catalog_id=catalog AND cs.publication_order<=working_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,cs.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY cs.business_date DESC,cs.clearing_house_code,cs.account_code,cs.statement_id,cs.revision_number DESC LIMIT 200) sub));
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR (can_edit AND security.market_access(catalog,'ImportObservations') IS NOT TRUE)
  OR (can_read_stp AND security.trading_access(catalog,'ReadTrades') IS NOT TRUE AND security.market_access(catalog,'ImportObservations') IS NOT TRUE) THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

CREATE FUNCTION market_data.read_exchange_stp(catalog uuid,as_of timestamptz,working_ceiling integer DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE working boolean;can_import boolean;can_read_trades boolean;can_book_trades boolean;can_read_stp boolean;
 is_pinned boolean;pinned_through integer;pinned_known_at timestamptz;pinned_effective_on date;
 order_ceiling integer;
 total_executions int:=0;total_booked int:=0;total_account_mappings int:=0;
 account_mappings_json jsonb:='[]'::jsonb;executions_json jsonb:='[]'::jsonb;
 books_json jsonb:='[]'::jsonb;entities_json jsonb:='[]'::jsonb;counterparties_json jsonb:='[]'::jsonb;
 result jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF as_of IS NULL OR NOT isfinite(as_of) THEN
  RAISE EXCEPTION 'exchange_intake_input' USING ERRCODE='22023';
 END IF;
 working=security.current_write_context();
 can_import=security.market_access(catalog,'ImportObservations') IS TRUE;
 can_read_trades=security.trading_access(catalog,'ReadTrades') IS TRUE;
 can_book_trades=working AND can_read_trades AND security.trading_access(catalog,'BookTrade') IS TRUE;
 can_read_stp=can_read_trades OR can_import;

 SELECT EXISTS(
   SELECT 1 FROM security.request_contexts c
   WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
    AND c.runtime_login=session_user AND c.market_context_id IS NOT NULL) INTO is_pinned;
 IF is_pinned THEN
  SELECT x.known_through,t.known_at,t.effective_on INTO pinned_through,pinned_known_at,pinned_effective_on
  FROM security.request_contexts c
  JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(c.market_catalog_id,c.market_context_id)
  JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(x.catalog_id,x.context_id)
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND x.catalog_id=catalog;
  IF pinned_through IS NULL THEN pinned_through=-1; END IF;
  IF pinned_effective_on IS NOT NULL AND abs(((as_of AT TIME ZONE 'UTC')::date) - pinned_effective_on) > 1 THEN
   RAISE EXCEPTION 'exchange_intake_input' USING ERRCODE='22023';
  END IF;
  order_ceiling=pinned_through;
 ELSE
  order_ceiling=coalesce(working_ceiling,(SELECT coalesce(max(p.publication_order),0) FROM trading.publications p WHERE p.catalog_id=catalog));
 END IF;

 IF can_read_stp THEN
  SELECT count(*) INTO total_executions FROM market_data.exchange_execution_revisions e
   WHERE e.catalog_id=catalog AND e.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
    SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,e.publication_order) AND k.known_from<=pinned_known_at));
  IF can_read_trades THEN
   SELECT count(*) INTO total_booked FROM market_data.exchange_execution_bookings bk
    WHERE bk.catalog_id=catalog AND bk.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,bk.publication_order) AND k.known_from<=pinned_known_at));
   SELECT count(*) INTO total_account_mappings FROM market_data.exchange_account_mappings m
    WHERE m.catalog_id=catalog AND m.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,m.publication_order) AND k.known_from<=pinned_known_at));

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',b.id,'name',b.name,'portfolioId',b.portfolio_id,'portfolio',p.name) ORDER BY b.name,b.id),'[]')
   INTO books_json
   FROM trading.books b
   JOIN trading.portfolios p ON(p.catalog_id,p.id)=(b.catalog_id,b.portfolio_id)
   WHERE b.catalog_id=catalog AND b.effective_at<=as_of AND p.effective_at<=as_of
    AND b.publication_order<=order_ceiling AND p.publication_order<=order_ceiling
    AND (NOT is_pinned OR (
     EXISTS(SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,b.publication_order) AND k.known_from<=pinned_known_at)
     AND EXISTS(SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,p.publication_order) AND k.known_from<=pinned_known_at)));

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',t.id,'revision',t.revision,'code',t.code,'name',t.name) ORDER BY t.code,t.id),'[]')
   INTO entities_json
   FROM (
    SELECT DISTINCT ON(le.id) le.id,le.revision,le.code,le.name
    FROM trading.legal_entities le
    WHERE le.catalog_id=catalog AND le.effective_at<=as_of AND le.publication_order<=order_ceiling
     AND (NOT is_pinned OR EXISTS(
      SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,le.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY le.id,le.revision DESC) t;

   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',t.id,'revision',t.revision,'code',t.code,'name',t.name) ORDER BY t.code,t.id),'[]')
   INTO counterparties_json
   FROM (
    SELECT DISTINCT ON(cp.id) cp.id,cp.revision,cp.code,cp.name
    FROM trading.counterparties cp
    WHERE cp.catalog_id=catalog AND cp.effective_at<=as_of AND cp.publication_order<=order_ceiling
     AND (NOT is_pinned OR EXISTS(
      SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,cp.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY cp.id,cp.revision DESC) t;

   SELECT coalesce(jsonb_agg(row_json ORDER BY provider_code,exchange_code,clearing_house_code,clearing_firm_code,account_code,revision DESC),'[]')
   INTO account_mappings_json
   FROM (
    SELECT m.provider_code,m.exchange_code,m.clearing_house_code,m.clearing_firm_code,m.account_code,m.revision,
     jsonb_build_object(
      'id',m.id,'providerCode',m.provider_code,'exchangeCode',m.exchange_code,
      'clearingHouseCode',m.clearing_house_code,'clearingFirmCode',m.clearing_firm_code,'accountCode',m.account_code,
      'revision',m.revision,'bookId',m.book_id,'bookName',bk.name,'portfolioName',pf.name,
      'legalEntityId',m.legal_entity_id,'legalEntityRevision',m.legal_entity_revision,'legalEntityCode',le.code,'legalEntityName',le.name,
      'counterpartyId',m.counterparty_id,'counterpartyRevision',m.counterparty_revision,'counterpartyCode',cp.code,'counterpartyName',cp.name,
      'clearingBrokerId',m.clearing_broker_id,'clearingBrokerRevision',m.clearing_broker_revision,'clearingBrokerCode',cb.code,'clearingBrokerName',cb.name,
      'executingBrokerId',m.executing_broker_id,'executingBrokerRevision',m.executing_broker_revision,
      'executingBrokerCode',xb.code,'executingBrokerName',xb.name,
      'publicationOrder',m.publication_order) AS row_json
    FROM market_data.exchange_account_mappings m
    JOIN trading.books bk ON(bk.catalog_id,bk.id)=(m.catalog_id,m.book_id)
    JOIN trading.portfolios pf ON(pf.catalog_id,pf.id)=(bk.catalog_id,bk.portfolio_id)
    JOIN trading.legal_entities le ON(le.catalog_id,le.id,le.revision)=(m.catalog_id,m.legal_entity_id,m.legal_entity_revision)
    JOIN trading.counterparties cp ON(cp.catalog_id,cp.id,cp.revision)=(m.catalog_id,m.counterparty_id,m.counterparty_revision)
    JOIN trading.counterparties cb ON(cb.catalog_id,cb.id,cb.revision)=(m.catalog_id,m.clearing_broker_id,m.clearing_broker_revision)
    LEFT JOIN trading.counterparties xb ON(xb.catalog_id,xb.id,xb.revision)=(m.catalog_id,m.executing_broker_id,m.executing_broker_revision)
    WHERE m.catalog_id=catalog AND m.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
     SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,m.publication_order) AND k.known_from<=pinned_known_at))
    ORDER BY m.provider_code,m.exchange_code,m.clearing_house_code,m.clearing_firm_code,m.account_code,m.revision DESC LIMIT 500) sub;
  END IF;

  SELECT coalesce(jsonb_agg(row_json ORDER BY trade_date DESC,executed_at DESC,execution_id,revision_number DESC,id),'[]')
  INTO executions_json
  FROM (
   SELECT e.trade_date,e.executed_at,e.execution_id,e.revision_number,e.id,
    jsonb_build_object(
     'id',e.id,'batchId',e.batch_id,'provenanceKind',b.provenance_kind,'connectorId',b.connector_id,
     'providerCode',e.provider_code,'exchangeCode',e.exchange_code,'clearingHouseCode',e.clearing_house_code,
     'executionId',e.execution_id,'revisionNumber',e.revision_number,'supersedesExecutionId',e.supersedes_execution_id,
     'highestVisibleRevision',(
      SELECT coalesce(max(e2.revision_number),e.revision_number)
      FROM market_data.exchange_execution_revisions e2
      WHERE (e2.catalog_id,e2.provider_code,e2.exchange_code,e2.execution_id)=(e.catalog_id,e.provider_code,e.exchange_code,e.execution_id)
       AND e2.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
        SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,e2.publication_order) AND k.known_from<=pinned_known_at))),
     'tradeDate',to_char(e.trade_date,'YYYY-MM-DD'),
     'executedAtUtc',to_char(e.executed_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
     'instrumentKind',e.instrument_kind,'productCode',e.product_code,'contractCode',e.contract_code,
     'maturityPeriod',e.maturity_period,'optionRight',e.option_right,'strikePrice',trim_scale(e.strike_price)::text,
     'side',e.side,'quantityLots',trim_scale(e.quantity_lots)::text,'executionPrice',trim_scale(e.execution_price)::text,
     'currencyCode',e.currency_code,'priceUnitCode',e.price_unit_code,'positionEffect',e.position_effect,
     'accountCode',e.account_code,'clearingFirmCode',e.clearing_firm_code,
     'executingBrokerCode',e.executing_broker_code,'counterpartyCode',e.counterparty_code,
     'status',e.status,'documentSha256',e.document_sha256,'dedupKey',e.dedup_key,'economicPayloadSha256',e.economic_payload_sha256,
     'publicationOrder',e.publication_order,
     'streamBooked',CASE WHEN can_read_trades THEN EXISTS(
      SELECT 1 FROM market_data.exchange_execution_bookings bk2
      WHERE (bk2.catalog_id,bk2.provider_code,bk2.exchange_code,bk2.execution_id)=(e.catalog_id,e.provider_code,e.exchange_code,e.execution_id)
       AND bk2.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
        SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,bk2.publication_order) AND k.known_from<=pinned_known_at)))
      ELSE false END,
     'booking',CASE WHEN can_read_trades THEN (
      SELECT jsonb_build_object(
       'id',bk.id,'accountMappingId',bk.account_mapping_id,'tradeId',bk.trade_id,'tradeRevision',bk.trade_revision,
       'bookId',bk.book_id,'bookName',tb.name,'definitionRevisionId',bk.definition_revision_id,
       'curveCode',bk.curve_code,'contractId',bk.contract_id,'signedLots',trim_scale(bk.signed_lots)::text,
       'executionPrice',trim_scale(bk.execution_price)::text,'publicationOrder',bk.publication_order)
      FROM market_data.exchange_execution_bookings bk
      JOIN trading.books tb ON(tb.catalog_id,tb.id)=(bk.catalog_id,bk.book_id)
      WHERE (bk.catalog_id,bk.staged_execution_id)=(e.catalog_id,e.id)
       AND bk.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
        SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,bk.publication_order) AND k.known_from<=pinned_known_at)))
      ELSE NULL END) AS row_json
   FROM market_data.exchange_execution_revisions e
   JOIN market_data.exchange_intake_batches b ON(b.catalog_id,b.id)=(e.catalog_id,e.batch_id)
   WHERE e.catalog_id=catalog AND e.publication_order<=order_ceiling AND (NOT is_pinned OR EXISTS(
    SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,e.publication_order) AND k.known_from<=pinned_known_at))
   ORDER BY e.trade_date DESC,e.executed_at DESC,e.execution_id,e.revision_number DESC,e.id LIMIT 500) sub;
 END IF;

 result=jsonb_build_object(
  'canReadStp',can_read_stp,
  'canReadTrades',can_read_trades,
  'canBookTrades',can_book_trades,
  'counts',jsonb_build_object(
   'executionCount',total_executions,'bookedExecutionCount',total_booked,'accountMappingCount',total_account_mappings),
  'accountMappings',account_mappings_json,
  'executions',executions_json,
  'books',books_json,
  'legalEntities',entities_json,
  'counterparties',counterparties_json);
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR (can_import AND security.market_access(catalog,'ImportObservations') IS NOT TRUE)
  OR (can_read_trades AND security.trading_access(catalog,'ReadTrades') IS NOT TRUE)
  OR (can_book_trades AND security.trading_access(catalog,'BookTrade') IS NOT TRUE) THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

CREATE FUNCTION market_data.save_exchange_account_mapping(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior market_data.exchange_intake_requests;head market_data.exchange_account_mappings;
 expected int;b_id uuid;le_id uuid;le_rev int;cp_id uuid;cp_rev int;cb_id uuid;cb_rev int;eb_id uuid;eb_rev int;
 canonical jsonb;f_hash bytea;cmd_hash bytea;ordinal int;new_id uuid;new_rev int;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=market_data.exchange_trading_actor(catalog,'BookTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>32768 THEN
  RAISE EXCEPTION 'exchange_account_mapping_input' USING ERRCODE='22023';
 END IF;
 expected=(body->>'expectedRevision')::int;
 b_id=(body->>'bookId')::uuid;
 le_id=(body->>'legalEntityId')::uuid;
 le_rev=(body->>'legalEntityRevision')::int;
 cp_id=(body->>'counterpartyId')::uuid;
 cp_rev=(body->>'counterpartyRevision')::int;
 cb_id=(body->>'clearingBrokerId')::uuid;
 cb_rev=(body->>'clearingBrokerRevision')::int;
 eb_id=CASE WHEN NULLIF(body->>'executingBrokerId','') IS NULL THEN NULL ELSE (body->>'executingBrokerId')::uuid END;
 eb_rev=CASE WHEN NULLIF(body->>'executingBrokerRevision','') IS NULL THEN NULL ELSE (body->>'executingBrokerRevision')::int END;
 IF expected IS NULL OR expected<0 OR b_id IS NULL OR le_id IS NULL OR le_rev IS NULL OR le_rev<=0
  OR cp_id IS NULL OR cp_rev IS NULL OR cp_rev<=0 OR cb_id IS NULL OR cb_rev IS NULL OR cb_rev<=0
  OR (eb_id IS NULL)<>(eb_rev IS NULL) OR (eb_rev IS NOT NULL AND eb_rev<=0) THEN
  RAISE EXCEPTION 'exchange_account_mapping_input' USING ERRCODE='22023';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM trading.books b JOIN trading.portfolios p ON(p.catalog_id,p.id)=(b.catalog_id,b.portfolio_id) WHERE(b.catalog_id,b.id)=(catalog,b_id))
  OR NOT EXISTS(SELECT 1 FROM trading.legal_entities le WHERE(le.catalog_id,le.id,le.revision)=(catalog,le_id,le_rev))
  OR NOT EXISTS(SELECT 1 FROM trading.counterparties cp WHERE(cp.catalog_id,cp.id,cp.revision)=(catalog,cp_id,cp_rev))
  OR NOT EXISTS(SELECT 1 FROM trading.counterparties cb WHERE(cb.catalog_id,cb.id,cb.revision)=(catalog,cb_id,cb_rev))
  OR (eb_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM trading.counterparties eb WHERE(eb.catalog_id,eb.id,eb.revision)=(catalog,eb_id,eb_rev))) THEN
  RAISE EXCEPTION 'exchange_account_mapping_target' USING ERRCODE='22023';
 END IF;
 canonical=jsonb_build_object(
  'providerCode',body->>'providerCode','exchangeCode',body->>'exchangeCode',
  'clearingHouseCode',body->>'clearingHouseCode','clearingFirmCode',body->>'clearingFirmCode','accountCode',body->>'accountCode',
  'bookId',b_id,'legalEntityId',le_id,'legalEntityRevision',le_rev,'counterpartyId',cp_id,'counterpartyRevision',cp_rev,
  'clearingBrokerId',cb_id,'clearingBrokerRevision',cb_rev,'executingBrokerId',eb_id,'executingBrokerRevision',eb_rev);
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=sha256(f_hash||int4send(expected));
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF FOUND THEN
  IF prior.kind<>'account_mapping' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001'; END IF;
  RETURN prior.outcome;
 END IF;
 SELECT * INTO head FROM market_data.exchange_account_mappings m
 WHERE (m.catalog_id,m.provider_code,m.exchange_code,m.clearing_house_code,m.clearing_firm_code,m.account_code)=
  (catalog,body->>'providerCode',body->>'exchangeCode',body->>'clearingHouseCode',body->>'clearingFirmCode',body->>'accountCode')
 ORDER BY m.revision DESC LIMIT 1;
 IF head.id IS NOT NULL AND head.fact_hash=f_hash THEN
  new_id=head.id;new_rev=head.revision;
 ELSE
  IF expected<>coalesce(head.revision,0) THEN RAISE EXCEPTION 'exchange_account_mapping_stale' USING ERRCODE='40001'; END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();new_rev=expected+1;
  INSERT INTO market_data.exchange_account_mappings VALUES(
   catalog,new_id,body->>'providerCode',body->>'exchangeCode',body->>'clearingHouseCode',body->>'clearingFirmCode',body->>'accountCode',
   new_rev,b_id,le_id,le_rev,cp_id,cp_rev,cb_id,cb_rev,eb_id,eb_rev,actor,ordinal,f_hash);
 END IF;
 IF market_data.exchange_trading_actor(catalog,'BookTrade') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'revision',new_rev,'bookId',b_id,
  'legalEntityId',le_id,'legalEntityRevision',le_rev,'counterpartyId',cp_id,'counterpartyRevision',cp_rev,
  'clearingBrokerId',cb_id,'clearingBrokerRevision',cb_rev,'executingBrokerId',eb_id,'executingBrokerRevision',eb_rev);
 INSERT INTO market_data.exchange_intake_requests VALUES(catalog,actor,request,'account_mapping',cmd_hash,result);
 RETURN result;
END$$;

CREATE FUNCTION market_data.record_exchange_execution_batch(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior market_data.exchange_intake_requests;existing_batch market_data.exchange_intake_batches;
 existing_row market_data.exchange_execution_revisions;
 receipt jsonb;executions jsonb;item jsonb;cmd_hash bytea;f_hash bytea;
 ordinal int;b_id uuid;first_existing_batch uuid;e_id uuid;
 inserted_count int:=0;duplicate_count int:=0;new_needed int:=0;ids jsonb:='[]'::jsonb;
 opt_right text;strike ref_data.exact_number;qty ref_data.exact_number;px ref_data.exact_number;
 pos_eff text;supersedes text;exec_brk text;cpty text;rev_num int;exec_at timestamptz;
 item_key text;seen_keys text[]:=ARRAY[]::text[];result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'ImportObservations');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>1048576 THEN
  RAISE EXCEPTION 'exchange_intake_input' USING ERRCODE='22023';
 END IF;
 receipt=body->'receipt';executions=body->'executions';
 IF jsonb_typeof(receipt)<>'object' OR jsonb_typeof(executions)<>'array' OR jsonb_array_length(executions)<1 OR jsonb_array_length(executions)>500
  OR (receipt->>'requestId')::uuid IS DISTINCT FROM request THEN
  RAISE EXCEPTION 'exchange_intake_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=sha256(convert_to(jsonb_build_object(
  'connectorId',receipt->>'connectorId','providerCode',receipt->>'providerCode','provenanceKind',receipt->>'provenanceKind',
  'inputSha256',receipt->>'inputSha256','outputSha256',receipt->>'outputSha256','executions',executions)::text,'UTF8'));
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF FOUND THEN
  IF prior.kind<>'executions' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001'; END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;
 SELECT * INTO existing_batch FROM market_data.exchange_intake_batches b WHERE(b.catalog_id,b.request_id)=(catalog,request);
 IF FOUND THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;

 -- Pass 1: validate intra-batch uniqueness and detect whether any new row must be written (D238 zero-phantom-batch guard).
 FOR item IN SELECT t.value FROM jsonb_array_elements(executions) WITH ORDINALITY AS t(value,ord) ORDER BY (t.value->>'revisionNumber')::int ASC,t.ord ASC LOOP
  rev_num=(item->>'revisionNumber')::int;
  item_key=coalesce(item->>'providerCode','')||'|'||coalesce(item->>'exchangeCode','')||'|'||coalesce(item->>'executionId','')||'|'||coalesce(rev_num::text,'');
  IF item_key = ANY(seen_keys) THEN
   RAISE EXCEPTION 'exchange_intake_input' USING ERRCODE='22023';
  END IF;
  seen_keys=array_append(seen_keys,item_key);
  SELECT * INTO existing_row FROM market_data.exchange_execution_revisions e
  WHERE (e.catalog_id,e.provider_code,e.exchange_code,e.execution_id,e.revision_number)=
   (catalog,item->>'providerCode',item->>'exchangeCode',item->>'executionId',rev_num);
  IF NOT FOUND THEN
   new_needed=new_needed+1;
  ELSIF first_existing_batch IS NULL THEN
   first_existing_batch=existing_row.batch_id;
  END IF;
 END LOOP;

 IF new_needed>0 THEN
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  b_id=gen_random_uuid();
  INSERT INTO market_data.exchange_intake_batches VALUES(
   catalog,b_id,receipt->>'connectorId',receipt->>'providerCode',receipt->>'provenanceKind','trade_executions',
   request,(receipt->>'startedAtUtc')::timestamptz,(receipt->>'completedAtUtc')::timestamptz,
   receipt->>'inputSha256',receipt->>'outputSha256',receipt->'documents',false,new_needed,actor,ordinal);
 ELSE
  b_id=first_existing_batch;
 END IF;

 FOR item IN SELECT t.value FROM jsonb_array_elements(executions) WITH ORDINALITY AS t(value,ord) ORDER BY (t.value->>'revisionNumber')::int ASC,t.ord ASC LOOP
  opt_right=NULLIF(item->>'optionRight','');
  strike=CASE WHEN NULLIF(item->>'strikePrice','') IS NULL THEN NULL ELSE trim_scale((item->>'strikePrice')::numeric) END;
  qty=trim_scale((item->>'quantityLots')::numeric);
  px=trim_scale((item->>'executionPrice')::numeric);
  pos_eff=NULLIF(item->>'positionEffect','');
  supersedes=NULLIF(item->>'supersedesExecutionId','');
  exec_brk=NULLIF(item->>'executingBrokerCode','');
  cpty=NULLIF(item->>'counterpartyCode','');
  rev_num=(item->>'revisionNumber')::int;
  exec_at=(item->>'executedAtUtc')::timestamptz;
  f_hash=sha256(convert_to(jsonb_build_object(
   'providerCode',item->>'providerCode','exchangeCode',item->>'exchangeCode','clearingHouseCode',item->>'clearingHouseCode',
   'executionId',item->>'executionId','revisionNumber',rev_num,'supersedesExecutionId',supersedes,
   'tradeDate',item->>'tradeDate','executedAtUtc',exec_at,'instrumentKind',item->>'instrumentKind',
   'productCode',item->>'productCode','contractCode',item->>'contractCode','maturityPeriod',item->>'maturityPeriod',
   'optionRight',opt_right,'strikePrice',trim_scale(strike)::text,'side',item->>'side',
   'quantityLots',qty::text,'executionPrice',px::text,'currencyCode',item->>'currencyCode','priceUnitCode',item->>'priceUnitCode',
   'positionEffect',pos_eff,'accountCode',item->>'accountCode','clearingFirmCode',item->>'clearingFirmCode',
   'executingBrokerCode',exec_brk,'counterpartyCode',cpty,'status',item->>'status')::text,'UTF8'));
  SELECT * INTO existing_row FROM market_data.exchange_execution_revisions e
  WHERE (e.catalog_id,e.provider_code,e.exchange_code,e.execution_id,e.revision_number)=
   (catalog,item->>'providerCode',item->>'exchangeCode',item->>'executionId',rev_num);
  IF FOUND THEN
   IF existing_row.fact_hash<>f_hash OR existing_row.economic_payload_sha256<>(item->>'economicPayloadSha256') THEN
    RAISE EXCEPTION 'exchange_execution_conflict' USING ERRCODE='40001';
   END IF;
   duplicate_count=duplicate_count+1;
   ids=ids||jsonb_build_array(existing_row.id);
  ELSE
   IF rev_num>1 AND NOT EXISTS(
    SELECT 1 FROM market_data.exchange_execution_revisions p
    WHERE (p.catalog_id,p.provider_code,p.exchange_code,p.execution_id,p.revision_number)=
     (catalog,item->>'providerCode',item->>'exchangeCode',item->>'executionId',rev_num-1)) THEN
    RAISE EXCEPTION 'exchange_execution_predecessor' USING ERRCODE='40001';
   END IF;
   e_id=gen_random_uuid();
   INSERT INTO market_data.exchange_execution_revisions VALUES(
    catalog,e_id,b_id,item->>'providerCode',item->>'exchangeCode',item->>'clearingHouseCode',
    item->>'executionId',rev_num,supersedes,(item->>'tradeDate')::date,exec_at,
    item->>'instrumentKind',item->>'productCode',item->>'contractCode',item->>'maturityPeriod',opt_right,strike,
    item->>'side',qty,px,item->>'currencyCode',item->>'priceUnitCode',pos_eff,
    item->>'accountCode',item->>'clearingFirmCode',exec_brk,cpty,item->>'status',
    item->>'documentSha256',item->>'dedupKey',item->>'economicPayloadSha256',f_hash,ordinal);
   inserted_count=inserted_count+1;
   ids=ids||jsonb_build_array(e_id);
  END IF;
 END LOOP;
 IF security.custom_curve_actor(catalog,'ImportObservations') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('batchId',b_id,'insertedCount',inserted_count,'duplicateCount',duplicate_count,'executionIds',ids,'replayed',false);
 INSERT INTO market_data.exchange_intake_requests VALUES(catalog,actor,request,'executions',cmd_hash,result);
 RETURN result;
END$$;

CREATE FUNCTION market_data.replay_exchange_execution_booking(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior market_data.exchange_intake_requests;
 staged_id uuid;acct_map_id uuid;def_rev uuid;curve text;c_id uuid;memo_norm text;cmd_hash bytea;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 actor=market_data.exchange_trading_actor(catalog,'BookTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 staged_id=(body->>'stagedExecutionId')::uuid;
 acct_map_id=(body->>'accountMappingId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 curve=body->>'curveCode';
 c_id=(body->>'contractId')::uuid;
 memo_norm=NULLIF(btrim(coalesce(body->>'memo','')),'');
 IF staged_id IS NULL OR acct_map_id IS NULL OR def_rev IS NULL OR curve IS NULL OR c_id IS NULL OR (memo_norm IS NOT NULL AND length(memo_norm)>4000) THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=market_data.exchange_execution_book_hash(staged_id,acct_map_id,def_rev,curve,c_id,memo_norm);
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF market_data.exchange_trading_actor(catalog,'BookTrade') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF NOT FOUND THEN
  RETURN NULL;
 END IF;
 IF prior.kind<>'execution_book' OR prior.command_hash<>cmd_hash THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;
 RETURN prior.outcome||jsonb_build_object('replayed',true);
END$$;

CREATE FUNCTION market_data.prepare_exchange_execution_booking(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior market_data.exchange_intake_requests;
 staged market_data.exchange_execution_revisions;acct_map market_data.exchange_account_mappings;
 staged_id uuid;acct_map_id uuid;def_rev uuid;curve text;c_id uuid;memo_norm text;cmd_hash bytea;
 q_curr_code text;q_curr_display text;q_multiplier ref_data.exact_number;u_code text;u_symbol text;
 v_signed_lots ref_data.exact_number;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=market_data.exchange_trading_actor(catalog,'BookTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 staged_id=(body->>'stagedExecutionId')::uuid;
 acct_map_id=(body->>'accountMappingId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 curve=body->>'curveCode';
 c_id=(body->>'contractId')::uuid;
 memo_norm=NULLIF(btrim(coalesce(body->>'memo','')),'');
 IF staged_id IS NULL OR acct_map_id IS NULL OR def_rev IS NULL OR curve IS NULL OR c_id IS NULL OR (memo_norm IS NOT NULL AND length(memo_norm)>4000) THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=market_data.exchange_execution_book_hash(staged_id,acct_map_id,def_rev,curve,c_id,memo_norm);
 SELECT * INTO prior FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'execution_book' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001'; END IF;
  IF market_data.exchange_trading_actor(catalog,'BookTrade') IS DISTINCT FROM actor THEN
   RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
  END IF;
  RETURN jsonb_build_object('replayed',true,'outcome',prior.outcome||jsonb_build_object('replayed',true));
 END IF;
 IF EXISTS(SELECT 1 FROM trading.trades t WHERE(t.catalog_id,t.operation_id)=(catalog,req_id))
  OR EXISTS(SELECT 1 FROM trading.trade_revisions tr WHERE(tr.catalog_id,tr.operation_id)=(catalog,req_id)) THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;
 SELECT * INTO staged FROM market_data.exchange_execution_revisions e WHERE(e.catalog_id,e.id)=(catalog,staged_id);
 IF staged.id IS NULL OR NOT market_data.exchange_intake_visible(catalog,staged.publication_order) THEN
  RAISE EXCEPTION 'exchange_execution_missing' USING ERRCODE='22023';
 END IF;
 IF staged.instrument_kind<>'Future' THEN
  RAISE EXCEPTION 'exchange_stp_unsupported_kind' USING ERRCODE='22023';
 END IF;
 IF staged.status NOT IN('New','Amended') THEN
  RAISE EXCEPTION 'exchange_stp_cancelled' USING ERRCODE='22023';
 END IF;
 IF staged.quantity_lots<>trunc(staged.quantity_lots) OR staged.quantity_lots<=0 OR staged.quantity_lots>100000 THEN
  RAISE EXCEPTION 'exchange_stp_lots' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_revisions newer
  WHERE (newer.catalog_id,newer.provider_code,newer.exchange_code,newer.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)
   AND newer.revision_number>staged.revision_number) THEN
  RAISE EXCEPTION 'exchange_execution_superseded' USING ERRCODE='40001';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_bookings bk
  WHERE (bk.catalog_id,bk.provider_code,bk.exchange_code,bk.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)) THEN
  RAISE EXCEPTION 'exchange_execution_already_booked' USING ERRCODE='40001';
 END IF;
 SELECT * INTO acct_map FROM market_data.exchange_account_mappings m WHERE(m.catalog_id,m.id)=(catalog,acct_map_id);
 IF acct_map.id IS NULL OR NOT market_data.exchange_intake_visible(catalog,acct_map.publication_order)
  OR (acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   IS DISTINCT FROM (staged.provider_code,staged.exchange_code,staged.clearing_house_code,staged.clearing_firm_code,staged.account_code) THEN
  RAISE EXCEPTION 'exchange_account_mapping_mismatch' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_account_mappings newer_m
  WHERE (newer_m.catalog_id,newer_m.provider_code,newer_m.exchange_code,newer_m.clearing_house_code,newer_m.clearing_firm_code,newer_m.account_code)=
   (catalog,acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   AND newer_m.revision>acct_map.revision) THEN
  RAISE EXCEPTION 'exchange_account_mapping_stale' USING ERRCODE='40001';
 END IF;
 IF NOT security.custom_curve_source_visible(catalog,def_rev) THEN
  RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';
 END IF;
 SELECT c.code,c.display_code,q.multiplier,u.code,u.symbol INTO q_curr_code,q_curr_display,q_multiplier,u_code,u_symbol
 FROM market_data.curve_members cm
 JOIN market_data.curves cv ON(cv.catalog_id,cv.revision_id,cv.code)=(cm.catalog_id,cm.revision_id,cm.curve_code)
 JOIN market_data.contracts ct ON(ct.catalog_id,ct.revision_id,ct.id)=(cm.catalog_id,cm.revision_id,cm.contract_id)
 JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(cv.reference_catalog_id,cv.reference_revision_id,cv.quote_code)
 JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code)
 JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(q.catalog_id,q.revision_id,q.quantity_code)
 JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
 WHERE (cm.catalog_id,cm.revision_id,cm.curve_code,cm.contract_id)=(catalog,def_rev,curve,c_id)
  AND ct.kind='future' AND cv.rule='direct';
 IF q_curr_code IS NULL THEN
  RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';
 END IF;
 IF upper(q_curr_code) IS DISTINCT FROM staged.currency_code AND upper(q_curr_display) IS DISTINCT FROM staged.currency_code THEN
  RAISE EXCEPTION 'exchange_stp_currency' USING ERRCODE='22023';
 END IF;
 IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
  ) THEN
  RAISE EXCEPTION 'exchange_stp_unit' USING ERRCODE='22023';
 END IF;
 IF market_data.exchange_trading_actor(catalog,'BookTrade') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 v_signed_lots=CASE WHEN staged.side='Buy' THEN staged.quantity_lots ELSE -staged.quantity_lots END;
 RETURN jsonb_build_object(
  'replayed',false,
  'signedLots',trim_scale(v_signed_lots)::text,
  'executionPrice',trim_scale(staged.execution_price)::text,
  'positionEffect',CASE staged.position_effect WHEN 'Open' THEN 'open' WHEN 'Close' THEN 'close' ELSE NULL END,
  'providerCode',staged.provider_code,'exchangeCode',staged.exchange_code,'executionId',staged.execution_id,
  'revisionNumber',staged.revision_number,'clearingFirmCode',staged.clearing_firm_code,'accountCode',staged.account_code,
  'bookId',acct_map.book_id,'legalEntityId',acct_map.legal_entity_id,'legalEntityRevision',acct_map.legal_entity_revision,
  'counterpartyId',acct_map.counterparty_id,'counterpartyRevision',acct_map.counterparty_revision,
  'clearingBrokerId',acct_map.clearing_broker_id,'clearingBrokerRevision',acct_map.clearing_broker_revision,
  'executingBrokerId',acct_map.executing_broker_id,'executingBrokerRevision',acct_map.executing_broker_revision);
END$$;

CREATE FUNCTION market_data.complete_exchange_execution_booking(catalog uuid,req_id uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;staged market_data.exchange_execution_revisions;acct_map market_data.exchange_account_mappings;
 tr trading.trade_revisions;fm trading.futures_revision_markets;eb trading.execution_brokers;bk_name text;
 q_curr_code text;q_curr_display text;q_multiplier ref_data.exact_number;u_code text;u_symbol text;
 staged_id uuid;acct_map_id uuid;def_rev uuid;curve text;c_id uuid;memo_norm text;expected_memo text;
 target_trade_id uuid;target_trade_rev int;v_signed_lots ref_data.exact_number;expected_pos text;
 fresh boolean;cmd_hash bytea;ordinal int;booking_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=market_data.exchange_trading_actor(catalog,'BookTrade');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 staged_id=(body->>'stagedExecutionId')::uuid;
 acct_map_id=(body->>'accountMappingId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 curve=body->>'curveCode';
 c_id=(body->>'contractId')::uuid;
 target_trade_id=(body->>'tradeId')::uuid;
 target_trade_rev=(body->>'tradeRevision')::int;
 memo_norm=NULLIF(btrim(coalesce(body->>'memo','')),'');
 IF staged_id IS NULL OR acct_map_id IS NULL OR def_rev IS NULL OR curve IS NULL OR c_id IS NULL
  OR target_trade_id IS NULL OR target_trade_rev IS DISTINCT FROM 1
  OR (memo_norm IS NOT NULL AND length(memo_norm)>4000) THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_intake_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id)) THEN
  RAISE EXCEPTION 'exchange_request_conflict' USING ERRCODE='40001';
 END IF;
 SELECT * INTO staged FROM market_data.exchange_execution_revisions e WHERE(e.catalog_id,e.id)=(catalog,staged_id);
 IF staged.id IS NULL OR staged.instrument_kind<>'Future' OR staged.status NOT IN('New','Amended') THEN
  RAISE EXCEPTION 'exchange_execution_missing' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_revisions newer
  WHERE (newer.catalog_id,newer.provider_code,newer.exchange_code,newer.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)
   AND newer.revision_number>staged.revision_number) THEN
  RAISE EXCEPTION 'exchange_execution_superseded' USING ERRCODE='40001';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_execution_bookings bk
  WHERE (bk.catalog_id,bk.provider_code,bk.exchange_code,bk.execution_id)=(catalog,staged.provider_code,staged.exchange_code,staged.execution_id)) THEN
  RAISE EXCEPTION 'exchange_execution_already_booked' USING ERRCODE='40001';
 END IF;
 SELECT * INTO acct_map FROM market_data.exchange_account_mappings m WHERE(m.catalog_id,m.id)=(catalog,acct_map_id);
 IF acct_map.id IS NULL
  OR (acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   IS DISTINCT FROM (staged.provider_code,staged.exchange_code,staged.clearing_house_code,staged.clearing_firm_code,staged.account_code) THEN
  RAISE EXCEPTION 'exchange_account_mapping_mismatch' USING ERRCODE='22023';
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.exchange_account_mappings newer_m
  WHERE (newer_m.catalog_id,newer_m.provider_code,newer_m.exchange_code,newer_m.clearing_house_code,newer_m.clearing_firm_code,newer_m.account_code)=
   (catalog,acct_map.provider_code,acct_map.exchange_code,acct_map.clearing_house_code,acct_map.clearing_firm_code,acct_map.account_code)
   AND newer_m.revision>acct_map.revision) THEN
  RAISE EXCEPTION 'exchange_account_mapping_stale' USING ERRCODE='40001';
 END IF;
 IF NOT security.custom_curve_source_visible(catalog,def_rev) THEN
  RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';
 END IF;
 SELECT c.code,c.display_code,q.multiplier,u.code,u.symbol INTO q_curr_code,q_curr_display,q_multiplier,u_code,u_symbol
 FROM market_data.curve_members cm
 JOIN market_data.curves cv ON(cv.catalog_id,cv.revision_id,cv.code)=(cm.catalog_id,cm.revision_id,cm.curve_code)
 JOIN market_data.contracts ct ON(ct.catalog_id,ct.revision_id,ct.id)=(cm.catalog_id,cm.revision_id,cm.contract_id)
 JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(cv.reference_catalog_id,cv.reference_revision_id,cv.quote_code)
 JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code)
 JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(q.catalog_id,q.revision_id,q.quantity_code)
 JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
 WHERE (cm.catalog_id,cm.revision_id,cm.curve_code,cm.contract_id)=(catalog,def_rev,curve,c_id)
  AND ct.kind='future' AND cv.rule='direct';
 IF q_curr_code IS NULL THEN
  RAISE EXCEPTION 'exchange_stp_target' USING ERRCODE='22023';
 END IF;
 IF upper(q_curr_code) IS DISTINCT FROM staged.currency_code AND upper(q_curr_display) IS DISTINCT FROM staged.currency_code THEN
  RAISE EXCEPTION 'exchange_stp_currency' USING ERRCODE='22023';
 END IF;
 IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
  ) THEN
  RAISE EXCEPTION 'exchange_stp_unit' USING ERRCODE='22023';
 END IF;
 v_signed_lots=CASE WHEN staged.side='Buy' THEN staged.quantity_lots ELSE -staged.quantity_lots END;
 expected_pos=CASE staged.position_effect WHEN 'Open' THEN 'open' WHEN 'Close' THEN 'close' ELSE NULL END;
 expected_memo=coalesce(memo_norm,'STP '||staged.provider_code||'/'||staged.exchange_code||' '||staged.execution_id||' rev '||staged.revision_number::text||' ('||staged.clearing_firm_code||'/'||staged.account_code||')');
 SELECT * INTO tr FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id,r.revision)=(catalog,target_trade_id,target_trade_rev);
 SELECT * INTO fm FROM trading.futures_revision_markets m WHERE(m.catalog_id,m.trade_id,m.revision)=(catalog,target_trade_id,target_trade_rev);
 SELECT * INTO eb FROM trading.execution_brokers b WHERE(b.catalog_id,b.trade_id,b.revision)=(catalog,target_trade_id,target_trade_rev);
 IF tr.trade_id IS NULL OR fm.trade_id IS NULL OR eb.trade_id IS NULL
  OR tr.event_kind IS DISTINCT FROM 'booked'
  OR tr.operation_id IS DISTINCT FROM req_id OR tr.actor_id IS DISTINCT FROM actor
  OR tr.book_id IS DISTINCT FROM acct_map.book_id
  OR tr.lots IS DISTINCT FROM v_signed_lots OR tr.execution_price IS DISTINCT FROM staged.execution_price
  OR tr.memo IS DISTINCT FROM expected_memo
  OR (tr.legal_entity_id,tr.legal_entity_revision,tr.counterparty_id,tr.counterparty_revision)
   IS DISTINCT FROM (acct_map.legal_entity_id,acct_map.legal_entity_revision,acct_map.counterparty_id,acct_map.counterparty_revision)
  OR (eb.clearing_broker_id,eb.clearing_broker_revision,eb.executing_broker_id,eb.executing_broker_revision,eb.position_effect)
   IS DISTINCT FROM (acct_map.clearing_broker_id,acct_map.clearing_broker_revision,acct_map.executing_broker_id,acct_map.executing_broker_revision,expected_pos)
  OR (fm.definition_revision_id,fm.curve_code,fm.contract_id) IS DISTINCT FROM (def_rev,curve,c_id) THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 SELECT p.publication_xid=pg_current_xact_id() INTO fresh FROM trading.publications p WHERE(p.catalog_id,p.publication_order)=(catalog,tr.publication_order);
 IF fresh IS NOT TRUE THEN
  RAISE EXCEPTION 'exchange_book_input' USING ERRCODE='22023';
 END IF;
 SELECT b.name INTO bk_name FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,acct_map.book_id);
 ordinal=tr.publication_order;
 booking_id=gen_random_uuid();
 INSERT INTO market_data.exchange_execution_bookings VALUES(
  catalog,booking_id,staged_id,staged.provider_code,staged.exchange_code,staged.execution_id,
  acct_map_id,def_rev,curve,c_id,acct_map.book_id,target_trade_id,target_trade_rev,v_signed_lots,staged.execution_price,actor,ordinal);
 IF market_data.exchange_trading_actor(catalog,'BookTrade') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 cmd_hash=market_data.exchange_execution_book_hash(staged_id,acct_map_id,def_rev,curve,c_id,memo_norm);
 result=jsonb_build_object(
  'bookingId',booking_id,'stagedExecutionId',staged_id,'accountMappingId',acct_map_id,
  'tradeId',target_trade_id,'tradeRevision',target_trade_rev,'bookId',acct_map.book_id,'bookName',bk_name,
  'definitionRevisionId',def_rev,'curveCode',curve,'contractId',c_id,
  'signedLots',trim_scale(v_signed_lots)::text,'executionPrice',trim_scale(staged.execution_price)::text,
  'publicationOrder',ordinal,'replayed',false);
 INSERT INTO market_data.exchange_intake_requests VALUES(catalog,actor,req_id,'execution_book',cmd_hash,result);
 RETURN result;
END$$;

DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure signature,p.proname FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
 WHERE n.nspname='market_data' AND p.proname IN(
  'exchange_trading_actor','exchange_execution_book_hash','read_exchange_intake','read_exchange_stp',
  'save_exchange_account_mapping','record_exchange_execution_batch','replay_exchange_execution_booking',
  'prepare_exchange_execution_booking','complete_exchange_execution_booking') LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
  IF f.proname NOT IN('exchange_trading_actor','exchange_execution_book_hash') THEN
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f.signature);
  END IF;
 END LOOP;
END$$;
COMMIT;
