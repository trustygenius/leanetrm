-- Proposal P48B: packed FTR curve-grid slabs (LZ4, RANGE-partitioned, BRIN, D282 RLS,
-- D238 idempotency, D375 commit-certified cutoffs, catalog-global publication journal),
-- monthly RANGE partitioning + BRIN D541 populated upgrades for power_data.prices and
-- market_data.interval_series_values, and statement-level transition-table triggers for
-- market_data.guard_definition, market_data.guard_observation, and market observation
-- knowledge event recording.
BEGIN;
SET LOCAL search_path = pg_catalog;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = 0;

-- Canonical fence order (matches 0063): collector fence -> security epoch -> knowledge gate.
SELECT pg_advisory_xact_lock(730849110);
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- ============================================================================
-- 0. D541 Predecessor Upgrade Guards
-- ============================================================================
DO $guard$
DECLARE
  p pg_proc;
  expected_def_tables text[] := ARRAY[
    'market_data.constituent_mappings',
    'market_data.contract_intervals',
    'market_data.contracts',
    'market_data.curve_actual_rules',
    'market_data.curve_blocks',
    'market_data.curve_expiry_rules',
    'market_data.curve_inputs',
    'market_data.curve_members',
    'market_data.curve_physical_price_sources',
    'market_data.curves',
    'market_data.fx_curves',
    'market_data.generation_asset_versions',
    'market_data.generation_assets',
    'market_data.index_fixing_observations',
    'market_data.lng_valuation_assignments',
    'market_data.location_valuation_assignments',
    'market_data.rate_curve_tenors',
    'market_data.rate_curves',
    'market_data.rec_valuation_assignments',
    'market_data.revision_periods',
    'market_data.series',
    'market_data.shaped_curve_actual_rules',
    'market_data.shaped_curve_blocks',
    'market_data.shaped_curves',
    'market_data.volume_sources'
  ];
  actual_def_tables text[];
  actual_acl text[];
  expected_acl text[];
  spec record;
