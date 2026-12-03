BEGIN;
CREATE SCHEMA preview_exchange;
CREATE TABLE preview_exchange.settlement_imports (
    catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
    venue text NOT NULL CHECK (venue IN ('cme','ice')),
    business_date date NOT NULL,
    stage smallint NOT NULL CHECK (stage IN (1,2)),
    replaces_stage smallint,
    listing text NOT NULL,
    source_code text NOT NULL,
    source_revision text NOT NULL,
    observed_at timestamptz NOT NULL,
    published_at timestamptz NOT NULL,
    known_at timestamptz NOT NULL,
    imported_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    price numeric NOT NULL,
    margin numeric NOT NULL CHECK (margin >= 0),
    currency text NOT NULL CHECK (currency = 'XTS'),
    base_pv numeric NOT NULL,
    down_pv numeric NOT NULL,
    up_pv numeric NOT NULL,
    method text NOT NULL,
    engine_version text NOT NULL,
    parameter_revision text NOT NULL,
    receipt_id text NOT NULL,
    PRIMARY KEY (catalog_id, venue, business_date, stage),
    UNIQUE (catalog_id, venue, business_date, source_revision),
    UNIQUE (catalog_id, receipt_id),
    FOREIGN KEY (catalog_id, venue, business_date, replaces_stage)
        REFERENCES preview_exchange.settlement_imports(catalog_id, venue, business_date, stage),
    CHECK (observed_at <= published_at AND published_at <= known_at),
    CHECK ((stage = 1 AND replaces_stage IS NULL) OR
           (stage = 2 AND replaces_stage IS NOT NULL AND replaces_stage = 1))
);
ALTER TABLE preview_exchange.settlement_imports ENABLE ROW LEVEL SECURITY;
CREATE POLICY read_imports ON preview_exchange.settlement_imports FOR SELECT TO openetrm_runtime
    USING (security.market_access(catalog_id, 'ReadMarketData'));
CREATE POLICY append_imports ON preview_exchange.settlement_imports FOR INSERT TO openetrm_runtime
    WITH CHECK (security.market_access(catalog_id, 'ImportObservations') AND security.current_write_context());
GRANT USAGE ON SCHEMA preview_exchange TO openetrm_runtime;
GRANT SELECT, INSERT ON preview_exchange.settlement_imports TO openetrm_runtime;
COMMIT;
