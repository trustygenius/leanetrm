-- ISO market contracts, versioned pricing-node topology, exact-rational node
-- remaps, multi-component LMP storage, and ISO auction clearing marks (D544).
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);

-- Sealed ISO market reference contracts: explicit clocks, settlement cadences,
-- LMP decomposition structure, congestion payoff sign, FTR rules, and tolerances.
CREATE TABLE ref_data.iso_markets(
 catalog_id uuid NOT NULL,
 revision_id uuid NOT NULL,
 code ref_data.code NOT NULL,
 name text NOT NULL CHECK(name=btrim(name) AND length(name) BETWEEN 1 AND 128),
 clock_code ref_data.code NOT NULL,
 currency_code ref_data.code NOT NULL,
 energy_quantity_code ref_data.code NOT NULL,
 power_quantity_code ref_data.code NOT NULL,
 holiday_calendar_code ref_data.code NOT NULL,
 da_settlement_minutes integer NOT NULL CHECK(da_settlement_minutes IN(15,60)),
 rt_physical_settlement_minutes integer NOT NULL CHECK(rt_physical_settlement_minutes IN(5,15,60)),
 rt_fmm_minutes integer CHECK(rt_fmm_minutes IS NULL OR rt_fmm_minutes IN(5,15)),
 rt_virtual_settlement_basis text NOT NULL CHECK(rt_virtual_settlement_basis IN('hourly_integrated_rt_lmp','hourly_mean_15m_spp','hourly_mean_15m_fmm_lmp')),
 lmp_structure text NOT NULL CHECK(lmp_structure IN('energy_congestion_loss','single_spp')),
 congestion_payoff_sign smallint NOT NULL CHECK(congestion_payoff_sign IN(-1,1)),
 ftr_settlement_measure text NOT NULL CHECK(ftr_settlement_measure IN('congestion_component','settlement_point_price')),
 ftr_supports_options boolean NOT NULL,
 ftr_billing_style text NOT NULL CHECK(ftr_billing_style IN('pro_rata_monthly','pro_rata_daily','upfront_invoice','bpm_invoice','upfront_or_multi_year','upfront_seasonal')),
 capacity_market_kind text NOT NULL CHECK(capacity_market_kind IN('rpm','not_applicable','pra','resource_adequacy','icap','fcm','bilateral_seasonal_ra')),
 lmp_sum_tolerance ref_data.exact_number NOT NULL CHECK(lmp_sum_tolerance>=0 AND lmp_sum_tolerance<=0.05),
 PRIMARY KEY(catalog_id,revision_id,code),
 CHECK((lmp_structure='single_spp' AND ftr_settlement_measure='settlement_point_price' AND congestion_payoff_sign=1)
    OR (lmp_structure='energy_congestion_loss' AND ftr_settlement_measure='congestion_component')),
 FOREIGN KEY(catalog_id,revision_id) REFERENCES ref_data.revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,revision_id,clock_code) REFERENCES ref_data.clock_rules(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,revision_id,energy_quantity_code) REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,revision_id,power_quantity_code) REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,revision_id,holiday_calendar_code) REFERENCES ref_data.calendars(catalog_id,revision_id,code)
);

CREATE FUNCTION ref_data.require_iso_market_dimensions() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 IF NOT EXISTS(
  SELECT 1 FROM ref_data.quantity_specifications q
  JOIN ref_data.dimensions d ON(d.catalog_id,d.revision_id,d.code)=(q.catalog_id,q.revision_id,q.dimension_code)
  WHERE(q.catalog_id,q.revision_id,q.code)=(NEW.catalog_id,NEW.revision_id,NEW.energy_quantity_code)
   AND (d.mass_power,d.length_power,d.time_power,d.temperature_power,d.amount_power,d.current_power,d.luminous_power)=(1,2,-2,0,0,0,0)
 ) THEN RAISE EXCEPTION 'iso_market_energy_quantity' USING ERRCODE='23514'; END IF;
 IF NOT EXISTS(
  SELECT 1 FROM ref_data.quantity_specifications q
  JOIN ref_data.dimensions d ON(d.catalog_id,d.revision_id,d.code)=(q.catalog_id,q.revision_id,q.dimension_code)
  WHERE(q.catalog_id,q.revision_id,q.code)=(NEW.catalog_id,NEW.revision_id,NEW.power_quantity_code)
   AND (d.mass_power,d.length_power,d.time_power,d.temperature_power,d.amount_power,d.current_power,d.luminous_power)=(1,2,-3,0,0,0,0)
 ) THEN RAISE EXCEPTION 'iso_market_power_quantity' USING ERRCODE='23514'; END IF;
 RETURN NEW;
END$$;
ALTER FUNCTION ref_data.require_iso_market_dimensions() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION ref_data.require_iso_market_dimensions() FROM PUBLIC;
CREATE TRIGGER require_iso_market_dimensions BEFORE INSERT OR UPDATE ON ref_data.iso_markets
 FOR EACH ROW EXECUTE FUNCTION ref_data.require_iso_market_dimensions();
CREATE TRIGGER guard_definition BEFORE INSERT OR UPDATE OR DELETE ON ref_data.iso_markets
 FOR EACH ROW EXECUTE FUNCTION ref_data.guard_definition();
ALTER TABLE ref_data.iso_markets OWNER TO openetrm_security_owner;
ALTER TABLE ref_data.iso_markets ENABLE ROW LEVEL SECURITY;
ALTER TABLE ref_data.iso_markets FORCE ROW LEVEL SECURITY;
REVOKE ALL ON ref_data.iso_markets FROM PUBLIC;
GRANT SELECT ON ref_data.iso_markets TO openetrm_runtime,openetrm_risk_worker,openetrm_security_owner;
GRANT INSERT ON ref_data.iso_markets TO openetrm_runtime,openetrm_security_owner;
CREATE POLICY scoped_insert ON ref_data.iso_markets FOR INSERT TO openetrm_runtime
 WITH CHECK(security.reference_access(catalog_id,'WriteReferenceData'));
CREATE POLICY current_insert ON ref_data.iso_markets AS RESTRICTIVE FOR INSERT TO openetrm_runtime
 WITH CHECK(security.current_write_context());
CREATE POLICY owner_access ON ref_data.iso_markets TO openetrm_security_owner USING(true) WITH CHECK(true);

-- Reuse exact clock_rules SELECT RLS fences (including openetrm_risk_worker admission)
-- and preserve ISO market contracts across reference display revision clones.
DO $$DECLARE policy record;roles text;source text;BEGIN
 FOR policy IN SELECT * FROM pg_policy WHERE polrelid='ref_data.clock_rules'::regclass AND polcmd IN('r','*') LOOP
  SELECT string_agg(CASE WHEN id=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(id)) END,',') INTO roles FROM unnest(policy.polroles) id;
  IF policy.polname<>'owner_access' THEN
   EXECUTE format('CREATE POLICY %I ON ref_data.iso_markets AS %s FOR SELECT TO %s USING(%s)',policy.polname,
    CASE WHEN policy.polpermissive THEN 'PERMISSIVE' ELSE 'RESTRICTIVE' END,roles,pg_get_expr(policy.polqual,policy.polrelid));
  END IF;
 END LOOP;
 source=pg_get_functiondef('security.reference_display_tables()'::regprocedure);
 IF strpos(source,'''incoterms_rules''')=0 THEN RAISE EXCEPTION 'iso_reference_display_upgrade'; END IF;
 IF strpos(source,'''iso_markets''')=0 THEN
  EXECUTE replace(source,'''incoterms_rules''','''incoterms_rules'',''iso_markets''');
 END IF;
END$$;

-- Market-scoped TOU class bindings linking sealed ISO markets to published TOU products.
CREATE TABLE market_data.iso_market_tou_classes(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 tou_class_code ref_data.code NOT NULL,
 display_name text NOT NULL CHECK(display_name=btrim(display_name) AND length(display_name) BETWEEN 1 AND 128),
 tou_product_id uuid NOT NULL,
 tou_product_version integer NOT NULL,
 tou_selection text NOT NULL CHECK(tou_selection IN('all_hours','on_peak','off_peak','weekend_on_peak','night_off_peak')),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code,tou_class_code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code)
  REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,tou_product_id,tou_product_version)
  REFERENCES market_data.tou_product_versions(catalog_id,product_id,version),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Versioned operational ISO network models and pricing nodes (separate from sealed ref_data.locations).