BEGIN
  FOR spec IN SELECT * FROM (VALUES
    ('market_data.guard_definition()',
     '04a0eedbef9dc82b2cc494c23ff70d0de2cfa0434080767dc611520ddd17e171',
     false, false, 'market_data.contracts'::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('market_data.guard_observation()',
     '00a8f7ea2be2053a79f8f33663ddb257d22a14170f962b3193f30901a6557b68',
     false, false, 'market_data.observations'::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('security.record_market_event()',
     'e94b37117cfa68e05e0f708e1bc992b886adb8bb677711e6df2af55c9fb4ab9b',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('security.certify_knowledge(uuid)',
     '9583e2a43bfad1b4f96af3191a8477af8b239daa704381fc55f0a98505570676',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('security.postgresql_upgrade_data_digest()',
     '68e9475bb014fe6e2b3625aee480ae72ad89c7cdaf565fa1759c7ce5e82cb2f8',
     false, false, 'security.postgresql_upgrade_source'::regclass,
     ARRAY['search_path=pg_catalog','TimeZone=UTC','DateStyle=ISO, YMD','extra_float_digits=3']::text[], false),
    ('security.prepare_postgresql_upgrade(uuid,text,text)',
     '29eec430af14bf346c9cbeb3657e7dca1f399fc1111992e97e272831c59973f3',
     false, false, 'security.postgresql_upgrade_source'::regclass,
     ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[], false),
    ('risk.worker_read()',
     '28379c6e83be163f3d7c2a97056971dafe6f8c1ebe77e5a8801c1d29d8f08877',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], true),
    ('risk.require_worker_attempt()',
     'afa96ea2416416c3126a0069ebaf91b963e30d10e32b878e3f4774500ac8497f',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('automation.operator(text)',
     '2be4534a499c3d762c70f74b321e5bb800a8906348c26cf7b433cc00cc3c4002',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], false),
    ('automation.guard_vol_surface_sweep_non_fit()',
     '754a24fdd8dd37fa278daafd5bb02152cee95bdc29beaae20109dd77a223879d',
     true, true, NULL::regclass,
     ARRAY['search_path=pg_catalog']::text[], false)
  ) v(signature, expected_sha, expected_secdef, owner_is_sec, owner_rel, expected_config, allows_worker_exec) LOOP
    SELECT * INTO STRICT p FROM pg_proc WHERE oid = to_regprocedure(spec.signature);
    SELECT array_agg(x::text ORDER BY x::text) INTO actual_acl
    FROM unnest(coalesce(p.proacl, acldefault('f', p.proowner))) x;
    IF spec.allows_worker_exec THEN
      expected_acl := ARRAY[
        'openetrm_risk_worker=X/openetrm_security_owner',
        'openetrm_security_owner=X/openetrm_security_owner'
      ];
    ELSE
      expected_acl := ARRAY[pg_get_userbyid(p.proowner) || '=X/' || pg_get_userbyid(p.proowner)];
    END IF;
    IF encode(sha256(convert_to(pg_get_functiondef(p.oid), 'UTF8')), 'hex') <> spec.expected_sha
       OR p.prosecdef IS DISTINCT FROM spec.expected_secdef
       OR p.provolatile <> 'v' OR p.proisstrict OR p.proleakproof OR p.proparallel <> 'u'
       OR p.proconfig IS DISTINCT FROM spec.expected_config
       OR (spec.owner_is_sec AND p.proowner <> 'openetrm_security_owner'::regrole)
       OR (NOT spec.owner_is_sec AND p.proowner <> (SELECT relowner FROM pg_class WHERE oid = spec.owner_rel))
       OR actual_acl IS DISTINCT FROM expected_acl
    THEN
      RAISE EXCEPTION 'p48b_upgrade: unexpected helper %', spec.signature;
    END IF;
  END LOOP;

  -- Verify exact 25 tables currently wired to market_data.guard_definition().
  SELECT array_agg(t.tgrelid::regclass::text ORDER BY t.tgrelid::regclass::text)
  INTO actual_def_tables
  FROM pg_trigger t
  WHERE t.tgfoid = 'market_data.guard_definition()'::regprocedure
    AND NOT t.tgisinternal
    AND t.tgname = 'guard_definition'
    AND t.tgenabled = 'O';
  IF actual_def_tables IS DISTINCT FROM expected_def_tables
     OR EXISTS (
       SELECT 1 FROM pg_trigger t
       WHERE t.tgfoid = 'market_data.guard_definition()'::regprocedure
         AND NOT t.tgisinternal
         AND (t.tgname <> 'guard_definition' OR t.tgenabled <> 'O')
     )
  THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected guard_definition trigger bindings';
  END IF;

  -- Verify exact observation trigger bindings before statement-level upgrade.
  IF NOT EXISTS (
    SELECT 1 FROM pg_trigger t
    WHERE t.tgrelid = 'market_data.observations'::regclass
      AND t.tgname = 'record_market_observation'
      AND t.tgfoid = 'security.record_market_event()'::regprocedure
      AND t.tgenabled = 'O' AND NOT t.tgisinternal
  ) OR NOT EXISTS (
    SELECT 1 FROM pg_trigger t
    WHERE t.tgrelid = 'market_data.observations'::regclass
      AND t.tgname = 'guard_observation'
      AND t.tgfoid = 'market_data.guard_observation()'::regprocedure
      AND t.tgenabled = 'O' AND NOT t.tgisinternal
  ) THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected observation trigger bindings';
  END IF;

  -- Verify exact target heap tables & incoming FKs before D541 partitioning swap.
  IF NOT EXISTS (
    SELECT 1 FROM pg_class c WHERE c.oid = 'power_data.prices'::regclass
      AND c.relkind = 'r' AND c.relrowsecurity AND c.relforcerowsecurity
  ) OR EXISTS (
    SELECT 1 FROM pg_constraint WHERE confrelid = 'power_data.prices'::regclass
  ) OR NOT EXISTS (
    SELECT 1 FROM pg_trigger WHERE tgrelid = 'power_data.prices'::regclass
      AND tgname = 'immutable_fact' AND tgfoid = 'market_data.guard_knowledge_receipt()'::regprocedure
      AND tgenabled = 'O' AND NOT tgisinternal
  ) THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected power_data.prices structure';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM pg_class c WHERE c.oid = 'market_data.interval_series_values'::regclass
      AND c.relkind = 'r' AND c.relrowsecurity AND c.relforcerowsecurity
  ) OR (
    SELECT array_agg(conrelid::regclass::text || ':' || conname ORDER BY conrelid::regclass::text, conname)
    FROM pg_constraint WHERE confrelid = 'market_data.interval_series_values'::regclass
  ) IS DISTINCT FROM ARRAY['settlement_data.meter_finality_heads:meter_finality_heads_catalog_id_series_id_reading_revision_fkey']
    OR NOT EXISTS (
    SELECT 1 FROM pg_trigger WHERE tgrelid = 'market_data.interval_series_values'::regclass
      AND tgname = 'immutable_record' AND tgfoid = 'market_data.guard_knowledge_receipt()'::regprocedure
      AND tgenabled = 'O' AND NOT tgisinternal
  ) THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected market_data.interval_series_values structure';
  END IF;
EXCEPTION
  WHEN no_data_found THEN
    RAISE EXCEPTION 'p48b_upgrade: missing predecessor object';
END$guard$;

-- ============================================================================
-- 1. Packed FTR Curve-Grid Slabs (market_data.curve_grids, curve_grid_slabs,
--    curve_grid_slab_publications, curve_grid_slab_knowledge_receipts)
--    + D282 RLS + Risk Worker Fence + Vol-Sweep Fence + D238 Publish + D375 Read
-- ============================================================================

CREATE TABLE market_data.curve_grids (
  catalog_id uuid NOT NULL,
  definition_revision_id uuid NOT NULL,
  grid_id uuid NOT NULL,
  code ref_data.code NOT NULL,
  reference_catalog_id uuid NOT NULL,
  reference_revision_id uuid NOT NULL,
  quote_code ref_data.code NOT NULL,
  node_count integer NOT NULL CHECK (node_count BETWEEN 1 AND 200000),
  tenor_count integer NOT NULL CHECK (tenor_count BETWEEN 1 AND 240),
  topology_format text NOT NULL CHECK (topology_format = 'ftr_topology_v1'),
  layout_sha256 bytea NOT NULL,
  topology_payload bytea COMPRESSION lz4 NOT NULL,
  actor_id uuid NOT NULL REFERENCES security.principals(id),
  tenant_id uuid NOT NULL,
  workspace_id uuid NOT NULL,
  recorded_at ref_data.instant NOT NULL,
  PRIMARY KEY (catalog_id, definition_revision_id, grid_id),
  UNIQUE (catalog_id, grid_id),
  UNIQUE (catalog_id, definition_revision_id, code),
  FOREIGN KEY (catalog_id, definition_revision_id, reference_catalog_id, reference_revision_id)
    REFERENCES market_data.revisions(catalog_id, id, reference_catalog_id, reference_revision_id),
  FOREIGN KEY (reference_catalog_id, reference_revision_id, quote_code)
    REFERENCES ref_data.quote_specifications(catalog_id, revision_id, code),
  FOREIGN KEY (tenant_id, workspace_id, actor_id)
    REFERENCES security.workspace_memberships(tenant_id, workspace_id, principal_id),
  CHECK (node_count::bigint * tenor_count::bigint <= 10000000),
  CHECK (octet_length(topology_payload) > 0),
  CHECK (octet_length(layout_sha256) = 32 AND layout_sha256 = sha256(topology_payload))
);
COMMENT ON TABLE market_data.curve_grids IS
  'Immutable nodal curve-grid topology pinned to a sealed definition revision (P48B ftr_topology_v1).';

CREATE FUNCTION market_data.guard_curve_grid_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM market_data.revisions r
    WHERE (r.catalog_id, r.id) = (NEW.catalog_id, NEW.definition_revision_id)
      AND r.state = 'sealed'
  ) THEN
    RAISE EXCEPTION 'Curve grids require sealed definitions' USING ERRCODE = '55000';
  END IF;
  RETURN NEW;
END;
$$;
ALTER FUNCTION market_data.guard_curve_grid_insert() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.guard_curve_grid_insert() FROM PUBLIC;

CREATE FUNCTION market_data.guard_curve_grid_immutable() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  RAISE EXCEPTION 'Curve grid definitions, slabs, publications, and knowledge receipts are immutable' USING ERRCODE = '55000';
END;
$$;
ALTER FUNCTION market_data.guard_curve_grid_immutable() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.guard_curve_grid_immutable() FROM PUBLIC;

CREATE TRIGGER require_sealed_definition BEFORE INSERT ON market_data.curve_grids
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_grid_insert();
CREATE TRIGGER vol_surface_sweep_forbid_curve_grid_writes BEFORE INSERT ON market_data.curve_grids
  FOR EACH STATEMENT EXECUTE FUNCTION automation.guard_vol_surface_sweep_non_fit();
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.curve_grids
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_grid_immutable();

CREATE TABLE market_data.curve_grid_slabs (
  catalog_id uuid NOT NULL,
  business_date date NOT NULL CHECK (
    isfinite(business_date) AND business_date >= DATE '0001-01-01' AND business_date < DATE '9999-12-31'
  ),
  slab_id uuid NOT NULL,
  definition_revision_id uuid NOT NULL,
  grid_id uuid NOT NULL,
  reference_catalog_id uuid NOT NULL,
  reference_revision_id uuid NOT NULL,
  source_code ref_data.code NOT NULL,
  source_event_id text NOT NULL CHECK (btrim(source_event_id) <> '' AND length(source_event_id) <= 200),
  source_revision_id text NOT NULL CHECK (btrim(source_revision_id) <> '' AND length(source_revision_id) <= 200),
  role text NOT NULL CHECK (role IN ('trader_mark', 'daily_settlement', 'final_contract_settlement')),
  publication_state text NOT NULL CHECK (publication_state IN ('preliminary', 'final')),
  observed_at ref_data.instant NOT NULL,
  received_at ref_data.instant NOT NULL,
  corrects_slab_id uuid,
  publication_order bigint NOT NULL CHECK (publication_order > 0),
  publication_xid xid8 NOT NULL,
  payload_format text NOT NULL CHECK (payload_format = 'ftr_slab_i64e6_v1'),
  payload_sha256 bytea NOT NULL,
  payload bytea COMPRESSION lz4 NOT NULL,
  actor_id uuid NOT NULL REFERENCES security.principals(id),
  tenant_id uuid NOT NULL,
  workspace_id uuid NOT NULL,
  PRIMARY KEY (catalog_id, business_date, slab_id),
  UNIQUE (catalog_id, business_date, grid_id, source_code, source_event_id, source_revision_id),
  UNIQUE (catalog_id, business_date, publication_order),
  UNIQUE (catalog_id, business_date, publication_order, publication_xid),
  UNIQUE (catalog_id, business_date, corrects_slab_id),
  FOREIGN KEY (catalog_id, definition_revision_id, grid_id)
    REFERENCES market_data.curve_grids(catalog_id, definition_revision_id, grid_id),
  FOREIGN KEY (catalog_id, definition_revision_id, reference_catalog_id, reference_revision_id)
    REFERENCES market_data.revisions(catalog_id, id, reference_catalog_id, reference_revision_id),
  FOREIGN KEY (reference_catalog_id, reference_revision_id, source_code)
    REFERENCES ref_data.sources(catalog_id, revision_id, code),
  FOREIGN KEY (catalog_id, business_date, corrects_slab_id)
    REFERENCES market_data.curve_grid_slabs(catalog_id, business_date, slab_id),
  FOREIGN KEY (tenant_id, workspace_id, actor_id)
    REFERENCES security.workspace_memberships(tenant_id, workspace_id, principal_id),
  CHECK (corrects_slab_id IS NULL OR corrects_slab_id <> slab_id),
  CHECK (observed_at <= received_at),
  CHECK (octet_length(payload) >= 64
         AND substring(payload FROM 1 FOR 8) = '\x4f4554524d473031'::bytea
         AND substring(payload FROM 9 FOR 4) = '\x00000000'::bytea
         AND substring(payload FROM 21 FOR 4) = '\xfaffffff'::bytea
         AND substring(payload FROM 57 FOR 8) = '\x0000000000000000'::bytea),
  CHECK (octet_length(payload_sha256) = 32 AND payload_sha256 = sha256(payload))
) PARTITION BY RANGE (business_date);
COMMENT ON TABLE market_data.curve_grid_slabs IS
  'Monthly RANGE-partitioned LZ4-compressed packed FTR curve-grid slabs (P48B ftr_slab_i64e6_v1).';

CREATE INDEX curve_grid_slabs_history_brin
  ON market_data.curve_grid_slabs USING brin (business_date, publication_order) WITH (pages_per_range = 16);
CREATE INDEX curve_grid_slabs_close_lookup
  ON market_data.curve_grid_slabs (catalog_id, grid_id, business_date, role, publication_order DESC);
CREATE INDEX curve_grid_slabs_pub_order
  ON market_data.curve_grid_slabs (catalog_id, publication_order DESC);

CREATE TRIGGER vol_surface_sweep_forbid_curve_grid_slab_writes BEFORE INSERT ON market_data.curve_grid_slabs
  FOR EACH STATEMENT EXECUTE FUNCTION automation.guard_vol_surface_sweep_non_fit();
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.curve_grid_slabs
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_grid_immutable();

-- Unpartitioned publication journal enforcing structural catalog-global uniqueness
-- of (catalog_id, publication_order) across all business_date partitions.
CREATE TABLE market_data.curve_grid_slab_publications (
  catalog_id uuid NOT NULL,
  publication_order bigint NOT NULL CHECK (publication_order > 0),
  business_date date NOT NULL,
  slab_id uuid NOT NULL,
  publication_xid xid8 NOT NULL,
  PRIMARY KEY (catalog_id, publication_order),
  UNIQUE (catalog_id, business_date, slab_id),
  UNIQUE (catalog_id, business_date, publication_order, publication_xid),
  FOREIGN KEY (catalog_id, business_date, slab_id)
    REFERENCES market_data.curve_grid_slabs(catalog_id, business_date, slab_id),
  FOREIGN KEY (catalog_id, business_date, publication_order, publication_xid)
    REFERENCES market_data.curve_grid_slabs(catalog_id, business_date, publication_order, publication_xid)
);
COMMENT ON TABLE market_data.curve_grid_slab_publications IS
  'Catalog-global immutable publication order journal for partitioned curve-grid slabs.';

CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.curve_grid_slab_publications
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_grid_immutable();

CREATE TABLE market_data.curve_grid_slab_knowledge_receipts (
  catalog_id uuid NOT NULL,
  business_date date NOT NULL,
  publication_order bigint NOT NULL CHECK (publication_order > 0),
  publication_xid xid8 NOT NULL,
  known_from timestamptz NOT NULL CHECK (
    isfinite(known_from) AND known_from < TIMESTAMPTZ '9999-12-31 00:00:00+00'
  ),
  PRIMARY KEY (catalog_id, publication_order),
  UNIQUE (catalog_id, business_date, publication_order, publication_xid),
  FOREIGN KEY (catalog_id, business_date, publication_order, publication_xid)
    REFERENCES market_data.curve_grid_slab_publications(catalog_id, business_date, publication_order, publication_xid)
);
COMMENT ON TABLE market_data.curve_grid_slab_knowledge_receipts IS
  'Commit-certified knowledge time (D375) of each published curve-grid slab.';

CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.curve_grid_slab_knowledge_receipts
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_curve_grid_immutable();

-- Transfer ownership of all four new slab tables to openetrm_security_owner so
-- SECURITY DEFINER operations (including bounded partition creation) never need superuser.
ALTER TABLE market_data.curve_grids OWNER TO openetrm_security_owner;
ALTER TABLE market_data.curve_grid_slabs OWNER TO openetrm_security_owner;
ALTER TABLE market_data.curve_grid_slab_publications OWNER TO openetrm_security_owner;
ALTER TABLE market_data.curve_grid_slab_knowledge_receipts OWNER TO openetrm_security_owner;

-- D282 set-based visibility helper for curve-grid slabs, publications, and receipts
-- (operates strictly over slab headers, never individual curve points).
CREATE FUNCTION security.visible_curve_grid_slabs()
RETURNS TABLE(catalog uuid, business_day date, slab uuid, pub_order bigint)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE
  cut record;
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM security.request_contexts c
    WHERE c.backend_pid = pg_backend_pid()
      AND c.transaction_id = pg_current_xact_id_if_assigned()
      AND c.runtime_login = session_user
      AND c.market_context_id IS NOT NULL
  ) THEN
    RETURN QUERY
      SELECT s.catalog_id, s.business_date, s.slab_id, s.publication_order
      FROM market_data.curve_grid_slabs s
      WHERE s.catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
        AND s.reference_catalog_id IN (SELECT security.reference_catalogs('ReadMarketData'));
    RETURN;
  END IF;
  SELECT * INTO cut FROM security.request_market_cut();
  IF cut.catalog IS NULL OR cut.catalog NOT IN (SELECT security.market_catalogs('ReadMarketData')) THEN
    RETURN;
  END IF;
  RETURN QUERY
    SELECT s.catalog_id, s.business_date, s.slab_id, s.publication_order
    FROM market_data.curve_grid_slabs s
    JOIN market_data.curve_grid_slab_knowledge_receipts k
      ON (k.catalog_id, k.business_date, k.publication_order, k.publication_xid)
       = (s.catalog_id, s.business_date, s.publication_order, s.publication_xid)
    WHERE s.catalog_id = cut.catalog
      AND s.reference_catalog_id IN (SELECT security.reference_catalogs('ReadMarketData'))
      AND (s.catalog_id, s.definition_revision_id) IN (SELECT v.catalog, v.revision FROM security.visible_market_revisions() v)
      AND k.known_from <= cut.known_at
      AND s.business_date <= cut.effective_on;
END;
$$;
ALTER FUNCTION security.visible_curve_grid_slabs() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.visible_curve_grid_slabs() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.visible_curve_grid_slabs() TO openetrm_runtime, openetrm_risk_worker;

-- Enable & force D282 set-based RLS + risk_worker_service fence on all four slab tables.
DO $rls$
DECLARE
  t text;
