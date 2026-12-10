-- module: power
-- Slice 4: ISO Virtuals & Convergence Bids (INC / Virtual Supply, DEC / Virtual Demand,
-- PJM Up-To-Congestion (UTC), and ERCOT DAM PTP Obligation) with D516 deduplicated
-- Side/Instrument storage, 23h/24h/25h DST operating-day slots, bounded daily cleared-award
-- staging and 1:1 reviewed strip booking, immutable DART settlement determinations, and
-- worker-safe D375-filtered RT LMP/SPP/FMM evidence reads (D574).
-- Current consumers: IsoVirtualStore, IsoVirtualPositions, IsoVirtualPortfolio,
-- IsoVirtualBlotter, IsoVirtualRoutes, web/src/iso-virtuals-view.ts,
-- web/src/iso-markets-view.ts, and tools/check_iso_virtuals.py.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- 1. D516 deduplicated economic Sides (IsoVirtualDaAwardSide, IsoVirtualEnergySide, IsoVirtualPathSide)
CREATE TABLE trading.iso_virtual_sides(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 side_kind text NOT NULL CHECK(side_kind IN('da_award','rt_energy','rt_path')),
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 economic_version text NOT NULL CHECK(economic_version=btrim(economic_version) AND length(economic_version) BETWEEN 1 AND 80),
 economic_hash bytea NOT NULL,
 economic_canonical text NOT NULL CHECK(length(economic_canonical) BETWEEN 2 AND 262144),
 terms jsonb NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,id,side_kind),
 FOREIGN KEY(catalog_id) REFERENCES market_data.catalogs(id),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code) REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_virtual_sides_hash_idx ON trading.iso_virtual_sides(catalog_id,side_kind,economic_hash);

-- 2. D516 deduplicated economic Instruments (IsoVirtualInstrument)
CREATE TABLE trading.iso_virtual_instruments(
 catalog_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 definition_revision_id uuid NOT NULL,
 operating_date date NOT NULL CHECK(isfinite(operating_date) AND operating_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 virtual_kind text NOT NULL CHECK(virtual_kind IN('virtual_supply','virtual_demand','up_to_congestion','dam_ptp_obligation')),
 source_node_id uuid NOT NULL,
 sink_node_id uuid,
 settlement_policy text NOT NULL CHECK(settlement_policy IN('energy_da_rt_spread_v1','pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1','ercot_dam_ptp_spp_v1')),
 rt_source_policy text NOT NULL CHECK(rt_source_policy IN('hourly_integrated_rt_lmp_v1','hourly_mean_15m_spp_v1','hourly_mean_15m_fmm_lmp_v1')),
 valuation_policy text NOT NULL CHECK(valuation_policy IN('intraday_rt_forward_mark_v1','explicit_dart_spread_mark_v1')),
 payment_at ref_data.instant NOT NULL,
 currency_code ref_data.code NOT NULL,
 total_cleared_mwh ref_data.exact_number NOT NULL CHECK(total_cleared_mwh>0),
 slot_count integer NOT NULL CHECK(slot_count BETWEEN 1 AND 25),
 economic_version text NOT NULL CHECK(economic_version=btrim(economic_version) AND length(economic_version) BETWEEN 1 AND 80),
 economic_hash bytea NOT NULL,
 economic_canonical text NOT NULL CHECK(length(economic_canonical) BETWEEN 2 AND 524288),
 terms jsonb NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id),
 CHECK(
  (virtual_kind IN('virtual_supply','virtual_demand') AND sink_node_id IS NULL AND settlement_policy='energy_da_rt_spread_v1')
  OR (virtual_kind='up_to_congestion' AND sink_node_id IS NOT NULL AND sink_node_id<>source_node_id AND settlement_policy IN('pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1'))
  OR (virtual_kind='dam_ptp_obligation' AND sink_node_id IS NOT NULL AND sink_node_id<>source_node_id AND settlement_policy='ercot_dam_ptp_spp_v1')
 ),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.instruments(catalog_id,id),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code) REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,definition_revision_id) REFERENCES market_data.revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,source_node_id,iso_market_code) REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,sink_node_id,iso_market_code) REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_virtual_instruments_hash_idx ON trading.iso_virtual_instruments(catalog_id,economic_hash);
CREATE INDEX iso_virtual_instruments_day_idx ON trading.iso_virtual_instruments(catalog_id,iso_market_code,operating_date);

-- 3. Ordered signed Side memberships per virtual instrument (slot 0 = da_award, slot 1 = rt_energy | rt_path)
CREATE TABLE trading.iso_virtual_memberships(
 catalog_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 slot integer NOT NULL CHECK(slot BETWEEN 0 AND 1),
 side_id uuid NOT NULL,
 side_kind text NOT NULL CHECK(side_kind IN('da_award','rt_energy','rt_path')),
 coefficient ref_data.exact_number NOT NULL CHECK(coefficient IN(-1,1)),
 role text NOT NULL CHECK(role IN('da_award','rt_energy','rt_path')),
 PRIMARY KEY(catalog_id,instrument_id,slot),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.iso_virtual_instruments(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,side_id,side_kind) REFERENCES trading.iso_virtual_sides(catalog_id,id,side_kind)
);