CREATE TABLE market_data.iso_network_models(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 model_code text NOT NULL CHECK(model_code ~ '^[A-Za-z0-9._:-]{1,80}$'),
 effective_from date NOT NULL CHECK(isfinite(effective_from) AND effective_from BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 effective_to date CHECK(effective_to IS NULL OR (isfinite(effective_to) AND effective_to>effective_from AND effective_to<=DATE '2100-12-31')),
 source_code ref_data.code NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,iso_market_code,model_code),
 UNIQUE(catalog_id,id,iso_market_code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code)
  REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,source_code)
  REFERENCES ref_data.sources(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE market_data.iso_pricing_nodes(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 network_model_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 external_node_id text NOT NULL CHECK(external_node_id=btrim(external_node_id) AND length(external_node_id) BETWEEN 1 AND 80),
 node_code text NOT NULL CHECK(node_code=btrim(node_code) AND length(node_code) BETWEEN 1 AND 80),
 display_name text NOT NULL CHECK(display_name=btrim(display_name) AND length(display_name) BETWEEN 1 AND 160),
 node_kind text NOT NULL CHECK(node_kind IN('hub','zone','interface','aggregate','generator','load','bus','resource_node','trading_hub')),
 settlement_point_type text CHECK(settlement_point_type IS NULL OR settlement_point_type IN('HU','SH','AH','LZ','LZ_DC','RN','PCCRN','LCCRN','PUN')),
 CHECK((iso_market_code='ercot' AND settlement_point_type IS NOT NULL) OR (iso_market_code<>'ercot' AND settlement_point_type IS NULL)),
 parent_zone_node_id uuid CHECK(parent_zone_node_id IS NULL OR parent_zone_node_id<>id),
 active_from date NOT NULL CHECK(isfinite(active_from) AND active_from BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 active_to date CHECK(active_to IS NULL OR (isfinite(active_to) AND active_to>active_from AND active_to<=DATE '2100-12-31')),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,id,iso_market_code),
 UNIQUE(catalog_id,network_model_id,external_node_id),
 UNIQUE(catalog_id,network_model_id,node_code),
 FOREIGN KEY(catalog_id,network_model_id,iso_market_code)
  REFERENCES market_data.iso_network_models(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,parent_zone_node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_pricing_nodes_model_code ON market_data.iso_pricing_nodes(catalog_id,iso_market_code,network_model_id,node_code,id);
CREATE INDEX iso_pricing_nodes_kind ON market_data.iso_pricing_nodes(catalog_id,iso_market_code,node_kind,node_code);

CREATE TABLE market_data.iso_node_remaps(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 remap_group_id uuid NOT NULL,
 from_node_id uuid NOT NULL,
 to_node_id uuid NOT NULL CHECK(to_node_id<>from_node_id),
 weight_numerator bigint NOT NULL CHECK(weight_numerator>0),
 weight_denominator bigint NOT NULL CHECK(weight_denominator>0),
 CHECK(weight_numerator<=weight_denominator),
 effective_date date NOT NULL CHECK(isfinite(effective_date) AND effective_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 reason text NOT NULL CHECK(reason=btrim(reason) AND length(reason) BETWEEN 1 AND 240),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,remap_group_id,to_node_id),
 UNIQUE(catalog_id,from_node_id,effective_date,to_node_id),
 FOREIGN KEY(catalog_id,from_node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,to_node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_node_remaps_from ON market_data.iso_node_remaps(catalog_id,iso_market_code,from_node_id,effective_date);

CREATE TABLE market_data.iso_node_location_links(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 node_id uuid NOT NULL,
 reference_catalog_id uuid NOT NULL,
 reference_revision_id uuid NOT NULL,
 location_code ref_data.code NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,node_id,reference_catalog_id,reference_revision_id,location_code),
 FOREIGN KEY(catalog_id,node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,location_code)
  REFERENCES ref_data.locations(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Multi-component LMP / SPP storage alongside existing single-scalar power_data.prices.
CREATE TABLE power_data.component_sources(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 node_id uuid NOT NULL,
 provider text NOT NULL CHECK(provider IN('PJM','ERCOT','MISO','CAISO','NYISO','ISONE','SPP','OPERATOR_FILE','SYNTHETIC')),
 dataset text NOT NULL CHECK(dataset ~ '^[A-Za-z0-9._:/-]{1,120}$'),
 market text NOT NULL CHECK(market IN('DA','RT','FMM')),
 interval_minutes integer NOT NULL CHECK(interval_minutes IN(5,15,60)),
 series_role text NOT NULL CHECK(series_role IN('da_hourly_lmp','rt_physical_interval_lmp','rt_virtual_hourly_lmp','rt_fmm_lmp')),
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 clock_code ref_data.code NOT NULL,
 currency_code ref_data.code NOT NULL,
 quantity_code ref_data.code NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,iso_market_code,node_id,provider,dataset,market,interval_minutes,series_role),
 FOREIGN KEY(catalog_id,node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code)
  REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,clock_code)
  REFERENCES ref_data.clock_rules(catalog_id,revision_id,code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,currency_code)
  REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,quantity_code)
  REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE power_data.component_batches(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 source_id uuid NOT NULL,
 provenance_kind text NOT NULL CHECK(provenance_kind IN('OfficialIsoApi','OperatorRetainedFile','SyntheticFixture')),
 document_sha256 text NOT NULL CHECK(document_sha256 ~ '^[0-9a-f]{64}$'),
 request_id uuid NOT NULL CHECK(request_id<>'00000000-0000-0000-0000-000000000000'),
 row_count integer NOT NULL CHECK(row_count>=1),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,source_id) REFERENCES power_data.component_sources(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX component_batches_source ON power_data.component_batches(catalog_id,source_id,publication_order DESC);

CREATE TABLE power_data.component_prices(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 batch_id uuid NOT NULL,
 source_id uuid NOT NULL,
 starts_at ref_data.instant NOT NULL,
 ends_at ref_data.instant NOT NULL,
 price_measure text NOT NULL CHECK(price_measure IN('total_lmp','energy_component','congestion_component','loss_component','settlement_point_price','ancillary_clearing_price')),
 price ref_data.exact_number NOT NULL CHECK(abs(price)<1e9),
 provider_revision integer NOT NULL CHECK(provider_revision>=1),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,batch_id,source_id,starts_at,price_measure),
 CHECK(ends_at>starts_at),
 FOREIGN KEY(catalog_id,batch_id) REFERENCES power_data.component_batches(catalog_id,id),
 FOREIGN KEY(catalog_id,source_id) REFERENCES power_data.component_sources(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX component_prices_lookup ON power_data.component_prices(catalog_id,source_id,starts_at,price_measure,provider_revision DESC,publication_order DESC);

-- ISO auction definitions and retained clearing prices with explicit unit basis.
CREATE TABLE market_data.iso_auctions(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 auction_kind text NOT NULL CHECK(auction_kind IN('annual','monthly','balance_of_planning_period','long_term','seasonal','capacity_bra','capacity_incremental','capacity_strip','capacity_monthly','capacity_spot')),
 auction_code text NOT NULL CHECK(auction_code ~ '^[A-Za-z0-9._:-]{1,80}$'),
 round_number integer NOT NULL CHECK(round_number BETWEEN 1 AND 64),
 delivery_from date NOT NULL CHECK(isfinite(delivery_from) AND delivery_from BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 delivery_to date NOT NULL CHECK(isfinite(delivery_to) AND delivery_to>delivery_from AND delivery_to<=DATE '2100-12-31'),
 clearing_known_at ref_data.instant NOT NULL,
 status text NOT NULL CHECK(status IN('scheduled','cleared','finalized','cancelled')),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,iso_market_code,auction_code,round_number),
 UNIQUE(catalog_id,id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code)
  REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE market_data.iso_auction_clearing_prices(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 id uuid NOT NULL,
 auction_id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 tou_class_code ref_data.code NOT NULL,
 right_type text NOT NULL CHECK(right_type IN('obligation','option')),
 node_id uuid,
 source_node_id uuid,
 sink_node_id uuid,
 clearing_price ref_data.exact_number NOT NULL CHECK(abs(clearing_price)<1e9),
 price_unit_basis text NOT NULL CHECK(price_unit_basis IN('per_mw_hour','per_mw_period','per_mw_calendar_day')),
 currency_code ref_data.code NOT NULL,
 provenance_kind text NOT NULL CHECK(provenance_kind IN('OfficialIsoApi','OperatorRetainedFile','SyntheticFixture')),
 document_sha256 text NOT NULL CHECK(document_sha256 ~ '^[0-9a-f]{64}$'),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 CHECK((right_type='obligation' AND node_id IS NOT NULL AND source_node_id IS NULL AND sink_node_id IS NULL)
    OR (right_type='option' AND node_id IS NULL AND source_node_id IS NOT NULL AND sink_node_id IS NOT NULL AND source_node_id<>sink_node_id)),
 FOREIGN KEY(catalog_id,auction_id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code)
  REFERENCES market_data.iso_auctions(catalog_id,id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code),
 FOREIGN KEY(catalog_id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code,tou_class_code)
  REFERENCES market_data.iso_market_tou_classes(catalog_id,iso_reference_catalog_id,iso_reference_revision_id,iso_market_code,tou_class_code),
 FOREIGN KEY(catalog_id,node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,source_node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,sink_node_id,iso_market_code)
  REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,currency_code)
  REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE UNIQUE INDEX iso_auction_clearing_prices_key ON market_data.iso_auction_clearing_prices(
 catalog_id,auction_id,tou_class_code,right_type,
 coalesce(node_id,'00000000-0000-0000-0000-000000000000'::uuid),
 coalesce(source_node_id,'00000000-0000-0000-0000-000000000000'::uuid),
 coalesce(sink_node_id,'00000000-0000-0000-0000-000000000000'::uuid),
 publication_order);
CREATE INDEX iso_auction_clearing_prices_auction ON market_data.iso_auction_clearing_prices(catalog_id,auction_id,tou_class_code,right_type,publication_order DESC);

CREATE TABLE market_data.iso_topology_requests(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL CHECK(request_id<>'00000000-0000-0000-0000-000000000000'),
 kind text NOT NULL CHECK(kind IN('tou_class','network_model','pricing_nodes','node_remap','location_link','component_source','component_lmp_batch','auction','auction_clearing_prices')),
 command_hash bytea NOT NULL,
 outcome jsonb NOT NULL CHECK(pg_column_size(outcome)<=524288),
 PRIMARY KEY(catalog_id,actor_id,request_id)
);

-- Private RLS storage + append-only immutability on all ISO operational tables.
DO $$DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY[
  'iso_market_tou_classes','iso_network_models','iso_pricing_nodes','iso_node_remaps',
  'iso_node_location_links','iso_auctions','iso_auction_clearing_prices','iso_topology_requests'] LOOP
  EXECUTE format('ALTER TABLE market_data.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY private_storage ON market_data.%I FOR SELECT TO openetrm_runtime USING(false)',t);
  EXECUTE format('REVOKE ALL ON market_data.%I FROM PUBLIC',t);
  EXECUTE format('GRANT SELECT ON market_data.%I TO openetrm_runtime',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
 FOREACH t IN ARRAY ARRAY['component_sources','component_batches','component_prices'] LOOP
  EXECUTE format('ALTER TABLE power_data.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE power_data.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE power_data.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY private_storage ON power_data.%I FOR SELECT TO openetrm_runtime USING(false)',t);
  EXECUTE format('REVOKE ALL ON power_data.%I FROM PUBLIC',t);
  EXECUTE format('GRANT SELECT ON power_data.%I TO openetrm_runtime',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON power_data.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- Owner-only D375 commit-certified visibility helper (never granted to openetrm_runtime).
CREATE FUNCTION market_data.iso_topology_visible(
 catalog uuid,
 ordinal integer,
 is_pinned boolean,
 pinned_through integer,
 pinned_known_at timestamptz
) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
 SELECT NOT is_pinned OR (
  ordinal<=pinned_through AND EXISTS(
   SELECT 1 FROM trading.knowledge_receipts k
   WHERE(k.catalog_id,k.publication_order)=(catalog,ordinal) AND k.known_from<=pinned_known_at));
$$;

-- Main topology read entrypoint: bounded paged nodes, sealed ISO contracts,
-- TOU bindings, network models, remaps, location links, component sources, and auctions.
CREATE FUNCTION market_data.iso_read_topology(
 catalog uuid,
 ref_catalog uuid,
 ref_revision uuid,
 iso_filter text DEFAULT NULL,
 model_filter uuid DEFAULT NULL,
 kind_filter text DEFAULT NULL,
 search_text text DEFAULT '',
 node_limit integer DEFAULT 50,
 node_offset integer DEFAULT 0,
 node_id_filter uuid DEFAULT NULL
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 working boolean;
 can_edit_defs boolean;
 can_import_marks boolean;
 can_edit_ref boolean;
 is_pinned boolean;
 pinned_through integer;
 pinned_known_at timestamptz;
 eff_limit integer;
 eff_offset integer;
 q text;
 total_nodes integer;
 result jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(ref_catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_catalog,ref_revision) IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF node_limit IS NULL OR node_limit NOT BETWEEN 1 AND 200
  OR node_offset IS NULL OR node_offset NOT BETWEEN 0 AND 100000 THEN
  RAISE EXCEPTION 'iso_page_input' USING ERRCODE='22023';
 END IF;
 eff_limit=node_limit;
 eff_offset=node_offset;
 q=coalesce(btrim(search_text),'');
 IF length(q)>160 THEN RAISE EXCEPTION 'iso_page_input' USING ERRCODE='22023'; END IF;

 working=security.current_write_context();
 can_edit_defs=working AND security.market_access(catalog,'WriteMarketDefinitions') IS TRUE;
 can_import_marks=working AND security.market_access(catalog,'ImportObservations') IS TRUE;
 can_edit_ref=working AND security.reference_access(ref_catalog,'WriteReferenceData') IS TRUE;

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

 SELECT count(*) INTO total_nodes
 FROM market_data.iso_pricing_nodes n
 JOIN market_data.iso_network_models nm ON(nm.catalog_id,nm.id)=(n.catalog_id,n.network_model_id)
 WHERE n.catalog_id=catalog
  AND security.reference_access(nm.iso_reference_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(nm.iso_reference_catalog_id,nm.iso_reference_revision_id) IS TRUE
  AND (iso_filter IS NULL OR n.iso_market_code=iso_filter)
  AND (model_filter IS NULL OR n.network_model_id=model_filter)
  AND (kind_filter IS NULL OR n.node_kind=kind_filter)
  AND (node_id_filter IS NULL OR n.id=node_id_filter)
  AND (q='' OR strpos(lower(n.node_code),lower(q))>0 OR strpos(lower(n.display_name),lower(q))>0 OR strpos(lower(n.external_node_id),lower(q))>0)
  AND market_data.iso_topology_visible(catalog,n.publication_order,is_pinned,pinned_through,pinned_known_at)
  AND market_data.iso_topology_visible(catalog,nm.publication_order,is_pinned,pinned_through,pinned_known_at);

 result=jsonb_build_object(
  'working',working,
  'canEditDefinitions',can_edit_defs,
  'canImportMarks',can_import_marks,
  'canEditReference',can_edit_ref,
  'referenceCatalogId',ref_catalog,
  'referenceRevisionId',ref_revision,
  'markets',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'code',m.code,'name',m.name,'clockCode',m.clock_code,'currencyCode',m.currency_code,
    'energyQuantityCode',m.energy_quantity_code,'powerQuantityCode',m.power_quantity_code,
    'holidayCalendarCode',m.holiday_calendar_code,'daSettlementMinutes',m.da_settlement_minutes,
    'rtPhysicalSettlementMinutes',m.rt_physical_settlement_minutes,'rtFmmMinutes',m.rt_fmm_minutes,
    'rtVirtualSettlementBasis',m.rt_virtual_settlement_basis,'lmpStructure',m.lmp_structure,
    'congestionPayoffSign',m.congestion_payoff_sign,'ftrSettlementMeasure',m.ftr_settlement_measure,
    'ftrSupportsOptions',m.ftr_supports_options,'ftrBillingStyle',m.ftr_billing_style,
    'capacityMarketKind',m.capacity_market_kind,'lmpSumTolerance',trim_scale(m.lmp_sum_tolerance)::text,
    'clockKind',ck.kind,'clockIanaZone',ck.iana_zone,'clockFixedOffsetSeconds',ck.fixed_offset_seconds,'clockTzdbVersion',ck.tzdb_version
   ) ORDER BY m.code),'[]'::jsonb)
   FROM ref_data.iso_markets m
   JOIN ref_data.revisions rv ON(rv.catalog_id,rv.id)=(m.catalog_id,m.revision_id) AND rv.state='sealed'
   JOIN ref_data.clock_rules ck ON(ck.catalog_id,ck.revision_id,ck.code)=(m.catalog_id,m.revision_id,m.clock_code)
   WHERE(m.catalog_id,m.revision_id)=(ref_catalog,ref_revision)),
  'touClasses',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',tc.id,'isoReferenceCatalogId',tc.iso_reference_catalog_id,'isoReferenceRevisionId',tc.iso_reference_revision_id,
    'isoMarketCode',tc.iso_market_code,'touClassCode',tc.tou_class_code,'displayName',tc.display_name,
    'touProductId',tc.tou_product_id,'touProductCode',tp.code,'touProductVersion',tc.tou_product_version,
    'touSelection',tc.tou_selection,'peakStartHour',tv.peak_start_hour,'peakEndHour',tv.peak_end_hour,
    'peakSaturday',tv.peak_saturday,'publicationOrder',tc.publication_order
   ) ORDER BY tc.iso_market_code,tc.tou_class_code),'[]'::jsonb)
   FROM market_data.iso_market_tou_classes tc
   JOIN market_data.tou_products tp ON(tp.catalog_id,tp.id)=(tc.catalog_id,tc.tou_product_id)
   JOIN market_data.tou_product_versions tv ON(tv.catalog_id,tv.product_id,tv.version)=(tc.catalog_id,tc.tou_product_id,tc.tou_product_version)
   WHERE tc.catalog_id=catalog
    AND (tc.iso_reference_catalog_id,tc.iso_reference_revision_id)=(ref_catalog,ref_revision)
    AND (iso_filter IS NULL OR tc.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,tc.publication_order,is_pinned,pinned_through,pinned_known_at)),
  'networkModels',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',nm.id,'isoReferenceCatalogId',nm.iso_reference_catalog_id,'isoReferenceRevisionId',nm.iso_reference_revision_id,
    'isoMarketCode',nm.iso_market_code,'modelCode',nm.model_code,
    'effectiveFrom',to_char(nm.effective_from,'YYYY-MM-DD'),
    'effectiveTo',CASE WHEN nm.effective_to IS NULL THEN NULL ELSE to_char(nm.effective_to,'YYYY-MM-DD') END,
    'sourceCode',nm.source_code,'publicationOrder',nm.publication_order
   ) ORDER BY nm.iso_market_code,nm.effective_from DESC,nm.model_code),'[]'::jsonb)
   FROM market_data.iso_network_models nm
   WHERE nm.catalog_id=catalog
    AND security.reference_access(nm.iso_reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(nm.iso_reference_catalog_id,nm.iso_reference_revision_id) IS TRUE
    AND (iso_filter IS NULL OR nm.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,nm.publication_order,is_pinned,pinned_through,pinned_known_at)),
  'nodesPage',jsonb_build_object(
   'total',total_nodes,'limit',eff_limit,'offset',eff_offset,'hasMore',(eff_offset+eff_limit)<total_nodes,
   'rows',(
    SELECT coalesce(jsonb_agg(row_json ORDER BY iso_market_code,node_code,id),'[]'::jsonb)
    FROM (
     SELECT n.iso_market_code,n.node_code,n.id,
      jsonb_build_object(
       'id',n.id,'networkModelId',n.network_model_id,'modelCode',nm.model_code,'isoMarketCode',n.iso_market_code,
       'externalNodeId',n.external_node_id,'nodeCode',n.node_code,'displayName',n.display_name,
       'nodeKind',n.node_kind,'settlementPointType',n.settlement_point_type,'parentZoneNodeId',n.parent_zone_node_id,
       'activeFrom',to_char(n.active_from,'YYYY-MM-DD'),
       'activeTo',CASE WHEN n.active_to IS NULL THEN NULL ELSE to_char(n.active_to,'YYYY-MM-DD') END,
       'publicationOrder',n.publication_order) AS row_json
     FROM market_data.iso_pricing_nodes n
     JOIN market_data.iso_network_models nm ON(nm.catalog_id,nm.id)=(n.catalog_id,n.network_model_id)
     WHERE n.catalog_id=catalog
      AND security.reference_access(nm.iso_reference_catalog_id,'ReadMarketData') IS TRUE
      AND security.reference_version_visible(nm.iso_reference_catalog_id,nm.iso_reference_revision_id) IS TRUE
      AND (iso_filter IS NULL OR n.iso_market_code=iso_filter)
      AND (model_filter IS NULL OR n.network_model_id=model_filter)
      AND (kind_filter IS NULL OR n.node_kind=kind_filter)
      AND (node_id_filter IS NULL OR n.id=node_id_filter)
      AND (q='' OR strpos(lower(n.node_code),lower(q))>0 OR strpos(lower(n.display_name),lower(q))>0 OR strpos(lower(n.external_node_id),lower(q))>0)
      AND market_data.iso_topology_visible(catalog,n.publication_order,is_pinned,pinned_through,pinned_known_at)
      AND market_data.iso_topology_visible(catalog,nm.publication_order,is_pinned,pinned_through,pinned_known_at)
     ORDER BY n.iso_market_code,n.node_code,n.id LIMIT eff_limit OFFSET eff_offset) sub)),
  'remaps',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',r.id,'isoMarketCode',r.iso_market_code,'remapGroupId',r.remap_group_id,
    'fromNodeId',r.from_node_id,'fromNodeCode',fn.node_code,'fromDisplayName',fn.display_name,
    'toNodeId',r.to_node_id,'toNodeCode',tn.node_code,'toDisplayName',tn.display_name,
    'weightNumerator',r.weight_numerator,'weightDenominator',r.weight_denominator,
    'effectiveDate',to_char(r.effective_date,'YYYY-MM-DD'),'reason',r.reason,'publicationOrder',r.publication_order
   ) ORDER BY r.iso_market_code,r.effective_date DESC,r.remap_group_id,tn.node_code),'[]'::jsonb)
   FROM market_data.iso_node_remaps r
   JOIN market_data.iso_pricing_nodes fn ON(fn.catalog_id,fn.id)=(r.catalog_id,r.from_node_id)
   JOIN market_data.iso_pricing_nodes tn ON(tn.catalog_id,tn.id)=(r.catalog_id,r.to_node_id)
   JOIN market_data.iso_network_models fnm ON(fnm.catalog_id,fnm.id)=(fn.catalog_id,fn.network_model_id)
   JOIN market_data.iso_network_models tnm ON(tnm.catalog_id,tnm.id)=(tn.catalog_id,tn.network_model_id)
   WHERE r.catalog_id=catalog
    AND security.reference_access(fnm.iso_reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(fnm.iso_reference_catalog_id,fnm.iso_reference_revision_id) IS TRUE
    AND security.reference_access(tnm.iso_reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(tnm.iso_reference_catalog_id,tnm.iso_reference_revision_id) IS TRUE
    AND (iso_filter IS NULL OR r.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,r.publication_order,is_pinned,pinned_through,pinned_known_at)),
  'locationLinks',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',l.id,'isoMarketCode',l.iso_market_code,'nodeId',l.node_id,'nodeCode',n.node_code,'nodeDisplayName',n.display_name,
    'referenceCatalogId',l.reference_catalog_id,'referenceRevisionId',l.reference_revision_id,
    'locationCode',l.location_code,'locationName',rl.name,'publicationOrder',l.publication_order
   ) ORDER BY l.iso_market_code,n.node_code,l.location_code),'[]'::jsonb)
   FROM market_data.iso_node_location_links l
   JOIN market_data.iso_pricing_nodes n ON(n.catalog_id,n.id)=(l.catalog_id,l.node_id)
   JOIN ref_data.locations rl ON(rl.catalog_id,rl.revision_id,rl.code)=(l.reference_catalog_id,l.reference_revision_id,l.location_code)
   WHERE l.catalog_id=catalog
    AND security.reference_access(l.reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(l.reference_catalog_id,l.reference_revision_id) IS TRUE
    AND (iso_filter IS NULL OR l.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,l.publication_order,is_pinned,pinned_through,pinned_known_at)),
  'componentSources',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',s.id,'isoMarketCode',s.iso_market_code,'nodeId',s.node_id,'nodeCode',n.node_code,'nodeDisplayName',n.display_name,
    'provider',s.provider,'dataset',s.dataset,'market',s.market,'intervalMinutes',s.interval_minutes,
    'seriesRole',s.series_role,'isoReferenceCatalogId',s.iso_reference_catalog_id,
    'isoReferenceRevisionId',s.iso_reference_revision_id,'clockCode',s.clock_code,
    'currencyCode',s.currency_code,'quantityCode',s.quantity_code,'publicationOrder',s.publication_order
   ) ORDER BY s.iso_market_code,n.node_code,s.market,s.interval_minutes,s.series_role),'[]'::jsonb)
   FROM power_data.component_sources s
   JOIN market_data.iso_pricing_nodes n ON(n.catalog_id,n.id)=(s.catalog_id,s.node_id)
   WHERE s.catalog_id=catalog
    AND security.reference_access(s.iso_reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(s.iso_reference_catalog_id,s.iso_reference_revision_id) IS TRUE
    AND (iso_filter IS NULL OR s.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,s.publication_order,is_pinned,pinned_through,pinned_known_at)),
  'auctions',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',a.id,'isoReferenceCatalogId',a.iso_reference_catalog_id,'isoReferenceRevisionId',a.iso_reference_revision_id,
    'isoMarketCode',a.iso_market_code,'auctionKind',a.auction_kind,'auctionCode',a.auction_code,
    'roundNumber',a.round_number,'deliveryFrom',to_char(a.delivery_from,'YYYY-MM-DD'),
    'deliveryTo',to_char(a.delivery_to,'YYYY-MM-DD'),
    'clearingKnownAtUtc',to_char(a.clearing_known_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'status',a.status,'publicationOrder',a.publication_order
   ) ORDER BY a.iso_market_code,a.delivery_from DESC,a.auction_code,a.round_number),'[]'::jsonb)
   FROM market_data.iso_auctions a
   WHERE a.catalog_id=catalog
    AND security.reference_access(a.iso_reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(a.iso_reference_catalog_id,a.iso_reference_revision_id) IS TRUE
    AND (iso_filter IS NULL OR a.iso_market_code=iso_filter)
    AND market_data.iso_topology_visible(catalog,a.publication_order,is_pinned,pinned_through,pinned_known_at)));

 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(ref_catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_catalog,ref_revision) IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