BEGIN
  FOREACH t IN ARRAY ARRAY[
    'curve_grids',
    'curve_grid_slabs',
    'curve_grid_slab_publications',
    'curve_grid_slab_knowledge_receipts'
  ] LOOP
    EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY', t);
    EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY', t);
    EXECUTE format('REVOKE ALL ON TABLE market_data.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector', t);
    EXECUTE format('GRANT SELECT, INSERT ON TABLE market_data.%I TO openetrm_security_owner', t);
    EXECUTE format('GRANT SELECT ON TABLE market_data.%I TO openetrm_runtime, openetrm_risk_worker', t);
    EXECUTE format('CREATE POLICY owner_access ON market_data.%I FOR ALL TO openetrm_security_owner USING (true) WITH CHECK (true)', t);
    EXECUTE format(
      'CREATE POLICY risk_worker_service ON market_data.%I AS RESTRICTIVE FOR SELECT TO openetrm_risk_worker USING (risk.worker_read())',
      t
    );
  END LOOP;
END$rls$;

CREATE POLICY scoped_read ON market_data.curve_grids FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
      AND reference_catalog_id IN (SELECT security.reference_catalogs('ReadMarketData'))
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );
CREATE POLICY temporal_read ON market_data.curve_grids AS RESTRICTIVE FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      (catalog_id, definition_revision_id) IN (SELECT v.catalog, v.revision FROM security.visible_market_revisions() v)
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );

CREATE POLICY scoped_read ON market_data.curve_grid_slabs FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
      AND reference_catalog_id IN (SELECT security.reference_catalogs('ReadMarketData'))
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );
CREATE POLICY temporal_read ON market_data.curve_grid_slabs AS RESTRICTIVE FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      (catalog_id, business_date, slab_id) IN (SELECT v.catalog, v.business_day, v.slab FROM security.visible_curve_grid_slabs() v)
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );

CREATE POLICY scoped_read ON market_data.curve_grid_slab_publications FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );
CREATE POLICY temporal_read ON market_data.curve_grid_slab_publications AS RESTRICTIVE FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      (catalog_id, business_date, slab_id) IN (SELECT v.catalog, v.business_day, v.slab FROM security.visible_curve_grid_slabs() v)
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );

