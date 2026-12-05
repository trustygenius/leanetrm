-- Unbounded latest-mapping lookup for live internal-book clearing reconciliation (D532).
-- Returns all latest visible contract mappings matching the requested native series IDs
-- under the exact bound D375 knowledge cutoff, without the 500-row UI table cap or
-- unrelated batch/settlement/statement scans.
BEGIN;

CREATE FUNCTION market_data.read_latest_exchange_contract_mappings(catalog uuid,series_ids uuid[]) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE is_pinned boolean;pinned_through integer;pinned_known_at timestamptz;result jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 IF series_ids IS NULL OR coalesce(array_length(series_ids,1),0)=0 THEN
  RETURN '[]'::jsonb;
 END IF;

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
 END IF;

 SELECT coalesce(jsonb_agg(row_json ORDER BY provider_code,exchange_code,contract_code,maturity_period),'[]') INTO result
 FROM (
  SELECT DISTINCT ON (m.provider_code,m.exchange_code,m.product_code,m.contract_code,m.maturity_period,m.instrument_kind,coalesce(m.option_right,''),coalesce(m.strike_price,-1))
   m.provider_code,m.exchange_code,m.contract_code,m.maturity_period,m.series_id,
   jsonb_build_object(
    'id',m.id,'providerCode',m.provider_code,'exchangeCode',m.exchange_code,'productCode',m.product_code,
    'contractCode',m.contract_code,'maturityPeriod',m.maturity_period,'instrumentKind',m.instrument_kind,
    'optionRight',m.option_right,'strikePrice',trim_scale(m.strike_price)::text,'revision',m.revision,
    'definitionRevisionId',m.definition_revision_id,'seriesId',m.series_id,
    'referenceCatalogId',m.reference_catalog_id,'referenceRevisionId',m.reference_revision_id,
    'sourceCode',m.source_code,'publicationOrder',m.publication_order) AS row_json
  FROM market_data.exchange_contract_mappings m
  WHERE m.catalog_id=catalog
   AND (NOT is_pinned OR (m.publication_order<=pinned_through AND EXISTS(
    SELECT 1 FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(catalog,m.publication_order) AND k.known_from<=pinned_known_at)))
  ORDER BY m.provider_code,m.exchange_code,m.product_code,m.contract_code,m.maturity_period,m.instrument_kind,coalesce(m.option_right,''),coalesce(m.strike_price,-1),m.revision DESC
 ) sub WHERE sub.series_id=ANY(series_ids);

 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'exchange_denied' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

ALTER FUNCTION market_data.read_latest_exchange_contract_mappings(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.read_latest_exchange_contract_mappings(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.read_latest_exchange_contract_mappings(uuid,uuid[]) TO openetrm_runtime;
COMMIT;