-- D375-filtered multi-component LMP reader resolving latest revision by
-- (provider_revision DESC, publication_order DESC) within the active knowledge cutoff.
CREATE FUNCTION market_data.iso_read_component_prices(
 catalog uuid,
 target_source_id uuid,
 from_utc timestamptz DEFAULT NULL,
 to_utc timestamptz DEFAULT NULL,
 row_limit integer DEFAULT 200,
 row_offset integer DEFAULT 0
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 is_pinned boolean;
 pinned_through integer;
 pinned_known_at timestamptz;
 src power_data.component_sources;
 total_rows integer;
 result jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF target_source_id IS NULL OR row_limit IS NULL OR row_limit NOT BETWEEN 1 AND 5000
  OR row_offset IS NULL OR row_offset NOT BETWEEN 0 AND 100000 THEN
  RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023';
 END IF;
 IF from_utc IS NOT NULL AND to_utc IS NOT NULL AND to_utc<=from_utc THEN
  RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023';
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

 SELECT * INTO src FROM power_data.component_sources s
 WHERE(s.catalog_id,s.id)=(catalog,target_source_id)
  AND security.reference_access(s.iso_reference_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(s.iso_reference_catalog_id,s.iso_reference_revision_id) IS TRUE
  AND market_data.iso_topology_visible(catalog,s.publication_order,is_pinned,pinned_through,pinned_known_at);
 IF src.id IS NULL THEN RAISE EXCEPTION 'iso_source_missing' USING ERRCODE='P0002'; END IF;

 WITH visible AS (
  SELECT DISTINCT ON(p.starts_at,p.price_measure)
   p.starts_at,p.ends_at,p.price_measure,p.price,p.provider_revision,p.batch_id,p.publication_order,
   b.provenance_kind,b.document_sha256
  FROM power_data.component_prices p
  JOIN power_data.component_batches b ON(b.catalog_id,b.id)=(p.catalog_id,p.batch_id)
  WHERE(p.catalog_id,p.source_id)=(catalog,target_source_id)
   AND (from_utc IS NULL OR p.starts_at>=from_utc)
   AND (to_utc IS NULL OR p.starts_at<to_utc)
   AND market_data.iso_topology_visible(catalog,p.publication_order,is_pinned,pinned_through,pinned_known_at)
  ORDER BY p.starts_at,p.price_measure,p.provider_revision DESC,p.publication_order DESC
 ),
 grouped AS (
  SELECT starts_at,ends_at,
   max(price) FILTER(WHERE price_measure='total_lmp') AS total_lmp,
   max(price) FILTER(WHERE price_measure='energy_component') AS energy_component,
   max(price) FILTER(WHERE price_measure='congestion_component') AS congestion_component,
   max(price) FILTER(WHERE price_measure='loss_component') AS loss_component,
   max(price) FILTER(WHERE price_measure='settlement_point_price') AS settlement_point_price,
   max(provider_revision) AS provider_revision,
   max(publication_order) AS publication_order,
   (array_agg(batch_id ORDER BY publication_order DESC))[1] AS batch_id,
   (array_agg(provenance_kind ORDER BY publication_order DESC))[1] AS provenance_kind,
   (array_agg(document_sha256 ORDER BY publication_order DESC))[1] AS document_sha256
  FROM visible
  GROUP BY starts_at,ends_at
 )
 SELECT count(*),
  coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'startsAtUtc',to_char(g.starts_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'endsAtUtc',to_char(g.ends_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    'totalLmp',trim_scale(g.total_lmp)::text,
    'energyComponent',trim_scale(g.energy_component)::text,
    'congestionComponent',trim_scale(g.congestion_component)::text,
    'lossComponent',trim_scale(g.loss_component)::text,
    'settlementPointPrice',trim_scale(g.settlement_point_price)::text,
    'providerRevision',g.provider_revision,
    'batchId',g.batch_id,
    'provenanceKind',g.provenance_kind,
    'documentSha256',g.document_sha256,
    'publicationOrder',g.publication_order
   ) ORDER BY g.starts_at)
   FROM (SELECT * FROM grouped ORDER BY starts_at LIMIT row_limit OFFSET row_offset) g
  ),'[]'::jsonb)
 INTO total_rows,result
 FROM grouped;

 result=jsonb_build_object(
  'source',jsonb_build_object(
   'id',src.id,'isoMarketCode',src.iso_market_code,'nodeId',src.node_id,'provider',src.provider,
   'dataset',src.dataset,'market',src.market,'intervalMinutes',src.interval_minutes,'seriesRole',src.series_role,
   'isoReferenceCatalogId',src.iso_reference_catalog_id,'isoReferenceRevisionId',src.iso_reference_revision_id,
   'clockCode',src.clock_code,'currencyCode',src.currency_code,'quantityCode',src.quantity_code),
  'total',total_rows,'limit',row_limit,'offset',row_offset,'hasMore',(row_offset+row_limit)<total_rows,
  'rows',result,
  'batches',(
   SELECT coalesce(jsonb_agg(jsonb_build_object(
    'id',b.id,'provenanceKind',b.provenance_kind,'documentSha256',b.document_sha256,
    'requestId',b.request_id,'rowCount',b.row_count,'publicationOrder',b.publication_order
   ) ORDER BY b.publication_order DESC),'[]'::jsonb)
   FROM (
    SELECT * FROM power_data.component_batches b
    WHERE(b.catalog_id,b.source_id)=(catalog,target_source_id)
     AND market_data.iso_topology_visible(catalog,b.publication_order,is_pinned,pinned_through,pinned_known_at)
    ORDER BY b.publication_order DESC LIMIT 50) b));

 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(src.iso_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(src.iso_reference_catalog_id,src.iso_reference_revision_id) IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

-- D375-filtered ISO auction clearing price reader with optional targeted node/path filtering.
CREATE FUNCTION market_data.iso_read_auction_clearing_prices(
 catalog uuid,
 target_auction_id uuid,
 tou_class_filter text DEFAULT NULL,
 right_type_filter text DEFAULT NULL,
 row_limit integer DEFAULT 200,
 row_offset integer DEFAULT 0,
 node_filter uuid[] DEFAULT NULL,
 source_node_filter uuid DEFAULT NULL,
 sink_node_filter uuid DEFAULT NULL
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 is_pinned boolean;
 pinned_through integer;
 pinned_known_at timestamptz;
 auc market_data.iso_auctions;
 total_rows integer;
 rows_json jsonb;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF target_auction_id IS NULL OR row_limit IS NULL OR row_limit NOT BETWEEN 1 AND 500
  OR row_offset IS NULL OR row_offset NOT BETWEEN 0 AND 100000 THEN
  RAISE EXCEPTION 'iso_auction_input' USING ERRCODE='22023';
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

 SELECT * INTO auc FROM market_data.iso_auctions a
 WHERE(a.catalog_id,a.id)=(catalog,target_auction_id)
  AND security.reference_access(a.iso_reference_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(a.iso_reference_catalog_id,a.iso_reference_revision_id) IS TRUE
  AND market_data.iso_topology_visible(catalog,a.publication_order,is_pinned,pinned_through,pinned_known_at);
 IF auc.id IS NULL THEN RAISE EXCEPTION 'iso_auction_missing' USING ERRCODE='P0002'; END IF;

 WITH latest AS (
  SELECT DISTINCT ON(
   p.tou_class_code,p.right_type,
   coalesce(p.node_id,'00000000-0000-0000-0000-000000000000'::uuid),
   coalesce(p.source_node_id,'00000000-0000-0000-0000-000000000000'::uuid),
   coalesce(p.sink_node_id,'00000000-0000-0000-0000-000000000000'::uuid))
   p.*,n.node_code,n.display_name AS node_display_name,
   sn.node_code AS source_node_code,sn.display_name AS source_display_name,
   kn.node_code AS sink_node_code,kn.display_name AS sink_display_name
  FROM market_data.iso_auction_clearing_prices p
  LEFT JOIN market_data.iso_pricing_nodes n ON(n.catalog_id,n.id)=(p.catalog_id,p.node_id)
  LEFT JOIN market_data.iso_pricing_nodes sn ON(sn.catalog_id,sn.id)=(p.catalog_id,p.source_node_id)
  LEFT JOIN market_data.iso_pricing_nodes kn ON(kn.catalog_id,kn.id)=(p.catalog_id,p.sink_node_id)
  WHERE(p.catalog_id,p.auction_id)=(catalog,target_auction_id)
   AND (tou_class_filter IS NULL OR p.tou_class_code=tou_class_filter)
   AND (right_type_filter IS NULL OR p.right_type=right_type_filter)
   AND (node_filter IS NULL OR p.node_id=ANY(node_filter))
   AND (source_node_filter IS NULL OR p.source_node_id=source_node_filter)
   AND (sink_node_filter IS NULL OR p.sink_node_id=sink_node_filter)
   AND market_data.iso_topology_visible(catalog,p.publication_order,is_pinned,pinned_through,pinned_known_at)
  ORDER BY p.tou_class_code,p.right_type,
   coalesce(p.node_id,'00000000-0000-0000-0000-000000000000'::uuid),
   coalesce(p.source_node_id,'00000000-0000-0000-0000-000000000000'::uuid),
   coalesce(p.sink_node_id,'00000000-0000-0000-0000-000000000000'::uuid),
   p.publication_order DESC
 )
 SELECT count(*),
  coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'id',l.id,'auctionId',l.auction_id,'isoMarketCode',l.iso_market_code,'touClassCode',l.tou_class_code,
    'rightType',l.right_type,'nodeId',l.node_id,'nodeCode',l.node_code,'nodeDisplayName',l.node_display_name,
    'sourceNodeId',l.source_node_id,'sourceNodeCode',l.source_node_code,'sourceDisplayName',l.source_display_name,
    'sinkNodeId',l.sink_node_id,'sinkNodeCode',l.sink_node_code,'sinkDisplayName',l.sink_display_name,
    'clearingPrice',trim_scale(l.clearing_price)::text,'priceUnitBasis',l.price_unit_basis,
    'currencyCode',l.currency_code,'provenanceKind',l.provenance_kind,
    'documentSha256',l.document_sha256,'publicationOrder',l.publication_order
   ) ORDER BY l.tou_class_code,l.right_type,coalesce(l.node_code,l.source_node_code),coalesce(l.sink_node_code,''))
   FROM (
    SELECT * FROM latest
    ORDER BY tou_class_code,right_type,coalesce(node_code,source_node_code),coalesce(sink_node_code,'')
    LIMIT row_limit OFFSET row_offset) l
  ),'[]'::jsonb)
 INTO total_rows,rows_json
 FROM latest;

 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(auc.iso_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(auc.iso_reference_catalog_id,auc.iso_reference_revision_id) IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 RETURN jsonb_build_object(
  'auction',jsonb_build_object(
   'id',auc.id,'isoReferenceCatalogId',auc.iso_reference_catalog_id,'isoReferenceRevisionId',auc.iso_reference_revision_id,
   'isoMarketCode',auc.iso_market_code,'auctionKind',auc.auction_kind,'auctionCode',auc.auction_code,
   'roundNumber',auc.round_number,'deliveryFrom',to_char(auc.delivery_from,'YYYY-MM-DD'),
   'deliveryTo',to_char(auc.delivery_to,'YYYY-MM-DD'),
   'clearingKnownAtUtc',to_char(auc.clearing_known_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
   'status',auc.status,'publicationOrder',auc.publication_order),
  'total',total_rows,'limit',row_limit,'offset',row_offset,'hasMore',(row_offset+row_limit)<total_rows,
  'rows',rows_json);
END$$;

-- Writer 1: Bind an ISO TOU class to a published TOU product version (same sealed clock).
CREATE FUNCTION market_data.iso_save_tou_class(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;existing market_data.iso_market_tou_classes;
 ref_cat uuid;ref_rev uuid;iso_code ref_data.code;cls_code ref_data.code;disp text;
 prod_id uuid;prod_ver integer;sel text;
 market_clock ref_data.code;
 f_hash bytea;cmd_hash bytea;ordinal integer;new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'iso_tou_class_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'tou_class' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 ref_cat=(body->>'isoReferenceCatalogId')::uuid;
 ref_rev=(body->>'isoReferenceRevisionId')::uuid;
 iso_code=body->>'isoMarketCode';
 cls_code=body->>'touClassCode';
 disp=btrim(coalesce(body->>'displayName',''));
 prod_id=(body->>'touProductId')::uuid;
 prod_ver=(body->>'touProductVersion')::integer;
 sel=body->>'touSelection';
 IF ref_cat IS NULL OR ref_rev IS NULL OR iso_code IS NULL OR cls_code IS NULL OR disp='' OR prod_id IS NULL OR prod_ver IS NULL OR sel IS NULL THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_tou_class_input' USING ERRCODE='22023';
 END IF;
 f_hash=sha256(convert_to(jsonb_build_object(
  'isoReferenceCatalogId',ref_cat,'isoReferenceRevisionId',ref_rev,'isoMarketCode',iso_code,
  'touClassCode',cls_code,'displayName',disp,'touProductId',prod_id,'touProductVersion',prod_ver,'touSelection',sel)::text,'UTF8'));
 cmd_hash=f_hash;
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 SELECT m.clock_code INTO market_clock
 FROM ref_data.iso_markets m
 JOIN ref_data.revisions r ON(r.catalog_id,r.id)=(m.catalog_id,m.revision_id)
 WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,iso_code) AND r.state='sealed';
 IF market_clock IS NULL THEN
  RAISE EXCEPTION 'iso_market_missing' USING ERRCODE='22023';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM market_data.tou_product_versions tv
  WHERE(tv.catalog_id,tv.product_id,tv.version)=(catalog,prod_id,prod_ver)
   AND tv.state='published'
   AND (tv.clock_catalog_id,tv.clock_revision_id,tv.clock_code)=(ref_cat,ref_rev,market_clock)
 ) THEN
  RAISE EXCEPTION 'iso_tou_product_clock_mismatch' USING ERRCODE='22023';
 END IF;

 SELECT * INTO existing FROM market_data.iso_market_tou_classes tc
 WHERE(tc.catalog_id,tc.iso_reference_catalog_id,tc.iso_reference_revision_id,tc.iso_market_code,tc.tou_class_code)=(catalog,ref_cat,ref_rev,iso_code,cls_code);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN
   RAISE EXCEPTION 'iso_tou_class_conflict' USING ERRCODE='40001';
  END IF;
  new_id=existing.id;ordinal=existing.publication_order;
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();
  INSERT INTO market_data.iso_market_tou_classes VALUES(
   catalog,new_id,ref_cat,ref_rev,iso_code,cls_code,disp,prod_id,prod_ver,sel,actor,ordinal,f_hash);
 END IF;
 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'isoMarketCode',iso_code,'touClassCode',cls_code,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'tou_class',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 2: Register an operational ISO network model release.
CREATE FUNCTION market_data.iso_save_network_model(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;existing market_data.iso_network_models;
 ref_cat uuid;ref_rev uuid;iso_code ref_data.code;m_code text;eff_from date;eff_to date;src_code ref_data.code;
 f_hash bytea;cmd_hash bytea;ordinal integer;new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'iso_network_model_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'network_model' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 ref_cat=(body->>'isoReferenceCatalogId')::uuid;
 ref_rev=(body->>'isoReferenceRevisionId')::uuid;
 iso_code=body->>'isoMarketCode';
 m_code=body->>'modelCode';
 eff_from=(body->>'effectiveFrom')::date;
 eff_to=CASE WHEN NULLIF(body->>'effectiveTo','') IS NULL THEN NULL ELSE (body->>'effectiveTo')::date END;
 src_code=body->>'sourceCode';
 IF ref_cat IS NULL OR ref_rev IS NULL OR iso_code IS NULL OR m_code IS NULL OR eff_from IS NULL OR src_code IS NULL THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_network_model_input' USING ERRCODE='22023';
 END IF;
 f_hash=sha256(convert_to(jsonb_build_object(
  'isoReferenceCatalogId',ref_cat,'isoReferenceRevisionId',ref_rev,'isoMarketCode',iso_code,
  'modelCode',m_code,'effectiveFrom',to_char(eff_from,'YYYY-MM-DD'),
  'effectiveTo',CASE WHEN eff_to IS NULL THEN NULL ELSE to_char(eff_to,'YYYY-MM-DD') END,
  'sourceCode',src_code)::text,'UTF8'));
 cmd_hash=f_hash;
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM ref_data.iso_markets m
  JOIN ref_data.revisions r ON(r.catalog_id,r.id)=(m.catalog_id,m.revision_id)
  JOIN ref_data.sources s ON(s.catalog_id,s.revision_id,s.code)=(m.catalog_id,m.revision_id,src_code)
  WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,iso_code) AND r.state='sealed'
 ) THEN
  RAISE EXCEPTION 'iso_network_model_target' USING ERRCODE='22023';
 END IF;

 SELECT * INTO existing FROM market_data.iso_network_models nm
 WHERE(nm.catalog_id,nm.iso_market_code,nm.model_code)=(catalog,iso_code,m_code);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN
   RAISE EXCEPTION 'iso_network_model_conflict' USING ERRCODE='40001';
  END IF;
  new_id=existing.id;ordinal=existing.publication_order;
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();
  INSERT INTO market_data.iso_network_models VALUES(
   catalog,new_id,ref_cat,ref_rev,iso_code,m_code,eff_from,eff_to,src_code,actor,ordinal,f_hash);
 END IF;
 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'isoMarketCode',iso_code,'modelCode',m_code,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'network_model',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 3: Register 1..500 pricing nodes inside a network model (idempotent per node key).