-- 4. Normalized immutable hourly cleared slots per operating-day virtual instrument (23h/24h/25h DST aware)
CREATE TABLE trading.iso_virtual_hourly_slots(
 catalog_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 slot_ordinal integer NOT NULL CHECK(slot_ordinal BETWEEN 0 AND 24),
 hour_start_utc ref_data.instant NOT NULL,
 hour_end_utc ref_data.instant NOT NULL,
 operating_date date NOT NULL CHECK(isfinite(operating_date) AND operating_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 hour_beginning integer NOT NULL CHECK(hour_beginning BETWEEN 0 AND 23),
 dst_occurrence integer NOT NULL CHECK(dst_occurrence IN(1,2)),
 cleared_mw ref_data.exact_number NOT NULL CHECK(cleared_mw>0),
 cleared_da_price ref_data.exact_number NOT NULL CHECK(abs(cleared_da_price)<1e9),
 cleared_da_source_price ref_data.exact_number CHECK(cleared_da_source_price IS NULL OR abs(cleared_da_source_price)<1e9),
 cleared_da_sink_price ref_data.exact_number CHECK(cleared_da_sink_price IS NULL OR abs(cleared_da_sink_price)<1e9),
 PRIMARY KEY(catalog_id,instrument_id,slot_ordinal),
 UNIQUE(catalog_id,instrument_id,hour_start_utc),
 CHECK(hour_end_utc-hour_start_utc=interval '1 hour'),
 CHECK((cleared_da_source_price IS NULL)=(cleared_da_sink_price IS NULL)),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.iso_virtual_instruments(catalog_id,instrument_id)
);

-- 5. Official ISO virtual trade revisions (D542 official FK to trading_ledger.trades)
CREATE TABLE trading.iso_virtual_trade_revisions(
 catalog_id uuid NOT NULL,
 trade_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>=1),
 official boolean NOT NULL DEFAULT true CHECK(official),
 binding_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 book_id uuid NOT NULL,
 definition_revision_id uuid NOT NULL,
 iso_account_id uuid NOT NULL,
 quantity_scale ref_data.exact_number NOT NULL DEFAULT 1 CHECK(quantity_scale>0),
 external_strip_id text CHECK(external_strip_id IS NULL OR(external_strip_id=btrim(external_strip_id) AND length(external_strip_id) BETWEEN 1 AND 128)),
 trade_date date NOT NULL CHECK(isfinite(trade_date) AND trade_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL CHECK(legal_entity_revision>=1),
 counterparty_id uuid NOT NULL,
 counterparty_revision integer NOT NULL CHECK(counterparty_revision>=1),
 executed_at ref_data.instant NOT NULL,
 booking_facts jsonb NOT NULL,
 memo text CHECK(memo IS NULL OR(memo=btrim(memo) AND length(memo) BETWEEN 1 AND 500)),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,trade_id,revision),
 UNIQUE(catalog_id,binding_id),
 FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading_ledger.trades(catalog_id,id,official),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.iso_virtual_instruments(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(catalog_id,definition_revision_id) REFERENCES market_data.revisions(catalog_id,id),
 FOREIGN KEY(catalog_id,iso_account_id) REFERENCES settlement_data.iso_accounts(catalog_id,id),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,counterparty_id,counterparty_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_virtual_trade_revisions_account_idx ON trading.iso_virtual_trade_revisions(catalog_id,iso_account_id,trade_id);
CREATE INDEX iso_virtual_trade_revisions_book_idx ON trading.iso_virtual_trade_revisions(catalog_id,book_id,trade_id);

-- 6. Daily cleared DA virtual award bulk intake batches
CREATE TABLE trading.iso_virtual_award_batches(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 iso_reference_catalog_id uuid NOT NULL,
 iso_reference_revision_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 provenance_kind text NOT NULL CHECK(provenance_kind IN('OfficialIsoApi','OperatorRetainedFile','SyntheticFixture')),
 source_format text NOT NULL CHECK(source_format IN('csv','json')),
 document_sha256 text NOT NULL CHECK(document_sha256 ~ '^[0-9a-f]{64}$'),
 row_count integer NOT NULL CHECK(row_count BETWEEN 1 AND 10000),
 strip_count integer NOT NULL CHECK(strip_count BETWEEN 1 AND 10000),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 FOREIGN KEY(catalog_id) REFERENCES market_data.catalogs(id),
 FOREIGN KEY(iso_reference_catalog_id,iso_reference_revision_id,iso_market_code) REFERENCES ref_data.iso_markets(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- 7. Staged daily cleared virtual hourly award rows grouped by operating-day strip_key
CREATE TABLE trading.iso_virtual_award_rows(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 batch_id uuid NOT NULL,
 strip_key text NOT NULL CHECK(strip_key=btrim(strip_key) AND length(strip_key) BETWEEN 1 AND 256),
 iso_market_code ref_data.code NOT NULL,
 iso_account_id uuid NOT NULL,
 external_award_id text NOT NULL CHECK(external_award_id=btrim(external_award_id) AND length(external_award_id) BETWEEN 1 AND 128),
 operating_date date NOT NULL CHECK(isfinite(operating_date) AND operating_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 virtual_kind text NOT NULL CHECK(virtual_kind IN('virtual_supply','virtual_demand','up_to_congestion','dam_ptp_obligation')),
 source_node_id uuid NOT NULL,
 sink_node_id uuid,
 hour_start_utc ref_data.instant NOT NULL,
 hour_end_utc ref_data.instant NOT NULL,
 hour_beginning integer NOT NULL CHECK(hour_beginning BETWEEN 0 AND 23),
 dst_occurrence integer NOT NULL CHECK(dst_occurrence IN(1,2)),
 cleared_mw ref_data.exact_number NOT NULL CHECK(cleared_mw>0),
 cleared_da_price ref_data.exact_number NOT NULL CHECK(abs(cleared_da_price)<1e9),
 cleared_da_source_price ref_data.exact_number CHECK(cleared_da_source_price IS NULL OR abs(cleared_da_source_price)<1e9),
 cleared_da_sink_price ref_data.exact_number CHECK(cleared_da_sink_price IS NULL OR abs(cleared_da_sink_price)<1e9),
 settlement_policy text NOT NULL CHECK(settlement_policy IN('energy_da_rt_spread_v1','pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1','ercot_dam_ptp_spp_v1')),
 rt_source_policy text NOT NULL CHECK(rt_source_policy IN('hourly_integrated_rt_lmp_v1','hourly_mean_15m_spp_v1','hourly_mean_15m_fmm_lmp_v1')),
 valuation_policy text NOT NULL CHECK(valuation_policy IN('intraday_rt_forward_mark_v1','explicit_dart_spread_mark_v1')),
 currency_code ref_data.code NOT NULL,
 payload jsonb NOT NULL,
 fact_hash bytea NOT NULL,
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,iso_account_id,operating_date,external_award_id),
 CHECK(hour_end_utc-hour_start_utc=interval '1 hour'),
 CHECK((cleared_da_source_price IS NULL)=(cleared_da_sink_price IS NULL)),
 CHECK(
  (virtual_kind IN('virtual_supply','virtual_demand') AND sink_node_id IS NULL AND settlement_policy='energy_da_rt_spread_v1')
  OR (virtual_kind='up_to_congestion' AND sink_node_id IS NOT NULL AND sink_node_id<>source_node_id AND settlement_policy IN('pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1'))
  OR (virtual_kind='dam_ptp_obligation' AND sink_node_id IS NOT NULL AND sink_node_id<>source_node_id AND settlement_policy='ercot_dam_ptp_spp_v1')
 ),
 FOREIGN KEY(catalog_id,batch_id) REFERENCES trading.iso_virtual_award_batches(catalog_id,id),
 FOREIGN KEY(catalog_id,iso_account_id,iso_market_code) REFERENCES settlement_data.iso_accounts(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,source_node_id,iso_market_code) REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,sink_node_id,iso_market_code) REFERENCES market_data.iso_pricing_nodes(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_virtual_award_rows_strip_idx ON trading.iso_virtual_award_rows(catalog_id,batch_id,strip_key,hour_start_utc);

-- 8. 1:1 reviewed strip-level booking receipts linking staged virtual strips to official trades
CREATE TABLE trading.iso_virtual_award_bookings(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 batch_id uuid NOT NULL,
 strip_key text NOT NULL CHECK(strip_key=btrim(strip_key) AND length(strip_key) BETWEEN 1 AND 256),
 account_mapping_id uuid NOT NULL,
 trade_id uuid NOT NULL,
 official boolean NOT NULL DEFAULT true CHECK(official),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,batch_id,strip_key),
 UNIQUE(catalog_id,trade_id),
 FOREIGN KEY(catalog_id,batch_id) REFERENCES trading.iso_virtual_award_batches(catalog_id,id),
 FOREIGN KEY(catalog_id,account_mapping_id) REFERENCES trading.iso_ftr_account_book_mappings(catalog_id,id),
 FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading_ledger.trades(catalog_id,id,official),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- 9. Immutable DART settlement determination receipts per operating-day virtual trade
CREATE TABLE settlement_data.iso_virtual_determinations(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 trade_id uuid NOT NULL,
 official boolean NOT NULL DEFAULT true CHECK(official),
 binding_id uuid NOT NULL,
 iso_account_id uuid NOT NULL,
 iso_market_code ref_data.code NOT NULL,
 operating_date date NOT NULL CHECK(isfinite(operating_date) AND operating_date BETWEEN DATE '2000-01-01' AND DATE '2100-12-31'),
 virtual_kind text NOT NULL CHECK(virtual_kind IN('virtual_supply','virtual_demand','up_to_congestion','dam_ptp_obligation')),
 settlement_policy text NOT NULL CHECK(settlement_policy IN('energy_da_rt_spread_v1','pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1','ercot_dam_ptp_spp_v1')),
 rt_source_policy text NOT NULL CHECK(rt_source_policy IN('hourly_integrated_rt_lmp_v1','hourly_mean_15m_spp_v1','hourly_mean_15m_fmm_lmp_v1')),
 currency_code ref_data.code NOT NULL,
 da_cleared_num numeric NOT NULL CHECK(scale(da_cleared_num)=0),
 da_cleared_den numeric NOT NULL CHECK(da_cleared_den>0 AND scale(da_cleared_den)=0),
 rt_settled_num numeric NOT NULL CHECK(scale(rt_settled_num)=0),
 rt_settled_den numeric NOT NULL CHECK(rt_settled_den>0 AND scale(rt_settled_den)=0),
 realized_dart_num numeric NOT NULL CHECK(scale(realized_dart_num)=0),
 realized_dart_den numeric NOT NULL CHECK(realized_dart_den>0 AND scale(realized_dart_den)=0),
 unrealized_dart_num numeric NOT NULL CHECK(scale(unrealized_dart_num)=0),
 unrealized_dart_den numeric NOT NULL CHECK(unrealized_dart_den>0 AND scale(unrealized_dart_den)=0),
 net_dart_num numeric NOT NULL CHECK(scale(net_dart_num)=0),
 net_dart_den numeric NOT NULL CHECK(net_dart_den>0 AND scale(net_dart_den)=0),
 settled_hours integer NOT NULL CHECK(settled_hours>=0),
 unsettled_hours integer NOT NULL CHECK(unsettled_hours>=0),
 total_hours integer NOT NULL CHECK(total_hours BETWEEN 1 AND 25 AND total_hours=settled_hours+unsettled_hours),
 total_cleared_mwh ref_data.exact_number NOT NULL CHECK(total_cleared_mwh>0),
 determined_at ref_data.instant NOT NULL,
 input_sha256 text NOT NULL CHECK(input_sha256 ~ '^[0-9a-f]{64}$'),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,trade_id,binding_id,input_sha256),
 FOREIGN KEY(catalog_id,trade_id,official) REFERENCES trading_ledger.trades(catalog_id,id,official),
 FOREIGN KEY(catalog_id,binding_id) REFERENCES trading.iso_virtual_trade_revisions(catalog_id,binding_id),
 FOREIGN KEY(catalog_id,iso_account_id,iso_market_code) REFERENCES settlement_data.iso_accounts(catalog_id,id,iso_market_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX iso_virtual_determinations_trade_idx ON settlement_data.iso_virtual_determinations(catalog_id,trade_id,publication_order DESC);

-- 10. D238 first-outcome request idempotency table for Slice 4 commands
CREATE TABLE trading.iso_virtual_requests(
 catalog_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 request_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN('book_virtual','stage_virtual_awards','book_staged_strip','book_staged_batch','record_virtual_determination')),
 command_hash bytea NOT NULL,
 outcome jsonb NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id) REFERENCES market_data.catalogs(id)
);

-- Enforce owner, FORCE RLS, private_storage deny policy, deterministic grants, and append-only triggers across all 10 tables
DO $rls$
DECLARE tbl text;
BEGIN
 FOREACH tbl IN ARRAY ARRAY[
  'trading.iso_virtual_sides',
  'trading.iso_virtual_instruments',
  'trading.iso_virtual_memberships',
  'trading.iso_virtual_hourly_slots',
  'trading.iso_virtual_trade_revisions',
  'trading.iso_virtual_award_batches',
  'trading.iso_virtual_award_rows',
  'trading.iso_virtual_award_bookings',
  'settlement_data.iso_virtual_determinations',
  'trading.iso_virtual_requests'
 ] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',tbl);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',tbl);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',tbl);
  EXECUTE format('CREATE POLICY private_storage ON %s FOR SELECT TO openetrm_runtime USING(false)',tbl);
  EXECUTE format('CREATE POLICY owner_access ON %s FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',tbl);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC',tbl);
  EXECUTE format('GRANT SELECT ON %s TO openetrm_runtime',tbl);
  EXECUTE format('GRANT SELECT,INSERT ON %s TO openetrm_security_owner',tbl);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',tbl);
 END LOOP;
END$rls$;

-- Upfront D238 replay/conflict check for Slice 4 commands
CREATE FUNCTION security.iso_virtual_check_request(catalog uuid,perm text,req_id uuid,expected_kind text,envelope jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
BEGIN
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR expected_kind IS NULL OR jsonb_typeof(envelope) IS DISTINCT FROM 'object'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 IF expected_kind NOT IN('book_virtual','stage_virtual_awards','book_staged_strip','book_staged_batch','record_virtual_determination')
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 IF (expected_kind IN('book_virtual','book_staged_strip','book_staged_batch') AND perm IS DISTINCT FROM 'BookTrade')
  OR (expected_kind='stage_virtual_awards' AND perm IS DISTINCT FROM 'ImportObservations')
  OR (expected_kind='record_virtual_determination' AND perm IS DISTINCT FROM 'AmendTrade')
 THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 actor:=security.iso_ftr_scope(catalog,perm,true);
 cmd_hash:=sha256(convert_to(envelope::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF prior.kind<>expected_kind OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
 RETURN prior.outcome||jsonb_build_object('replayed',true);
END$$;

-- Record parent D238 receipt for atomic multi-strip staged virtual award booking
CREATE FUNCTION security.iso_virtual_record_batch_receipt(catalog uuid,req_id uuid,envelope jsonb,outcome jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
BEGIN
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000'
  OR jsonb_typeof(envelope) IS DISTINCT FROM 'object' OR jsonb_typeof(outcome) IS DISTINCT FROM 'object'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 cmd_hash:=sha256(convert_to(envelope::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'book_staged_batch' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;
 INSERT INTO trading.iso_virtual_requests VALUES(catalog,actor,req_id,'book_staged_batch',cmd_hash,outcome);
 PERFORM security.iso_ftr_scope(catalog,'BookTrade',true);
 RETURN outcome;
END$$;

-- Book an operating-day ISO virtual / UTC / ERCOT DAM PTP strip with atomic D516 deduplication and D542 trade-ledger registration
CREATE FUNCTION security.iso_virtual_book(catalog uuid,req_id uuid,payload jsonb,at_time timestamptz) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
 v_trade_id uuid;v_binding_id uuid;v_book_id uuid;def_rev uuid;ref_cat uuid;ref_rev uuid;iso_code text;
 acct_id uuid;op_date date;v_kind text;src_node uuid;sink_node uuid;
 settle_pol text;rt_pol text;val_pol text;pay_at timestamptz;ccy_code text;
 q_scale numeric;ext_strip text;t_date date;le_id uuid;le_rev integer;cp_id uuid;cp_rev integer;memo_val text;
 mkt_rec ref_data.iso_markets;expected_rt text;
 slots_arr jsonb;slot_el jsonb;slot_idx integer:=0;total_mwh numeric:=0;
 prev_start timestamptz:=NULL;h_start timestamptz;h_end timestamptz;h_beg integer;h_occ integer;
 h_mw numeric;h_da numeric;h_da_src numeric;h_da_sink numeric;
 curve_key text;curve_obj jsonb;
 sides_arr jsonb;side_row jsonb;s_kind text;s_role text;s_coeff numeric;s_ver text;s_hash bytea;s_canon text;s_terms jsonb;s_id uuid;s_slot integer:=0;
 resolved_sides jsonb:='[]'::jsonb;
 inst_version text;inst_hash bytea;inst_canonical text;inst_terms jsonb;
 inst_id uuid;existing_inst uuid;pub integer;inst_effective_at timestamptz;
 booking jsonb;trade_num integer;inst_num integer;outcome jsonb;
BEGIN
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000'
  OR jsonb_typeof(payload) IS DISTINCT FROM 'object' OR at_time IS NULL OR NOT isfinite(at_time)
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 IF security.trading_access(catalog,'BookTrade') IS NOT TRUE THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);

 cmd_hash:=sha256(convert_to(coalesce(payload->'commandEnvelope',jsonb_build_object('payload',payload,'at',to_char(at_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"')))::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'book_virtual' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;
 IF EXISTS(SELECT 1 FROM trading.trades t WHERE(t.catalog_id,t.operation_id)=(catalog,req_id))
 THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
 IF (SELECT count(*) FROM trading.trades t WHERE t.catalog_id=catalog)>=100000
 THEN RAISE EXCEPTION 'trade_limit_reached';END IF;

 v_trade_id:=coalesce(nullif(payload->>'tradeId','')::uuid,gen_random_uuid());
 IF EXISTS(SELECT 1 FROM trading.trades t WHERE(t.catalog_id,t.id)=(catalog,v_trade_id))
 THEN RAISE EXCEPTION 'iso_virtual_trade_conflict' USING ERRCODE='40001';END IF;

 v_book_id:=(payload->>'bookId')::uuid;
 def_rev:=(payload->>'definitionRevisionId')::uuid;
 ref_cat:=(payload->>'isoReferenceCatalogId')::uuid;
 ref_rev:=(payload->>'isoReferenceRevisionId')::uuid;
 iso_code:=payload->>'isoMarketCode';
 acct_id:=(payload->>'isoAccountId')::uuid;
 op_date:=(payload->>'operatingDate')::date;
 v_kind:=payload->>'virtualKind';
 src_node:=(payload->>'sourceNodeId')::uuid;
 sink_node:=nullif(payload->>'sinkNodeId','')::uuid;
 settle_pol:=payload->>'settlementPolicy';
 rt_pol:=payload->>'rtSourcePolicy';
 val_pol:=payload->>'valuationPolicy';
 pay_at:=(payload->>'paymentAt')::timestamptz;
 ccy_code:=payload->>'currencyCode';
 q_scale:=coalesce(nullif(payload->>'quantityScale','')::numeric,1);
 ext_strip:=nullif(btrim(coalesce(payload->>'externalStripId','')),'');
 t_date:=(payload->>'tradeDate')::date;
 le_id:=(payload->>'legalEntityId')::uuid;
 le_rev:=(payload->>'legalEntityRevision')::integer;
 cp_id:=(payload->>'counterpartyId')::uuid;
 cp_rev:=(payload->>'counterpartyRevision')::integer;
 memo_val:=nullif(btrim(coalesce(payload->>'memo','')),'');

 IF q_scale<=0 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 IF v_kind NOT IN('virtual_supply','virtual_demand','up_to_congestion','dam_ptp_obligation') THEN RAISE EXCEPTION 'iso_virtual_kind';END IF;
 IF val_pol NOT IN('intraday_rt_forward_mark_v1','explicit_dart_spread_mark_v1') THEN RAISE EXCEPTION 'iso_virtual_valuation_policy';END IF;
 IF NOT isfinite(pay_at) THEN RAISE EXCEPTION 'iso_virtual_payment';END IF;

 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 SELECT m.* INTO mkt_rec FROM ref_data.iso_markets m
  JOIN ref_data.revisions rv ON(rv.catalog_id,rv.id)=(m.catalog_id,m.revision_id)
  WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,iso_code) AND m.currency_code=ccy_code AND rv.state='sealed';
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_market_missing';END IF;

 -- Validate market contract capabilities (RT virtual basis + LMP structure + settlement policy alignment)
 expected_rt:=CASE mkt_rec.rt_virtual_settlement_basis
  WHEN 'hourly_integrated_rt_lmp' THEN 'hourly_integrated_rt_lmp_v1'
  WHEN 'hourly_mean_15m_spp' THEN 'hourly_mean_15m_spp_v1'
  WHEN 'hourly_mean_15m_fmm_lmp' THEN 'hourly_mean_15m_fmm_lmp_v1'
  ELSE NULL END;
 IF rt_pol IS DISTINCT FROM expected_rt THEN RAISE EXCEPTION 'iso_virtual_rt_basis_mismatch';END IF;

 IF v_kind IN('virtual_supply','virtual_demand') THEN
  IF sink_node IS NOT NULL OR settle_pol<>'energy_da_rt_spread_v1' THEN RAISE EXCEPTION 'iso_virtual_policy_mismatch';END IF;
 ELSIF v_kind='up_to_congestion' THEN
  IF mkt_rec.code<>'pjm' OR mkt_rec.lmp_structure<>'energy_congestion_loss' OR sink_node IS NULL OR sink_node=src_node
   OR settle_pol NOT IN('pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1')
  THEN RAISE EXCEPTION 'iso_virtual_policy_mismatch';END IF;
 ELSIF v_kind='dam_ptp_obligation' THEN
  IF mkt_rec.lmp_structure<>'single_spp' OR sink_node IS NULL OR sink_node=src_node
   OR settle_pol<>'ercot_dam_ptp_spp_v1'
  THEN RAISE EXCEPTION 'iso_virtual_policy_mismatch';END IF;
 END IF;

 IF NOT EXISTS(SELECT 1 FROM market_data.revisions mr
   WHERE(mr.catalog_id,mr.id)=(catalog,def_rev) AND mr.state='sealed'
    AND(mr.reference_catalog_id,mr.reference_revision_id)=(ref_cat,ref_rev)
    AND security.market_fact_visible(catalog,def_rev,NULL))
 THEN RAISE EXCEPTION 'iso_virtual_definition_missing';END IF;
 IF NOT EXISTS(SELECT 1 FROM trading.books b JOIN trading.portfolios p ON(p.catalog_id,p.id)=(b.catalog_id,b.portfolio_id)
   WHERE(b.catalog_id,b.id)=(catalog,v_book_id) AND b.effective_at<=at_time AND p.effective_at<=at_time)
 THEN RAISE EXCEPTION 'iso_virtual_book_missing';END IF;
 IF NOT EXISTS(SELECT 1 FROM settlement_data.iso_accounts a WHERE(a.catalog_id,a.id,a.iso_market_code)=(catalog,acct_id,iso_code))
 THEN RAISE EXCEPTION 'iso_virtual_account_missing';END IF;
 IF NOT EXISTS(SELECT 1 FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id,n.iso_market_code)=(catalog,src_node,iso_code))
  OR (sink_node IS NOT NULL AND NOT EXISTS(SELECT 1 FROM market_data.iso_pricing_nodes n WHERE(n.catalog_id,n.id,n.iso_market_code)=(catalog,sink_node,iso_code)))
 THEN RAISE EXCEPTION 'iso_virtual_node_missing';END IF;

 booking:=jsonb_build_object('tradeDate',to_char(t_date,'YYYY-MM-DD'),'legalEntityId',le_id,'legalEntityRevision',le_rev,'counterpartyId',cp_id,'counterpartyRevision',cp_rev);
 PERFORM security.require_trade_parties(catalog,booking,at_time);

 -- Validate 1..25 ordered hourly slots (DST-aware operating day)
 slots_arr:=payload->'slots';
 IF jsonb_typeof(slots_arr)<>'array' OR jsonb_array_length(slots_arr) NOT BETWEEN 1 AND 25 THEN RAISE EXCEPTION 'iso_virtual_slot';END IF;
 FOR slot_el IN SELECT value FROM jsonb_array_elements(slots_arr) LOOP
  h_start:=(slot_el->>'hourStartUtc')::timestamptz;
  h_end:=(slot_el->>'hourEndUtc')::timestamptz;
  h_beg:=(slot_el->>'hourBeginning')::integer;
  h_occ:=(slot_el->>'dstOccurrence')::integer;
  h_mw:=(slot_el->>'clearedMw')::numeric;
  h_da:=(slot_el->>'clearedDaPrice')::numeric;
  h_da_src:=nullif(slot_el->>'clearedDaSourcePrice','')::numeric;
  h_da_sink:=nullif(slot_el->>'clearedDaSinkPrice','')::numeric;
  IF NOT isfinite(h_start) OR NOT isfinite(h_end) OR h_end-h_start<>interval '1 hour'
   OR date_trunc('hour',h_start)<>h_start
   OR (prev_start IS NOT NULL AND h_start<=prev_start)
   OR h_beg NOT BETWEEN 0 AND 23 OR h_occ NOT IN(1,2)
   OR h_mw<=0 OR abs(h_da)>=1e9
   OR (h_da_src IS NULL)<>(h_da_sink IS NULL)
   OR (v_kind IN('virtual_supply','virtual_demand') AND h_da_src IS NOT NULL)
  THEN RAISE EXCEPTION 'iso_virtual_slot';END IF;
  prev_start:=h_start;
  total_mwh:=total_mwh+h_mw;
 END LOOP;

 -- Verify every declared curve member exists in the sealed definition revision and respects kind/settlement/valuation policy
 IF jsonb_typeof(payload->'curves')='object' THEN
  FOREACH curve_key IN ARRAY ARRAY['rtNodeCurve','rtSinkCurve','rtSourceCurve','rtSinkLossCurve','rtSourceLossCurve','dartSpreadCurve'] LOOP
   curve_obj:=payload->'curves'->curve_key;
   IF curve_obj IS NOT NULL AND jsonb_typeof(curve_obj)<>'null' THEN
    IF jsonb_typeof(curve_obj)<>'object' THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF v_kind IN('virtual_supply','virtual_demand') AND curve_key IN('rtSinkCurve','rtSourceCurve','rtSinkLossCurve','rtSourceLossCurve') THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF v_kind IN('up_to_congestion','dam_ptp_obligation') AND curve_key='rtNodeCurve' THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF curve_key IN('rtSinkLossCurve','rtSourceLossCurve') AND settle_pol<>'pjm_utc_congestion_plus_loss_v1' THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF curve_key='dartSpreadCurve' AND val_pol<>'explicit_dart_spread_mark_v1' THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF curve_key<>'dartSpreadCurve' AND val_pol='explicit_dart_spread_mark_v1' THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
    IF NOT EXISTS(
     SELECT 1 FROM market_data.curve_members cm
     WHERE(cm.catalog_id,cm.revision_id,cm.curve_code,cm.contract_id)=(catalog,def_rev,curve_obj->>'curveCode',(curve_obj->>'contractId')::uuid)
    ) THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
   END IF;
  END LOOP;
  IF (jsonb_typeof(payload->'curves'->'rtSinkCurve')='object') <> (jsonb_typeof(payload->'curves'->'rtSourceCurve')='object') THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
  IF (jsonb_typeof(payload->'curves'->'rtSinkLossCurve')='object') <> (jsonb_typeof(payload->'curves'->'rtSourceLossCurve')='object') THEN RAISE EXCEPTION 'iso_virtual_curve';END IF;
 END IF;

 -- Validate exact 2-Side composition (slot 0 = da_award, slot 1 = rt_energy | rt_path)
 sides_arr:=payload->'sides';
 IF jsonb_typeof(sides_arr)<>'array' OR jsonb_array_length(sides_arr)<>2 THEN RAISE EXCEPTION 'iso_virtual_composition';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 s_slot:=0;
 FOR side_row IN SELECT value FROM jsonb_array_elements(sides_arr) LOOP
  s_kind:=side_row->>'sideKind';
  s_role:=side_row->>'role';
  s_coeff:=(side_row->>'coefficient')::numeric;
  s_ver:=side_row->>'economicVersion';
  s_canon:=side_row->>'economicCanonical';
  s_terms:=side_row->'terms';
  IF s_canon IS NULL OR length(s_canon)<2 THEN RAISE EXCEPTION 'iso_virtual_composition';END IF;
  IF s_slot=0 THEN
   IF s_kind<>'da_award' OR s_role<>'da_award'
    OR (v_kind='virtual_supply' AND s_coeff<>1)
    OR (v_kind<>'virtual_supply' AND s_coeff<>-1)
   THEN RAISE EXCEPTION 'iso_virtual_composition';END IF;
  ELSE
   IF (v_kind IN('virtual_supply','virtual_demand') AND (s_kind<>'rt_energy' OR s_role<>'rt_energy'))
    OR (v_kind IN('up_to_congestion','dam_ptp_obligation') AND (s_kind<>'rt_path' OR s_role<>'rt_path'))
    OR (v_kind='virtual_supply' AND s_coeff<>-1)
    OR (v_kind<>'virtual_supply' AND s_coeff<>1)
   THEN RAISE EXCEPTION 'iso_virtual_composition';END IF;
  END IF;
  s_hash:=sha256(convert_to(s_canon,'UTF8'));
  SELECT s.id INTO s_id FROM trading.iso_virtual_sides s
   WHERE s.catalog_id=catalog AND s.side_kind=s_kind AND s.economic_hash=s_hash AND s.economic_canonical=s_canon
   ORDER BY s.id ASC LIMIT 1;
  IF s_id IS NULL THEN
   s_id:=coalesce(nullif(side_row->>'proposedSideId','')::uuid,gen_random_uuid());
   INSERT INTO trading.iso_virtual_sides VALUES(catalog,s_id,s_kind,ref_cat,ref_rev,iso_code,s_ver,s_hash,s_canon,s_terms,actor,pub);
  END IF;
  resolved_sides:=resolved_sides||jsonb_build_array(jsonb_build_object('slot',s_slot,'sideId',s_id,'sideKind',s_kind,'coefficient',s_coeff,'role',s_role));
  s_slot:=s_slot+1;
 END LOOP;

 inst_version:=payload->>'instrumentEconomicVersion';
 inst_canonical:=payload->>'instrumentEconomicCanonical';
 inst_terms:=payload->'instrumentTerms';
 IF inst_canonical IS NULL OR length(inst_canonical)<2 THEN RAISE EXCEPTION 'iso_virtual_composition';END IF;
 inst_hash:=sha256(convert_to(inst_canonical,'UTF8'));

 -- Atomic D516 deduplication of IsoVirtualInstrument by canonical identity & resolved Side memberships (H1 backdate-safe)
 SELECT h.instrument_id INTO existing_inst
  FROM trading.iso_virtual_instruments h
  WHERE h.catalog_id=catalog AND h.economic_hash=inst_hash AND h.economic_canonical=inst_canonical
   AND h.definition_revision_id=def_rev
   AND (SELECT jsonb_agg(jsonb_build_object('slot',m.slot,'sideId',m.side_id,'sideKind',m.side_kind,'coefficient',m.coefficient,'role',m.role) ORDER BY m.slot)
        FROM trading.iso_virtual_memberships m WHERE(m.catalog_id,m.instrument_id)=(h.catalog_id,h.instrument_id)) = resolved_sides
  ORDER BY h.instrument_id ASC LIMIT 1;

 IF existing_inst IS NOT NULL THEN
  inst_id:=existing_inst;
 ELSE
  inst_id:=coalesce(nullif(payload->>'proposedInstrumentId','')::uuid,gen_random_uuid());
  inst_effective_at:=TIMESTAMPTZ '0001-01-01 00:00:00+00';
  INSERT INTO trading.instruments VALUES(catalog,inst_id,pub,inst_effective_at);
  INSERT INTO trading.iso_virtual_instruments VALUES(
   catalog,inst_id,ref_cat,ref_rev,iso_code,def_rev,op_date,v_kind,src_node,sink_node,
   settle_pol,rt_pol,val_pol,pay_at,ccy_code,total_mwh,jsonb_array_length(slots_arr),
   inst_version,inst_hash,inst_canonical,inst_terms,actor,pub);
  FOR side_row IN SELECT value FROM jsonb_array_elements(resolved_sides) LOOP
   INSERT INTO trading.iso_virtual_memberships VALUES(
    catalog,inst_id,(side_row->>'slot')::integer,(side_row->>'sideId')::uuid,
    side_row->>'sideKind',(side_row->>'coefficient')::numeric,side_row->>'role');
  END LOOP;
  slot_idx:=0;
  FOR slot_el IN SELECT value FROM jsonb_array_elements(slots_arr) LOOP
   INSERT INTO trading.iso_virtual_hourly_slots VALUES(
    catalog,inst_id,slot_idx,
    (slot_el->>'hourStartUtc')::timestamptz,
    (slot_el->>'hourEndUtc')::timestamptz,
    op_date,
    (slot_el->>'hourBeginning')::integer,
    (slot_el->>'dstOccurrence')::integer,
    (slot_el->>'clearedMw')::numeric,
    (slot_el->>'clearedDaPrice')::numeric,
    nullif(slot_el->>'clearedDaSourcePrice','')::numeric,
    nullif(slot_el->>'clearedDaSinkPrice','')::numeric);
   slot_idx:=slot_idx+1;
  END LOOP;
 END IF;

 v_binding_id:=gen_random_uuid();
 PERFORM security.stamp_trade_booking(catalog);
 INSERT INTO trading.trades(catalog_id,id,book_id,operation_id,actor_id,request,publication_order,effective_at)
  VALUES(catalog,v_trade_id,v_book_id,req_id,actor,payload,pub,at_time);
 INSERT INTO trading.iso_virtual_trade_revisions(
  catalog_id,trade_id,revision,binding_id,instrument_id,book_id,definition_revision_id,iso_account_id,
  quantity_scale,external_strip_id,trade_date,legal_entity_id,legal_entity_revision,
  counterparty_id,counterparty_revision,executed_at,booking_facts,memo,actor_id,publication_order,effective_at)
 VALUES(
  catalog,v_trade_id,1,v_binding_id,inst_id,v_book_id,def_rev,acct_id,
  q_scale,ext_strip,t_date,le_id,le_rev,cp_id,cp_rev,
  at_time,jsonb_build_object('implementation','iso_virtual_booking_v1','capturedAt',to_char(at_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"')),
  memo_val,actor,pub,at_time);

 SELECT tr.reference_number,ir.reference_number INTO STRICT trade_num,inst_num
  FROM trading.trade_references tr JOIN trading.instrument_references ir ON(ir.catalog_id,ir.instrument_id)=(tr.catalog_id,inst_id)
  WHERE(tr.catalog_id,tr.trade_id)=(catalog,v_trade_id);

 outcome:=jsonb_build_object(
  'requestId',req_id,'tradeId',v_trade_id,'revision',1,'bindingId',v_binding_id,'instrumentId',inst_id,
  'instrumentReused',existing_inst IS NOT NULL,
  'tradeReference','TR-'||lpad(trade_num::text,greatest(6,length(trade_num::text)),'0'),
  'instrumentReference','IN-'||lpad(inst_num::text,greatest(6,length(inst_num::text)),'0'),
  'operatingDate',to_char(op_date,'YYYY-MM-DD'),'virtualKind',v_kind,
  'settlementPolicy',settle_pol,'rtSourcePolicy',rt_pol,'valuationPolicy',val_pol,
  'slotCount',jsonb_array_length(slots_arr),'totalClearedMwh',trim_scale(total_mwh)::text,
  'sides',resolved_sides,'replayed',false);
 INSERT INTO trading.iso_virtual_requests VALUES(catalog,actor,req_id,'book_virtual',cmd_hash,outcome);
 PERFORM security.iso_ftr_scope(catalog,'BookTrade',true);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR check_violation OR not_null_violation
 THEN RAISE EXCEPTION 'iso_virtual_input';
END$$;

-- Stage daily cleared DA virtual awards (D238 zero-phantom-batch idempotent staging)
CREATE FUNCTION security.iso_virtual_stage_awards(catalog uuid,req_id uuid,payload jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
 ref_cat uuid;ref_rev uuid;iso_code text;prov text;fmt text;sha text;rows_arr jsonb;row_el jsonb;
 mkt_rec ref_data.iso_markets;expected_rt text;
 s_key text;acct_id uuid;ext_id text;op_date date;v_kind text;src_n uuid;sink_n uuid;
 h_start timestamptz;h_end timestamptz;h_beg integer;h_occ integer;
 h_mw numeric;h_da numeric;h_da_src numeric;h_da_sink numeric;
 s_pol text;r_pol text;v_pol text;ccy text;
 fhash bytea;existing trading.iso_virtual_award_rows;
 new_count integer:=0;dup_count integer:=0;new_strips text[]:=ARRAY[]::text[];
 v_batch_id uuid;first_existing_batch uuid;pub integer;
 seen_keys text[]:=ARRAY[]::text[];k text;outcome jsonb;
BEGIN
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR jsonb_typeof(payload) IS DISTINCT FROM 'object'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 actor:=security.iso_ftr_scope(catalog,'ImportObservations',true);
 PERFORM pg_advisory_xact_lock(730849102);
 actor:=security.iso_ftr_scope(catalog,'ImportObservations',true);
 cmd_hash:=sha256(convert_to(coalesce(payload->'commandEnvelope',payload)::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'stage_virtual_awards' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;

 ref_cat:=(payload->>'isoReferenceCatalogId')::uuid;
 ref_rev:=(payload->>'isoReferenceRevisionId')::uuid;
 iso_code:=payload->>'isoMarketCode';
 prov:=payload->>'provenanceKind';
 fmt:=payload->>'sourceFormat';
 sha:=payload->>'documentSha256';
 rows_arr:=payload->'rows';
 IF jsonb_typeof(rows_arr)<>'array' OR jsonb_array_length(rows_arr) NOT BETWEEN 1 AND 10000 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 IF security.reference_access(ref_cat,'ReadMarketData') IS NOT TRUE THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 SELECT m.* INTO mkt_rec FROM ref_data.iso_markets m
  JOIN ref_data.revisions rv ON(rv.catalog_id,rv.id)=(m.catalog_id,m.revision_id)
  WHERE(m.catalog_id,m.revision_id,m.code)=(ref_cat,ref_rev,iso_code) AND rv.state='sealed';
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_market_missing';END IF;

 expected_rt:=CASE mkt_rec.rt_virtual_settlement_basis
  WHEN 'hourly_integrated_rt_lmp' THEN 'hourly_integrated_rt_lmp_v1'
  WHEN 'hourly_mean_15m_spp' THEN 'hourly_mean_15m_spp_v1'
  WHEN 'hourly_mean_15m_fmm_lmp' THEN 'hourly_mean_15m_fmm_lmp_v1'
  ELSE NULL END;

 -- Pass 1: validate intra-batch uniqueness, contract alignment, and existing row hashes
 FOR row_el IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
  s_key:=btrim(coalesce(row_el->>'stripKey',''));
  acct_id:=(row_el->>'isoAccountId')::uuid;
  ext_id:=btrim(coalesce(row_el->>'externalAwardId',''));
  op_date:=(row_el->>'operatingDate')::date;
  v_kind:=row_el->>'virtualKind';
  src_n:=(row_el->>'sourceNodeId')::uuid;
  sink_n:=nullif(row_el->>'sinkNodeId','')::uuid;
  h_start:=(row_el->>'hourStartUtc')::timestamptz;
  h_end:=(row_el->>'hourEndUtc')::timestamptz;
  h_beg:=(row_el->>'hourBeginning')::integer;
  h_occ:=(row_el->>'dstOccurrence')::integer;
  h_mw:=(row_el->>'clearedMw')::numeric;
  h_da:=(row_el->>'clearedDaPrice')::numeric;
  h_da_src:=nullif(row_el->>'clearedDaSourcePrice','')::numeric;
  h_da_sink:=nullif(row_el->>'clearedDaSinkPrice','')::numeric;
  s_pol:=row_el->>'settlementPolicy';
  r_pol:=row_el->>'rtSourcePolicy';
  v_pol:=row_el->>'valuationPolicy';
  ccy:=row_el->>'currencyCode';

  IF iso_code<>'pjm' AND (v_kind='up_to_congestion' OR s_pol IN('pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1'))
  THEN RAISE EXCEPTION 'iso_virtual_policy_mismatch';END IF;
  IF r_pol IS DISTINCT FROM expected_rt THEN RAISE EXCEPTION 'iso_virtual_rt_basis_mismatch';END IF;
  IF ccy IS DISTINCT FROM mkt_rec.currency_code THEN RAISE EXCEPTION 'iso_virtual_currency';END IF;
  k:=acct_id::text||'|'||to_char(op_date,'YYYY-MM-DD')||'|'||ext_id;
  IF k=ANY(seen_keys) THEN RAISE EXCEPTION 'iso_virtual_award_duplicate';END IF;
  seen_keys:=array_append(seen_keys,k);

  fhash:=sha256(convert_to(jsonb_build_object(
   'iso',iso_code,'acct',acct_id,'ext',ext_id,'opDate',to_char(op_date,'YYYY-MM-DD'),'kind',v_kind,
   'src',src_n,'sink',sink_n,'start',to_char(h_start AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'end',to_char(h_end AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'hb',h_beg,'occ',h_occ,'mw',trim_scale(h_mw)::text,'da',trim_scale(h_da)::text,
   'daSrc',CASE WHEN h_da_src IS NULL THEN NULL ELSE trim_scale(h_da_src)::text END,
   'daSink',CASE WHEN h_da_sink IS NULL THEN NULL ELSE trim_scale(h_da_sink)::text END,
   'settle',s_pol,'rt',r_pol,'val',v_pol,'ccy',ccy)::text,'UTF8'));

  SELECT * INTO existing FROM trading.iso_virtual_award_rows r
   WHERE(r.catalog_id,r.iso_account_id,r.operating_date,r.external_award_id)=(catalog,acct_id,op_date,ext_id);
  IF FOUND THEN
   IF existing.fact_hash<>fhash THEN RAISE EXCEPTION 'iso_virtual_award_conflict' USING ERRCODE='40001';END IF;
   dup_count:=dup_count+1;
   IF first_existing_batch IS NULL THEN first_existing_batch:=existing.batch_id;END IF;
  ELSE
   new_count:=new_count+1;
   IF NOT (s_key=ANY(new_strips)) THEN new_strips:=array_append(new_strips,s_key);END IF;
  END IF;
 END LOOP;

 IF new_count>0 THEN
  -- Prevent splitting an already-staged operating-day strip across multiple batches (P2-5)
  IF EXISTS(SELECT 1 FROM trading.iso_virtual_award_rows r WHERE r.catalog_id=catalog AND r.strip_key=ANY(new_strips)) THEN
   RAISE EXCEPTION 'iso_virtual_award_partial_overlap' USING ERRCODE='40001';
  END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
  v_batch_id:=gen_random_uuid();
  INSERT INTO trading.iso_virtual_award_batches VALUES(
   catalog,v_batch_id,ref_cat,ref_rev,iso_code,prov,fmt,sha,new_count,cardinality(new_strips),actor,pub);
  FOR row_el IN SELECT value FROM jsonb_array_elements(rows_arr) LOOP
   acct_id:=(row_el->>'isoAccountId')::uuid;
   ext_id:=btrim(coalesce(row_el->>'externalAwardId',''));
   op_date:=(row_el->>'operatingDate')::date;
   IF EXISTS(SELECT 1 FROM trading.iso_virtual_award_rows r
     WHERE(r.catalog_id,r.iso_account_id,r.operating_date,r.external_award_id)=(catalog,acct_id,op_date,ext_id)) THEN CONTINUE;END IF;
   s_key:=btrim(coalesce(row_el->>'stripKey',''));
   v_kind:=row_el->>'virtualKind';
   src_n:=(row_el->>'sourceNodeId')::uuid;
   sink_n:=nullif(row_el->>'sinkNodeId','')::uuid;
   h_start:=(row_el->>'hourStartUtc')::timestamptz;
   h_end:=(row_el->>'hourEndUtc')::timestamptz;
   h_beg:=(row_el->>'hourBeginning')::integer;
   h_occ:=(row_el->>'dstOccurrence')::integer;
   h_mw:=(row_el->>'clearedMw')::numeric;
   h_da:=(row_el->>'clearedDaPrice')::numeric;
   h_da_src:=nullif(row_el->>'clearedDaSourcePrice','')::numeric;
   h_da_sink:=nullif(row_el->>'clearedDaSinkPrice','')::numeric;
   s_pol:=row_el->>'settlementPolicy';
   r_pol:=row_el->>'rtSourcePolicy';
   v_pol:=row_el->>'valuationPolicy';
   ccy:=row_el->>'currencyCode';
   fhash:=sha256(convert_to(jsonb_build_object(
    'iso',iso_code,'acct',acct_id,'ext',ext_id,'opDate',to_char(op_date,'YYYY-MM-DD'),'kind',v_kind,
    'src',src_n,'sink',sink_n,'start',to_char(h_start AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
    'end',to_char(h_end AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
    'hb',h_beg,'occ',h_occ,'mw',trim_scale(h_mw)::text,'da',trim_scale(h_da)::text,
    'daSrc',CASE WHEN h_da_src IS NULL THEN NULL ELSE trim_scale(h_da_src)::text END,
    'daSink',CASE WHEN h_da_sink IS NULL THEN NULL ELSE trim_scale(h_da_sink)::text END,
    'settle',s_pol,'rt',r_pol,'val',v_pol,'ccy',ccy)::text,'UTF8'));
   INSERT INTO trading.iso_virtual_award_rows VALUES(
    catalog,gen_random_uuid(),v_batch_id,s_key,iso_code,acct_id,ext_id,op_date,v_kind,src_n,sink_n,
    h_start,h_end,h_beg,h_occ,h_mw,h_da,h_da_src,h_da_sink,s_pol,r_pol,v_pol,ccy,row_el,fhash,pub);
  END LOOP;
 ELSE
  v_batch_id:=first_existing_batch;
 END IF;

 outcome:=jsonb_build_object('batchId',v_batch_id,'insertedRows',new_count,'duplicateRows',dup_count,'insertedStrips',cardinality(new_strips),'replayed',false);
 INSERT INTO trading.iso_virtual_requests VALUES(catalog,actor,req_id,'stage_virtual_awards',cmd_hash,outcome);
 PERFORM security.iso_ftr_scope(catalog,'ImportObservations',true);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR check_violation OR not_null_violation OR foreign_key_violation
 THEN RAISE EXCEPTION 'iso_virtual_input';
END$$;

-- Link a staged virtual strip 1:1 to an official virtual trade booked in THIS exact transaction
CREATE FUNCTION security.iso_virtual_book_staged_strip(
 catalog uuid,
 req_id uuid,
 p_batch_id uuid,
 p_strip_key text,
 p_account_mapping_id uuid,
 p_trade_id uuid
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
 first_row trading.iso_virtual_award_rows;amap trading.iso_ftr_account_book_mappings;
 tr trading.iso_virtual_trade_revisions;ti trading.iso_virtual_instruments;
 staged_slots jsonb;booked_slots jsonb;
 pub integer;xid xid8;link_id uuid;outcome jsonb;
BEGIN
 IF req_id IS NULL OR p_batch_id IS NULL OR nullif(btrim(coalesce(p_strip_key,'')),'') IS NULL
  OR p_account_mapping_id IS NULL OR p_trade_id IS NULL
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 actor:=security.iso_ftr_scope(catalog,'BookTrade',true);
 cmd_hash:=sha256(convert_to(jsonb_build_object('batchId',p_batch_id,'stripKey',p_strip_key,'mappingId',p_account_mapping_id,'tradeId',p_trade_id)::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'book_staged_strip' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;

 SELECT * INTO first_row FROM trading.iso_virtual_award_rows r
  WHERE(r.catalog_id,r.batch_id,r.strip_key)=(catalog,p_batch_id,p_strip_key)
  ORDER BY r.hour_start_utc LIMIT 1;
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_award_missing';END IF;
 -- Every staged row in (batch_id, strip_key) must carry identical strip header terms (P1-6)
 IF EXISTS(
  SELECT 1 FROM trading.iso_virtual_award_rows r
  WHERE(r.catalog_id,r.batch_id,r.strip_key)=(catalog,p_batch_id,p_strip_key)
   AND (r.iso_market_code<>first_row.iso_market_code
    OR r.iso_account_id<>first_row.iso_account_id
    OR r.operating_date<>first_row.operating_date
    OR r.virtual_kind<>first_row.virtual_kind
    OR r.source_node_id<>first_row.source_node_id
    OR r.sink_node_id IS DISTINCT FROM first_row.sink_node_id
    OR r.settlement_policy<>first_row.settlement_policy
    OR r.rt_source_policy<>first_row.rt_source_policy
    OR r.valuation_policy<>first_row.valuation_policy
    OR r.currency_code<>first_row.currency_code)
 ) THEN RAISE EXCEPTION 'iso_virtual_award_booking_mismatch';END IF;
 IF EXISTS(SELECT 1 FROM trading.iso_virtual_award_bookings b WHERE(b.catalog_id,b.batch_id,b.strip_key)=(catalog,p_batch_id,p_strip_key))
 THEN RAISE EXCEPTION 'iso_virtual_award_already_booked' USING ERRCODE='40001';END IF;

 SELECT * INTO amap FROM trading.iso_ftr_account_book_mappings m WHERE(m.catalog_id,m.id)=(catalog,p_account_mapping_id);
 IF NOT FOUND OR amap.iso_account_id<>first_row.iso_account_id THEN RAISE EXCEPTION 'iso_virtual_mapping_mismatch';END IF;

 SELECT * INTO tr FROM trading.iso_virtual_trade_revisions r WHERE(r.catalog_id,r.trade_id,r.revision)=(catalog,p_trade_id,1);
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_award_booking_mismatch';END IF;
 SELECT * INTO ti FROM trading.iso_virtual_instruments i WHERE(i.catalog_id,i.instrument_id)=(catalog,tr.instrument_id);
 IF NOT FOUND
  OR tr.quantity_scale<>1
  OR tr.book_id<>amap.book_id OR tr.iso_account_id<>first_row.iso_account_id
  OR tr.counterparty_id<>amap.counterparty_id OR tr.counterparty_revision<>amap.counterparty_revision
  OR ti.iso_market_code<>first_row.iso_market_code
  OR ti.operating_date<>first_row.operating_date
  OR ti.virtual_kind<>first_row.virtual_kind
  OR ti.source_node_id<>first_row.source_node_id
  OR ti.sink_node_id IS DISTINCT FROM first_row.sink_node_id
  OR ti.settlement_policy<>first_row.settlement_policy
  OR ti.rt_source_policy<>first_row.rt_source_policy
  OR ti.valuation_policy<>first_row.valuation_policy
  OR ti.currency_code<>first_row.currency_code
 THEN RAISE EXCEPTION 'iso_virtual_award_booking_mismatch';END IF;

 -- Verify 1:1 exact slot equality between staged award rows and the booked instrument's hourly slots
 SELECT jsonb_agg(jsonb_build_object(
   'start',to_char(r.hour_start_utc AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'end',to_char(r.hour_end_utc AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'hb',r.hour_beginning,'occ',r.dst_occurrence,
   'mw',trim_scale(r.cleared_mw)::text,'da',trim_scale(r.cleared_da_price)::text,
   'daSrc',CASE WHEN r.cleared_da_source_price IS NULL THEN NULL ELSE trim_scale(r.cleared_da_source_price)::text END,
   'daSink',CASE WHEN r.cleared_da_sink_price IS NULL THEN NULL ELSE trim_scale(r.cleared_da_sink_price)::text END)
   ORDER BY r.hour_start_utc)
  INTO staged_slots
  FROM trading.iso_virtual_award_rows r
  WHERE(r.catalog_id,r.batch_id,r.strip_key)=(catalog,p_batch_id,p_strip_key);

 SELECT jsonb_agg(jsonb_build_object(
   'start',to_char(s.hour_start_utc AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'end',to_char(s.hour_end_utc AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'hb',s.hour_beginning,'occ',s.dst_occurrence,
   'mw',trim_scale(s.cleared_mw)::text,'da',trim_scale(s.cleared_da_price)::text,
   'daSrc',CASE WHEN s.cleared_da_source_price IS NULL THEN NULL ELSE trim_scale(s.cleared_da_source_price)::text END,
   'daSink',CASE WHEN s.cleared_da_sink_price IS NULL THEN NULL ELSE trim_scale(s.cleared_da_sink_price)::text END)
   ORDER BY s.hour_start_utc)
  INTO booked_slots
  FROM trading.iso_virtual_hourly_slots s
  WHERE(s.catalog_id,s.instrument_id)=(catalog,tr.instrument_id);

 IF staged_slots IS DISTINCT FROM booked_slots THEN RAISE EXCEPTION 'iso_virtual_award_booking_mismatch';END IF;

 SELECT p.publication_xid INTO xid FROM trading.publications p WHERE(p.catalog_id,p.publication_order)=(catalog,tr.publication_order);
 IF xid IS DISTINCT FROM pg_current_xact_id() THEN RAISE EXCEPTION 'iso_virtual_award_same_xact';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
 link_id:=gen_random_uuid();
 INSERT INTO trading.iso_virtual_award_bookings(catalog_id,id,batch_id,strip_key,account_mapping_id,trade_id,actor_id,publication_order)
  VALUES(catalog,link_id,p_batch_id,p_strip_key,p_account_mapping_id,p_trade_id,actor,pub);

 outcome:=jsonb_build_object('bookingId',link_id,'batchId',p_batch_id,'stripKey',p_strip_key,'tradeId',p_trade_id,'replayed',false);
 INSERT INTO trading.iso_virtual_requests VALUES(catalog,actor,req_id,'book_staged_strip',cmd_hash,outcome);
 PERFORM security.iso_ftr_scope(catalog,'BookTrade',true);
 RETURN outcome;
END$$;

-- Read staged daily cleared virtual award batches and grouped strip rows (D375-visible & reference-scoped)
CREATE FUNCTION security.iso_virtual_read_award_batches(catalog uuid,iso_market text DEFAULT NULL,op_date date DEFAULT NULL,p_batch_ids uuid[] DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid;batches_json jsonb;rows_json jsonb;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 SELECT c.market_context_id INTO context FROM security.request_contexts c
  WHERE c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'id',b.id,'isoMarketCode',b.iso_market_code,'provenanceKind',b.provenance_kind,
   'sourceFormat',b.source_format,'documentSha256',b.document_sha256,
   'rowCount',b.row_count,'stripCount',b.strip_count,'publicationOrder',b.publication_order) ORDER BY b.publication_order DESC),'[]'::jsonb)
  INTO batches_json
  FROM trading.iso_virtual_award_batches b
  WHERE b.catalog_id=catalog AND security.iso_ftr_visible(b.catalog_id,b.publication_order)
   AND security.reference_access(b.iso_reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(b.iso_reference_catalog_id,b.iso_reference_revision_id)
   AND (iso_market IS NULL OR b.iso_market_code=iso_market)
   AND (p_batch_ids IS NULL OR b.id=ANY(p_batch_ids));

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'id',r.id,'batchId',r.batch_id,'stripKey',r.strip_key,'isoMarketCode',r.iso_market_code,
   'isoAccountId',r.iso_account_id,'externalAccountId',ac.external_account_id,'accountDisplayName',ac.display_name,
   'externalAwardId',r.external_award_id,'operatingDate',to_char(r.operating_date,'YYYY-MM-DD'),
   'virtualKind',r.virtual_kind,'sourceNodeId',r.source_node_id,'sourceNodeCode',sn.node_code,
   'sinkNodeId',r.sink_node_id,'sinkNodeCode',kn.node_code,
   'hourStartUtc',to_char(r.hour_start_utc,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'hourEndUtc',to_char(r.hour_end_utc,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
   'hourBeginning',r.hour_beginning,'dstOccurrence',r.dst_occurrence,
   'clearedMw',trim_scale(r.cleared_mw)::text,'clearedDaPrice',trim_scale(r.cleared_da_price)::text,
   'clearedDaSourcePrice',CASE WHEN r.cleared_da_source_price IS NULL THEN NULL ELSE trim_scale(r.cleared_da_source_price)::text END,
   'clearedDaSinkPrice',CASE WHEN r.cleared_da_sink_price IS NULL THEN NULL ELSE trim_scale(r.cleared_da_sink_price)::text END,
   'settlementPolicy',r.settlement_policy,'rtSourcePolicy',r.rt_source_policy,
   'valuationPolicy',r.valuation_policy,'currencyCode',r.currency_code,
   'bookedTradeId',CASE WHEN bk_vis.trade_id IS NULL THEN NULL ELSE bk.trade_id END,
   'bookedTradeReference',CASE WHEN bk_vis.trade_id IS NULL OR tr.reference_number IS NULL THEN NULL ELSE 'TR-'||lpad(tr.reference_number::text,greatest(6,length(tr.reference_number::text)),'0') END)
   ORDER BY r.operating_date DESC,r.strip_key,r.hour_start_utc),'[]'::jsonb)
  INTO rows_json
  FROM trading.iso_virtual_award_rows r
  JOIN trading.iso_virtual_award_batches b ON(b.catalog_id,b.id)=(r.catalog_id,r.batch_id)
  JOIN settlement_data.iso_accounts ac ON(ac.catalog_id,ac.id)=(r.catalog_id,r.iso_account_id)
  JOIN market_data.iso_pricing_nodes sn ON(sn.catalog_id,sn.id)=(r.catalog_id,r.source_node_id)
  LEFT JOIN market_data.iso_pricing_nodes kn ON(kn.catalog_id,kn.id)=(r.catalog_id,r.sink_node_id)
  LEFT JOIN trading.iso_virtual_award_bookings bk ON(bk.catalog_id,bk.batch_id,bk.strip_key)=(r.catalog_id,r.batch_id,r.strip_key)
   AND security.iso_ftr_visible(bk.catalog_id,bk.publication_order)
  LEFT JOIN LATERAL (
   SELECT trv.trade_id FROM trading.iso_virtual_trade_revisions trv
   WHERE(trv.catalog_id,trv.trade_id)=(bk.catalog_id,bk.trade_id)
    AND CASE WHEN context IS NOT NULL
      THEN security.trading_visible(trv.catalog_id,trv.publication_order,trv.effective_at)
      ELSE security.iso_ftr_visible(trv.catalog_id,trv.publication_order)
     END
    AND security.trading_access(trv.catalog_id,'ReadTrades') IS TRUE
   ORDER BY trv.revision DESC LIMIT 1
  ) bk_vis ON true
  LEFT JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(bk.catalog_id,bk_vis.trade_id)
  WHERE r.catalog_id=catalog
   AND security.iso_ftr_visible(b.catalog_id,b.publication_order)
   AND security.iso_ftr_visible(r.catalog_id,r.publication_order)
   AND security.reference_access(b.iso_reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(b.iso_reference_catalog_id,b.iso_reference_revision_id)
   AND (iso_market IS NULL OR r.iso_market_code=iso_market)
   AND (op_date IS NULL OR r.operating_date=op_date)
   AND (p_batch_ids IS NULL OR r.batch_id=ANY(p_batch_ids));

 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN jsonb_build_object('batches',batches_json,'rows',rows_json);
END$$;

-- Record an immutable DART settlement determination receipt for a booked virtual strip (D238 idempotent)
CREATE FUNCTION security.iso_virtual_record_determination(catalog uuid,req_id uuid,payload jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;cmd_hash bytea;prior trading.iso_virtual_requests;
 v_trade_id uuid;v_binding_id uuid;tr trading.iso_virtual_trade_revisions;ti trading.iso_virtual_instruments;
 da_num numeric;da_den numeric;rt_num numeric;rt_den numeric;
 real_num numeric;real_den numeric;unreal_num numeric;unreal_den numeric;net_num numeric;net_den numeric;
 s_hrs integer;u_hrs integer;tot_hrs integer;tot_mwh numeric;det_at timestamptz;in_sha text;
 fhash bytea;existing settlement_data.iso_virtual_determinations;det_id uuid;pub integer;outcome jsonb;
BEGIN
 IF req_id IS NULL OR req_id='00000000-0000-0000-0000-000000000000' OR jsonb_typeof(payload) IS DISTINCT FROM 'object'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 cmd_hash:=sha256(convert_to(coalesce(payload->'commandEnvelope',payload)::text,'UTF8'));
 SELECT * INTO prior FROM trading.iso_virtual_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req_id);
 IF FOUND THEN
  IF prior.kind<>'record_virtual_determination' OR prior.command_hash<>cmd_hash THEN RAISE EXCEPTION 'iso_virtual_request_conflict' USING ERRCODE='40001';END IF;
  RETURN prior.outcome||jsonb_build_object('replayed',true);
 END IF;

 v_trade_id:=(payload->>'tradeId')::uuid;
 v_binding_id:=(payload->>'bindingId')::uuid;
 da_num:=(payload->>'daClearedNum')::numeric;da_den:=(payload->>'daClearedDen')::numeric;
 rt_num:=(payload->>'rtSettledNum')::numeric;rt_den:=(payload->>'rtSettledDen')::numeric;
 real_num:=(payload->>'realizedDartNum')::numeric;real_den:=(payload->>'realizedDartDen')::numeric;
 unreal_num:=(payload->>'unrealizedDartNum')::numeric;unreal_den:=(payload->>'unrealizedDartDen')::numeric;
 net_num:=(payload->>'netDartNum')::numeric;net_den:=(payload->>'netDartDen')::numeric;
 s_hrs:=(payload->>'settledHours')::integer;
 u_hrs:=(payload->>'unsettledHours')::integer;
 tot_hrs:=(payload->>'totalHours')::integer;
 tot_mwh:=(payload->>'totalClearedMwh')::numeric;
 det_at:=(payload->>'determinedAtUtc')::timestamptz;
 in_sha:=payload->>'inputSha256';

 SELECT * INTO tr FROM trading.iso_virtual_trade_revisions r
  WHERE(r.catalog_id,r.trade_id,r.binding_id)=(catalog,v_trade_id,v_binding_id)
  ORDER BY r.revision DESC LIMIT 1;
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_trade_missing';END IF;
 SELECT * INTO ti FROM trading.iso_virtual_instruments i WHERE(i.catalog_id,i.instrument_id)=(catalog,tr.instrument_id);
 IF NOT FOUND THEN RAISE EXCEPTION 'iso_virtual_trade_missing';END IF;
 IF tot_hrs<>ti.slot_count OR tot_hrs<>s_hrs+u_hrs OR tot_mwh<>(ti.total_cleared_mwh*tr.quantity_scale)
  OR NOT isfinite(det_at) OR in_sha !~ '^[0-9a-f]{64}$'
 THEN RAISE EXCEPTION 'iso_virtual_determination';END IF;

 fhash:=sha256(convert_to(jsonb_build_object(
  'trade',v_trade_id,'binding',v_binding_id,'sha',in_sha,
  'daNum',da_num::text,'daDen',da_den::text,'rtNum',rt_num::text,'rtDen',rt_den::text,
  'realNum',real_num::text,'realDen',real_den::text,'unrealNum',unreal_num::text,'unrealDen',unreal_den::text,
  'netNum',net_num::text,'netDen',net_den::text,'sHrs',s_hrs,'uHrs',u_hrs,'totMwh',trim_scale(tot_mwh)::text)::text,'UTF8'));

 SELECT * INTO existing FROM settlement_data.iso_virtual_determinations d
  WHERE(d.catalog_id,d.trade_id,d.binding_id,d.input_sha256)=(catalog,v_trade_id,v_binding_id,in_sha);
 IF FOUND THEN
  IF existing.fact_hash<>fhash THEN RAISE EXCEPTION 'iso_virtual_determination_conflict' USING ERRCODE='40001';END IF;
  outcome:=jsonb_build_object('determinationId',existing.id,'tradeId',v_trade_id,'inputSha256',in_sha,'created',false,'replayed',false);
 ELSE
  SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
  det_id:=gen_random_uuid();
  INSERT INTO settlement_data.iso_virtual_determinations VALUES(
   catalog,det_id,v_trade_id,true,v_binding_id,tr.iso_account_id,ti.iso_market_code,ti.operating_date,
   ti.virtual_kind,ti.settlement_policy,ti.rt_source_policy,ti.currency_code,
   da_num,da_den,rt_num,rt_den,real_num,real_den,unreal_num,unreal_den,net_num,net_den,
   s_hrs,u_hrs,tot_hrs,tot_mwh,det_at,in_sha,actor,pub,fhash);
  outcome:=jsonb_build_object('determinationId',det_id,'tradeId',v_trade_id,'inputSha256',in_sha,'created',true,'replayed',false);
 END IF;

 INSERT INTO trading.iso_virtual_requests VALUES(catalog,actor,req_id,'record_virtual_determination',cmd_hash,outcome);
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR check_violation OR not_null_violation
 THEN RAISE EXCEPTION 'iso_virtual_input';
END$$;

-- Read D375-visible ISO virtual DART determinations for UI inspection
CREATE FUNCTION security.iso_virtual_read_determinations(catalog uuid,iso_market text DEFAULT NULL,trade_filter uuid DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE rows_json jsonb;positions jsonb;
BEGIN
 positions:=security.iso_virtual_position_scope(catalog,ARRAY[]::uuid[],ARRAY[]::uuid[],
  CASE WHEN trade_filter IS NULL THEN NULL ELSE ARRAY[trade_filter] END);
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'id',d.id,'tradeId',d.trade_id,'bindingId',d.binding_id,
   'tradeReference','TR-'||lpad(tr.reference_number::text,greatest(6,length(tr.reference_number::text)),'0'),
   'isoAccountId',d.iso_account_id,'externalAccountId',ac.external_account_id,
   'isoMarketCode',d.iso_market_code,'operatingDate',to_char(d.operating_date,'YYYY-MM-DD'),
   'virtualKind',d.virtual_kind,'settlementPolicy',d.settlement_policy,'rtSourcePolicy',d.rt_source_policy,
   'currencyCode',d.currency_code,
   'daClearedNum',d.da_cleared_num::text,'daClearedDen',d.da_cleared_den::text,
   'rtSettledNum',d.rt_settled_num::text,'rtSettledDen',d.rt_settled_den::text,
   'realizedDartNum',d.realized_dart_num::text,'realizedDartDen',d.realized_dart_den::text,
   'unrealizedDartNum',d.unrealized_dart_num::text,'unrealizedDartDen',d.unrealized_dart_den::text,
   'netDartNum',d.net_dart_num::text,'netDartDen',d.net_dart_den::text,
   'settledHours',d.settled_hours,'unsettledHours',d.unsettled_hours,'totalHours',d.total_hours,
   'totalClearedMwh',trim_scale(d.total_cleared_mwh)::text,
   'determinedAtUtc',to_char(d.determined_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
   'inputSha256',d.input_sha256,'publicationOrder',d.publication_order)
   ORDER BY d.operating_date DESC,d.publication_order DESC),'[]'::jsonb)
  INTO rows_json
  FROM settlement_data.iso_virtual_determinations d
  JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(d.catalog_id,d.trade_id)
  JOIN settlement_data.iso_accounts ac ON(ac.catalog_id,ac.id)=(d.catalog_id,d.iso_account_id)
  JOIN trading.iso_virtual_trade_revisions rv ON(rv.catalog_id,rv.trade_id,rv.binding_id)=(d.catalog_id,d.trade_id,d.binding_id)
  JOIN trading.iso_virtual_instruments vi ON(vi.catalog_id,vi.instrument_id)=(rv.catalog_id,rv.instrument_id)
  WHERE d.catalog_id=catalog AND security.iso_ftr_visible(d.catalog_id,d.publication_order)
   AND EXISTS(SELECT 1 FROM jsonb_array_elements(positions) visible(position)
    WHERE(d.trade_id,d.binding_id,rv.revision)=
     ((visible.position->>'trade_id')::uuid,(visible.position->>'binding_id')::uuid,(visible.position->>'revision')::integer))
   AND security.reference_access(vi.iso_reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(vi.iso_reference_catalog_id,vi.iso_reference_revision_id)
   AND (iso_market IS NULL OR d.iso_market_code=iso_market)
   AND (trade_filter IS NULL OR d.trade_id=trade_filter);

 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN jsonb_build_object('determinations',rows_json);
END$$;

-- Virtual position inventory scope (runtime + durable risk worker)
CREATE FUNCTION security.iso_virtual_position_scope(catalog uuid,books uuid[],portfolios uuid[],trades uuid[]) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE ctx_cat uuid;context uuid;as_of timestamptz;result jsonb;complete boolean;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 IF books IS NULL OR portfolios IS NULL
  OR array_position(books,NULL) IS NOT NULL OR array_position(portfolios,NULL) IS NOT NULL
  OR (trades IS NOT NULL AND(cardinality(trades) NOT BETWEEN 1 AND 256 OR array_position(trades,NULL) IS NOT NULL OR(SELECT count(DISTINCT x) FROM unnest(trades) x)<>cardinality(trades)))
 THEN RAISE EXCEPTION 'iso_virtual_scope';END IF;

 SELECT c.market_catalog_id,c.market_context_id,c.trading_as_of INTO ctx_cat,context,as_of FROM security.request_contexts c
  WHERE c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF context IS NOT NULL THEN
  IF ctx_cat IS DISTINCT FROM catalog THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
  PERFORM security.require_trading_history(catalog,context);
  IF as_of IS NULL THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
 END IF;

 WITH held AS(
  SELECT DISTINCT ON(r.trade_id) r.* FROM trading.iso_virtual_trade_revisions r
   JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
   JOIN trading.portfolios p ON(p.catalog_id,p.id)=(b.catalog_id,b.portfolio_id)
  WHERE r.catalog_id=catalog
   AND CASE WHEN context IS NOT NULL THEN
     security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
     AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
     AND security.trading_visible(p.catalog_id,p.publication_order,p.effective_at)
    ELSE
     security.iso_ftr_visible(r.catalog_id,r.publication_order)
     AND security.iso_ftr_visible(b.catalog_id,b.publication_order)
     AND security.iso_ftr_visible(p.catalog_id,p.publication_order)
    END
   AND (cardinality(books)=0 OR r.book_id=ANY(books))
   AND (cardinality(portfolios)=0 OR b.portfolio_id=ANY(portfolios))
   AND (trades IS NULL OR r.trade_id=ANY(trades))
  ORDER BY r.trade_id,r.revision DESC
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'trade_id',r.trade_id,'binding_id',r.binding_id,'instrument_id',r.instrument_id,
   'definition_revision_id',h.definition_revision_id,'book_id',r.book_id,'revision',r.revision,
   'trade_reference',tr.reference_number) ORDER BY tr.reference_number),'[]'),
  coalesce(bool_and(h.instrument_id IS NOT NULL AND tr.reference_number IS NOT NULL
   AND security.market_fact_visible(h.catalog_id,h.definition_revision_id,NULL)
   AND security.reference_access(h.iso_reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(h.iso_reference_catalog_id,h.iso_reference_revision_id)),true)
 INTO result,complete
 FROM held r
 LEFT JOIN trading.iso_virtual_instruments h USING(catalog_id,instrument_id)
 LEFT JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(r.catalog_id,r.trade_id);

 IF complete IS NOT TRUE THEN RAISE EXCEPTION 'iso_virtual_unavailable' USING ERRCODE='42501';END IF;
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN result;
END$$;

-- Full ISO virtual position read (runtime + durable risk worker)
CREATE FUNCTION security.read_iso_virtual_positions(catalog uuid,books uuid[],portfolios uuid[],trades uuid[]) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE inventory jsonb;result jsonb;
BEGIN
 inventory:=security.iso_virtual_position_scope(catalog,books,portfolios,trades);
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'head',jsonb_build_object(
   'trade_id',r.trade_id,'revision',r.revision,'binding_id',r.binding_id,'instrument_id',r.instrument_id,
   'book_id',r.book_id,'definition_revision_id',r.definition_revision_id,'iso_account_id',r.iso_account_id,
   'quantity_scale',trim_scale(r.quantity_scale)::text,'external_strip_id',r.external_strip_id,
   'trade_date',to_char(r.trade_date,'YYYY-MM-DD'),
   'legal_entity_id',r.legal_entity_id,'legal_entity_revision',r.legal_entity_revision,'legal_entity',le.name,
   'counterparty_id',r.counterparty_id,'counterparty_revision',r.counterparty_revision,'counterparty',cp.name,
   'trade_reference',tr.reference_number,'instrument_reference',ir.reference_number,
   'booker_id',bf.booker_id,'booker_name',bf.booker_name,'booker_login',bf.booker_login,
   'executed_at',bf.executed_at,'booking_implementation',bf.implementation,'label_captured_at',bf.label_captured_at,
   'memo',r.memo,'publication_order',r.publication_order,'effective_at',r.effective_at),
  'book',jsonb_build_object('id',bk.id,'name',bk.name,'portfolio_id',bk.portfolio_id,'portfolio',pf.name),
  'instrument',jsonb_build_object(
   'instrument_id',h.instrument_id,'iso_reference_catalog_id',h.iso_reference_catalog_id,
   'iso_reference_revision_id',h.iso_reference_revision_id,'iso_market_code',h.iso_market_code,
   'iso_market_name',m.name,'clock_code',m.clock_code,'currency_code',h.currency_code,'currency',ccy.display_code,
   'energy_quantity_code',m.energy_quantity_code,'power_quantity_code',m.power_quantity_code,
   'energy_unit',eu.symbol,'power_unit',pu.symbol,'commodity_code',eq.commodity_code,'commodity_name',comm.name,
   'holiday_calendar_code',m.holiday_calendar_code,'da_settlement_minutes',m.da_settlement_minutes,
   'rt_physical_settlement_minutes',m.rt_physical_settlement_minutes,'rt_fmm_minutes',m.rt_fmm_minutes,
   'rt_virtual_settlement_basis',m.rt_virtual_settlement_basis,'lmp_structure',m.lmp_structure,
   'congestion_payoff_sign',m.congestion_payoff_sign,'ftr_settlement_measure',m.ftr_settlement_measure,
   'ftr_supports_options',m.ftr_supports_options,'ftr_billing_style',m.ftr_billing_style,
   'capacity_market_kind',m.capacity_market_kind,'lmp_sum_tolerance',m.lmp_sum_tolerance::text,
   'operating_date',to_char(h.operating_date,'YYYY-MM-DD'),'virtual_kind',h.virtual_kind,
   'source_node_id',h.source_node_id,'source_node_code',sn.node_code,'source_node_name',sn.display_name,
   'sink_node_id',h.sink_node_id,'sink_node_code',kn.node_code,'sink_node_name',kn.display_name,
   'settlement_policy',h.settlement_policy,'rt_source_policy',h.rt_source_policy,'valuation_policy',h.valuation_policy,
   'payment_at',to_char(h.payment_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
   'total_cleared_mwh',trim_scale(h.total_cleared_mwh)::text,'slot_count',h.slot_count,
   'economic_version',h.economic_version,'terms',h.terms),
  'members',(SELECT jsonb_agg(jsonb_build_object(
    'slot',mb.slot,'side_id',mb.side_id,'side_kind',mb.side_kind,'coefficient',trim_scale(mb.coefficient)::text,
    'role',mb.role,'economic_version',sd.economic_version,'terms',sd.terms) ORDER BY mb.slot)
    FROM trading.iso_virtual_memberships mb JOIN trading.iso_virtual_sides sd ON(sd.catalog_id,sd.id)=(mb.catalog_id,mb.side_id)
    WHERE(mb.catalog_id,mb.instrument_id)=(h.catalog_id,h.instrument_id)),
  'slots',(SELECT jsonb_agg(jsonb_build_object(
    'slot_ordinal',sl.slot_ordinal,
    'hour_start_utc',to_char(sl.hour_start_utc,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
    'hour_end_utc',to_char(sl.hour_end_utc,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
    'operating_date',to_char(sl.operating_date,'YYYY-MM-DD'),
    'hour_beginning',sl.hour_beginning,'dst_occurrence',sl.dst_occurrence,
    'cleared_mw',trim_scale(sl.cleared_mw)::text,
    'cleared_da_price',trim_scale(sl.cleared_da_price)::text,
    'cleared_da_source_price',CASE WHEN sl.cleared_da_source_price IS NULL THEN NULL ELSE trim_scale(sl.cleared_da_source_price)::text END,
    'cleared_da_sink_price',CASE WHEN sl.cleared_da_sink_price IS NULL THEN NULL ELSE trim_scale(sl.cleared_da_sink_price)::text END) ORDER BY sl.slot_ordinal)
    FROM trading.iso_virtual_hourly_slots sl
    WHERE(sl.catalog_id,sl.instrument_id)=(h.catalog_id,h.instrument_id)),
  'account',jsonb_build_object('id',ac.id,'external_account_id',ac.external_account_id,'display_name',ac.display_name,'account_role',ac.account_role),
  'determinations',coalesce((SELECT jsonb_agg(jsonb_build_object(
    'id',d.id,'da_cleared_num',d.da_cleared_num::text,'da_cleared_den',d.da_cleared_den::text,
    'rt_settled_num',d.rt_settled_num::text,'rt_settled_den',d.rt_settled_den::text,
    'realized_dart_num',d.realized_dart_num::text,'realized_dart_den',d.realized_dart_den::text,
    'unrealized_dart_num',d.unrealized_dart_num::text,'unrealized_dart_den',d.unrealized_dart_den::text,
    'net_dart_num',d.net_dart_num::text,'net_dart_den',d.net_dart_den::text,
    'settled_hours',d.settled_hours,'unsettled_hours',d.unsettled_hours,'total_hours',d.total_hours,
    'determined_at',to_char(d.determined_at,'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),'input_sha256',d.input_sha256) ORDER BY d.publication_order DESC)
    FROM settlement_data.iso_virtual_determinations d
    WHERE(d.catalog_id,d.trade_id,d.binding_id)=(r.catalog_id,r.trade_id,r.binding_id)
     AND security.iso_ftr_visible(d.catalog_id,d.publication_order)),'[]'::jsonb)
 ) ORDER BY tr.reference_number),'[]'::jsonb)
 INTO result
 FROM jsonb_array_elements(inventory) inv(val)
 JOIN trading.iso_virtual_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(catalog,(inv.val->>'trade_id')::uuid,(inv.val->>'revision')::integer)
 JOIN trading.books bk ON(bk.catalog_id,bk.id)=(r.catalog_id,r.book_id)
 JOIN trading.portfolios pf ON(pf.catalog_id,pf.id)=(bk.catalog_id,bk.portfolio_id)
 JOIN trading.iso_virtual_instruments h ON(h.catalog_id,h.instrument_id)=(r.catalog_id,r.instrument_id)
 JOIN ref_data.iso_markets m ON(m.catalog_id,m.revision_id,m.code)=(h.iso_reference_catalog_id,h.iso_reference_revision_id,h.iso_market_code)
 JOIN ref_data.currencies ccy ON(ccy.catalog_id,ccy.revision_id,ccy.code)=(m.catalog_id,m.revision_id,h.currency_code)
 JOIN ref_data.quantity_specifications eq ON(eq.catalog_id,eq.revision_id,eq.code)=(m.catalog_id,m.revision_id,m.energy_quantity_code)
 JOIN ref_data.units eu ON(eu.catalog_id,eu.revision_id,eu.code)=(eq.catalog_id,eq.revision_id,eq.unit_code)
 JOIN ref_data.quantity_specifications pq ON(pq.catalog_id,pq.revision_id,pq.code)=(m.catalog_id,m.revision_id,m.power_quantity_code)
 JOIN ref_data.units pu ON(pu.catalog_id,pu.revision_id,pu.code)=(pq.catalog_id,pq.revision_id,pq.unit_code)
 JOIN ref_data.commodities comm ON(comm.catalog_id,comm.revision_id,comm.code)=(eq.catalog_id,eq.revision_id,eq.commodity_code)
 JOIN market_data.iso_pricing_nodes sn ON(sn.catalog_id,sn.id)=(h.catalog_id,h.source_node_id)
 LEFT JOIN market_data.iso_pricing_nodes kn ON(kn.catalog_id,kn.id)=(h.catalog_id,h.sink_node_id)
 JOIN settlement_data.iso_accounts ac ON(ac.catalog_id,ac.id)=(r.catalog_id,r.iso_account_id)
 JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(r.catalog_id,r.trade_id)
 JOIN trading.instrument_references ir ON(ir.catalog_id,ir.instrument_id)=(r.catalog_id,r.instrument_id)
 JOIN trading.booking_facts bf ON(bf.catalog_id,bf.trade_id)=(r.catalog_id,r.trade_id)
 JOIN trading.legal_entities le ON(le.catalog_id,le.id,le.revision)=(r.catalog_id,r.legal_entity_id,r.legal_entity_revision)
 JOIN trading.counterparties cp ON(cp.catalog_id,cp.id,cp.revision)=(r.catalog_id,r.counterparty_id,r.counterparty_revision);

 IF jsonb_array_length(result)<>jsonb_array_length(inventory) THEN RAISE EXCEPTION 'iso_virtual_metadata';END IF;
 PERFORM security.iso_virtual_position_scope(catalog,books,portfolios,trades);
 RETURN result;
END$$;

-- Worker-safe D375-filtered RT LMP/SPP/FMM component observations for virtual settlement & valuation
CREATE FUNCTION security.read_iso_virtual_evidence(
 catalog uuid,
 ref_catalog uuid,
 ref_revision uuid,
 p_iso_code text,
 p_node_ids uuid[],
 p_from_utc timestamptz,
 p_to_utc timestamptz
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE obs_json jsonb;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_access(ref_catalog,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(ref_catalog,ref_revision) IS NOT TRUE
 THEN RAISE EXCEPTION 'iso_virtual_denied' USING ERRCODE='42501';END IF;
 IF p_node_ids IS NULL OR cardinality(p_node_ids) NOT BETWEEN 1 AND 64 OR array_position(p_node_ids,NULL) IS NOT NULL
  OR p_from_utc IS NULL OR p_to_utc IS NULL OR NOT isfinite(p_from_utc) OR NOT isfinite(p_to_utc)
  OR p_to_utc<=p_from_utc OR p_to_utc-p_from_utc>interval '3 days'
 THEN RAISE EXCEPTION 'iso_virtual_input';END IF;

 -- Reject ambiguous visible RT sources for the same (node, series_role, interval_minutes) (P1-3)
 IF EXISTS(
  SELECT 1 FROM power_data.component_sources cs
  WHERE cs.catalog_id=catalog
   AND cs.iso_reference_catalog_id=ref_catalog
   AND cs.iso_reference_revision_id=ref_revision
   AND cs.iso_market_code=p_iso_code
   AND cs.node_id=ANY(p_node_ids)
   AND ((cs.series_role IN('rt_virtual_hourly_lmp','rt_physical_interval_lmp') AND cs.market='RT')
     OR (cs.series_role='rt_fmm_lmp' AND cs.market='FMM'))
   AND security.iso_ftr_visible(cs.catalog_id,cs.publication_order)
  GROUP BY cs.node_id,cs.series_role,cs.interval_minutes
  HAVING count(*)>1
 ) THEN RAISE EXCEPTION 'iso_virtual_rt_source_ambiguous' USING ERRCODE='22023';END IF;

 WITH latest_obs AS (
  SELECT DISTINCT ON(cs.node_id,cs.series_role,cs.interval_minutes,cp.starts_at,cp.ends_at,cp.price_measure)
   cs.node_id,cs.series_role,cs.interval_minutes,cp.starts_at,cp.ends_at,cp.price_measure,
   cp.price,cp.provider_revision,cp.publication_order
  FROM power_data.component_sources cs
  JOIN power_data.component_prices cp ON(cp.catalog_id,cp.source_id)=(cs.catalog_id,cs.id)
  WHERE cs.catalog_id=catalog
   AND cs.iso_reference_catalog_id=ref_catalog
   AND cs.iso_reference_revision_id=ref_revision
   AND cs.iso_market_code=p_iso_code
   AND cs.node_id=ANY(p_node_ids)
   AND ((cs.series_role IN('rt_virtual_hourly_lmp','rt_physical_interval_lmp') AND cs.market='RT')
     OR (cs.series_role='rt_fmm_lmp' AND cs.market='FMM'))
   AND cp.starts_at>=p_from_utc AND cp.starts_at<p_to_utc
   AND security.iso_ftr_visible(cs.catalog_id,cs.publication_order)
   AND security.iso_ftr_visible(cp.catalog_id,cp.publication_order)
  ORDER BY cs.node_id,cs.series_role,cs.interval_minutes,cp.starts_at,cp.ends_at,cp.price_measure,
   cp.provider_revision DESC,cp.publication_order DESC
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'nodeId',o.node_id,'seriesRole',o.series_role,'intervalMinutes',o.interval_minutes,
  'startsAtUtc',to_char(o.starts_at,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
  'endsAtUtc',to_char(o.ends_at,'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
  'priceMeasure',o.price_measure,'price',trim_scale(o.price)::text,
  'providerRevision',o.provider_revision)
  ORDER BY o.node_id,o.series_role,o.starts_at,o.price_measure),'[]'::jsonb)
 INTO obs_json
 FROM latest_obs o;

 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN jsonb_build_object('observations',obs_json);
END$$;

-- Owner & deterministic privilege grants across all Slice 4 functions
DO $funcs$
DECLARE f regprocedure;
BEGIN
 FOR f IN SELECT p.oid::regprocedure FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname='security' AND p.proname IN(
   'iso_virtual_check_request','iso_virtual_record_batch_receipt','iso_virtual_book',
   'iso_virtual_stage_awards','iso_virtual_book_staged_strip','iso_virtual_read_award_batches',
   'iso_virtual_record_determination','iso_virtual_read_determinations',
   'iso_virtual_position_scope','read_iso_virtual_positions','read_iso_virtual_evidence')
  ORDER BY p.oid::regprocedure::text LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$funcs$;

-- Runtime-only writers & interactive operational readers (revoked from PUBLIC and openetrm_risk_worker)
GRANT EXECUTE ON FUNCTION
 security.iso_virtual_check_request(uuid,text,uuid,text,jsonb),
 security.iso_virtual_record_batch_receipt(uuid,uuid,jsonb,jsonb),
 security.iso_virtual_book(uuid,uuid,jsonb,timestamptz),
 security.iso_virtual_stage_awards(uuid,uuid,jsonb),
 security.iso_virtual_book_staged_strip(uuid,uuid,uuid,text,uuid,uuid),
 security.iso_virtual_read_award_batches(uuid,text,date,uuid[]),
 security.iso_virtual_record_determination(uuid,uuid,jsonb),
 security.iso_virtual_read_determinations(uuid,text,uuid)
TO openetrm_runtime;

-- Virtual position & RT evidence readers also admit openetrm_risk_worker for durable risk jobs
GRANT EXECUTE ON FUNCTION
 security.iso_virtual_position_scope(uuid,uuid[],uuid[],uuid[]),
 security.read_iso_virtual_positions(uuid,uuid[],uuid[],uuid[]),
 security.read_iso_virtual_evidence(uuid,uuid,uuid,text,uuid[],timestamptz,timestamptz)
TO openetrm_risk_worker,openetrm_runtime;

COMMIT;