CREATE POLICY scoped_read ON market_data.curve_grid_slab_knowledge_receipts FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );
CREATE POLICY temporal_read ON market_data.curve_grid_slab_knowledge_receipts AS RESTRICTIVE FOR SELECT TO openetrm_runtime, openetrm_risk_worker
  USING (
    COALESCE(
      (catalog_id, business_date, publication_order) IN (
        SELECT v.catalog, v.business_day, v.pub_order FROM security.visible_curve_grid_slabs() v
      )
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
  );

-- Bounded monthly partition management helper for market_data.curve_grid_slabs.
-- Restricted strictly to superuser or installation operators holding
-- automation.operator('ManageInfrastructure') (never tenant PublishMarketData or agents).
CREATE FUNCTION market_data.ensure_curve_grid_slab_partitions(from_month date, through_month date)
RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  cur_month date;
  next_month date;
  part_name text;
  created_count integer := 0;
  months_span integer;
  is_super boolean;
BEGIN
  SELECT rolsuper INTO is_super FROM pg_roles WHERE rolname = session_user;
  IF NOT coalesce(is_super, false) THEN
    IF NOT security.current_write_context()
       OR automation.operator('ManageInfrastructure') IS NOT TRUE
    THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
  END IF;

  IF from_month IS NULL OR through_month IS NULL OR NOT isfinite(from_month) OR NOT isfinite(through_month)
     OR from_month < DATE '1970-01-01' OR through_month > DATE '2100-12-01'
     OR date_trunc('month', from_month::timestamp)::date <> from_month
     OR date_trunc('month', through_month::timestamp)::date <> through_month
     OR from_month > through_month
  THEN
    RAISE EXCEPTION 'curve_grid_partition_bounds' USING ERRCODE = '22023';
  END IF;

  months_span := (extract(year FROM through_month)::integer - extract(year FROM from_month)::integer) * 12
               + (extract(month FROM through_month)::integer - extract(month FROM from_month)::integer) + 1;
  IF months_span < 1 OR months_span > 60 THEN
    RAISE EXCEPTION 'curve_grid_partition_bounds' USING ERRCODE = '22023';
  END IF;

  SET LOCAL lock_timeout = '5s';
  PERFORM pg_advisory_xact_lock(730849120);

  cur_month := from_month;
  WHILE cur_month <= through_month LOOP
    next_month := (cur_month + interval '1 month')::date;
    part_name := format('curve_grid_slabs_p_%s', to_char(cur_month, 'YYYY_MM'));
    IF to_regclass(format('market_data.%I', part_name)) IS NULL THEN
      EXECUTE format(
        'CREATE TABLE IF NOT EXISTS market_data.%I PARTITION OF market_data.curve_grid_slabs FOR VALUES FROM (%L) TO (%L)',
        part_name, cur_month, next_month
      );
      EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY', part_name);
      EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY', part_name);
      EXECUTE format('REVOKE ALL ON TABLE market_data.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector', part_name);
      EXECUTE format('GRANT SELECT, INSERT ON TABLE market_data.%I TO openetrm_security_owner', part_name);
      created_count := created_count + 1;
    END IF;
    cur_month := next_month;
  END LOOP;

  IF NOT coalesce(is_super, false) AND automation.operator('ManageInfrastructure') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  RETURN created_count;
END;
$$;
ALTER FUNCTION market_data.ensure_curve_grid_slab_partitions(date, date) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.ensure_curve_grid_slab_partitions(date, date) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.ensure_curve_grid_slab_partitions(date, date) TO openetrm_runtime;
GRANT CREATE ON SCHEMA market_data TO openetrm_security_owner;

-- Provision deterministic initial monthly partitions (2026-01 .. 2027-12).
SELECT market_data.ensure_curve_grid_slab_partitions(DATE '2026-01-01', DATE '2027-12-01');

-- D238 idempotent curve-grid definition operation.
CREATE FUNCTION market_data.define_curve_grid(
  p_catalog uuid,
  p_definition_revision uuid,
  p_grid_id uuid,
  p_code text,
  p_quote_code text,
  p_node_count integer,
  p_tenor_count integer,
  p_topology_format text,
  p_layout_sha256 bytea,
  p_topology_payload bytea
) RETURNS TABLE(
  catalog_id uuid,
  definition_revision_id uuid,
  grid_id uuid,
  code text,
  layout_sha256 bytea,
  created boolean
)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  ctx security.request_contexts;
  rev market_data.revisions;
  existing market_data.curve_grids;
  until_at timestamptz;
BEGIN
  IF current_setting('transaction_isolation') <> 'read committed' THEN
    RAISE EXCEPTION 'curve_grid_isolation' USING ERRCODE = '25000';
  END IF;

  until_at := security.authority_until('PublishMarketData');
  IF NOT security.current_write_context()
     OR security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
     OR until_at IS NULL OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  SELECT * INTO ctx FROM security.request_contexts r
  WHERE r.backend_pid = pg_backend_pid()
    AND r.transaction_id = pg_current_xact_id_if_assigned()
    AND r.runtime_login = session_user;
  IF ctx.id IS NULL THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  IF p_catalog IS NULL OR p_definition_revision IS NULL OR p_grid_id IS NULL
     OR p_grid_id = '00000000-0000-0000-0000-000000000000'::uuid
     OR pg_input_is_valid(p_code, 'ref_data.code') IS NOT TRUE
     OR pg_input_is_valid(p_quote_code, 'ref_data.code') IS NOT TRUE
     OR p_node_count IS NULL OR p_node_count NOT BETWEEN 1 AND 200000
     OR p_tenor_count IS NULL OR p_tenor_count NOT BETWEEN 1 AND 240
     OR p_node_count::bigint * p_tenor_count::bigint > 10000000
     OR p_topology_format IS DISTINCT FROM 'ftr_topology_v1'
     OR p_topology_payload IS NULL OR octet_length(p_topology_payload) = 0
     OR p_layout_sha256 IS NULL OR octet_length(p_layout_sha256) <> 32
     OR p_layout_sha256 IS DISTINCT FROM sha256(p_topology_payload)
  THEN
    RAISE EXCEPTION 'curve_grid_input' USING ERRCODE = '23514';
  END IF;

  SELECT * INTO rev FROM market_data.revisions r
  WHERE (r.catalog_id, r.id) = (p_catalog, p_definition_revision);
  IF rev.id IS NULL OR security.reference_access(rev.reference_catalog_id, 'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  IF rev.state <> 'sealed' THEN
    RAISE EXCEPTION 'Curve grids require sealed definitions' USING ERRCODE = '55000';
  END IF;
  IF NOT EXISTS (
    SELECT 1 FROM ref_data.quote_specifications q
    WHERE (q.catalog_id, q.revision_id, q.code)
        = (rev.reference_catalog_id, rev.reference_revision_id, p_quote_code)
  ) THEN
    RAISE EXCEPTION 'curve_grid_input' USING ERRCODE = '23503';
  END IF;

  PERFORM pg_advisory_xact_lock(730849102);

  -- D238 exact-fact idempotency by grid_id or (definition_revision_id, code).
  SELECT * INTO existing FROM market_data.curve_grids g
  WHERE g.catalog_id = p_catalog
    AND (g.grid_id = p_grid_id
         OR (g.definition_revision_id, g.code) = (p_definition_revision, p_code))
  ORDER BY g.grid_id
  LIMIT 1;
  IF FOUND THEN
    IF existing.definition_revision_id = p_definition_revision
       AND existing.grid_id = p_grid_id
       AND existing.code = p_code
       AND existing.quote_code = p_quote_code
       AND existing.node_count = p_node_count
       AND existing.tenor_count = p_tenor_count
       AND existing.topology_format = p_topology_format
       AND existing.layout_sha256 = p_layout_sha256
       AND existing.topology_payload = p_topology_payload
    THEN
      IF security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
         OR security.reference_access(rev.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
         OR clock_timestamp() >= until_at
      THEN
        RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
      END IF;
      RETURN QUERY SELECT existing.catalog_id, existing.definition_revision_id, existing.grid_id,
                          existing.code::text, existing.layout_sha256, false;
      RETURN;
    END IF;
    RAISE EXCEPTION 'curve_grid_conflict' USING ERRCODE = '23505';
  END IF;

  INSERT INTO market_data.curve_grids(
    catalog_id, definition_revision_id, grid_id, code,
    reference_catalog_id, reference_revision_id, quote_code,
    node_count, tenor_count, topology_format, layout_sha256, topology_payload,
    actor_id, tenant_id, workspace_id, recorded_at
  ) VALUES (
    p_catalog, p_definition_revision, p_grid_id, p_code,
    rev.reference_catalog_id, rev.reference_revision_id, p_quote_code,
    p_node_count, p_tenor_count,
    p_topology_format, p_layout_sha256, p_topology_payload,
    ctx.actor_id, ctx.tenant_id, ctx.workspace_id, clock_timestamp()
  );

  IF security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
     OR security.reference_access(rev.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
     OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  RETURN QUERY SELECT p_catalog, p_definition_revision, p_grid_id,
                      p_code, p_layout_sha256, true;
END;
$$;
ALTER FUNCTION market_data.define_curve_grid(uuid, uuid, uuid, text, text, integer, integer, text, bytea, bytea)
  OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.define_curve_grid(uuid, uuid, uuid, text, text, integer, integer, text, bytea, bytea) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.define_curve_grid(uuid, uuid, uuid, text, text, integer, integer, text, bytea, bytea) TO openetrm_runtime;

-- D238 idempotent curve-grid slab publish operation with full binary header verification,
-- READ COMMITTED isolation guard, preliminary-after-final refusal, and catalog-global journal.
CREATE FUNCTION market_data.publish_curve_grid_slab(
  p_catalog uuid,
  p_business_date date,
  p_slab_id uuid,
  p_grid_id uuid,
  p_source_code text,
  p_source_event_id text,
  p_source_revision_id text,
  p_role text,
  p_publication_state text,
  p_observed_at timestamptz,
  p_received_at timestamptz,
  p_corrects_slab_id uuid,
  p_payload_format text,
  p_payload_sha256 bytea,
  p_payload bytea
) RETURNS TABLE(
  slab_id uuid,
  publication_order bigint,
  payload_sha256 bytea,
  replayed boolean
)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  ctx security.request_contexts;
  grid market_data.curve_grids;
  existing market_data.curve_grid_slabs;
  previous market_data.curve_grid_slabs;
  until_at timestamptz;
  point_count bigint;
  mask_len bigint;
  expected_len bigint;
  expected_nodes_le bytea;
  expected_tenors_le bytea;
  rem_bits integer;
  last_mask_byte integer;
  next_order bigint;
BEGIN
  IF current_setting('transaction_isolation') <> 'read committed' THEN
    RAISE EXCEPTION 'curve_grid_isolation' USING ERRCODE = '25000';
  END IF;

  until_at := security.authority_until('PublishMarketData');
  IF NOT security.current_write_context()
     OR security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
     OR until_at IS NULL OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  SELECT * INTO ctx FROM security.request_contexts r
  WHERE r.backend_pid = pg_backend_pid()
    AND r.transaction_id = pg_current_xact_id_if_assigned()
    AND r.runtime_login = session_user;
  IF ctx.id IS NULL THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  IF current_setting('track_commit_timestamp') <> 'on' THEN
    RAISE EXCEPTION 'knowledge_tracking' USING ERRCODE = 'P0001';
  END IF;

  IF p_catalog IS NULL OR p_business_date IS NULL
     OR NOT isfinite(p_business_date)
     OR p_business_date < DATE '0001-01-01' OR p_business_date >= DATE '9999-12-31'
     OR p_slab_id IS NULL
     OR p_slab_id = '00000000-0000-0000-0000-000000000000'::uuid
     OR p_grid_id IS NULL
     OR pg_input_is_valid(p_source_code, 'ref_data.code') IS NOT TRUE
     OR p_source_event_id IS NULL OR btrim(p_source_event_id) = ''
     OR length(p_source_event_id) > 200
     OR p_source_revision_id IS NULL OR btrim(p_source_revision_id) = ''
     OR length(p_source_revision_id) > 200
     OR p_role NOT IN ('trader_mark', 'daily_settlement', 'final_contract_settlement')
     OR p_publication_state NOT IN ('preliminary', 'final')
     OR p_observed_at IS NULL OR p_received_at IS NULL
     OR NOT isfinite(p_observed_at) OR NOT isfinite(p_received_at)
     OR p_observed_at > p_received_at
     OR p_received_at > clock_timestamp()
     OR p_payload_format IS DISTINCT FROM 'ftr_slab_i64e6_v1'
     OR p_payload IS NULL
     OR p_payload_sha256 IS NULL
     OR octet_length(p_payload_sha256) <> 32
  THEN
    RAISE EXCEPTION 'curve_grid_slab_input' USING ERRCODE = '23514';
  END IF;

  SELECT * INTO grid FROM market_data.curve_grids g
  WHERE (g.catalog_id, g.grid_id) = (p_catalog, p_grid_id);
  IF grid.grid_id IS NULL THEN
    RAISE EXCEPTION 'curve_grid_missing' USING ERRCODE = '23503';
  END IF;
  IF security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  IF NOT EXISTS (
    SELECT 1 FROM ref_data.sources s
    WHERE (s.catalog_id, s.revision_id, s.code)
        = (grid.reference_catalog_id, grid.reference_revision_id, p_source_code)
  ) THEN
    RAISE EXCEPTION 'curve_grid_slab_input' USING ERRCODE = '23503';
  END IF;

  -- Complete binary header, LE dimensions, flags, scale_exp, reserved, trailing mask bits & SHA-256 checks.
  point_count := grid.node_count::bigint * grid.tenor_count::bigint;
  mask_len := (point_count + 7) / 8;
  expected_len := 64 + mask_len + (point_count * 8);
  expected_nodes_le := set_byte(set_byte(set_byte(set_byte('\x00000000'::bytea,
    0, grid.node_count & 255),
    1, (grid.node_count >> 8) & 255),
    2, (grid.node_count >> 16) & 255),
    3, (grid.node_count >> 24) & 255);
  expected_tenors_le := set_byte(set_byte(set_byte(set_byte('\x00000000'::bytea,
    0, grid.tenor_count & 255),
    1, (grid.tenor_count >> 8) & 255),
    2, (grid.tenor_count >> 16) & 255),
    3, (grid.tenor_count >> 24) & 255);

  IF octet_length(p_payload)::bigint <> expected_len
     OR substring(p_payload FROM 1 FOR 8) <> '\x4f4554524d473031'::bytea
     OR substring(p_payload FROM 9 FOR 4) <> '\x00000000'::bytea
     OR substring(p_payload FROM 13 FOR 4) IS DISTINCT FROM expected_nodes_le
     OR substring(p_payload FROM 17 FOR 4) IS DISTINCT FROM expected_tenors_le
     OR substring(p_payload FROM 21 FOR 4) <> '\xfaffffff'::bytea
     OR substring(p_payload FROM 25 FOR 32) IS DISTINCT FROM grid.layout_sha256
     OR substring(p_payload FROM 57 FOR 8) <> '\x0000000000000000'::bytea
     OR p_payload_sha256 IS DISTINCT FROM sha256(p_payload)
  THEN
    RAISE EXCEPTION 'curve_grid_slab_payload' USING ERRCODE = '23514';
  END IF;

  rem_bits := (point_count & 7)::integer;
  IF rem_bits <> 0 THEN
    last_mask_byte := get_byte(p_payload, 64 + mask_len::integer - 1);
    IF (last_mask_byte & (255 - ((1 << rem_bits) - 1))) <> 0 THEN
      RAISE EXCEPTION 'curve_grid_slab_payload' USING ERRCODE = '23514';
    END IF;
  END IF;

  PERFORM pg_advisory_xact_lock(730849102);

  -- D238 exact idempotent replay by business key (catalog, business_date, grid, source, event, revision).
  SELECT * INTO existing FROM market_data.curve_grid_slabs s
  WHERE (s.catalog_id, s.business_date, s.grid_id, s.source_code, s.source_event_id, s.source_revision_id)
      = (p_catalog, p_business_date, p_grid_id, p_source_code, p_source_event_id, p_source_revision_id);
  IF FOUND THEN
    IF existing.definition_revision_id = grid.definition_revision_id
       AND existing.role = p_role
       AND existing.publication_state = p_publication_state
       AND existing.observed_at = p_observed_at
       AND existing.corrects_slab_id IS NOT DISTINCT FROM p_corrects_slab_id
       AND existing.payload_format = p_payload_format
       AND existing.payload_sha256 = p_payload_sha256
       AND existing.payload = p_payload
    THEN
      IF security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
         OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
         OR clock_timestamp() >= until_at
      THEN
        RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
      END IF;
      RETURN QUERY SELECT existing.slab_id, existing.publication_order, existing.payload_sha256, true;
      RETURN;
    END IF;
    RAISE EXCEPTION 'curve_grid_slab_conflict' USING ERRCODE = '23505';
  END IF;

  -- A preliminary slab can never supersede an already-published final slab for the same grid/day/role.
  IF p_publication_state = 'preliminary' AND EXISTS (
    SELECT 1 FROM market_data.curve_grid_slabs s
    WHERE (s.catalog_id, s.grid_id, s.business_date, s.role)
        = (p_catalog, p_grid_id, p_business_date, p_role)
      AND s.publication_state = 'final'
  ) THEN
    RAISE EXCEPTION 'curve_grid_slab_state' USING ERRCODE = '23514';
  END IF;

  IF p_corrects_slab_id IS NOT NULL THEN
    SELECT * INTO previous FROM market_data.curve_grid_slabs s
    WHERE (s.catalog_id, s.business_date, s.slab_id)
        = (p_catalog, p_business_date, p_corrects_slab_id);
    IF previous.slab_id IS NULL THEN
      RAISE EXCEPTION 'curve_grid_slab_correction' USING ERRCODE = '23503';
    END IF;
    IF (previous.definition_revision_id, previous.grid_id, previous.source_code,
        previous.source_event_id, previous.role, previous.observed_at)
       IS DISTINCT FROM
       (grid.definition_revision_id, p_grid_id, p_source_code,
        p_source_event_id, p_role, p_observed_at)
       OR p_received_at < previous.received_at
    THEN
      RAISE EXCEPTION 'curve_grid_slab_correction' USING ERRCODE = '23514';
    END IF;
  END IF;

  SELECT coalesce(max(p.publication_order), 0) + 1
  INTO next_order
  FROM market_data.curve_grid_slab_publications p
  WHERE p.catalog_id = p_catalog;

  BEGIN
    INSERT INTO market_data.curve_grid_slabs(
      catalog_id, business_date, slab_id, definition_revision_id, grid_id,
      reference_catalog_id, reference_revision_id,
      source_code, source_event_id, source_revision_id,
      role, publication_state, observed_at, received_at, corrects_slab_id,
      publication_order, publication_xid,
      payload_format, payload_sha256, payload,
      actor_id, tenant_id, workspace_id
    ) VALUES (
      p_catalog, p_business_date, p_slab_id,
      grid.definition_revision_id, p_grid_id,
      grid.reference_catalog_id, grid.reference_revision_id,
      p_source_code, p_source_event_id, p_source_revision_id,
      p_role, p_publication_state, p_observed_at, p_received_at, p_corrects_slab_id,
      next_order, pg_current_xact_id(),
      p_payload_format, p_payload_sha256, p_payload,
      ctx.actor_id, ctx.tenant_id, ctx.workspace_id
    );
    INSERT INTO market_data.curve_grid_slab_publications(
      catalog_id, publication_order, business_date, slab_id, publication_xid
    ) VALUES (
      p_catalog, next_order, p_business_date, p_slab_id, pg_current_xact_id()
    );
  EXCEPTION
    WHEN check_violation THEN
      IF SQLERRM LIKE 'no partition of relation "curve_grid_slabs"%' THEN
        RAISE EXCEPTION 'curve_grid_partition_missing' USING ERRCODE = '23514';
      END IF;
      RAISE;
    WHEN unique_violation THEN
      RAISE EXCEPTION 'curve_grid_slab_conflict' USING ERRCODE = '23505';
  END;

  IF security.market_access(p_catalog, 'PublishMarketData') IS NOT TRUE
     OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
     OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  RETURN QUERY SELECT p_slab_id, next_order, p_payload_sha256, false;
END;
$$;
ALTER FUNCTION market_data.publish_curve_grid_slab(
  uuid, date, uuid, uuid, text, text, text, text, text, timestamptz, timestamptz, uuid, text, bytea, bytea
) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.publish_curve_grid_slab(
  uuid, date, uuid, uuid, text, text, text, text, text, timestamptz, timestamptz, uuid, text, bytea, bytea
) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.publish_curve_grid_slab(
  uuid, date, uuid, uuid, text, text, text, text, text, timestamptz, timestamptz, uuid, text, bytea, bytea
) TO openetrm_runtime;

-- Commit-time knowledge certification for curve-grid slabs (shared gate 730849102),
-- mirroring power_data.certify's timeline, origin, monotonicity, and current-xact guards.
CREATE FUNCTION market_data.certify_curve_grid_slabs(catalog uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE
  row record;
  clock market_data.knowledge_clocks;
  origin_at timestamptz;
  last_commit timestamptz;
  commit_at timestamptz;
  current_xid xid8;
BEGIN
  IF current_setting('transaction_isolation') <> 'read committed' THEN
    RAISE EXCEPTION 'curve_grid_isolation' USING ERRCODE = '25000';
  END IF;
  IF security.market_access(catalog, 'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  PERFORM pg_advisory_xact_lock(730849102);
  SELECT * INTO clock FROM market_data.knowledge_clocks WHERE catalog_id = catalog FOR SHARE;
  IF clock.catalog_id IS NULL OR current_setting('track_commit_timestamp') <> 'on' THEN
    RAISE EXCEPTION 'knowledge_coverage' USING ERRCODE = 'P0001';
  END IF;
  IF NOT security.knowledge_source_current(clock.system_identifier, clock.timeline_id) THEN
    RAISE EXCEPTION 'knowledge_timeline' USING ERRCODE = 'P0001';
  END IF;
  origin_at := coalesce(clock.coverage_from, security.checked_commit_time(clock.origin_xid));
  SELECT known_from INTO last_commit
  FROM market_data.curve_grid_slab_knowledge_receipts
  WHERE catalog_id = catalog
  ORDER BY publication_order DESC
  LIMIT 1;

  current_xid := pg_current_xact_id_if_assigned();
  FOR row IN
    SELECT p.business_date, p.publication_order, p.publication_xid
    FROM market_data.curve_grid_slab_publications p
    LEFT JOIN market_data.curve_grid_slab_knowledge_receipts k
      ON (k.catalog_id, k.publication_order) = (p.catalog_id, p.publication_order)
    WHERE p.catalog_id = catalog AND k.publication_order IS NULL
    ORDER BY p.publication_order
  LOOP
    -- Stop cleanly at uncommitted rows from the current transaction so same-xact
    -- reads do not fail checked_commit_time before this transaction commits.
    IF current_xid IS NOT NULL AND row.publication_xid = current_xid THEN
      EXIT;
    END IF;
    IF row.publication_xid < clock.origin_xid THEN
      RAISE EXCEPTION 'knowledge_coverage' USING ERRCODE = 'P0001';
    END IF;
    commit_at := security.checked_commit_time(row.publication_xid);
    IF commit_at < origin_at
       OR (last_commit IS NOT NULL AND commit_at < last_commit)
       OR commit_at > clock_timestamp()
       OR (clock.certified_through IS NOT NULL AND commit_at <= clock.certified_through)
    THEN
      RAISE EXCEPTION 'knowledge_clock' USING ERRCODE = 'P0001';
    END IF;
    INSERT INTO market_data.curve_grid_slab_knowledge_receipts(
      catalog_id, business_date, publication_order, publication_xid, known_from
    ) VALUES (
      catalog, row.business_date, row.publication_order, row.publication_xid, commit_at
    );
    last_commit := commit_at;
  END LOOP;
END;
$$;
ALTER FUNCTION market_data.certify_curve_grid_slabs(uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.certify_curve_grid_slabs(uuid) FROM PUBLIC;

-- Wire curve-grid slab certification into security.certify_knowledge(uuid) before
-- market_data.knowledge_clocks.certified_through advances.
DO $certify_wire$
DECLARE
  fn pg_proc;
  body text;
  marker text := 'PERFORM power_data.certify(catalog);';
BEGIN
  SELECT * INTO STRICT fn FROM pg_proc WHERE oid = 'security.certify_knowledge(uuid)'::regprocedure;
  body := pg_get_functiondef(fn.oid);
  IF (length(body) - length(replace(body, marker, ''))) / length(marker) <> 1 THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected security.certify_knowledge(uuid) body';
  END IF;
  EXECUTE replace(body, marker, 'PERFORM market_data.certify_curve_grid_slabs(catalog);' || E'\n ' || marker);
END$certify_wire$;

-- D375 bi-temporal historical cutoff reader (typed binary output; no row_to_json).
CREATE FUNCTION market_data.read_curve_grid_slab(
  p_catalog uuid,
  p_grid_id uuid,
  p_business_date date,
  p_role text,
  p_cutoff timestamptz
) RETURNS TABLE(
  slab_id uuid,
  definition_revision_id uuid,
  grid_id uuid,
  business_date date,
  source_code text,
  source_event_id text,
  source_revision_id text,
  role text,
  publication_state text,
  observed_at timestamptz,
  received_at timestamptz,
  corrects_slab_id uuid,
  publication_order bigint,
  known_from timestamptz,
  payload_format text,
  payload_sha256 bytea,
  payload bytea
)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  until_at timestamptz;
  grid market_data.curve_grids;
  cut record;
BEGIN
  IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM risk.require_worker_attempt();
  END IF;

  until_at := security.authority_until('ReadMarketData');
  IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
     OR until_at IS NULL OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  IF p_catalog IS NULL OR p_grid_id IS NULL
     OR p_business_date IS NULL OR NOT isfinite(p_business_date)
     OR p_role NOT IN ('trader_mark', 'daily_settlement', 'final_contract_settlement')
     OR p_cutoff IS NULL OR NOT isfinite(p_cutoff) OR p_cutoff > clock_timestamp()
  THEN
    RAISE EXCEPTION 'curve_grid_read_input' USING ERRCODE = '22023';
  END IF;

  -- If the request has a bound historical market context, refuse cutoff or effective-date escalation.
  SELECT * INTO cut FROM security.request_market_cut();
  IF cut.catalog IS NOT NULL THEN
    IF cut.catalog IS DISTINCT FROM p_catalog
       OR p_cutoff > cut.known_at
       OR p_business_date > cut.effective_on
    THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
  ELSIF NOT pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM market_data.certify_curve_grid_slabs(p_catalog);
  END IF;

  SELECT * INTO grid FROM market_data.curve_grids g
  WHERE (g.catalog_id, g.grid_id) = (p_catalog, p_grid_id);
  IF grid.grid_id IS NULL THEN
    IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE OR clock_timestamp() >= until_at THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
    IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
      PERFORM risk.require_worker_attempt();
    END IF;
    RETURN;
  END IF;
  IF security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  -- Enforce definition-revision historical visibility when a historical context is bound.
  IF cut.catalog IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM security.visible_market_revisions() v
    WHERE (v.catalog, v.revision) = (grid.catalog_id, grid.definition_revision_id)
  ) THEN
    IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
       OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
       OR clock_timestamp() >= until_at
    THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
    IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
      PERFORM risk.require_worker_attempt();
    END IF;
    RETURN;
  END IF;

  RETURN QUERY
    SELECT s.slab_id, s.definition_revision_id, s.grid_id, s.business_date,
           s.source_code::text, s.source_event_id, s.source_revision_id,
           s.role, s.publication_state, s.observed_at::timestamptz, s.received_at::timestamptz,
           s.corrects_slab_id, s.publication_order, k.known_from,
           s.payload_format, s.payload_sha256, s.payload
    FROM market_data.curve_grid_slabs s
    JOIN market_data.curve_grid_slab_knowledge_receipts k
      ON (k.catalog_id, k.business_date, k.publication_order, k.publication_xid)
       = (s.catalog_id, s.business_date, s.publication_order, s.publication_xid)
    WHERE s.catalog_id = p_catalog
      AND s.grid_id = p_grid_id
      AND s.business_date = p_business_date
      AND s.role = p_role
      AND k.known_from <= p_cutoff
      AND clock_timestamp() < until_at
    ORDER BY s.publication_order DESC
    LIMIT 1;

  IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
     OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
     OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM risk.require_worker_attempt();
  END IF;
END;
$$;
ALTER FUNCTION market_data.read_curve_grid_slab(uuid, uuid, date, text, timestamptz)
  OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.read_curve_grid_slab(uuid, uuid, date, text, timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.read_curve_grid_slab(uuid, uuid, date, text, timestamptz)
  TO openetrm_runtime, openetrm_risk_worker;

-- D375 multi-day slab header range reader (typed binary output without payload transfer,
-- certifying pending slabs and enforcing bounded window, worker fence, and historical visibility).
CREATE FUNCTION market_data.read_curve_grid_slab_headers(
  p_catalog uuid,
  p_grid_id uuid,
  p_from_date date,
  p_through_date date,
  p_role text,
  p_cutoff timestamptz
) RETURNS TABLE(
  slab_id uuid,
  definition_revision_id uuid,
  grid_id uuid,
  business_date date,
  source_code text,
  source_event_id text,
  source_revision_id text,
  role text,
  publication_state text,
  observed_at timestamptz,
  received_at timestamptz,
  corrects_slab_id uuid,
  publication_order bigint,
  known_from timestamptz,
  payload_format text,
  payload_sha256 bytea
)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  until_at timestamptz;
  grid market_data.curve_grids;
  cut record;
BEGIN
  IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM risk.require_worker_attempt();
  END IF;

  until_at := security.authority_until('ReadMarketData');
  IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
     OR until_at IS NULL OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  IF p_catalog IS NULL OR p_grid_id IS NULL
     OR p_from_date IS NULL OR p_through_date IS NULL
     OR NOT isfinite(p_from_date) OR NOT isfinite(p_through_date)
     OR p_from_date > p_through_date
     OR (p_through_date - p_from_date) > 3660
     OR p_role NOT IN ('trader_mark', 'daily_settlement', 'final_contract_settlement')
     OR p_cutoff IS NULL OR NOT isfinite(p_cutoff) OR p_cutoff > clock_timestamp()
  THEN
    RAISE EXCEPTION 'curve_grid_read_input' USING ERRCODE = '22023';
  END IF;

  SELECT * INTO cut FROM security.request_market_cut();
  IF cut.catalog IS NOT NULL THEN
    IF cut.catalog IS DISTINCT FROM p_catalog
       OR p_cutoff > cut.known_at
       OR p_through_date > cut.effective_on
    THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
  ELSIF NOT pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM market_data.certify_curve_grid_slabs(p_catalog);
  END IF;

  SELECT * INTO grid FROM market_data.curve_grids g
  WHERE (g.catalog_id, g.grid_id) = (p_catalog, p_grid_id);
  IF grid.grid_id IS NULL THEN
    IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE OR clock_timestamp() >= until_at THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
    IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
      PERFORM risk.require_worker_attempt();
    END IF;
    RETURN;
  END IF;
  IF security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;

  IF cut.catalog IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM security.visible_market_revisions() v
    WHERE (v.catalog, v.revision) = (grid.catalog_id, grid.definition_revision_id)
  ) THEN
    IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
       OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
       OR clock_timestamp() >= until_at
    THEN
      RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
    END IF;
    IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
      PERFORM risk.require_worker_attempt();
    END IF;
    RETURN;
  END IF;

  RETURN QUERY
    SELECT DISTINCT ON (s.business_date)
           s.slab_id, s.definition_revision_id, s.grid_id, s.business_date,
           s.source_code::text, s.source_event_id, s.source_revision_id,
           s.role, s.publication_state, s.observed_at::timestamptz, s.received_at::timestamptz,
           s.corrects_slab_id, s.publication_order, k.known_from,
           s.payload_format, s.payload_sha256
    FROM market_data.curve_grid_slabs s
    JOIN market_data.curve_grid_slab_knowledge_receipts k
      ON (k.catalog_id, k.business_date, k.publication_order, k.publication_xid)
       = (s.catalog_id, s.business_date, s.publication_order, s.publication_xid)
    WHERE s.catalog_id = p_catalog
      AND s.grid_id = p_grid_id
      AND s.business_date >= p_from_date
      AND s.business_date <= p_through_date
      AND s.role = p_role
      AND k.known_from <= p_cutoff
      AND clock_timestamp() < until_at
    ORDER BY s.business_date, s.publication_order DESC;

  IF security.market_access(p_catalog, 'ReadMarketData') IS NOT TRUE
     OR security.reference_access(grid.reference_catalog_id, 'ReadMarketData') IS NOT TRUE
     OR clock_timestamp() >= until_at
  THEN
    RAISE EXCEPTION 'curve_grid_denied' USING ERRCODE = '42501';
  END IF;
  IF pg_has_role(session_user, 'openetrm_risk_worker', 'MEMBER') THEN
    PERFORM risk.require_worker_attempt();
  END IF;
END;
$$;
ALTER FUNCTION market_data.read_curve_grid_slab_headers(uuid, uuid, date, date, text, timestamptz)
  OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.read_curve_grid_slab_headers(uuid, uuid, date, date, text, timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION market_data.read_curve_grid_slab_headers(uuid, uuid, date, date, text, timestamptz)
  TO openetrm_runtime, openetrm_risk_worker;

-- ============================================================================
-- 2. D541 Populated-Database Monthly RANGE Partitioning + BRIN (pages_per_range=32)
--    for power_data.prices and market_data.interval_series_values
-- ============================================================================

-- 2A. power_data.prices
LOCK TABLE power_data.prices IN ACCESS EXCLUSIVE MODE;

ALTER TABLE power_data.prices RENAME TO prices_legacy_0492;
ALTER TABLE power_data.prices_legacy_0492 RENAME CONSTRAINT prices_pkey TO prices_legacy_0492_pkey;
ALTER TABLE power_data.prices_legacy_0492 RENAME CONSTRAINT prices_check TO prices_legacy_0492_check;
ALTER TABLE power_data.prices_legacy_0492 RENAME CONSTRAINT prices_provider_revision_check TO prices_legacy_0492_provider_revision_check;
ALTER TABLE power_data.prices_legacy_0492 RENAME CONSTRAINT prices_batch_id_catalog_id_fkey TO prices_legacy_0492_batch_fkey;
ALTER TABLE power_data.prices_legacy_0492 RENAME CONSTRAINT prices_source_id_catalog_id_fkey TO prices_legacy_0492_source_fkey;
ALTER INDEX power_data.prices_source_interval RENAME TO prices_legacy_0492_source_interval;

CREATE TABLE power_data.prices (
  batch_id uuid NOT NULL,
  source_id uuid NOT NULL,
  starts_at ref_data.instant NOT NULL,
  ends_at ref_data.instant NOT NULL,
  price ref_data.exact_number NOT NULL,
  provider_revision integer CONSTRAINT prices_provider_revision_check CHECK (provider_revision > 0),
  catalog_id uuid NOT NULL,
  CONSTRAINT prices_pkey PRIMARY KEY (batch_id, source_id, starts_at),
  CONSTRAINT prices_check CHECK (ends_at > starts_at),
  CONSTRAINT prices_batch_id_catalog_id_fkey FOREIGN KEY (batch_id, catalog_id) REFERENCES power_data.batches(id, catalog_id),
  CONSTRAINT prices_source_id_catalog_id_fkey FOREIGN KEY (source_id, catalog_id) REFERENCES power_data.sources(id, catalog_id)
) PARTITION BY RANGE (starts_at);

CREATE INDEX prices_source_interval ON power_data.prices (source_id, starts_at);
CREATE INDEX prices_starts_at_brin ON power_data.prices USING brin (starts_at) WITH (pages_per_range = 32);

CREATE FUNCTION power_data.ensure_price_partitions(from_month date, through_month date)
RETURNS integer
LANGUAGE plpgsql SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  cur_month date;
  next_month date;
  part_name text;
  created_count integer := 0;
  months_span integer;
BEGIN
  IF from_month IS NULL OR through_month IS NULL OR NOT isfinite(from_month) OR NOT isfinite(through_month)
     OR from_month < DATE '1970-01-01' OR through_month > DATE '2100-12-01'
     OR date_trunc('month', from_month::timestamp)::date <> from_month
     OR date_trunc('month', through_month::timestamp)::date <> through_month
     OR from_month > through_month
  THEN
    RAISE EXCEPTION 'price_partition_bounds' USING ERRCODE = '22023';
  END IF;
  months_span := (extract(year FROM through_month)::integer - extract(year FROM from_month)::integer) * 12
               + (extract(month FROM through_month)::integer - extract(month FROM from_month)::integer) + 1;
  IF months_span < 1 OR months_span > 60 THEN
    RAISE EXCEPTION 'price_partition_bounds' USING ERRCODE = '22023';
  END IF;

  SET LOCAL lock_timeout = '5s';
  PERFORM pg_advisory_xact_lock(730849120);

  cur_month := from_month;
  WHILE cur_month <= through_month LOOP
    next_month := (cur_month + interval '1 month')::date;
    part_name := format('prices_p_%s', to_char(cur_month, 'YYYY_MM'));
    IF to_regclass(format('power_data.%I', part_name)) IS NULL THEN
      BEGIN
        EXECUTE format(
          'CREATE TABLE IF NOT EXISTS power_data.%I PARTITION OF power_data.prices FOR VALUES FROM (%L::timestamptz) TO (%L::timestamptz)',
          part_name,
          to_char(cur_month, 'YYYY-MM-DD') || 'T00:00:00+00',
          to_char(next_month, 'YYYY-MM-DD') || 'T00:00:00+00'
        );
      EXCEPTION
        WHEN check_violation THEN
          RAISE EXCEPTION 'price_partition_default_occupied' USING ERRCODE = '23514';
      END;
      EXECUTE format('ALTER TABLE power_data.%I ENABLE ROW LEVEL SECURITY', part_name);
      EXECUTE format('ALTER TABLE power_data.%I FORCE ROW LEVEL SECURITY', part_name);
      EXECUTE format('REVOKE ALL ON TABLE power_data.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector', part_name);
      created_count := created_count + 1;
    END IF;
    cur_month := next_month;
  END LOOP;
  RETURN created_count;
END;
$$;
REVOKE ALL ON FUNCTION power_data.ensure_price_partitions(date, date) FROM PUBLIC;

-- Provision deterministic baseline window + exact monthly partitions for populated legacy months
-- inside [1970-01, 2100-12] + default overflow partition (handling Dec-9999 & out-of-window rows).
SELECT power_data.ensure_price_partitions(DATE '2026-01-01', DATE '2027-12-01');
DO $prices_migrate$
DECLARE
  m date;
  legacy_rows bigint;
  migrated_rows bigint;
BEGIN
  FOR m IN
    SELECT DISTINCT date_trunc('month', starts_at AT TIME ZONE 'UTC')::date AS month_start
    FROM power_data.prices_legacy_0492
    WHERE starts_at >= TIMESTAMPTZ '1970-01-01 00:00:00+00'
      AND starts_at < TIMESTAMPTZ '2101-01-01 00:00:00+00'
    ORDER BY 1
  LOOP
    PERFORM power_data.ensure_price_partitions(m, m);
  END LOOP;

  CREATE TABLE power_data.prices_p_default PARTITION OF power_data.prices DEFAULT;
  ALTER TABLE power_data.prices_p_default ENABLE ROW LEVEL SECURITY;
  ALTER TABLE power_data.prices_p_default FORCE ROW LEVEL SECURITY;
  REVOKE ALL ON TABLE power_data.prices_p_default FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector;

  SELECT count(*) INTO legacy_rows FROM power_data.prices_legacy_0492;
  INSERT INTO power_data.prices (batch_id, source_id, starts_at, ends_at, price, provider_revision, catalog_id)
  SELECT batch_id, source_id, starts_at, ends_at, price, provider_revision, catalog_id
  FROM power_data.prices_legacy_0492;
  SELECT count(*) INTO migrated_rows FROM power_data.prices;
  IF migrated_rows IS DISTINCT FROM legacy_rows THEN
    RAISE EXCEPTION 'p48b_upgrade: power_data.prices row count mismatch (% vs %)', migrated_rows, legacy_rows;
  END IF;
END$prices_migrate$;

ALTER TABLE power_data.prices ENABLE ROW LEVEL SECURITY;
ALTER TABLE power_data.prices FORCE ROW LEVEL SECURITY;
CREATE POLICY owner_access ON power_data.prices TO openetrm_security_owner USING (true) WITH CHECK (true);
REVOKE ALL ON TABLE power_data.prices FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector;
GRANT ALL ON TABLE power_data.prices TO openetrm_security_owner;
CREATE TRIGGER immutable_fact BEFORE UPDATE OR DELETE ON power_data.prices
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

DROP TABLE power_data.prices_legacy_0492;

-- 2B. market_data.interval_series_values
LOCK TABLE market_data.interval_series_values, settlement_data.meter_finality_heads IN ACCESS EXCLUSIVE MODE;

ALTER TABLE settlement_data.meter_finality_heads
  DROP CONSTRAINT meter_finality_heads_catalog_id_series_id_reading_revision_fkey;

ALTER TABLE market_data.interval_series_values RENAME TO interval_series_values_legacy_0492;
ALTER TABLE market_data.interval_series_values_legacy_0492 RENAME CONSTRAINT interval_series_values_pkey TO interval_series_values_legacy_0492_pkey;
ALTER TABLE market_data.interval_series_values_legacy_0492 RENAME CONSTRAINT interval_series_values_check TO interval_series_values_legacy_0492_check;
ALTER TABLE market_data.interval_series_values_legacy_0492 RENAME CONSTRAINT interval_series_values_catalog_id_series_id_revision_fkey TO interval_series_values_legacy_0492_rev_fkey;
ALTER INDEX market_data.interval_series_value_history RENAME TO interval_series_value_history_legacy_0492;

CREATE TABLE market_data.interval_series_values (
  catalog_id uuid NOT NULL,
  series_id uuid NOT NULL,
  revision integer NOT NULL,
  starts_at ref_data.instant NOT NULL,
  ends_at ref_data.instant NOT NULL,
  value ref_data.exact_number,
  CONSTRAINT interval_series_values_pkey PRIMARY KEY (catalog_id, series_id, revision, starts_at),
  CONSTRAINT interval_series_values_check CHECK (ends_at > starts_at),
  CONSTRAINT interval_series_values_catalog_id_series_id_revision_fkey
    FOREIGN KEY (catalog_id, series_id, revision) REFERENCES market_data.interval_series_revisions(catalog_id, series_id, revision)
) PARTITION BY RANGE (starts_at);
COMMENT ON TABLE market_data.interval_series_values IS
  'The intervals one revision sets, keyed by exact UTC start; a null value withdraws the interval.';

CREATE INDEX interval_series_value_history
  ON market_data.interval_series_values (catalog_id, series_id, starts_at, revision);
CREATE INDEX interval_series_values_starts_at_brin
  ON market_data.interval_series_values USING brin (starts_at) WITH (pages_per_range = 32);

CREATE FUNCTION market_data.ensure_interval_series_partitions(from_month date, through_month date)
RETURNS integer
LANGUAGE plpgsql SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
  cur_month date;
  next_month date;
  part_name text;
  created_count integer := 0;
  months_span integer;
BEGIN
  IF from_month IS NULL OR through_month IS NULL OR NOT isfinite(from_month) OR NOT isfinite(through_month)
     OR from_month < DATE '1970-01-01' OR through_month > DATE '2100-12-01'
     OR date_trunc('month', from_month::timestamp)::date <> from_month
     OR date_trunc('month', through_month::timestamp)::date <> through_month
     OR from_month > through_month
  THEN
    RAISE EXCEPTION 'interval_series_partition_bounds' USING ERRCODE = '22023';
  END IF;
  months_span := (extract(year FROM through_month)::integer - extract(year FROM from_month)::integer) * 12
               + (extract(month FROM through_month)::integer - extract(month FROM from_month)::integer) + 1;
  IF months_span < 1 OR months_span > 60 THEN
    RAISE EXCEPTION 'interval_series_partition_bounds' USING ERRCODE = '22023';
  END IF;

  SET LOCAL lock_timeout = '5s';
  PERFORM pg_advisory_xact_lock(730849120);

  cur_month := from_month;
  WHILE cur_month <= through_month LOOP
    next_month := (cur_month + interval '1 month')::date;
    part_name := format('interval_series_values_p_%s', to_char(cur_month, 'YYYY_MM'));
    IF to_regclass(format('market_data.%I', part_name)) IS NULL THEN
      BEGIN
        EXECUTE format(
          'CREATE TABLE IF NOT EXISTS market_data.%I PARTITION OF market_data.interval_series_values FOR VALUES FROM (%L::timestamptz) TO (%L::timestamptz)',
          part_name,
          to_char(cur_month, 'YYYY-MM-DD') || 'T00:00:00+00',
          to_char(next_month, 'YYYY-MM-DD') || 'T00:00:00+00'
        );
      EXCEPTION
        WHEN check_violation THEN
          RAISE EXCEPTION 'interval_series_partition_default_occupied' USING ERRCODE = '23514';
      END;
      EXECUTE format('ALTER TABLE market_data.%I ENABLE ROW LEVEL SECURITY', part_name);
      EXECUTE format('ALTER TABLE market_data.%I FORCE ROW LEVEL SECURITY', part_name);
      EXECUTE format('REVOKE ALL ON TABLE market_data.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector', part_name);
      created_count := created_count + 1;
    END IF;
    cur_month := next_month;
  END LOOP;
  RETURN created_count;
END;
$$;
REVOKE ALL ON FUNCTION market_data.ensure_interval_series_partitions(date, date) FROM PUBLIC;

SELECT market_data.ensure_interval_series_partitions(DATE '2026-01-01', DATE '2027-12-01');
DO $isv_migrate$
DECLARE
  m date;
  legacy_rows bigint;
  migrated_rows bigint;
BEGIN
  FOR m IN
    SELECT DISTINCT date_trunc('month', starts_at AT TIME ZONE 'UTC')::date AS month_start
    FROM market_data.interval_series_values_legacy_0492
    WHERE starts_at >= TIMESTAMPTZ '1970-01-01 00:00:00+00'
      AND starts_at < TIMESTAMPTZ '2101-01-01 00:00:00+00'
    ORDER BY 1
  LOOP
    PERFORM market_data.ensure_interval_series_partitions(m, m);
  END LOOP;

  CREATE TABLE market_data.interval_series_values_p_default PARTITION OF market_data.interval_series_values DEFAULT;
  ALTER TABLE market_data.interval_series_values_p_default ENABLE ROW LEVEL SECURITY;
  ALTER TABLE market_data.interval_series_values_p_default FORCE ROW LEVEL SECURITY;
  REVOKE ALL ON TABLE market_data.interval_series_values_p_default FROM PUBLIC, openetrm_runtime, openetrm_risk_worker, openetrm_collector;

  SELECT count(*) INTO legacy_rows FROM market_data.interval_series_values_legacy_0492;
  INSERT INTO market_data.interval_series_values (catalog_id, series_id, revision, starts_at, ends_at, value)
  SELECT catalog_id, series_id, revision, starts_at, ends_at, value
  FROM market_data.interval_series_values_legacy_0492;
  SELECT count(*) INTO migrated_rows FROM market_data.interval_series_values;
  IF migrated_rows IS DISTINCT FROM legacy_rows THEN
    RAISE EXCEPTION 'p48b_upgrade: market_data.interval_series_values row count mismatch (% vs %)', migrated_rows, legacy_rows;
  END IF;
END$isv_migrate$;

ALTER TABLE market_data.interval_series_values ENABLE ROW LEVEL SECURITY;
ALTER TABLE market_data.interval_series_values FORCE ROW LEVEL SECURITY;
CREATE POLICY owner_access ON market_data.interval_series_values TO openetrm_security_owner USING (true) WITH CHECK (true);
CREATE POLICY current_read ON market_data.interval_series_values AS RESTRICTIVE FOR SELECT TO openetrm_runtime
  USING (security.current_write_context());
CREATE POLICY scoped_read ON market_data.interval_series_values FOR SELECT TO openetrm_runtime
  USING (
    COALESCE(
      catalog_id IN (SELECT security.market_catalogs('ReadMarketData'))
      AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData')),
      false
    )
    AND (catalog_id, series_id) IN (SELECT s.catalog_id, s.id FROM market_data.interval_series s)
  );
REVOKE ALL ON TABLE market_data.interval_series_values FROM PUBLIC, openetrm_risk_worker, openetrm_collector;
GRANT SELECT, INSERT ON TABLE market_data.interval_series_values TO openetrm_security_owner;
GRANT SELECT ON TABLE market_data.interval_series_values TO openetrm_runtime;
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON market_data.interval_series_values
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

ALTER TABLE settlement_data.meter_finality_heads
  ADD CONSTRAINT meter_finality_heads_catalog_id_series_id_reading_revision_fkey
  FOREIGN KEY (catalog_id, series_id, reading_revision, starts_at)
  REFERENCES market_data.interval_series_values(catalog_id, series_id, revision, starts_at);

DROP TABLE market_data.interval_series_values_legacy_0492;

-- ============================================================================
-- 3. Statement-Level Transition-Table Triggers for guard_definition,
--    guard_observation, and z_record_market_observation
-- ============================================================================

CREATE FUNCTION market_data.guard_definition_immutable() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  RAISE EXCEPTION 'Market definitions are immutable; create another revision' USING ERRCODE = '55000';
END;
$$;
REVOKE ALL ON FUNCTION market_data.guard_definition_immutable() FROM PUBLIC;

-- Statement-level AFTER INSERT trigger: locks each distinct touched revision once in
-- deterministic (catalog_id, revision_id) order and increments revisions.generation once
-- per statement per touched revision (eliminating N dead MVCC revision tuples per N-row bulk load).
CREATE OR REPLACE FUNCTION market_data.guard_definition() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
  pair record;
  rev_state text;
BEGIN
  FOR pair IN
    SELECT DISTINCT catalog_id, revision_id
    FROM new_rows
    ORDER BY catalog_id, revision_id
  LOOP
    SELECT r.state INTO rev_state
    FROM market_data.revisions r
    WHERE r.catalog_id = pair.catalog_id AND r.id = pair.revision_id
    FOR UPDATE;
    IF rev_state IS DISTINCT FROM 'draft' THEN
      RAISE EXCEPTION 'Market revision is absent or frozen' USING ERRCODE = '55000';
    END IF;
    UPDATE market_data.revisions
    SET generation = generation + 1
    WHERE catalog_id = pair.catalog_id AND id = pair.revision_id;
  END LOOP;
  RETURN NULL;
END;
$$;
REVOKE ALL ON FUNCTION market_data.guard_definition() FROM PUBLIC;

DO $def_triggers$
DECLARE
  tbl text;
BEGIN
  FOREACH tbl IN ARRAY ARRAY[
    'constituent_mappings', 'contract_intervals', 'contracts', 'curve_actual_rules',
    'curve_blocks', 'curve_expiry_rules', 'curve_inputs', 'curve_members',
    'curve_physical_price_sources', 'curves', 'fx_curves', 'generation_asset_versions',
    'generation_assets', 'index_fixing_observations', 'lng_valuation_assignments',
    'location_valuation_assignments', 'rate_curve_tenors', 'rate_curves',
    'rec_valuation_assignments', 'revision_periods', 'series',
    'shaped_curve_actual_rules', 'shaped_curve_blocks', 'shaped_curves', 'volume_sources'
  ] LOOP
    EXECUTE format('DROP TRIGGER guard_definition ON market_data.%I', tbl);
    EXECUTE format(
      'CREATE TRIGGER guard_definition_immutable BEFORE UPDATE OR DELETE ON market_data.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_definition_immutable()',
      tbl
    );
    EXECUTE format(
      'CREATE TRIGGER guard_definition AFTER INSERT ON market_data.%I REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION market_data.guard_definition()',
      tbl
    );
  END LOOP;
END$def_triggers$;

CREATE FUNCTION market_data.guard_observation_immutable() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  RAISE EXCEPTION 'Observations are immutable; append a correction' USING ERRCODE = '55000';
END;
$$;
REVOKE ALL ON FUNCTION market_data.guard_observation_immutable() FROM PUBLIC;

-- Statement-level AFTER INSERT trigger preserving 100% of 0002 + 0462 FX validation rules,
-- error messages, SQLSTATEs, and same-statement forward-reference/cycle refusal set-wise.
CREATE OR REPLACE FUNCTION market_data.guard_observation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM new_rows) THEN
    RETURN NULL;
  END IF;

  IF EXISTS (
    SELECT 1
    FROM (SELECT DISTINCT catalog_id, definition_revision_id FROM new_rows) r
    WHERE NOT EXISTS (
      SELECT 1 FROM market_data.revisions m
      WHERE m.catalog_id = r.catalog_id
        AND m.id = r.definition_revision_id
        AND m.state = 'sealed'
    )
  ) THEN
    RAISE EXCEPTION 'Observations require sealed definitions' USING ERRCODE = '55000';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM new_rows n
    JOIN market_data.series s
      ON (s.catalog_id, s.revision_id, s.id) = (n.catalog_id, n.definition_revision_id, n.series_id)
    LEFT JOIN ref_data.quote_specifications q
      ON (q.catalog_id, q.revision_id, q.code) = (s.reference_catalog_id, s.reference_revision_id, s.quote_code)
    WHERE s.quote_code IS NOT NULL
      AND (n.role = 'parameter' OR n.value < q.minimum OR n.value > q.maximum)
  ) THEN
    RAISE EXCEPTION 'Price observation role/domain mismatch' USING ERRCODE = '23514';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM new_rows n
    JOIN market_data.series s
      ON (s.catalog_id, s.revision_id, s.id) = (n.catalog_id, n.definition_revision_id, n.series_id)
    LEFT JOIN ref_data.quote_specifications q
      ON (q.catalog_id, q.revision_id, q.code) = (s.reference_catalog_id, s.reference_revision_id, s.quote_code)
    WHERE s.quote_code IS NOT NULL
      AND n.role IN ('daily_settlement', 'final_contract_settlement')
      AND mod(n.value, q.clearing_increment) <> 0
  ) THEN
    RAISE EXCEPTION 'Settlement observation violates explicit clearing increment' USING ERRCODE = '23514';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM new_rows n
    JOIN market_data.series s
      ON (s.catalog_id, s.revision_id, s.id) = (n.catalog_id, n.definition_revision_id, n.series_id)
    LEFT JOIN ref_data.value_specifications v
      ON (v.catalog_id, v.revision_id, v.code) = (s.reference_catalog_id, s.reference_revision_id, s.value_specification_code)
    LEFT JOIN market_data.fx_curves f
      ON (f.catalog_id, f.revision_id, f.spot_series_id) = (n.catalog_id, n.definition_revision_id, n.series_id)
    WHERE s.quote_code IS NULL
      AND (
        n.value < v.minimum OR n.value > v.maximum
        OR (
          CASE WHEN f.spot_series_id IS NOT NULL
            THEN n.role <> 'index_fixing'
              OR n.publication_state <> 'final'
              OR n.value <= 0
              OR f.source_code IS DISTINCT FROM n.source_code
            ELSE n.role <> 'parameter'
          END
        )
      )
  ) THEN
    RAISE EXCEPTION 'Numeric observation role/domain mismatch' USING ERRCODE = '23514';
  END IF;

  -- A correction predecessor must already exist prior to this INSERT statement
  -- (blocks forward-reference multi-row corrections and same-statement cycles).
  IF EXISTS (
    SELECT 1
    FROM new_rows n
    JOIN new_rows p ON (p.catalog_id, p.id) = (n.catalog_id, n.corrects_id)
    WHERE n.corrects_id IS NOT NULL
  ) OR EXISTS (
    SELECT 1
    FROM new_rows n
    LEFT JOIN market_data.observations previous
      ON (previous.catalog_id, previous.id) = (n.catalog_id, n.corrects_id)
    WHERE n.corrects_id IS NOT NULL AND previous.id IS NULL
  ) THEN
    RAISE EXCEPTION 'Correction predecessor must already exist' USING ERRCODE = '23503';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM new_rows n
    JOIN market_data.observations previous
      ON (previous.catalog_id, previous.id) = (n.catalog_id, n.corrects_id)
    WHERE n.corrects_id IS NOT NULL
      AND (
        (n.definition_revision_id, n.series_id, n.source_code, n.source_event_id, n.role, n.observed_at)
        IS DISTINCT FROM
        (previous.definition_revision_id, previous.series_id, previous.source_code, previous.source_event_id, previous.role, previous.observed_at)
        OR n.received_at < previous.received_at
      )
  ) THEN
    RAISE EXCEPTION 'Correction must preserve source fact identity and receipt ordering' USING ERRCODE = '23514';
  END IF;

  RETURN NULL;
END;
$$;
REVOKE ALL ON FUNCTION market_data.guard_observation() FROM PUBLIC;

-- Statement-level knowledge event recorder for market_data.observations, named
-- z_record_market_observation so it fires strictly AFTER guard_observation:
-- invalid batches fail before acquiring 730849102 and valid bulk inserts append
-- knowledge_events in one set-based operation instead of N max(event_order) scans.
CREATE FUNCTION security.record_market_observation_batch() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE
  cat record;
  is_super boolean;
  base_order integer;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM new_rows) THEN
    RETURN NULL;
  END IF;
  SELECT rolsuper INTO is_super FROM pg_roles WHERE rolname = session_user;
  PERFORM pg_advisory_xact_lock(730849102);
  IF current_setting('track_commit_timestamp') <> 'on' THEN
    RAISE EXCEPTION 'knowledge_tracking' USING ERRCODE = 'P0001';
  END IF;
  FOR cat IN
    SELECT DISTINCT catalog_id FROM new_rows ORDER BY catalog_id
  LOOP
    IF NOT coalesce(is_super, false)
       AND security.market_access(cat.catalog_id, 'ImportObservations') IS NOT TRUE
    THEN
      RAISE EXCEPTION 'Market publication authority expired during admission' USING ERRCODE = '42501';
    END IF;
    SELECT coalesce(max(event_order), 0) INTO base_order
    FROM market_data.knowledge_events
    WHERE catalog_id = cat.catalog_id;
    INSERT INTO market_data.knowledge_events(
      catalog_id, event_order, revision_id, observation_id, publication_xid
    )
    SELECT n.catalog_id,
           base_order + (row_number() OVER (ORDER BY n.observed_at, n.received_at, n.id))::integer,
           n.definition_revision_id,
           n.id,
           pg_current_xact_id()
    FROM new_rows n
    WHERE n.catalog_id = cat.catalog_id;
  END LOOP;
  RETURN NULL;
END;
$$;
ALTER FUNCTION security.record_market_observation_batch() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.record_market_observation_batch() FROM PUBLIC;

DROP TRIGGER guard_observation ON market_data.observations;
DROP TRIGGER record_market_observation ON market_data.observations;
CREATE TRIGGER guard_observation_immutable BEFORE UPDATE OR DELETE ON market_data.observations
  FOR EACH ROW EXECUTE FUNCTION market_data.guard_observation_immutable();
CREATE TRIGGER guard_observation AFTER INSERT ON market_data.observations
  REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION market_data.guard_observation();
CREATE TRIGGER z_record_market_observation AFTER INSERT ON market_data.observations
  REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION security.record_market_observation_batch();

-- ============================================================================
-- 4. PostgreSQL Major-Upgrade Continuity (D469) for Partitioned Tables & Slab XIDs
-- ============================================================================
DO $upgrade_continuity$
DECLARE
  def text;
  old_rel text := 'AND(c.relkind IN(''p'',''f'',''m'') OR c.relkind IN(''r'',''S'') AND c.relpersistence<>''p'')';
  new_rel text := 'AND(c.relkind IN(''f'',''m'') OR c.relkind IN(''r'',''p'',''S'') AND c.relpersistence<>''p'')';
  old_lock text := 'FOR relation IN SELECT n.nspname,c.relname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace' || E'\n'
                   || ' WHERE c.relkind=''r'' AND left(n.nspname,3)<>''pg_'' AND n.nspname<>''information_schema''' || E'\n'
                   || ' AND NOT(n.nspname=''security'' AND c.relname IN(''postgresql_upgrade_source'',''postgresql_upgrade_times'',''postgresql_upgrade_admission''))' || E'\n'
                   || ' ORDER BY n.nspname COLLATE "C",c.relname COLLATE "C" LOOP' || E'\n'
                   || '  EXECUTE format(''LOCK TABLE %I.%I IN SHARE MODE'',relation.nspname,relation.relname);';
  new_lock text := 'FOR relation IN SELECT n.nspname,c.relname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace' || E'\n'
                   || ' WHERE c.relkind IN(''r'',''p'') AND left(n.nspname,3)<>''pg_'' AND n.nspname<>''information_schema''' || E'\n'
                   || ' AND NOT(n.nspname=''security'' AND c.relname IN(''postgresql_upgrade_source'',''postgresql_upgrade_times'',''postgresql_upgrade_admission''))' || E'\n'
                   || ' ORDER BY n.nspname COLLATE "C",c.relname COLLATE "C" LOOP' || E'\n'
                   || '  EXECUTE format(''LOCK TABLE %I.%I IN SHARE MODE'',relation.nspname,relation.relname);';
  old_for text := 'FOR field IN SELECT n.nspname,c.relname,a.attname FROM pg_attribute a';
  new_for text := 'FOR field IN SELECT n.nspname,c.relname,a.attname,c.oid AS relid FROM pg_attribute a';
  old_list text := '''market_data.vol_surface_definition_versions.publication_xid''';
  new_list text := '''market_data.curve_grid_slab_knowledge_receipts.publication_xid'',''market_data.curve_grid_slab_publications.publication_xid'',''market_data.vol_surface_definition_versions.publication_xid''';
  old_cont text := '(''security'',''pending_crude_measurement_attestations'',''transaction_id'')) THEN CONTINUE;END IF;';
  new_cont text := '(''security'',''pending_crude_measurement_attestations'',''transaction_id'')) THEN CONTINUE;END IF;' || E'\n   IF NOT(field.attname=''publication_xid'' AND EXISTS(SELECT 1 FROM pg_inherits ih WHERE ih.inhrelid=field.relid AND ih.inhparent=''market_data.curve_grid_slabs''::regclass)) THEN';
  old_raise text := 'RAISE EXCEPTION ''postgresql_upgrade_inventory'' USING ERRCODE=''P0001'';' || E'\n  END IF;';
  new_raise text := 'RAISE EXCEPTION ''postgresql_upgrade_inventory'' USING ERRCODE=''P0001'';' || E'\n   END IF;' || E'\n  END IF;';
  old_rcpt text := '''trading.knowledge_receipts'',''presentation.close_session_listing_receipts''] LOOP';
  new_rcpt text := '''market_data.curve_grid_slab_knowledge_receipts'',''trading.knowledge_receipts'',''presentation.close_session_listing_receipts''] LOOP';