CREATE FUNCTION market_data.iso_save_pricing_nodes(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;model market_data.iso_network_models;
 existing market_data.iso_pricing_nodes;
 m_id uuid;nodes jsonb;item jsonb;
 ext_id text;n_code text;disp text;n_kind text;sp_type text;parent_id uuid;a_from date;a_to date;
 f_hash bytea;cmd_hash bytea;ordinal integer:=NULL;new_id uuid;
 inserted_count integer:=0;reused_count integer:=0;ids jsonb:='[]'::jsonb;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>1048576 THEN
  RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'pricing_nodes' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 m_id=(body->>'networkModelId')::uuid;
 nodes=body->'nodes';
 IF m_id IS NULL OR jsonb_typeof(nodes)<>'array' OR jsonb_array_length(nodes) NOT BETWEEN 1 AND 500 THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=sha256(convert_to(jsonb_build_object('networkModelId',m_id,'nodes',nodes)::text,'UTF8'));
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 SELECT * INTO model FROM market_data.iso_network_models nm WHERE(nm.catalog_id,nm.id)=(catalog,m_id);
 IF model.id IS NULL THEN RAISE EXCEPTION 'iso_network_model_missing' USING ERRCODE='22023'; END IF;

 FOR item IN SELECT value FROM jsonb_array_elements(nodes) LOOP
  IF jsonb_typeof(item)<>'object' THEN RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023'; END IF;
  ext_id=btrim(coalesce(item->>'externalNodeId',''));
  n_code=btrim(coalesce(item->>'nodeCode',''));
  disp=btrim(coalesce(item->>'displayName',''));
  n_kind=item->>'nodeKind';
  sp_type=NULLIF(btrim(coalesce(item->>'settlementPointType','')),'');
  parent_id=CASE WHEN NULLIF(item->>'parentZoneNodeId','') IS NULL THEN NULL ELSE (item->>'parentZoneNodeId')::uuid END;
  a_from=(item->>'activeFrom')::date;
  a_to=CASE WHEN NULLIF(item->>'activeTo','') IS NULL THEN NULL ELSE (item->>'activeTo')::date END;
  IF ext_id='' OR n_code='' OR disp='' OR n_kind IS NULL OR a_from IS NULL THEN
   RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023';
  END IF;
  IF a_from<model.effective_from OR (model.effective_to IS NOT NULL AND (a_to IS NULL OR a_to>model.effective_to)) THEN
   RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023';
  END IF;
  IF parent_id IS NOT NULL AND NOT EXISTS(
   SELECT 1 FROM market_data.iso_pricing_nodes pn
   WHERE(pn.catalog_id,pn.network_model_id,pn.id)=(catalog,m_id,parent_id)
  ) THEN
   RAISE EXCEPTION 'iso_pricing_node_input' USING ERRCODE='22023';
  END IF;
  f_hash=sha256(convert_to(jsonb_build_object(
   'networkModelId',m_id,'isoMarketCode',model.iso_market_code,'externalNodeId',ext_id,'nodeCode',n_code,
   'displayName',disp,'nodeKind',n_kind,'settlementPointType',sp_type,'parentZoneNodeId',parent_id,
   'activeFrom',to_char(a_from,'YYYY-MM-DD'),
   'activeTo',CASE WHEN a_to IS NULL THEN NULL ELSE to_char(a_to,'YYYY-MM-DD') END)::text,'UTF8'));
  SELECT * INTO existing FROM market_data.iso_pricing_nodes n
  WHERE(n.catalog_id,n.network_model_id,n.external_node_id)=(catalog,m_id,ext_id);
  IF FOUND THEN
   IF existing.fact_hash<>f_hash THEN
    RAISE EXCEPTION 'iso_pricing_node_conflict' USING ERRCODE='40001';
   END IF;
   reused_count=reused_count+1;
   ids=ids||jsonb_build_array(jsonb_build_object('id',existing.id,'nodeCode',existing.node_code,'externalNodeId',existing.external_node_id,'reused',true));
  ELSE
   IF ordinal IS NULL THEN
    SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
    INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
   END IF;
   new_id=gen_random_uuid();
   INSERT INTO market_data.iso_pricing_nodes VALUES(
    catalog,new_id,m_id,model.iso_market_code,ext_id,n_code,disp,n_kind,sp_type,parent_id,a_from,a_to,actor,ordinal,f_hash);
   inserted_count=inserted_count+1;
   ids=ids||jsonb_build_array(jsonb_build_object('id',new_id,'nodeCode',n_code,'externalNodeId',ext_id,'reused',false));
  END IF;
 END LOOP;

 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('networkModelId',m_id,'isoMarketCode',model.iso_market_code,'insertedCount',inserted_count,'reusedCount',reused_count,'nodes',ids,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'pricing_nodes',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 4: Record an atomic exact-rational node remap group with reduced weights=1 and combined depth<=32 DAG cycle guard.
CREATE FUNCTION market_data.iso_record_node_remap_group(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;
 from_node market_data.iso_pricing_nodes;
 from_id uuid;eff_date date;reason_text text;splits jsonb;item jsonb;
 to_id uuid;w_num bigint;w_den bigint;g_num numeric;g_den numeric;g_tmp numeric;r_num bigint;r_den bigint;
 acc_num numeric:=0;acc_den numeric:=1;a numeric;b numeric;tmp numeric;
 target_ids uuid[]:=ARRAY[]::uuid[];
 reduced_list jsonb:='[]'::jsonb;
 canonical_splits jsonb;
 f_hash bytea;cmd_hash bytea;existing_group uuid;existing_hash bytea;existing_pub integer;
 in_depth integer:=0;out_depth integer:=0;has_cycle boolean:=false;
 grp_id uuid;ordinal integer;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>65536 THEN
  RAISE EXCEPTION 'iso_remap_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'node_remap' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 from_id=(body->>'fromNodeId')::uuid;
 eff_date=(body->>'effectiveDate')::date;
 reason_text=btrim(coalesce(body->>'reason',''));
 splits=body->'splits';
 IF from_id IS NULL OR eff_date IS NULL OR reason_text='' OR jsonb_typeof(splits)<>'array' OR jsonb_array_length(splits) NOT BETWEEN 1 AND 64 THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_remap_input' USING ERRCODE='22023';
 END IF;

 FOR item IN SELECT value FROM jsonb_array_elements(splits) LOOP
  IF jsonb_typeof(item)<>'object' THEN
   IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
   RAISE EXCEPTION 'iso_remap_input' USING ERRCODE='22023';
  END IF;
  to_id=(item->>'toNodeId')::uuid;
  w_num=(item->>'weightNumerator')::bigint;
  w_den=(item->>'weightDenominator')::bigint;
  IF to_id IS NULL OR to_id=from_id OR w_num IS NULL OR w_den IS NULL OR w_num<=0 OR w_den<=0 OR w_num>w_den THEN
   IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
   RAISE EXCEPTION 'iso_remap_input' USING ERRCODE='22023';
  END IF;
  IF to_id=ANY(target_ids) THEN
   IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
   RAISE EXCEPTION 'iso_remap_duplicate_target' USING ERRCODE='22023';
  END IF;
  target_ids=array_append(target_ids,to_id);
  -- Reduce each individual split fraction to lowest terms via exact Euclidean GCD.
  g_num=w_num::numeric;g_den=w_den::numeric;
  WHILE g_den<>0 LOOP g_tmp=mod(g_num,g_den);g_num=g_den;g_den=g_tmp; END LOOP;
  r_num=div(w_num::numeric,g_num)::bigint;
  r_den=div(w_den::numeric,g_num)::bigint;
  reduced_list=reduced_list||jsonb_build_array(jsonb_build_object(
   'toNodeId',to_id,'weightNumerator',r_num,'weightDenominator',r_den));
  -- Exact rational addition with arbitrary-precision numeric + integer div() reduction.
  acc_num=acc_num*r_den::numeric + r_num::numeric*acc_den;
  acc_den=acc_den*r_den::numeric;
  a=acc_num;b=acc_den;
  WHILE b<>0 LOOP tmp=mod(a,b);a=b;b=tmp; END LOOP;
  acc_num=div(acc_num,a);acc_den=div(acc_den,a);
 END LOOP;

 SELECT jsonb_agg(s ORDER BY (s->>'toNodeId')::uuid) INTO canonical_splits
 FROM jsonb_array_elements(reduced_list) s;
 cmd_hash=sha256(convert_to(jsonb_build_object(
  'fromNodeId',from_id,'effectiveDate',to_char(eff_date,'YYYY-MM-DD'),
  'reason',reason_text,'splits',canonical_splits)::text,'UTF8'));
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF acc_num<>acc_den THEN
  RAISE EXCEPTION 'iso_remap_weights' USING ERRCODE='22023';
 END IF;

 SELECT * INTO from_node FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id)=(catalog,from_id);
 IF from_node.id IS NULL THEN RAISE EXCEPTION 'iso_node_missing' USING ERRCODE='22023'; END IF;
 IF EXISTS(
  SELECT 1 FROM unnest(target_ids) AS t(t_id)
  WHERE NOT EXISTS(SELECT 1 FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id,n.iso_market_code)=(catalog,t.t_id,from_node.iso_market_code))
 ) THEN
  RAISE EXCEPTION 'iso_remap_target_missing' USING ERRCODE='22023';
 END IF;

 f_hash=sha256(convert_to(jsonb_build_object(
  'isoMarketCode',from_node.iso_market_code,'fromNodeId',from_id,
  'effectiveDate',to_char(eff_date,'YYYY-MM-DD'),'reason',reason_text,'splits',canonical_splits)::text,'UTF8'));

 SELECT r.remap_group_id,r.fact_hash,r.publication_order INTO existing_group,existing_hash,existing_pub
 FROM market_data.iso_node_remaps r
 WHERE(r.catalog_id,r.from_node_id,r.effective_date)=(catalog,from_id,eff_date)
 LIMIT 1;
 IF existing_group IS NOT NULL THEN
  IF existing_hash<>f_hash THEN
   RAISE EXCEPTION 'iso_remap_conflict' USING ERRCODE='40001';
  END IF;
  grp_id=existing_group;ordinal=existing_pub;
 ELSE
  -- Acyclic DAG and combined chain depth verification (max incoming + 1 + max outgoing <= 32, matching C# MaxChainDepth).
  WITH RECURSIVE upstream(node_id,depth) AS (
   SELECT from_id,0
   UNION
   SELECT r.from_node_id,upstream.depth+1
   FROM upstream
   JOIN market_data.iso_node_remaps r ON(r.catalog_id,r.iso_market_code,r.to_node_id)=(catalog,from_node.iso_market_code,upstream.node_id)
   WHERE upstream.depth<33
  )
  SELECT coalesce(max(depth),0) INTO in_depth FROM upstream;

  WITH RECURSIVE reach(node_id,depth) AS (
   SELECT t_id,1 FROM unnest(target_ids) AS t(t_id)
   UNION
   SELECT r.to_node_id,reach.depth+1
   FROM reach
   JOIN market_data.iso_node_remaps r ON(r.catalog_id,r.iso_market_code,r.from_node_id)=(catalog,from_node.iso_market_code,reach.node_id)
   WHERE reach.depth<33
  )
  SELECT coalesce(bool_or(node_id=from_id),false),coalesce(max(depth),1)
  INTO has_cycle,out_depth
  FROM reach;

  IF has_cycle OR (in_depth + out_depth) > 32 THEN
   RAISE EXCEPTION 'iso_remap_cycle' USING ERRCODE='22023';
  END IF;

  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  grp_id=gen_random_uuid();
  FOR item IN SELECT value FROM jsonb_array_elements(canonical_splits) LOOP
   INSERT INTO market_data.iso_node_remaps VALUES(
    catalog,gen_random_uuid(),from_node.iso_market_code,grp_id,from_id,(item->>'toNodeId')::uuid,
    (item->>'weightNumerator')::bigint,(item->>'weightDenominator')::bigint,eff_date,reason_text,actor,ordinal,f_hash);
  END LOOP;
 END IF;

 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object(
  'remapGroupId',grp_id,'isoMarketCode',from_node.iso_market_code,'fromNodeId',from_id,
  'effectiveDate',to_char(eff_date,'YYYY-MM-DD'),'splitCount',jsonb_array_length(canonical_splits),'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'node_remap',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 5: Link an operational pricing node to an exact sealed ref_data.location.
CREATE FUNCTION market_data.iso_save_node_location_link(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;existing market_data.iso_node_location_links;
 node_row market_data.iso_pricing_nodes;
 n_id uuid;ref_cat uuid;ref_rev uuid;loc_code ref_data.code;
 f_hash bytea;cmd_hash bytea;ordinal integer;new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>8192 THEN
  RAISE EXCEPTION 'iso_location_link_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'location_link' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 n_id=(body->>'nodeId')::uuid;
 ref_cat=(body->>'referenceCatalogId')::uuid;
 ref_rev=(body->>'referenceRevisionId')::uuid;
 loc_code=body->>'locationCode';
 IF n_id IS NULL OR ref_cat IS NULL OR ref_rev IS NULL OR loc_code IS NULL THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_location_link_input' USING ERRCODE='22023';
 END IF;
 f_hash=sha256(convert_to(jsonb_build_object(
  'nodeId',n_id,'referenceCatalogId',ref_cat,'referenceRevisionId',ref_rev,'locationCode',loc_code)::text,'UTF8'));
 cmd_hash=f_hash;
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 SELECT * INTO node_row FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id)=(catalog,n_id);
 IF node_row.id IS NULL THEN RAISE EXCEPTION 'iso_node_missing' USING ERRCODE='22023'; END IF;
 IF NOT EXISTS(
  SELECT 1 FROM ref_data.locations l
  JOIN ref_data.revisions r ON(r.catalog_id,r.id)=(l.catalog_id,l.revision_id)
  WHERE(l.catalog_id,l.revision_id,l.code)=(ref_cat,ref_rev,loc_code) AND r.state='sealed'
 ) THEN RAISE EXCEPTION 'iso_location_missing' USING ERRCODE='22023'; END IF;

 SELECT * INTO existing FROM market_data.iso_node_location_links l
 WHERE(l.catalog_id,l.node_id,l.reference_catalog_id,l.reference_revision_id,l.location_code)=(catalog,n_id,ref_cat,ref_rev,loc_code);
 IF FOUND THEN
  new_id=existing.id;ordinal=existing.publication_order;
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();
  INSERT INTO market_data.iso_node_location_links VALUES(
   catalog,new_id,node_row.iso_market_code,n_id,ref_cat,ref_rev,loc_code,actor,ordinal,f_hash);
 END IF;
 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'nodeId',n_id,'locationCode',loc_code,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'location_link',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 6: Register a multi-component LMP / SPP source bound to a node and sealed ISO contract.
CREATE FUNCTION power_data.iso_save_component_source(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;existing power_data.component_sources;
 node_row market_data.iso_pricing_nodes;mkt ref_data.iso_markets;
 n_id uuid;ref_cat uuid;ref_rev uuid;prov text;dset text;mkt_kind text;iv_mins integer;role_kind text;
 f_hash bytea;cmd_hash bytea;ordinal integer;new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'iso_source_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'component_source' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 n_id=(body->>'nodeId')::uuid;
 ref_cat=(body->>'isoReferenceCatalogId')::uuid;
 ref_rev=(body->>'isoReferenceRevisionId')::uuid;
 prov=body->>'provider';
 dset=body->>'dataset';
 mkt_kind=body->>'market';
 iv_mins=(body->>'intervalMinutes')::integer;
 role_kind=body->>'seriesRole';
 IF n_id IS NULL OR ref_cat IS NULL OR ref_rev IS NULL OR prov IS NULL OR dset IS NULL OR mkt_kind IS NULL OR iv_mins IS NULL OR role_kind IS NULL THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_source_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=sha256(convert_to(jsonb_build_object(
  'nodeId',n_id,'provider',prov,'dataset',dset,'market',mkt_kind,
  'intervalMinutes',iv_mins,'seriesRole',role_kind,'isoReferenceCatalogId',ref_cat,'isoReferenceRevisionId',ref_rev)::text,'UTF8'));
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 SELECT * INTO node_row FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id)=(catalog,n_id);
 IF node_row.id IS NULL THEN RAISE EXCEPTION 'iso_node_missing' USING ERRCODE='22023'; END IF;
 SELECT m.* INTO mkt FROM ref_data.iso_markets m
 JOIN ref_data.revisions r ON(r.catalog_id,r.id)=(m.catalog_id,m.revision_id)
 WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,node_row.iso_market_code) AND r.state='sealed';
 IF mkt.code IS NULL THEN RAISE EXCEPTION 'iso_market_missing' USING ERRCODE='22023'; END IF;

 -- Validate cadence and market role against the sealed ISO market contract.
 IF (role_kind='da_hourly_lmp' AND (mkt_kind<>'DA' OR iv_mins<>mkt.da_settlement_minutes))
  OR (role_kind='rt_physical_interval_lmp' AND (mkt_kind<>'RT' OR iv_mins<>mkt.rt_physical_settlement_minutes))
  OR (role_kind='rt_virtual_hourly_lmp' AND (mkt_kind<>'RT' OR iv_mins<>60))
  OR (role_kind='rt_fmm_lmp' AND (mkt_kind<>'FMM' OR mkt.rt_fmm_minutes IS NULL OR iv_mins<>mkt.rt_fmm_minutes)) THEN
  RAISE EXCEPTION 'iso_source_cadence_mismatch' USING ERRCODE='22023';
 END IF;

 f_hash=sha256(convert_to(jsonb_build_object(
  'isoMarketCode',mkt.code,'nodeId',n_id,'provider',prov,'dataset',dset,'market',mkt_kind,
  'intervalMinutes',iv_mins,'seriesRole',role_kind,'isoReferenceCatalogId',ref_cat,'isoReferenceRevisionId',ref_rev,
  'clockCode',mkt.clock_code,'currencyCode',mkt.currency_code,'quantityCode',mkt.energy_quantity_code)::text,'UTF8'));

 SELECT * INTO existing FROM power_data.component_sources s
 WHERE(s.catalog_id,s.iso_market_code,s.node_id,s.provider,s.dataset,s.market,s.interval_minutes,s.series_role)=
  (catalog,mkt.code,n_id,prov,dset,mkt_kind,iv_mins,role_kind);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN
   RAISE EXCEPTION 'iso_source_conflict' USING ERRCODE='40001';
  END IF;
  new_id=existing.id;ordinal=existing.publication_order;
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();
  INSERT INTO power_data.component_sources VALUES(
   catalog,new_id,mkt.code,n_id,prov,dset,mkt_kind,iv_mins,role_kind,
   ref_cat,ref_rev,mkt.clock_code,mkt.currency_code,mkt.energy_quantity_code,actor,ordinal,f_hash);
 END IF;
 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'isoMarketCode',mkt.code,'nodeId',n_id,'seriesRole',role_kind,'intervalMinutes',iv_mins,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'component_source',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 7: Atomically validate and record a multi-component LMP / SPP batch.
-- Enforces 4-component identity (with +/-1 congestion sign and tolerance) or SingleSpp,
-- explicit UTC offsets, whole-cell alignment, cadence, D238 exact-fact idempotency, and revision conflict protection.
CREATE FUNCTION power_data.iso_record_component_lmp_batch(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;
 src power_data.component_sources;mkt ref_data.iso_markets;
 src_id uuid;prov_kind text;doc_sha text;rows_arr jsonb;item jsonb;
 s_raw text;e_raw text;s_at timestamptz;e_at timestamptz;p_rev integer;
 p_total numeric;p_energy numeric;p_cong numeric;p_loss numeric;p_spp numeric;
 computed numeric;
 cmd_hash bytea;ordinal integer:=NULL;b_id uuid:=NULL;
 inserted_rows integer:=0;duplicate_rows integer:=0;
 m_name text;m_val numeric;existing_price numeric;
 seen_starts timestamptz[]:=ARRAY[]::timestamptz[];
 result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'ImportObservations');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>4194304 THEN
  RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'component_lmp_batch' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 src_id=(body->>'sourceId')::uuid;
 prov_kind=body->>'provenanceKind';
 doc_sha=body->>'documentSha256';
 rows_arr=body->'rows';
 IF src_id IS NULL OR prov_kind IS NULL OR doc_sha IS NULL OR jsonb_typeof(rows_arr)<>'array' OR jsonb_array_length(rows_arr) NOT BETWEEN 1 AND 5000 THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=sha256(convert_to(jsonb_build_object(
  'sourceId',src_id,'provenanceKind',prov_kind,'documentSha256',doc_sha,'rows',rows_arr)::text,'UTF8'));
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF prov_kind NOT IN('OfficialIsoApi','OperatorRetainedFile','SyntheticFixture')
  OR doc_sha !~ '^[0-9a-f]{64}$' THEN
  RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023';
 END IF;

 SELECT * INTO src FROM power_data.component_sources s WHERE(s.catalog_id,s.id)=(catalog,src_id);
 IF src.id IS NULL THEN RAISE EXCEPTION 'iso_source_missing' USING ERRCODE='P0002'; END IF;
 IF security.reference_access(src.iso_reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 SELECT * INTO mkt FROM ref_data.iso_markets m
 WHERE(m.catalog_id,m.revision_id,m.code)=(src.iso_reference_catalog_id,src.iso_reference_revision_id,src.iso_market_code);
 IF mkt.code IS NULL THEN RAISE EXCEPTION 'iso_market_missing' USING ERRCODE='22023'; END IF;

 -- Pass 1: validate every interval atomically before publishing anything.
 FOR item IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
  IF jsonb_typeof(item)<>'object' THEN RAISE EXCEPTION 'iso_lmp_input' USING ERRCODE='22023'; END IF;
  s_raw=item->>'startsAtUtc';
  e_raw=item->>'endsAtUtc';
  IF s_raw IS NULL OR e_raw IS NULL
   OR s_raw !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' OR e_raw !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' THEN
   RAISE EXCEPTION 'iso_lmp_interval' USING ERRCODE='22023';
  END IF;
  s_at=s_raw::timestamptz;
  e_at=e_raw::timestamptz;
  p_rev=(item->>'providerRevision')::integer;
  IF s_at IS NULL OR e_at IS NULL OR NOT isfinite(s_at) OR NOT isfinite(e_at)
   OR (e_at-s_at)<>make_interval(mins=>src.interval_minutes)
   OR extract(second FROM s_at)<>0
   OR (extract(minute FROM s_at)::integer % src.interval_minutes)<>0
   OR p_rev IS NULL OR p_rev<1 THEN
   RAISE EXCEPTION 'iso_lmp_interval' USING ERRCODE='22023';
  END IF;
  IF s_at=ANY(seen_starts) THEN RAISE EXCEPTION 'iso_lmp_duplicate_interval' USING ERRCODE='22023'; END IF;
  seen_starts=array_append(seen_starts,s_at);

  p_total=CASE WHEN NULLIF(item->>'totalLmp','') IS NULL THEN NULL ELSE trim_scale((item->>'totalLmp')::numeric) END;
  p_energy=CASE WHEN NULLIF(item->>'energyComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'energyComponent')::numeric) END;
  p_cong=CASE WHEN NULLIF(item->>'congestionComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'congestionComponent')::numeric) END;
  p_loss=CASE WHEN NULLIF(item->>'lossComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'lossComponent')::numeric) END;
  p_spp=CASE WHEN NULLIF(item->>'settlementPointPrice','') IS NULL THEN NULL ELSE trim_scale((item->>'settlementPointPrice')::numeric) END;

  IF mkt.lmp_structure='single_spp' THEN
   IF p_spp IS NULL OR p_total IS NOT NULL OR p_energy IS NOT NULL OR p_cong IS NOT NULL OR p_loss IS NOT NULL THEN
    RAISE EXCEPTION 'iso_lmp_structure_mismatch' USING ERRCODE='22023';
   END IF;
  ELSE
   IF p_spp IS NOT NULL OR p_total IS NULL OR p_energy IS NULL OR p_cong IS NULL OR p_loss IS NULL THEN
    RAISE EXCEPTION 'iso_lmp_structure_mismatch' USING ERRCODE='22023';
   END IF;
   computed=p_energy + (mkt.congestion_payoff_sign::numeric * p_cong) + p_loss;
   IF abs(p_total - computed) > mkt.lmp_sum_tolerance THEN
    RAISE EXCEPTION 'iso_lmp_component_mismatch' USING ERRCODE='22023';
   END IF;
  END IF;
 END LOOP;

 -- Pass 2: insert only genuinely new facts; skip exact D238 duplicates; reject conflicting same revision.
 FOR item IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
  s_at=(item->>'startsAtUtc')::timestamptz;
  e_at=(item->>'endsAtUtc')::timestamptz;
  p_rev=(item->>'providerRevision')::integer;
  p_total=CASE WHEN NULLIF(item->>'totalLmp','') IS NULL THEN NULL ELSE trim_scale((item->>'totalLmp')::numeric) END;
  p_energy=CASE WHEN NULLIF(item->>'energyComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'energyComponent')::numeric) END;
  p_cong=CASE WHEN NULLIF(item->>'congestionComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'congestionComponent')::numeric) END;
  p_loss=CASE WHEN NULLIF(item->>'lossComponent','') IS NULL THEN NULL ELSE trim_scale((item->>'lossComponent')::numeric) END;
  p_spp=CASE WHEN NULLIF(item->>'settlementPointPrice','') IS NULL THEN NULL ELSE trim_scale((item->>'settlementPointPrice')::numeric) END;

  FOR m_name,m_val IN
   SELECT k,v FROM (VALUES
    ('total_lmp',p_total),('energy_component',p_energy),('congestion_component',p_cong),
    ('loss_component',p_loss),('settlement_point_price',p_spp)
   ) AS pairs(k,v) WHERE v IS NOT NULL
  LOOP
   SELECT trim_scale(cp.price) INTO existing_price
   FROM power_data.component_prices cp
   WHERE(cp.catalog_id,cp.source_id,cp.starts_at,cp.price_measure,cp.provider_revision)=(catalog,src_id,s_at,m_name,p_rev)
   ORDER BY cp.publication_order DESC LIMIT 1;
   IF FOUND THEN
    IF existing_price=m_val THEN
     duplicate_rows=duplicate_rows+1;
     CONTINUE;
    ELSE
     RAISE EXCEPTION 'iso_lmp_revision_conflict' USING ERRCODE='40001';
    END IF;
   END IF;
   IF ordinal IS NULL THEN
    SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
    INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
    b_id=gen_random_uuid();
    INSERT INTO power_data.component_batches VALUES(
     catalog,b_id,src_id,prov_kind,doc_sha,request,jsonb_array_length(rows_arr),actor,ordinal);
   END IF;
   INSERT INTO power_data.component_prices VALUES(catalog,b_id,src_id,s_at,e_at,m_name,m_val,p_rev,ordinal);
   inserted_rows=inserted_rows+1;
  END LOOP;
 END LOOP;

 IF security.custom_curve_actor(catalog,'ImportObservations') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object(
  'batchId',b_id,'sourceId',src_id,'isoMarketCode',mkt.code,
  'intervalCount',jsonb_array_length(rows_arr),'insertedMeasures',inserted_rows,'duplicateMeasures',duplicate_rows,
  'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'component_lmp_batch',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 8: Register an ISO auction definition (FTR/CRR/TCR/TCC or capacity).
CREATE FUNCTION market_data.iso_save_auction(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;existing market_data.iso_auctions;
 ref_cat uuid;ref_rev uuid;iso_code ref_data.code;a_kind text;a_code text;r_num integer;
 d_from date;d_to date;known_raw text;known_at timestamptz;a_status text;
 f_hash bytea;cmd_hash bytea;ordinal integer;new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>16384 THEN
  RAISE EXCEPTION 'iso_auction_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'auction' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 ref_cat=(body->>'isoReferenceCatalogId')::uuid;
 ref_rev=(body->>'isoReferenceRevisionId')::uuid;
 iso_code=body->>'isoMarketCode';
 a_kind=body->>'auctionKind';
 a_code=body->>'auctionCode';
 r_num=(body->>'roundNumber')::integer;
 d_from=(body->>'deliveryFrom')::date;
 d_to=(body->>'deliveryTo')::date;
 known_raw=body->>'clearingKnownAtUtc';
 a_status=body->>'status';
 IF ref_cat IS NULL OR ref_rev IS NULL OR iso_code IS NULL OR a_kind IS NULL OR a_code IS NULL
  OR r_num IS NULL OR d_from IS NULL OR d_to IS NULL OR known_raw IS NULL
  OR known_raw !~ '(Z|[+-][0-9]{2}:[0-9]{2})$' OR a_status IS NULL THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_auction_input' USING ERRCODE='22023';
 END IF;
 known_at=known_raw::timestamptz;
 IF known_at IS NULL OR NOT isfinite(known_at) THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_auction_input' USING ERRCODE='22023';
 END IF;
 f_hash=sha256(convert_to(jsonb_build_object(
  'isoReferenceCatalogId',ref_cat,'isoReferenceRevisionId',ref_rev,'isoMarketCode',iso_code,
  'auctionKind',a_kind,'auctionCode',a_code,'roundNumber',r_num,
  'deliveryFrom',to_char(d_from,'YYYY-MM-DD'),'deliveryTo',to_char(d_to,'YYYY-MM-DD'),
  'clearingKnownAtUtc',to_char(known_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),'status',a_status)::text,'UTF8'));
 cmd_hash=f_hash;
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM ref_data.iso_markets m
  JOIN ref_data.revisions r ON(r.catalog_id,r.id)=(m.catalog_id,m.revision_id)
  WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,iso_code) AND r.state='sealed'
 ) THEN RAISE EXCEPTION 'iso_market_missing' USING ERRCODE='22023'; END IF;

 SELECT * INTO existing FROM market_data.iso_auctions a
 WHERE(a.catalog_id,a.iso_market_code,a.auction_code,a.round_number)=(catalog,iso_code,a_code,r_num);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash THEN
   RAISE EXCEPTION 'iso_auction_conflict' USING ERRCODE='40001';
  END IF;
  new_id=existing.id;ordinal=existing.publication_order;
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  new_id=gen_random_uuid();
  INSERT INTO market_data.iso_auctions VALUES(
   catalog,new_id,ref_cat,ref_rev,iso_code,a_kind,a_code,r_num,d_from,d_to,known_at,a_status,actor,ordinal,f_hash);
 END IF;
 IF security.custom_curve_actor(catalog,'WriteMarketDefinitions') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object('id',new_id,'isoMarketCode',iso_code,'auctionCode',a_code,'roundNumber',r_num,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'auction',cmd_hash,result);
 RETURN result;
END$$;

-- Writer 9: Record ISO auction clearing prices with explicit price_unit_basis, status gate, intra-batch duplicate check, and option-support gate.
CREATE FUNCTION market_data.iso_record_auction_clearing_prices(catalog uuid,request uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;prior market_data.iso_topology_requests;
 auc market_data.iso_auctions;mkt ref_data.iso_markets;
 auc_id uuid;prov_kind text;doc_sha text;rows_arr jsonb;item jsonb;
 tou_cls ref_data.code;r_type text;n_id uuid;src_n_id uuid;snk_n_id uuid;
 c_price numeric;unit_basis text;curr_code ref_data.code;
 row_key text;seen_keys text[]:=ARRAY[]::text[];
 f_hash bytea;cmd_hash bytea;existing_hash bytea;
 ordinal integer:=NULL;inserted_count integer:=0;duplicate_count integer:=0;
 new_id uuid;result jsonb;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 actor=security.custom_curve_actor(catalog,'ImportObservations');
 IF actor IS NULL OR NOT security.current_write_context() THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>4194304 THEN
  RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
 END IF;
 SELECT * INTO prior FROM market_data.iso_topology_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF prior.request_id IS NOT NULL AND prior.kind<>'auction_clearing_prices' THEN
  RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
 END IF;
 auc_id=(body->>'auctionId')::uuid;
 prov_kind=body->>'provenanceKind';
 doc_sha=body->>'documentSha256';
 rows_arr=body->'rows';
 IF auc_id IS NULL OR prov_kind IS NULL OR doc_sha IS NULL OR jsonb_typeof(rows_arr)<>'array' OR jsonb_array_length(rows_arr) NOT BETWEEN 1 AND 2000 THEN
  IF prior.request_id IS NOT NULL THEN RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001'; END IF;
  RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
 END IF;
 cmd_hash=sha256(convert_to(jsonb_build_object(
  'auctionId',auc_id,'provenanceKind',prov_kind,'documentSha256',doc_sha,'rows',rows_arr)::text,'UTF8'));
 IF prior.request_id IS NOT NULL THEN
  IF prior.command_hash<>cmd_hash THEN
   RAISE EXCEPTION 'iso_request_conflict' USING ERRCODE='40001';
  END IF;
  RETURN prior.outcome;
 END IF;

 IF prov_kind NOT IN('OfficialIsoApi','OperatorRetainedFile','SyntheticFixture')
  OR doc_sha !~ '^[0-9a-f]{64}$' THEN
  RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
 END IF;

 SELECT * INTO auc FROM market_data.iso_auctions a WHERE(a.catalog_id,a.id)=(catalog,auc_id);
 IF auc.id IS NULL THEN RAISE EXCEPTION 'iso_auction_missing' USING ERRCODE='P0002'; END IF;
 IF auc.status NOT IN('cleared','finalized') THEN
  RAISE EXCEPTION 'iso_auction_not_cleared' USING ERRCODE='22023';
 END IF;
 IF security.reference_access(auc.iso_reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 SELECT * INTO mkt FROM ref_data.iso_markets m
 WHERE(m.catalog_id,m.revision_id,m.code)=(auc.iso_reference_catalog_id,auc.iso_reference_revision_id,auc.iso_market_code);
 IF mkt.code IS NULL THEN RAISE EXCEPTION 'iso_market_missing' USING ERRCODE='22023'; END IF;

 -- Pass 1: validate every row atomically including intra-batch duplicate keys.
 FOR item IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
  IF jsonb_typeof(item)<>'object' THEN RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023'; END IF;
  tou_cls=item->>'touClassCode';
  r_type=item->>'rightType';
  n_id=CASE WHEN NULLIF(item->>'nodeId','') IS NULL THEN NULL ELSE (item->>'nodeId')::uuid END;
  src_n_id=CASE WHEN NULLIF(item->>'sourceNodeId','') IS NULL THEN NULL ELSE (item->>'sourceNodeId')::uuid END;
  snk_n_id=CASE WHEN NULLIF(item->>'sinkNodeId','') IS NULL THEN NULL ELSE (item->>'sinkNodeId')::uuid END;
  c_price=trim_scale((item->>'clearingPrice')::numeric);
  unit_basis=item->>'priceUnitBasis';
  curr_code=NULLIF(item->>'currencyCode','');
  IF tou_cls IS NULL OR r_type IS NULL OR c_price IS NULL OR unit_basis IS NULL OR curr_code IS NULL THEN
   RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
  END IF;
  IF r_type NOT IN('obligation','option') OR unit_basis NOT IN('per_mw_hour','per_mw_period','per_mw_calendar_day') THEN
   RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
  END IF;
  IF (r_type='obligation' AND (n_id IS NULL OR src_n_id IS NOT NULL OR snk_n_id IS NOT NULL))
   OR (r_type='option' AND (n_id IS NOT NULL OR src_n_id IS NULL OR snk_n_id IS NULL OR src_n_id=snk_n_id)) THEN
   RAISE EXCEPTION 'iso_auction_mark_input' USING ERRCODE='22023';
  END IF;
  IF r_type='option' AND NOT mkt.ftr_supports_options THEN
   RAISE EXCEPTION 'iso_option_unsupported' USING ERRCODE='22023';
  END IF;
  IF curr_code<>mkt.currency_code THEN
   RAISE EXCEPTION 'iso_currency_mismatch' USING ERRCODE='22023';
  END IF;
  row_key=tou_cls||'|'||r_type||'|'||coalesce(n_id::text,'')||'|'||coalesce(src_n_id::text,'')||'|'||coalesce(snk_n_id::text,'');
  IF row_key=ANY(seen_keys) THEN
   RAISE EXCEPTION 'iso_auction_duplicate_row' USING ERRCODE='22023';
  END IF;
  seen_keys=array_append(seen_keys,row_key);
 END LOOP;

 -- Pass 2: insert genuinely new clearing prices; skip exact D238 duplicates.
 FOR item IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
  tou_cls=item->>'touClassCode';
  r_type=item->>'rightType';
  n_id=CASE WHEN NULLIF(item->>'nodeId','') IS NULL THEN NULL ELSE (item->>'nodeId')::uuid END;
  src_n_id=CASE WHEN NULLIF(item->>'sourceNodeId','') IS NULL THEN NULL ELSE (item->>'sourceNodeId')::uuid END;
  snk_n_id=CASE WHEN NULLIF(item->>'sinkNodeId','') IS NULL THEN NULL ELSE (item->>'sinkNodeId')::uuid END;
  c_price=trim_scale((item->>'clearingPrice')::numeric);
  unit_basis=item->>'priceUnitBasis';
  curr_code=NULLIF(item->>'currencyCode','');

  f_hash=sha256(convert_to(jsonb_build_object(
   'auctionId',auc_id,'touClassCode',tou_cls,'rightType',r_type,'nodeId',n_id,
   'sourceNodeId',src_n_id,'sinkNodeId',snk_n_id,'clearingPrice',c_price::text,
   'priceUnitBasis',unit_basis,'currencyCode',curr_code)::text,'UTF8'));

  SELECT p.fact_hash INTO existing_hash
  FROM market_data.iso_auction_clearing_prices p
  WHERE p.catalog_id=catalog AND p.auction_id=auc_id AND p.tou_class_code=tou_cls AND p.right_type=r_type
   AND coalesce(p.node_id,'00000000-0000-0000-0000-000000000000'::uuid)=coalesce(n_id,'00000000-0000-0000-0000-000000000000'::uuid)
   AND coalesce(p.source_node_id,'00000000-0000-0000-0000-000000000000'::uuid)=coalesce(src_n_id,'00000000-0000-0000-0000-000000000000'::uuid)
   AND coalesce(p.sink_node_id,'00000000-0000-0000-0000-000000000000'::uuid)=coalesce(snk_n_id,'00000000-0000-0000-0000-000000000000'::uuid)
  ORDER BY p.publication_order DESC LIMIT 1;
  IF FOUND AND existing_hash=f_hash THEN
   duplicate_count=duplicate_count+1;
   CONTINUE;
  END IF;

  IF ordinal IS NULL THEN
   SELECT coalesce(max(publication_order),0)+1 INTO ordinal FROM trading.publications WHERE catalog_id=catalog;
   INSERT INTO trading.publications VALUES(catalog,ordinal,pg_current_xact_id());
  END IF;
  new_id=gen_random_uuid();
  INSERT INTO market_data.iso_auction_clearing_prices VALUES(
   catalog,new_id,auc_id,auc.iso_reference_catalog_id,auc.iso_reference_revision_id,auc.iso_market_code,
   tou_cls,r_type,n_id,src_n_id,snk_n_id,c_price,unit_basis,curr_code,prov_kind,doc_sha,actor,ordinal,f_hash);
  inserted_count=inserted_count+1;
 END LOOP;

 IF security.custom_curve_actor(catalog,'ImportObservations') IS DISTINCT FROM actor THEN
  RAISE EXCEPTION 'iso_denied' USING ERRCODE='42501';
 END IF;
 result=jsonb_build_object(
  'auctionId',auc_id,'isoMarketCode',auc.iso_market_code,
  'insertedCount',inserted_count,'duplicateCount',duplicate_count,'publicationOrder',ordinal);
 INSERT INTO market_data.iso_topology_requests VALUES(catalog,actor,request,'auction_clearing_prices',cmd_hash,result);
 RETURN result;
END$$;

-- Transfer function ownership and lock down execution:
-- iso_topology_visible stays owner-only; the 12 public entrypoints grant EXECUTE to openetrm_runtime only.
ALTER FUNCTION market_data.iso_topology_visible(uuid,integer,boolean,integer,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.iso_topology_visible(uuid,integer,boolean,integer,timestamptz) FROM PUBLIC;

DO $$DECLARE sig text; BEGIN
 FOREACH sig IN ARRAY ARRAY[
  'market_data.iso_read_topology(uuid,uuid,uuid,text,uuid,text,text,integer,integer,uuid)',
  'market_data.iso_read_component_prices(uuid,uuid,timestamptz,timestamptz,integer,integer)',
  'market_data.iso_read_auction_clearing_prices(uuid,uuid,text,text,integer,integer,uuid[],uuid,uuid)',
  'market_data.iso_save_tou_class(uuid,uuid,jsonb)',
  'market_data.iso_save_network_model(uuid,uuid,jsonb)',
  'market_data.iso_save_pricing_nodes(uuid,uuid,jsonb)',
  'market_data.iso_record_node_remap_group(uuid,uuid,jsonb)',
  'market_data.iso_save_node_location_link(uuid,uuid,jsonb)',
  'power_data.iso_save_component_source(uuid,uuid,jsonb)',
  'power_data.iso_record_component_lmp_batch(uuid,uuid,jsonb)',
  'market_data.iso_save_auction(uuid,uuid,jsonb)',
  'market_data.iso_record_auction_clearing_prices(uuid,uuid,jsonb)'] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',sig);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',sig);
  EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',sig);
 END LOOP;
END$$;

COMMIT;