BEGIN
  def := pg_get_functiondef('security.postgresql_upgrade_data_digest()'::regprocedure);
  IF (length(def) - length(replace(def, old_rel, ''))) / length(old_rel) <> 1
     OR (length(def) - length(replace(def, old_lock, ''))) / length(old_lock) <> 1
  THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected postgresql_upgrade_data_digest body';
  END IF;
  def := replace(def, old_rel, new_rel);
  def := replace(def, old_lock, new_lock);
  EXECUTE def;

  def := pg_get_functiondef('security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure);
  IF (length(def) - length(replace(def, old_for, ''))) / length(old_for) <> 1
     OR (length(def) - length(replace(def, old_list, ''))) / length(old_list) <> 1
     OR (length(def) - length(replace(def, old_cont, ''))) / length(old_cont) <> 1
     OR (length(def) - length(replace(def, old_raise, ''))) / length(old_raise) <> 1
     OR (length(def) - length(replace(def, old_rcpt, ''))) / length(old_rcpt) <> 1
  THEN
    RAISE EXCEPTION 'p48b_upgrade: unexpected prepare_postgresql_upgrade body';
  END IF;
  def := replace(def, old_for, new_for);
  def := replace(def, old_list, new_list);
  def := replace(def, old_cont, new_cont);
  def := replace(def, old_raise, new_raise);
  def := replace(def, old_rcpt, new_rcpt);
  EXECUTE def;
END$upgrade_continuity$;

COMMIT;
