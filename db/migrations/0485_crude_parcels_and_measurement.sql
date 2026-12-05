-- D533: Physical crude and liquids parcels, scheduling stages, splits,
-- multi-role custody measurements (direct NSV and API MPMS 11.1-2004 Ad2),
-- explicit governing basis selections, and many-to-many trade allocations.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='30s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Register crude_parcels in assistant prompt-page admission only.
-- No assistant read tool, navigation target, or write grant is added.
DO $pages$
DECLARE definition text;marker text:='''delivery_workbench_crude''';
BEGIN
 SELECT pg_get_functiondef(p.oid) INTO STRICT definition FROM pg_proc p WHERE p.oid='assistant.is_prompt_page(text)'::regprocedure
  AND md5(p.prosrc)='1ec22555291f985bac59333c29a5e1ef' AND pg_get_userbyid(p.proowner)='openetrm_security_owner'
  AND NOT p.prosecdef AND p.provolatile='i' AND p.prokind='f' AND p.proparallel='u' AND NOT p.proisstrict AND NOT p.proleakproof AND NOT p.proretset
  AND p.provariadic=0 AND p.proargmodes IS NULL AND p.proargnames=ARRAY['page'] AND p.prorettype='boolean'::regtype
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='sql') AND p.proconfig=ARRAY['search_path=pg_catalog']
  AND p.proacl='{openetrm_security_owner=X/openetrm_security_owner}'::aclitem[];
 IF (length(definition)-length(replace(definition,marker,'')))/length(marker)<>1
  OR definition LIKE '%''crude_parcels''%'
 THEN RAISE EXCEPTION 'crude_parcel_upgrade: unexpected helper assistant.is_prompt_page(text)';END IF;
 EXECUTE replace(definition,marker,marker||',''crude_parcels''');
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'crude_parcel_upgrade: unexpected helper assistant.is_prompt_page(text)';
END$pages$;

CREATE TABLE trading.crude_parcels(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parcel_key text NOT NULL CHECK(length(btrim(parcel_key)) BETWEEN 1 AND 128 AND parcel_key=btrim(parcel_key)),
 parent_parcel_id uuid,
 parent_split_id uuid,
 transport_mode text NOT NULL CHECK(transport_mode IN('marine_vessel','inland_barge','pipeline','rail','truck','tank_transfer')),
 legal_entity_id uuid NOT NULL,
 legal_entity_revision integer NOT NULL,
 delivery_reference_catalog_id uuid NOT NULL,
 delivery_reference_revision_id uuid NOT NULL,
 commodity_code ref_data.code NOT NULL,
 grade_code ref_data.code NOT NULL,
 quantity_code ref_data.code NOT NULL,
 origin_facility_code ref_data.code NOT NULL,
 origin_custody_point_code ref_data.code NOT NULL,
 destination_facility_code ref_data.code NOT NULL,
 destination_custody_point_code ref_data.code NOT NULL,
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_key),
 CHECK((parent_parcel_id IS NULL)=(parent_split_id IS NULL)),
 CHECK(parent_parcel_id IS NULL OR parent_parcel_id<>id),
 FOREIGN KEY(catalog_id,parent_parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(delivery_reference_catalog_id,delivery_reference_revision_id,grade_code,commodity_code)
  REFERENCES ref_data.crude_grades(catalog_id,revision_id,code,commodity_code),
 FOREIGN KEY(delivery_reference_catalog_id,delivery_reference_revision_id,quantity_code,commodity_code)
  REFERENCES ref_data.quantity_specifications(catalog_id,revision_id,code,commodity_code),
 FOREIGN KEY(delivery_reference_catalog_id,delivery_reference_revision_id,commodity_code,grade_code,origin_facility_code,origin_custody_point_code)
  REFERENCES ref_data.crude_delivery_points(catalog_id,revision_id,commodity_code,grade_code,facility_code,custody_point_code),
 FOREIGN KEY(delivery_reference_catalog_id,delivery_reference_revision_id,commodity_code,grade_code,destination_facility_code,destination_custody_point_code)
  REFERENCES ref_data.crude_delivery_points(catalog_id,revision_id,commodity_code,grade_code,facility_code,custody_point_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_parcels_parent_idx ON trading.crude_parcels(catalog_id,parent_parcel_id) WHERE parent_parcel_id IS NOT NULL;

CREATE TABLE trading.crude_parcel_stages(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 10000),
 previous_id uuid,
 stage text NOT NULL CHECK(stage IN('planned','nominated','scheduled','in_transit','actualized','cancelled')),
 lifting_from ref_data.instant NOT NULL,
 lifting_to ref_data.instant NOT NULL,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 carrier_reference text NOT NULL CHECK(length(btrim(carrier_reference)) BETWEEN 1 AND 128 AND carrier_reference=btrim(carrier_reference)),
 discrepancy_tolerance_percent ref_data.exact_number CHECK(discrepancy_tolerance_percent IS NULL OR(discrepancy_tolerance_percent>=0 AND discrepancy_tolerance_percent<=100)),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500 AND evidence=btrim(evidence)),
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_id,id),
 UNIQUE(catalog_id,parcel_id,revision),
 UNIQUE(catalog_id,parcel_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 CHECK(revision>1 OR stage<>'cancelled'),
 CHECK(lifting_from<lifting_to),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,parcel_id,previous_id) REFERENCES trading.crude_parcel_stages(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.crude_parcel_splits(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parent_parcel_id uuid NOT NULL,
 parent_stage_id uuid NOT NULL,
 child_parcel_id uuid NOT NULL,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500 AND evidence=btrim(evidence)),
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,child_parcel_id),
 UNIQUE(catalog_id,id,parent_parcel_id,child_parcel_id),
 CHECK(parent_parcel_id<>child_parcel_id),
 FOREIGN KEY(catalog_id,parent_parcel_id,parent_stage_id) REFERENCES trading.crude_parcel_stages(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,child_parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_parcel_splits_parent_idx ON trading.crude_parcel_splits(catalog_id,parent_parcel_id);
ALTER TABLE trading.crude_parcels
 ADD FOREIGN KEY(catalog_id,parent_split_id,parent_parcel_id,id)
  REFERENCES trading.crude_parcel_splits(catalog_id,id,parent_parcel_id,child_parcel_id) DEFERRABLE INITIALLY DEFERRED;

CREATE TABLE trading.crude_parcel_measurements(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 role text NOT NULL CHECK(role IN('load_shore','load_vessel','discharge_vessel','discharge_shore','in_tank_gauge')),
 ticket_key text NOT NULL CHECK(length(btrim(ticket_key)) BETWEEN 1 AND 128 AND ticket_key=btrim(ticket_key)),
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 10000),
 previous_id uuid,
 method text NOT NULL CHECK(method IN('direct_certified_nsv_v1','api_mpms_11_1_2004_ad2_v1')),
 observed_at ref_data.instant NOT NULL,
 commodity_group text CHECK(commodity_group IS NULL OR commodity_group IN('crude_oil','refined_products','lubricating_oils')),
 gross_observed_volume ref_data.exact_number CHECK(gross_observed_volume IS NULL OR gross_observed_volume>0),
 observed_temperature ref_data.exact_number,
 temperature_scale text CHECK(temperature_scale IS NULL OR temperature_scale IN('fahrenheit','celsius')),
 gauge_pressure_psi ref_data.exact_number CHECK(gauge_pressure_psi IS NULL OR(gauge_pressure_psi>=0 AND gauge_pressure_psi<=1500)),
 density_basis text CHECK(density_basis IS NULL OR density_basis IN('api_60f','density_60f_kg_m3','relative_density_60f','observed_api','observed_density_kg_m3')),
 density_input ref_data.exact_number,
 glass_hydrometer boolean,
 bsw_percent ref_data.exact_number CHECK(bsw_percent IS NULL OR(bsw_percent>=0 AND bsw_percent<100)),
 meter_factor ref_data.exact_number CHECK(meter_factor IS NULL OR(meter_factor>=0.5 AND meter_factor<=1.5)),
 vcf_decimal_places integer CHECK(vcf_decimal_places IS NULL OR vcf_decimal_places BETWEEN 4 AND 8),
 volume_decimal_places integer CHECK(volume_decimal_places IS NULL OR volume_decimal_places BETWEEN 0 AND 6),
 obq_rob_volume ref_data.exact_number CHECK(obq_rob_volume IS NULL OR obq_rob_volume>=0),
 computed_density_60 ref_data.exact_number,
 computed_api_60 ref_data.exact_number,
 computed_ctl ref_data.exact_number,
 computed_cpl ref_data.exact_number,
 computed_vcf ref_data.exact_number,
 gross_standard_volume ref_data.exact_number CHECK(gross_standard_volume IS NULL OR gross_standard_volume>0),
 net_standard_volume ref_data.exact_number NOT NULL CHECK(net_standard_volume>0 AND(gross_standard_volume IS NULL OR net_standard_volume<=gross_standard_volume)),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500 AND evidence=btrim(evidence)),
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_id,id),
 UNIQUE(catalog_id,parcel_id,role,ticket_key,id),
 UNIQUE(catalog_id,parcel_id,role,ticket_key,revision),
 UNIQUE(catalog_id,parcel_id,role,ticket_key,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 CHECK(observed_at<=effective_at),
 CHECK(
  (method='direct_certified_nsv_v1' AND commodity_group IS NULL AND gross_observed_volume IS NULL
   AND observed_temperature IS NULL AND temperature_scale IS NULL AND gauge_pressure_psi IS NULL
   AND density_basis IS NULL AND density_input IS NULL AND glass_hydrometer IS NULL
   AND meter_factor IS NULL AND vcf_decimal_places IS NULL AND volume_decimal_places IS NULL
   AND computed_density_60 IS NULL AND computed_api_60 IS NULL AND computed_ctl IS NULL
   AND computed_cpl IS NULL AND computed_vcf IS NULL
   AND(bsw_percent IS NULL OR(gross_standard_volume IS NOT NULL
    AND net_standard_volume*100=gross_standard_volume*(100-bsw_percent))))
  OR
  (method='api_mpms_11_1_2004_ad2_v1' AND commodity_group IS NOT NULL AND gross_observed_volume IS NOT NULL
   AND observed_temperature IS NOT NULL AND temperature_scale IS NOT NULL AND gauge_pressure_psi IS NOT NULL
   AND((temperature_scale='fahrenheit' AND observed_temperature BETWEEN -58 AND 302)
    OR(temperature_scale='celsius' AND observed_temperature BETWEEN -50 AND 150))
   AND density_basis IS NOT NULL AND density_input IS NOT NULL AND glass_hydrometer IS NOT NULL
   AND(glass_hydrometer=false OR(density_basis IN('observed_api','observed_density_kg_m3') AND gauge_pressure_psi=0))
   AND bsw_percent IS NOT NULL AND meter_factor IS NOT NULL AND vcf_decimal_places IS NOT NULL
   AND volume_decimal_places IS NOT NULL AND computed_density_60 IS NOT NULL AND computed_density_60>0
   AND computed_api_60 IS NOT NULL AND computed_ctl IS NOT NULL AND computed_ctl>0
   AND computed_cpl IS NOT NULL AND computed_cpl>0 AND computed_vcf IS NOT NULL AND computed_vcf>0
   AND gross_standard_volume IS NOT NULL)
 ),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,parcel_id,role,ticket_key,previous_id)
  REFERENCES trading.crude_parcel_measurements(catalog_id,parcel_id,role,ticket_key,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_parcel_measurements_parcel_idx ON trading.crude_parcel_measurements(catalog_id,parcel_id,role,ticket_key,revision);

CREATE TABLE trading.crude_parcel_governing_selections(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 10000),
 previous_id uuid,
 supply_basis_kind text NOT NULL CHECK(supply_basis_kind IN('planned_schedule','measurement_ticket')),
 supply_measurement_id uuid,
 disposition_basis_kind text NOT NULL CHECK(disposition_basis_kind IN('planned_schedule','measurement_ticket')),
 disposition_measurement_id uuid,
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500 AND evidence=btrim(evidence)),
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_id,id),
 UNIQUE(catalog_id,parcel_id,revision),
 UNIQUE(catalog_id,parcel_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 CHECK((supply_basis_kind='planned_schedule')=(supply_measurement_id IS NULL)),
 CHECK((disposition_basis_kind='planned_schedule')=(disposition_measurement_id IS NULL)),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,parcel_id,previous_id) REFERENCES trading.crude_parcel_governing_selections(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,parcel_id,supply_measurement_id) REFERENCES trading.crude_parcel_measurements(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,parcel_id,disposition_measurement_id) REFERENCES trading.crude_parcel_measurements(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.crude_parcel_allocation_plans(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 10000),
 previous_id uuid,
 kind text NOT NULL CHECK(kind IN('allocate','release')),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 500 AND evidence=btrim(evidence)),
 source_context_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,parcel_id,id),
 UNIQUE(catalog_id,parcel_id,revision),
 UNIQUE(catalog_id,parcel_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 CHECK(kind<>'release' OR previous_id IS NOT NULL),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id),
 FOREIGN KEY(catalog_id,parcel_id,previous_id) REFERENCES trading.crude_parcel_allocation_plans(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.crude_parcel_allocations(
 catalog_id uuid NOT NULL,
 plan_id uuid NOT NULL,
 parcel_id uuid NOT NULL,
 ordinal integer NOT NULL CHECK(ordinal BETWEEN 1 AND 256),
 allocation_role text NOT NULL CHECK(allocation_role IN('supply','sale','owned_inventory')),
 custody_side text NOT NULL CHECK(custody_side IN('origin','destination')),
 trade_id uuid,
 trade_revision integer,
 instrument_id uuid,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0),
 PRIMARY KEY(catalog_id,plan_id,ordinal),
 UNIQUE NULLS NOT DISTINCT(catalog_id,plan_id,allocation_role,custody_side,trade_id,trade_revision),
 CHECK(
  (allocation_role='owned_inventory' AND trade_id IS NULL AND trade_revision IS NULL AND instrument_id IS NULL)
  OR
  (allocation_role IN('supply','sale') AND trade_id IS NOT NULL AND trade_revision IS NOT NULL AND instrument_id IS NOT NULL)
 ),
 FOREIGN KEY(catalog_id,parcel_id,plan_id) REFERENCES trading.crude_parcel_allocation_plans(catalog_id,parcel_id,id),
 FOREIGN KEY(catalog_id,trade_id,trade_revision,instrument_id) REFERENCES trading.crude_trade_revisions(catalog_id,trade_id,revision,instrument_id)
);
CREATE INDEX crude_parcel_allocations_trade_idx ON trading.crude_parcel_allocations(catalog_id,trade_id,trade_revision,plan_id) WHERE trade_id IS NOT NULL;

-- A fulfillment links an exact parcel plan line to its native physical event.
-- It adds no receipt, inventory, title or cash balance of its own.
CREATE TABLE trading.crude_parcel_fulfillments(
 catalog_id uuid NOT NULL,
 plan_id uuid NOT NULL,
 ordinal integer NOT NULL,
 native_event_id uuid NOT NULL,
 source_receipt_id uuid NOT NULL,
 authority_until ref_data.instant NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,plan_id,ordinal),
 FOREIGN KEY(catalog_id,plan_id,ordinal) REFERENCES trading.crude_parcel_allocations(catalog_id,plan_id,ordinal),
 FOREIGN KEY(catalog_id,native_event_id) REFERENCES trading.crude_operational_events(catalog_id,id),
 FOREIGN KEY(catalog_id,source_receipt_id) REFERENCES trading.crude_receipts(catalog_id,id) DEFERRABLE INITIALLY DEFERRED,
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX crude_parcel_fulfillments_event_idx ON trading.crude_parcel_fulfillments(catalog_id,native_event_id);

CREATE TABLE trading.crude_parcel_commands(
 catalog_id uuid NOT NULL,
 operation_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 parcel_id uuid NOT NULL,
 command_kind text NOT NULL CHECK(command_kind IN('create','stage','split','measure','governing','allocate','release')),
 request jsonb NOT NULL CHECK(pg_column_size(request)<=262144),
 fact jsonb NOT NULL,
 outcome jsonb NOT NULL,
 authority_until ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,operation_id),
 FOREIGN KEY(catalog_id,parcel_id) REFERENCES trading.crude_parcels(catalog_id,id)
);
CREATE INDEX crude_parcel_commands_fact_idx ON trading.crude_parcel_commands(catalog_id,parcel_id,command_kind);

DO $$DECLARE name text;BEGIN
 FOREACH name IN ARRAY ARRAY[
  'crude_parcels','crude_parcel_stages','crude_parcel_splits','crude_parcel_measurements',
  'crude_parcel_governing_selections','crude_parcel_allocation_plans','crude_parcel_allocations','crude_parcel_fulfillments','crude_parcel_commands'
 ] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',name);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',name);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',name);
  EXECUTE format('CREATE POLICY owner_access ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',name);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',name);
 END LOOP;
END$$;

-- Bidirectional combined trade-capacity conservation with legacy crude receipts and allocations,
-- including backdated-insert refusal when any parcel referencing the trade holds a later plan/release.
CREATE FUNCTION trading.guard_legacy_crude_receipt_parcel_capacity() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE contract_qty numeric;legacy_used numeric;parcel_used numeric;ev_eff timestamptz;
BEGIN
 IF TG_TABLE_NAME='crude_receipts' AND EXISTS(
  SELECT 1 FROM trading.crude_parcel_fulfillments f WHERE(f.catalog_id,f.native_event_id)=(NEW.catalog_id,NEW.previous_id)
 ) THEN RAISE EXCEPTION 'crude_correction_requires_reversal';END IF;
 SELECT e.effective_at INTO STRICT ev_eff FROM trading.crude_operational_events e
  WHERE(e.catalog_id,e.id)=(NEW.catalog_id,NEW.id);
 IF EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE a.catalog_id=NEW.catalog_id AND a.trade_id=NEW.trade_id AND a.allocation_role='supply') THEN
  IF EXISTS(
   SELECT 1 FROM(
    SELECT DISTINCT ON(h.parcel_id)h.parcel_id,h.effective_at FROM trading.crude_parcel_allocation_plans h
     WHERE h.catalog_id=NEW.catalog_id ORDER BY h.parcel_id,h.revision DESC
   )head WHERE head.effective_at>ev_eff
    AND EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.parcel_id,a.trade_id,a.allocation_role)=(NEW.catalog_id,head.parcel_id,NEW.trade_id,'supply'))
  ) THEN RAISE EXCEPTION 'crude_receipt_capacity';END IF;
  SELECT h.quantity INTO STRICT contract_qty FROM trading.crude_trade_revisions h
   WHERE(h.catalog_id,h.trade_id)=(NEW.catalog_id,NEW.trade_id) ORDER BY h.revision DESC LIMIT 1;
  SELECT coalesce(sum(r.quantity),0) INTO legacy_used FROM trading.crude_receipts r
   WHERE(r.catalog_id,r.trade_id)=(NEW.catalog_id,NEW.trade_id) AND r.id IS DISTINCT FROM NEW.previous_id
    AND NOT EXISTS(SELECT 1 FROM trading.crude_receipts newer WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id));
  SELECT coalesce(sum(a.quantity),0) INTO parcel_used FROM trading.crude_parcel_allocations a
   JOIN(SELECT DISTINCT ON(parcel_id)id,kind FROM trading.crude_parcel_allocation_plans WHERE catalog_id=NEW.catalog_id ORDER BY parcel_id,revision DESC)h
    ON h.id=a.plan_id AND h.kind='allocate'
   WHERE(a.catalog_id,a.trade_id,a.allocation_role)=(NEW.catalog_id,NEW.trade_id,'supply');
  IF legacy_used+NEW.quantity+parcel_used-trading.crude_parcel_fulfilled_quantity(NEW.catalog_id,NEW.trade_id,NULL,1)>contract_qty THEN RAISE EXCEPTION 'crude_receipt_capacity';END IF;
 END IF;
 IF NEW.sale_trade_id IS NOT NULL AND EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,'sale')) THEN
  IF EXISTS(
   SELECT 1 FROM(
    SELECT DISTINCT ON(h.parcel_id)h.parcel_id,h.effective_at FROM trading.crude_parcel_allocation_plans h
     WHERE h.catalog_id=NEW.catalog_id ORDER BY h.parcel_id,h.revision DESC
   )head WHERE head.effective_at>ev_eff
    AND EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.parcel_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,head.parcel_id,NEW.sale_trade_id,NEW.sale_revision,'sale'))
  ) THEN RAISE EXCEPTION 'crude_onward_capacity';END IF;
  SELECT h.quantity INTO STRICT contract_qty FROM trading.crude_trade_revisions h
   WHERE(h.catalog_id,h.trade_id,h.revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision);
  SELECT coalesce(sum(r.quantity),0) INTO legacy_used FROM trading.crude_receipts r
   WHERE(r.catalog_id,r.sale_trade_id,r.sale_revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision) AND r.id IS DISTINCT FROM NEW.previous_id
    AND NOT EXISTS(SELECT 1 FROM trading.crude_receipts newer WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id));
  legacy_used=legacy_used+coalesce((SELECT sum(ia.quantity) FROM trading.crude_inventory_allocations ia
   WHERE(ia.catalog_id,ia.sale_trade_id,ia.sale_revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision)),0);
  SELECT coalesce(sum(a.quantity),0) INTO parcel_used FROM trading.crude_parcel_allocations a
   JOIN(SELECT DISTINCT ON(parcel_id)id,kind FROM trading.crude_parcel_allocation_plans WHERE catalog_id=NEW.catalog_id ORDER BY parcel_id,revision DESC)h
    ON h.id=a.plan_id AND h.kind='allocate'
   WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,'sale');
  IF legacy_used+NEW.quantity+parcel_used-trading.crude_parcel_fulfilled_quantity(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,-1)>contract_qty THEN RAISE EXCEPTION 'crude_onward_capacity';END IF;
 END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER guard_parcel_capacity BEFORE INSERT ON trading.crude_receipts FOR EACH ROW EXECUTE FUNCTION trading.guard_legacy_crude_receipt_parcel_capacity();

CREATE FUNCTION trading.guard_legacy_crude_allocation_parcel_capacity() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE contract_qty numeric;legacy_used numeric;parcel_used numeric;ev_eff timestamptz;
BEGIN
 SELECT e.effective_at INTO STRICT ev_eff FROM trading.crude_operational_events e
  WHERE(e.catalog_id,e.id)=(NEW.catalog_id,NEW.id);
 IF EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,'sale')) THEN
  IF EXISTS(
   SELECT 1 FROM(
    SELECT DISTINCT ON(h.parcel_id)h.parcel_id,h.effective_at FROM trading.crude_parcel_allocation_plans h
     WHERE h.catalog_id=NEW.catalog_id ORDER BY h.parcel_id,h.revision DESC
   )head WHERE head.effective_at>ev_eff
    AND EXISTS(SELECT 1 FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.parcel_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,head.parcel_id,NEW.sale_trade_id,NEW.sale_revision,'sale'))
  ) THEN RAISE EXCEPTION 'crude_onward_capacity';END IF;
  SELECT h.quantity INTO STRICT contract_qty FROM trading.crude_trade_revisions h
   WHERE(h.catalog_id,h.trade_id,h.revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision);
  SELECT coalesce(sum(r.quantity),0) INTO legacy_used FROM trading.crude_receipts r
   WHERE(r.catalog_id,r.sale_trade_id,r.sale_revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision)
    AND NOT EXISTS(SELECT 1 FROM trading.crude_receipts newer WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id));
  legacy_used=legacy_used+coalesce((SELECT sum(ia.quantity) FROM trading.crude_inventory_allocations ia
   WHERE(ia.catalog_id,ia.sale_trade_id,ia.sale_revision)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision)),0);
  SELECT coalesce(sum(a.quantity),0) INTO parcel_used FROM trading.crude_parcel_allocations a
   JOIN(SELECT DISTINCT ON(parcel_id)id,kind FROM trading.crude_parcel_allocation_plans WHERE catalog_id=NEW.catalog_id ORDER BY parcel_id,revision DESC)h
    ON h.id=a.plan_id AND h.kind='allocate'
   WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,'sale');
  IF legacy_used+NEW.quantity+parcel_used-trading.crude_parcel_fulfilled_quantity(NEW.catalog_id,NEW.sale_trade_id,NEW.sale_revision,-1)>contract_qty THEN RAISE EXCEPTION 'crude_onward_capacity';END IF;
 END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER guard_parcel_capacity BEFORE INSERT ON trading.crude_inventory_allocations FOR EACH ROW EXECUTE FUNCTION trading.guard_legacy_crude_allocation_parcel_capacity();

-- Authority and commit-admission helpers.
CREATE FUNCTION security.crude_parcel_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;
BEGIN
 IF security.market_access(catalog,'ReadMarketData') IS NOT TRUE OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR(writing AND security.trading_access(catalog,'AmendTrade') IS NOT TRUE)
 THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 IF writing AND security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 deadline=least(security.authority_until('ReadMarketData'),security.authority_until('ReadTrades'));
 IF writing THEN deadline=least(deadline,security.authority_until('AmendTrade'));END IF;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 RETURN deadline;
END$$;

CREATE FUNCTION security.require_crude_parcel_commit(catalog uuid,writing boolean,expected_until timestamptz) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 IF expected_until IS NULL OR clock_timestamp()>=expected_until THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 PERFORM security.crude_parcel_authority(catalog,writing);
END$$;

CREATE FUNCTION security.crude_parcel_owner(catalog uuid) RETURNS text
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 PERFORM security.crude_parcel_authority(catalog,false);
 RETURN presentation.preference_owner(security.presentation_actor(),'crude_parcels:'||catalog::text);
END$$;

-- Private closed-schema JSON key guard (revoked from PUBLIC and openetrm_runtime).
CREATE FUNCTION trading.crude_parcel_require_keys(obj jsonb,expected text[]) RETURNS void
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE key_count integer;all_allowed boolean;
BEGIN
 IF obj IS NULL OR jsonb_typeof(obj)<>'object' THEN RAISE EXCEPTION 'crude_parcel_input';END IF;
 SELECT count(*)::integer,coalesce(bool_and(k=ANY(expected)),true) INTO key_count,all_allowed FROM jsonb_object_keys(obj) k;
 IF key_count<>array_length(expected,1) OR NOT all_allowed THEN RAISE EXCEPTION 'crude_parcel_input';END IF;
END$$;

-- Private temporal visibility helper. Never granted to openetrm_runtime;
-- include_current_xact=true is used exclusively inside security.record_crude_parcel_command
-- after verifying security.current_write_context() at entry.
CREATE FUNCTION trading.crude_parcel_known(catalog uuid,pub integer,context uuid,include_current_xact boolean DEFAULT false) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT EXISTS(
  SELECT 1 FROM security.operation_knowledge t JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
  JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(catalog,pub)
  WHERE(t.catalog_id,t.id)=(catalog,context) AND pub<=x.known_through AND k.known_from<=t.known_at
 ) OR(include_current_xact AND EXISTS(
  SELECT 1 FROM trading.publications p WHERE(p.catalog_id,p.publication_order)=(catalog,pub) AND p.publication_xid=pg_current_xact_id()
 ))
$$;

CREATE FUNCTION trading.crude_parcel_bound(catalog uuid) RETURNS security.request_contexts
LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;
BEGIN
 SELECT c.* INTO bound FROM security.request_contexts c
  JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(c.market_catalog_id,c.market_context_id)
  JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
  WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user
   AND c.expires_at>clock_timestamp()
   AND c.trading_as_of IS NOT NULL;
 IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_context';END IF;
 RETURN bound;
END$$;

CREATE FUNCTION trading.crude_parcel_stage_rank(stage text) RETURNS integer
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT CASE stage
  WHEN 'planned' THEN 1 WHEN 'nominated' THEN 2 WHEN 'scheduled' THEN 3
  WHEN 'in_transit' THEN 4 WHEN 'actualized' THEN 5 WHEN 'cancelled' THEN 6 ELSE 0 END
$$;

-- Counts visible events up to as_of (when as_of IS NOT NULL) or across all effective times
-- strictly within the pinned knowledge cutoff context (when as_of IS NULL and context IS NOT NULL),
-- or across all committed rows (when context IS NULL, write concurrency only).
CREATE FUNCTION trading.crude_parcel_state_version(catalog uuid,parcel uuid,context uuid DEFAULT NULL,as_of timestamptz DEFAULT NULL,include_current_xact boolean DEFAULT false) RETURNS integer
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT greatest(0,(
  (SELECT count(*) FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.parcel_id)=(catalog,parcel)
   AND(context IS NULL OR(trading.crude_parcel_known(catalog,s.publication_order,context,include_current_xact) AND(as_of IS NULL OR s.effective_at<=as_of))))
  +(SELECT count(*) FROM trading.crude_parcel_splits sp WHERE(sp.catalog_id,sp.parent_parcel_id)=(catalog,parcel)
   AND(context IS NULL OR(trading.crude_parcel_known(catalog,sp.publication_order,context,include_current_xact) AND(as_of IS NULL OR sp.effective_at<=as_of))))
  +(SELECT count(*) FROM trading.crude_parcel_measurements m WHERE(m.catalog_id,m.parcel_id)=(catalog,parcel)
   AND(context IS NULL OR(trading.crude_parcel_known(catalog,m.publication_order,context,include_current_xact) AND(as_of IS NULL OR m.effective_at<=as_of))))
  +(SELECT count(*) FROM trading.crude_parcel_governing_selections g WHERE(g.catalog_id,g.parcel_id)=(catalog,parcel)
   AND(context IS NULL OR(trading.crude_parcel_known(catalog,g.publication_order,context,include_current_xact) AND(as_of IS NULL OR g.effective_at<=as_of))))
  +(SELECT count(*) FROM trading.crude_parcel_allocation_plans p WHERE(p.catalog_id,p.parcel_id)=(catalog,parcel)
   AND(context IS NULL OR(trading.crude_parcel_known(catalog,p.publication_order,context,include_current_xact) AND(as_of IS NULL OR p.effective_at<=as_of))))
  +(SELECT count(*) FROM trading.crude_parcel_fulfillments f
    JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
    WHERE(a.catalog_id,a.parcel_id)=(catalog,parcel)
     AND(context IS NULL OR(trading.crude_parcel_known(catalog,f.publication_order,context,include_current_xact) AND(as_of IS NULL OR f.effective_at<=as_of))))
 )::integer-1)
$$;

CREATE FUNCTION trading.crude_parcel_latest_effective(catalog uuid,parcel uuid) RETURNS timestamptz
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT max(eff) FROM(
  SELECT effective_at eff FROM trading.crude_parcels WHERE(catalog_id,id)=(catalog,parcel)
  UNION ALL SELECT effective_at FROM trading.crude_parcel_stages WHERE(catalog_id,parcel_id)=(catalog,parcel)
  UNION ALL SELECT effective_at FROM trading.crude_parcel_splits WHERE(catalog_id,parent_parcel_id)=(catalog,parcel)
  UNION ALL SELECT effective_at FROM trading.crude_parcel_measurements WHERE(catalog_id,parcel_id)=(catalog,parcel)
  UNION ALL SELECT effective_at FROM trading.crude_parcel_governing_selections WHERE(catalog_id,parcel_id)=(catalog,parcel)
  UNION ALL SELECT effective_at FROM trading.crude_parcel_allocation_plans WHERE(catalog_id,parcel_id)=(catalog,parcel)
  UNION ALL SELECT f.effective_at FROM trading.crude_parcel_fulfillments f
   JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
   WHERE(a.catalog_id,a.parcel_id)=(catalog,parcel)
 )t
$$;

CREATE FUNCTION trading.crude_parcel_fact(command_kind text,canonical jsonb,requested_at timestamptz) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT(canonical-ARRAY['expectedStateVersion','expectedStageRevision','expectedPreviousMeasurementId','expectedGoverningRevision','expectedAllocationPlanId'])
  ||jsonb_build_object('commandKind',command_kind,'effectiveAt',to_char(requested_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
$$;

CREATE FUNCTION trading.crude_parcel_governing_quantities(
 catalog uuid,parcel uuid,context uuid DEFAULT NULL,as_of timestamptz DEFAULT NULL,include_current_xact boolean DEFAULT false
) RETURNS TABLE(
 supply_qty numeric,disposition_qty numeric,split_out numeric,supply_allocated numeric,disposition_allocated numeric,
 stage text,stage_id uuid,stage_revision integer,stage_pub integer,
 governing_id uuid,governing_revision integer,governing_pub integer,
 allocation_plan_id uuid,allocation_revision integer,allocation_kind text,allocation_pub integer
) LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE st trading.crude_parcel_stages;gv trading.crude_parcel_governing_selections;ap trading.crude_parcel_allocation_plans;
BEGIN
 SELECT s.* INTO st FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.parcel_id)=(catalog,parcel)
  AND(context IS NULL OR(trading.crude_parcel_known(catalog,s.publication_order,context,include_current_xact) AND s.effective_at<=as_of))
  ORDER BY s.revision DESC LIMIT 1;
 SELECT g.* INTO gv FROM trading.crude_parcel_governing_selections g WHERE(g.catalog_id,g.parcel_id)=(catalog,parcel)
  AND(context IS NULL OR(trading.crude_parcel_known(catalog,g.publication_order,context,include_current_xact) AND g.effective_at<=as_of))
  ORDER BY g.revision DESC LIMIT 1;
 SELECT p.* INTO ap FROM trading.crude_parcel_allocation_plans p WHERE(p.catalog_id,p.parcel_id)=(catalog,parcel)
  AND(context IS NULL OR(trading.crude_parcel_known(catalog,p.publication_order,context,include_current_xact) AND p.effective_at<=as_of))
  ORDER BY p.revision DESC LIMIT 1;
 IF st.id IS NULL OR gv.id IS NULL THEN RETURN;END IF;
 IF gv.supply_basis_kind='planned_schedule' THEN supply_qty=st.quantity;
 ELSE
  SELECT m.net_standard_volume INTO STRICT supply_qty FROM trading.crude_parcel_measurements m
   WHERE(m.catalog_id,m.parcel_id,m.id)=(catalog,parcel,gv.supply_measurement_id)
    AND(context IS NULL OR(trading.crude_parcel_known(catalog,m.publication_order,context,include_current_xact) AND m.effective_at<=as_of));
 END IF;
 IF gv.disposition_basis_kind='planned_schedule' THEN disposition_qty=st.quantity;
 ELSE
  SELECT m.net_standard_volume INTO STRICT disposition_qty FROM trading.crude_parcel_measurements m
   WHERE(m.catalog_id,m.parcel_id,m.id)=(catalog,parcel,gv.disposition_measurement_id)
    AND(context IS NULL OR(trading.crude_parcel_known(catalog,m.publication_order,context,include_current_xact) AND m.effective_at<=as_of));
 END IF;
 SELECT coalesce(sum(sp.quantity),0) INTO split_out FROM trading.crude_parcel_splits sp WHERE(sp.catalog_id,sp.parent_parcel_id)=(catalog,parcel)
  AND(context IS NULL OR(trading.crude_parcel_known(catalog,sp.publication_order,context,include_current_xact) AND sp.effective_at<=as_of));
 IF ap.id IS NOT NULL AND ap.kind='allocate' THEN
  SELECT coalesce(sum(a.quantity) FILTER(WHERE a.allocation_role='supply'),0),
   coalesce(sum(a.quantity) FILTER(WHERE a.allocation_role IN('sale','owned_inventory')),0)
   INTO supply_allocated,disposition_allocated
   FROM trading.crude_parcel_allocations a WHERE(a.catalog_id,a.plan_id)=(catalog,ap.id);
 ELSE
  supply_allocated=0;disposition_allocated=0;
 END IF;
 stage=st.stage;stage_id=st.id;stage_revision=st.revision;stage_pub=st.publication_order;
 governing_id=gv.id;governing_revision=gv.revision;governing_pub=gv.publication_order;
 allocation_plan_id=ap.id;allocation_revision=coalesce(ap.revision,0);allocation_kind=ap.kind;allocation_pub=ap.publication_order;
 RETURN NEXT;
END$$;

CREATE FUNCTION trading.crude_parcel_trade_visible(catalog uuid,trade uuid,rev integer,context uuid,as_of timestamptz)
RETURNS TABLE(
 trade_id uuid,revision integer,instrument_id uuid,direction integer,legal_entity_id uuid,legal_entity_revision integer,
 delivery_catalog_id uuid,delivery_revision_id uuid,commodity_code ref_data.code,grade_code ref_data.code,quantity_code ref_data.code,
 facility_code ref_data.code,custody_point_code ref_data.code,quantity numeric,effective_at timestamptz,trade_reference text
) LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT r.trade_id,r.revision,r.instrument_id,r.direction,r.legal_entity_id,r.legal_entity_revision,
  a.delivery_catalog_id,a.delivery_revision_id,a.commodity_code,a.grade_code,g.quantity_code,
  a.facility_code,a.custody_point_code,r.quantity,r.effective_at,
  coalesce((SELECT 'TR-'||lpad(tr.reference_number::text,6,'0') FROM trading.trade_references tr WHERE(tr.catalog_id,tr.trade_id)=(r.catalog_id,r.trade_id)),r.trade_id::text)
 FROM trading.crude_trade_revisions r
 JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
 JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
 JOIN ref_data.crude_grades g ON(g.catalog_id,g.revision_id,g.code)=(a.delivery_catalog_id,a.delivery_revision_id,a.grade_code)
 WHERE(r.catalog_id,r.trade_id,r.revision)=(catalog,trade,rev)
  AND trading.crude_parcel_known(catalog,r.publication_order,context,false) AND r.effective_at<=as_of
  AND security.market_fact_visible(a.catalog_id,a.revision_id,NULL)
  AND security.reference_access(a.reference_catalog_id,'ReadMarketData')
  AND security.reference_version_visible(a.reference_catalog_id,a.reference_revision_id)
  AND security.reference_access(a.delivery_catalog_id,'ReadMarketData')
  AND security.reference_version_visible(a.delivery_catalog_id,a.delivery_revision_id)
  AND(a.setup_id IS NULL OR security.crude_setup_visible(catalog,a.setup_id))
$$;

CREATE FUNCTION trading.crude_parcel_fulfilled_quantity(
 catalog uuid,trade uuid,rev integer,direction integer,context uuid DEFAULT NULL,
 as_of timestamptz DEFAULT NULL,include_current_xact boolean DEFAULT false
) RETURNS numeric LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(sum(a.quantity),0) FROM trading.crude_parcel_fulfillments f
 JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
 JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(f.catalog_id,f.native_event_id)
 JOIN (
  SELECT DISTINCT ON(p.parcel_id)p.id,p.kind FROM trading.crude_parcel_allocation_plans p
   WHERE p.catalog_id=catalog AND(context IS NULL OR
    (trading.crude_parcel_known(catalog,p.publication_order,context,include_current_xact) AND p.effective_at<=as_of))
   ORDER BY p.parcel_id,p.revision DESC
 )head ON head.id=a.plan_id AND head.kind='allocate'
 WHERE(a.catalog_id,a.trade_id,a.allocation_role)=(catalog,trade,CASE WHEN direction=1 THEN 'supply' ELSE 'sale' END)
  AND(direction=1 OR a.trade_revision=rev)
  AND(context IS NULL OR(
   trading.crude_parcel_known(catalog,f.publication_order,context,include_current_xact) AND f.effective_at<=as_of
   AND trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of))
$$;

-- Private admission called only by the parcel writer or native lifecycle writer.
-- Native facts/quantities passed here have been checked by their owning writer.
CREATE FUNCTION trading.crude_parcel_fulfill(
 catalog uuid,plan uuid,line_ordinal integer,native_event uuid,source_qty numeric,
 source_trade uuid,source_rev integer,source_receipt uuid,publication integer,at_time timestamptz,context uuid
) RETURNS void LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE a trading.crude_parcel_allocations;p trading.crude_parcels;h trading.crude_parcel_allocation_plans;
 e trading.crude_operational_events;linked_trade uuid;
BEGIN
 SELECT * INTO a FROM trading.crude_parcel_allocations l WHERE(l.catalog_id,l.plan_id,l.ordinal)=(catalog,plan,line_ordinal);
 IF NOT FOUND OR a.allocation_role='owned_inventory' OR a.quantity IS DISTINCT FROM source_qty
  OR(a.trade_id,a.trade_revision) IS DISTINCT FROM(source_trade,source_rev)
 THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
 SELECT * INTO STRICT p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,a.parcel_id);
 SELECT * INTO STRICT h FROM trading.crude_parcel_allocation_plans x
  WHERE(x.catalog_id,x.parcel_id)=(catalog,a.parcel_id) ORDER BY revision DESC LIMIT 1;
 SELECT * INTO STRICT e FROM trading.crude_operational_events x WHERE(x.catalog_id,x.id)=(catalog,native_event);
 IF h.id<>plan OR h.kind<>'allocate' OR greatest(h.effective_at,e.effective_at)>at_time
  OR NOT trading.crude_parcel_known(catalog,h.publication_order,context,true)
  OR NOT trading.crude_parcel_known(catalog,e.publication_order,context,true)
  OR trading.crude_parcel_latest_effective(catalog,p.id)>at_time
  OR trading.crude_parcel_state_version(catalog,p.id,NULL,NULL,true)<>trading.crude_parcel_state_version(catalog,p.id,context,NULL,true)
 THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
 IF security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 -- A handoff must not reveal or mutate a parcel whose other booked sources are denied.
 FOR linked_trade IN SELECT DISTINCT l.trade_id FROM trading.crude_parcel_allocations l
  WHERE(l.catalog_id,l.parcel_id)=(catalog,p.id) AND l.trade_id IS NOT NULL
 LOOP PERFORM security.require_crude_lifecycle(catalog,linked_trade,false);END LOOP;
 IF EXISTS(
  SELECT 1 FROM trading.crude_parcel_fulfillments f
  JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id,l.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
  WHERE(f.catalog_id,f.native_event_id,l.allocation_role)=(catalog,native_event,a.allocation_role)
   AND(l.parcel_id<>a.parcel_id OR l.plan_id=plan)
 ) THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
 INSERT INTO trading.crude_parcel_fulfillments VALUES(catalog,plan,line_ordinal,native_event,source_receipt,security.crude_parcel_authority(catalog,true),publication,at_time);
END$$;

CREATE FUNCTION trading.crude_parcel_adopt_event(
 catalog uuid,plan uuid,line_ordinal integer,native_event uuid,publication integer,at_time timestamptz,context uuid
) RETURNS void LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE a trading.crude_parcel_allocations;r trading.crude_receipts;i trading.crude_inventory_allocations;
BEGIN
 SELECT * INTO STRICT a FROM trading.crude_parcel_allocations l WHERE(l.catalog_id,l.plan_id,l.ordinal)=(catalog,plan,line_ordinal);
 SELECT * INTO r FROM trading.crude_receipts x WHERE(x.catalog_id,x.id)=(catalog,native_event);
 IF FOUND THEN
  IF EXISTS(SELECT 1 FROM trading.crude_receipts x WHERE(x.catalog_id,x.previous_id)=(catalog,r.id))
  THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
  PERFORM security.require_crude_lifecycle(catalog,r.trade_id,false);
  PERFORM trading.crude_parcel_fulfill(catalog,plan,line_ordinal,native_event,r.quantity,
   CASE WHEN a.allocation_role='supply' THEN r.trade_id ELSE r.sale_trade_id END,
   CASE WHEN a.allocation_role='supply' THEN (SELECT e.trade_revision FROM trading.crude_operational_events e WHERE(e.catalog_id,e.id)=(catalog,r.id)) ELSE r.sale_revision END,
   r.id,publication,at_time,context);
 ELSE
  SELECT * INTO i FROM trading.crude_inventory_allocations x WHERE(x.catalog_id,x.id)=(catalog,native_event);
  IF NOT FOUND OR a.allocation_role<>'sale' THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
  PERFORM security.require_crude_lifecycle(catalog,i.trade_id,false);
  PERFORM trading.crude_parcel_fulfill(catalog,plan,line_ordinal,native_event,i.quantity,i.sale_trade_id,i.sale_revision,i.receipt_id,publication,at_time,context);
 END IF;
END$$;

CREATE FUNCTION trading.crude_parcel_handoff(catalog uuid,event uuid,body jsonb,context uuid) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE item jsonb;a trading.crude_parcel_allocations;e trading.crude_operational_events;
BEGIN
 IF NOT body?'parcelAllocations' THEN RETURN;END IF;
 IF jsonb_typeof(body->'parcelAllocations')<>'array' OR jsonb_array_length(body->'parcelAllocations') NOT BETWEEN 1 AND 2
 THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
 SELECT * INTO STRICT e FROM trading.crude_operational_events x WHERE(x.catalog_id,x.id)=(catalog,event);
 IF e.kind NOT IN('receipt','allocation') THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
 FOR item IN SELECT value FROM jsonb_array_elements(body->'parcelAllocations') LOOP
  PERFORM trading.crude_parcel_require_keys(item,ARRAY['planId','ordinal']);
  SELECT * INTO a FROM trading.crude_parcel_allocations l
   WHERE(l.catalog_id,l.plan_id,l.ordinal)=(catalog,(item->>'planId')::uuid,(item->>'ordinal')::integer);
  IF NOT FOUND OR(e.kind='allocation' AND a.allocation_role<>'sale') THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
  PERFORM trading.crude_parcel_fulfill(catalog,a.plan_id,a.ordinal,event,(body->>'quantity')::numeric,
   CASE WHEN a.allocation_role='supply' THEN e.trade_id ELSE (body->>'saleTradeId')::uuid END,
   CASE WHEN a.allocation_role='supply' THEN e.trade_revision ELSE (body->>'saleRevision')::integer END,
   CASE WHEN e.kind='receipt' THEN e.id ELSE (body->>'receiptId')::uuid END,
   e.publication_order,e.effective_at,context);
 END LOOP;
END$$;

-- Called after all plan links exist, including in previews, then rechecked at commit.
CREATE FUNCTION trading.crude_parcel_require_fulfillment_lineage(catalog uuid,plan uuid) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
BEGIN
 IF EXISTS(
  SELECT 1 FROM trading.crude_parcel_fulfillments f
  JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
  WHERE(f.catalog_id,f.plan_id,a.allocation_role)=(catalog,plan,'sale') AND NOT EXISTS(
   SELECT 1 FROM trading.crude_parcel_fulfillments supply
   JOIN trading.crude_parcel_allocations source ON(source.catalog_id,source.plan_id,source.ordinal)=(supply.catalog_id,supply.plan_id,supply.ordinal)
   WHERE(source.catalog_id,source.parcel_id,source.allocation_role,supply.native_event_id)=(catalog,a.parcel_id,'supply',f.source_receipt_id)
  )
 ) THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
END$$;

CREATE FUNCTION trading.crude_parcel_fulfillment_commit() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE a trading.crude_parcel_allocations;p trading.crude_parcels;linked_trade uuid;
BEGIN
 PERFORM security.require_crude_parcel_commit(NEW.catalog_id,true,NEW.authority_until);
 SELECT * INTO STRICT a FROM trading.crude_parcel_allocations l
  WHERE(l.catalog_id,l.plan_id,l.ordinal)=(NEW.catalog_id,NEW.plan_id,NEW.ordinal);
 SELECT * INTO STRICT p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(a.catalog_id,a.parcel_id);
 IF security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 FOR linked_trade IN SELECT DISTINCT l.trade_id FROM trading.crude_parcel_allocations l
  WHERE(l.catalog_id,l.parcel_id)=(a.catalog_id,a.parcel_id) AND l.trade_id IS NOT NULL
 LOOP PERFORM security.require_crude_lifecycle(a.catalog_id,linked_trade,false);END LOOP;
 PERFORM trading.crude_parcel_require_fulfillment_lineage(NEW.catalog_id,NEW.plan_id);
 RETURN NULL;
END$$;
CREATE CONSTRAINT TRIGGER crude_parcel_fulfillment_commit AFTER INSERT ON trading.crude_parcel_fulfillments
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION trading.crude_parcel_fulfillment_commit();

CREATE FUNCTION trading.crude_parcel_trade_other_allocated(
 catalog uuid,trade uuid,rev integer,direction integer,exclude_parcel uuid,
 context uuid DEFAULT NULL,as_of timestamptz DEFAULT NULL,include_current_xact boolean DEFAULT false,
 fail_on_denied boolean DEFAULT true
) RETURNS numeric LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE parcel_used numeric=0;legacy_used numeric=0;
BEGIN
 IF context IS NOT NULL AND EXISTS(
  SELECT 1 FROM trading.crude_parcel_allocations a
  JOIN(
   SELECT DISTINCT ON(p.parcel_id)p.id,p.parcel_id,p.kind FROM trading.crude_parcel_allocation_plans p
    WHERE p.catalog_id=catalog AND p.parcel_id IS DISTINCT FROM exclude_parcel
     AND trading.crude_parcel_known(catalog,p.publication_order,context,include_current_xact) AND p.effective_at<=as_of
    ORDER BY p.parcel_id,p.revision DESC
  )heads ON heads.id=a.plan_id AND heads.kind='allocate'
  JOIN trading.crude_parcels op ON(op.catalog_id,op.id)=(catalog,heads.parcel_id)
  WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(catalog,trade,rev,CASE WHEN direction=1 THEN 'supply' ELSE 'sale' END)
   AND(security.reference_access(op.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(op.delivery_reference_catalog_id,op.delivery_reference_revision_id) IS NOT TRUE)
 ) THEN
  IF fail_on_denied THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
  RETURN NULL;
 END IF;

 SELECT coalesce(sum(a.quantity),0) INTO parcel_used
  FROM trading.crude_parcel_allocations a
  JOIN(
   SELECT DISTINCT ON(p.parcel_id)p.id,p.kind FROM trading.crude_parcel_allocation_plans p
    WHERE p.catalog_id=catalog AND p.parcel_id IS DISTINCT FROM exclude_parcel
     AND(context IS NULL OR(trading.crude_parcel_known(catalog,p.publication_order,context,include_current_xact) AND p.effective_at<=as_of))
    ORDER BY p.parcel_id,p.revision DESC
  )heads ON heads.id=a.plan_id AND heads.kind='allocate'
  WHERE(a.catalog_id,a.trade_id,a.trade_revision,a.allocation_role)=(catalog,trade,rev,CASE WHEN direction=1 THEN 'supply' ELSE 'sale' END);

 IF direction=1 THEN
  SELECT coalesce(sum(r.quantity),0) INTO legacy_used
   FROM trading.crude_receipts r JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
   WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
    AND(context IS NULL OR(trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of))
    AND NOT EXISTS(
     SELECT 1 FROM trading.crude_receipts newer JOIN trading.crude_operational_events ne ON(ne.catalog_id,ne.id)=(newer.catalog_id,newer.id)
      WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id)
       AND(context IS NULL OR(trading.crude_parcel_known(catalog,ne.publication_order,context,include_current_xact) AND ne.effective_at<=as_of))
    );
 ELSE
  IF context IS NOT NULL AND (EXISTS(
   SELECT 1 FROM trading.crude_receipts r JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
    WHERE(r.catalog_id,r.sale_trade_id,r.sale_revision)=(catalog,trade,rev)
     AND trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of
     AND NOT EXISTS(
      SELECT 1 FROM trading.crude_receipts newer JOIN trading.crude_operational_events ne ON(ne.catalog_id,ne.id)=(newer.catalog_id,newer.id)
       WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id)
        AND trading.crude_parcel_known(catalog,ne.publication_order,context,include_current_xact) AND ne.effective_at<=as_of
     )
     AND NOT EXISTS(
      SELECT 1 FROM trading.crude_trade_revisions pr WHERE(pr.catalog_id,pr.trade_id)=(catalog,r.trade_id)
       AND EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,pr.trade_id,pr.revision,context,as_of))
     )
  ) OR EXISTS(
   SELECT 1 FROM trading.crude_inventory_allocations ia JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
    WHERE(ia.catalog_id,ia.sale_trade_id,ia.sale_revision)=(catalog,trade,rev)
     AND trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of
     AND NOT EXISTS(
      SELECT 1 FROM trading.crude_trade_revisions pr WHERE(pr.catalog_id,pr.trade_id)=(catalog,ia.trade_id)
       AND EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,pr.trade_id,pr.revision,context,as_of))
     )
  )) THEN
   IF fail_on_denied THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
   RETURN NULL;
  END IF;

  SELECT coalesce(sum(r.quantity),0) INTO legacy_used
   FROM trading.crude_receipts r JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
   WHERE(r.catalog_id,r.sale_trade_id,r.sale_revision)=(catalog,trade,rev)
    AND(context IS NULL OR(trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of))
    AND NOT EXISTS(
     SELECT 1 FROM trading.crude_receipts newer JOIN trading.crude_operational_events ne ON(ne.catalog_id,ne.id)=(newer.catalog_id,newer.id)
      WHERE(newer.catalog_id,newer.previous_id)=(r.catalog_id,r.id)
       AND(context IS NULL OR(trading.crude_parcel_known(catalog,ne.publication_order,context,include_current_xact) AND ne.effective_at<=as_of))
    );
  legacy_used=legacy_used+coalesce((
   SELECT sum(ia.quantity) FROM trading.crude_inventory_allocations ia
    JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
    WHERE(ia.catalog_id,ia.sale_trade_id,ia.sale_revision)=(catalog,trade,rev)
     AND(context IS NULL OR(trading.crude_parcel_known(catalog,e.publication_order,context,include_current_xact) AND e.effective_at<=as_of))
  ),0);
 END IF;
 RETURN parcel_used+legacy_used-trading.crude_parcel_fulfilled_quantity(catalog,trade,rev,direction,context,as_of,include_current_xact);
END$$;

-- Reference choices for creating and splitting parcels in the bound context.
CREATE FUNCTION trading.crude_parcel_native_events(catalog uuid,trade uuid,rev integer,direction integer,context uuid,as_of timestamptz)
RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',e.id,'kind',e.kind,'businessKey',e.business_key,'quantity',trim_scale(v.quantity)::text)
  ORDER BY e.effective_at,e.version),'[]') FROM(
  SELECT r.id,r.trade_id,r.quantity FROM trading.crude_receipts r
   WHERE r.catalog_id=catalog AND((direction=1 AND r.trade_id=trade) OR(direction=-1 AND(r.sale_trade_id,r.sale_revision)=(trade,rev)))
    AND NOT EXISTS(SELECT 1 FROM trading.crude_receipts n JOIN trading.crude_operational_events ne ON(ne.catalog_id,ne.id)=(n.catalog_id,n.id)
     WHERE(n.catalog_id,n.previous_id)=(catalog,r.id) AND trading.crude_parcel_known(catalog,ne.publication_order,context,false) AND ne.effective_at<=as_of)
  UNION ALL SELECT a.id,a.trade_id,a.quantity FROM trading.crude_inventory_allocations a
   WHERE(a.catalog_id,a.sale_trade_id,a.sale_revision)=(catalog,trade,rev) AND direction=-1
 )v JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(catalog,v.id)
 WHERE trading.crude_parcel_known(catalog,e.publication_order,context,false) AND e.effective_at<=as_of
  AND EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,v.trade_id,e.trade_revision,context,as_of))
$$;

CREATE FUNCTION security.crude_parcel_native_choices(catalog uuid,trade uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;result jsonb;deadline timestamptz;
BEGIN
 deadline=security.crude_parcel_authority(catalog,false);
 PERFORM security.require_crude_lifecycle(catalog,trade,false);
 bound=trading.crude_parcel_bound(catalog);
 SELECT coalesce(jsonb_agg(jsonb_build_object('planId',a.plan_id,'ordinal',a.ordinal,'parcelKey',p.parcel_key,
  'role',a.allocation_role,'tradeId',a.trade_id,'tradeRevision',a.trade_revision,'quantity',trim_scale(a.quantity)::text)
  ORDER BY p.parcel_key,a.ordinal),'[]') INTO result
 FROM trading.crude_parcel_allocations a JOIN trading.crude_parcels p ON(p.catalog_id,p.id)=(a.catalog_id,a.parcel_id)
 JOIN(
  SELECT DISTINCT ON(h.parcel_id)h.id,h.kind FROM trading.crude_parcel_allocation_plans h WHERE h.catalog_id=catalog
   AND trading.crude_parcel_known(catalog,h.publication_order,bound.market_context_id,false) AND h.effective_at<=bound.trading_as_of
   ORDER BY h.parcel_id,h.revision DESC
 )head ON head.id=a.plan_id AND head.kind='allocate'
 WHERE a.catalog_id=catalog AND a.allocation_role IN('supply','sale')
  AND((a.allocation_role='supply' AND a.trade_id=trade) OR(a.allocation_role='sale' AND EXISTS(
   SELECT 1 FROM trading.crude_parcel_allocations supply WHERE(supply.catalog_id,supply.plan_id,supply.allocation_role,supply.trade_id)=(catalog,a.plan_id,'supply',trade))))
  AND security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS TRUE
  AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_fulfillments f WHERE(f.catalog_id,f.plan_id,f.ordinal)=(a.catalog_id,a.plan_id,a.ordinal)
   AND trading.crude_parcel_known(catalog,f.publication_order,bound.market_context_id,false) AND f.effective_at<=bound.trading_as_of)
  AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_allocations l
   JOIN trading.crude_parcel_allocation_plans history ON(history.catalog_id,history.id)=(l.catalog_id,l.plan_id)
   WHERE(l.catalog_id,l.parcel_id)=(catalog,a.parcel_id) AND l.trade_id IS NOT NULL
    AND trading.crude_parcel_known(catalog,history.publication_order,bound.market_context_id,false)
    AND history.effective_at<=bound.trading_as_of
    AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,bound.market_context_id,bound.trading_as_of)));
 PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
 RETURN result;
END$$;

CREATE FUNCTION security.crude_parcel_choices(catalog uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;entities jsonb;points jsonb;
BEGIN
 deadline=security.crude_parcel_authority(catalog,false);
 bound=trading.crude_parcel_bound(catalog);
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',e.id,'revision',e.revision,'name',e.name) ORDER BY e.name,e.id),'[]') INTO entities
  FROM(
   SELECT DISTINCT ON(le.id)le.id,le.revision,le.name
    FROM trading.legal_entities le
    WHERE le.catalog_id=catalog
     AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false)
     AND le.effective_at<=bound.trading_as_of
    ORDER BY le.id,le.revision DESC
  )e;
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'deliveryReferenceCatalogId',dp.catalog_id,
  'deliveryReferenceRevisionId',dp.revision_id,
  'commodityCode',dp.commodity_code,
  'gradeCode',dp.grade_code,
  'gradeName',g.name,
  'quantityCode',g.quantity_code,
  'unitCode',qs.unit_code,
  'unitSymbol',u.symbol,
  'facilityCode',dp.facility_code,
  'facilityName',fl.name,
  'custodyPointCode',dp.custody_point_code,
  'custodyPointName',cl.name
 ) ORDER BY g.name,fl.name,cl.name,dp.catalog_id,dp.revision_id),'[]') INTO points
  FROM ref_data.crude_delivery_points dp
  JOIN ref_data.crude_grades g ON(g.catalog_id,g.revision_id,g.code)=(dp.catalog_id,dp.revision_id,dp.grade_code)
  JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(g.catalog_id,g.revision_id,g.quantity_code)
  JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
  JOIN ref_data.locations fl ON(fl.catalog_id,fl.revision_id,fl.code)=(dp.catalog_id,dp.revision_id,dp.facility_code)
  JOIN ref_data.locations cl ON(cl.catalog_id,cl.revision_id,cl.code)=(dp.catalog_id,dp.revision_id,dp.custody_point_code)
  WHERE security.reference_access(dp.catalog_id,'ReadMarketData')
   AND security.reference_version_visible(dp.catalog_id,dp.revision_id);
 PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
 RETURN jsonb_build_object('legalEntities',entities,'deliveryPoints',points,'authorityUntil',deadline);
END$$;

-- Paged filterable directory of visible parcels in the bound context.
CREATE FUNCTION security.crude_parcel_directory(
 catalog uuid,search text DEFAULT NULL,filter_mode text DEFAULT NULL,filter_stage text DEFAULT NULL,page integer DEFAULT 1,page_size integer DEFAULT 50
) RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;bound security.request_contexts;q text;total integer;rows jsonb;offset_rows integer;
BEGIN
 deadline=security.crude_parcel_authority(catalog,false);
 bound=trading.crude_parcel_bound(catalog);
 IF page IS NULL OR page<1 OR page>10000 OR page_size IS NULL OR page_size<1 OR page_size>200
  OR(search IS NOT NULL AND length(search)>200)
  OR(filter_mode IS NOT NULL AND filter_mode NOT IN('marine_vessel','inland_barge','pipeline','rail','truck','tank_transfer'))
  OR(filter_stage IS NOT NULL AND filter_stage NOT IN('planned','nominated','scheduled','in_transit','actualized','cancelled'))
 THEN RAISE EXCEPTION 'crude_parcel_input';END IF;
 q=CASE WHEN search IS NULL OR btrim(search)='' THEN NULL ELSE lower(btrim(search)) END;
 offset_rows=(page-1)*page_size;
 WITH visible AS(
  SELECT p.*,
   pp.parcel_key AS parent_parcel_key,
   le.name AS legal_entity_name,
   g.name AS grade_name,
   u.symbol AS unit_symbol,
   fl_o.name AS origin_facility_name,
   cl_o.name AS origin_point_name,
   fl_d.name AS destination_facility_name,
   cl_d.name AS destination_point_name,
   st.id AS stage_id,st.revision AS stage_revision,st.stage,st.lifting_from,st.lifting_to,st.quantity AS planned_quantity,st.carrier_reference,
   gq.supply_qty,gq.disposition_qty,gq.split_out,gq.supply_allocated,gq.disposition_allocated,
   trading.crude_parcel_state_version(catalog,p.id,bound.market_context_id,bound.trading_as_of,false) AS state_version
  FROM trading.crude_parcels p
  LEFT JOIN trading.crude_parcels pp ON(pp.catalog_id,pp.id)=(p.catalog_id,p.parent_parcel_id)
   AND trading.crude_parcel_known(catalog,pp.publication_order,bound.market_context_id,false) AND pp.effective_at<=bound.trading_as_of
  JOIN trading.legal_entities le ON(le.catalog_id,le.id,le.revision)=(p.catalog_id,p.legal_entity_id,p.legal_entity_revision)
   AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false) AND le.effective_at<=bound.trading_as_of
  JOIN ref_data.crude_grades g ON(g.catalog_id,g.revision_id,g.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.grade_code)
  JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.quantity_code)
  JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(qs.catalog_id,qs.revision_id,qs.unit_code)
  JOIN ref_data.locations fl_o ON(fl_o.catalog_id,fl_o.revision_id,fl_o.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.origin_facility_code)
  JOIN ref_data.locations cl_o ON(cl_o.catalog_id,cl_o.revision_id,cl_o.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.origin_custody_point_code)
  JOIN ref_data.locations fl_d ON(fl_d.catalog_id,fl_d.revision_id,fl_d.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.destination_facility_code)
  JOIN ref_data.locations cl_d ON(cl_d.catalog_id,cl_d.revision_id,cl_d.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.destination_custody_point_code)
  JOIN LATERAL(
   SELECT s.* FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.parcel_id)=(p.catalog_id,p.id)
    AND trading.crude_parcel_known(catalog,s.publication_order,bound.market_context_id,false) AND s.effective_at<=bound.trading_as_of
    ORDER BY s.revision DESC LIMIT 1
  )st ON true
  JOIN LATERAL trading.crude_parcel_governing_quantities(catalog,p.id,bound.market_context_id,bound.trading_as_of,false) gq ON true
  WHERE p.catalog_id=catalog
   AND trading.crude_parcel_known(catalog,p.publication_order,bound.market_context_id,false) AND p.effective_at<=bound.trading_as_of
   AND security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id)
   AND NOT EXISTS(
    SELECT 1 FROM trading.crude_parcel_allocation_plans ap
     JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
     WHERE(ap.catalog_id,ap.parcel_id)=(p.catalog_id,p.id) AND l.trade_id IS NOT NULL
      AND trading.crude_parcel_known(catalog,ap.publication_order,bound.market_context_id,false) AND ap.effective_at<=bound.trading_as_of
      AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,bound.market_context_id,bound.trading_as_of))
   )
   AND(filter_mode IS NULL OR p.transport_mode=filter_mode)
   AND(filter_stage IS NULL OR st.stage=filter_stage)
   AND(q IS NULL OR strpos(lower(p.parcel_key),q)>0 OR strpos(lower(st.carrier_reference),q)>0
    OR strpos(lower(g.name),q)>0 OR strpos(lower(cl_o.name),q)>0 OR strpos(lower(cl_d.name),q)>0)
 )
 SELECT count(*)::integer,coalesce((
  SELECT jsonb_agg(jsonb_build_object(
   'id',v.id,'parcelKey',v.parcel_key,'parentParcelId',v.parent_parcel_id,'parentParcelKey',v.parent_parcel_key,
   'transportMode',v.transport_mode,'legalEntityId',v.legal_entity_id,'legalEntityName',v.legal_entity_name,
   'gradeCode',v.grade_code,'gradeName',v.grade_name,'quantityCode',v.quantity_code,'unitSymbol',v.unit_symbol,
   'originFacility',v.origin_facility_name,'originPoint',v.origin_point_name,
   'destinationFacility',v.destination_facility_name,'destinationPoint',v.destination_point_name,
   'stage',v.stage,'liftingFrom',v.lifting_from,'liftingTo',v.lifting_to,'carrierReference',v.carrier_reference,
   'plannedQuantity',trim_scale(v.planned_quantity)::text,'supplyGoverningQuantity',trim_scale(v.supply_qty)::text,
   'dispositionGoverningQuantity',trim_scale(v.disposition_qty)::text,'splitOutQuantity',trim_scale(v.split_out)::text,
   'supplyAllocated',trim_scale(v.supply_allocated)::text,'dispositionAllocated',trim_scale(v.disposition_allocated)::text,
   'stateVersion',v.state_version,'effectiveAt',v.effective_at
  )) FROM(SELECT * FROM visible ORDER BY lifting_from DESC,parcel_key ASC LIMIT page_size OFFSET offset_rows)v
 ),'[]') INTO total,rows FROM visible;
 PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
 RETURN jsonb_build_object('totalCount',total,'page',page,'pageSize',page_size,'hasMore',(offset_rows+page_size)<total,'parcels',rows,'authorityUntil',deadline);
END$$;

-- Private snapshot assembly (revoked from PUBLIC and openetrm_runtime).
-- Only security.read_crude_parcel (with include_current_xact=false) and
-- security.record_crude_parcel_command (inside a rolled-back context subtransaction
-- after write authority checks) invoke this helper.
CREATE FUNCTION trading.read_crude_parcel_snapshot(catalog uuid,parcel uuid,include_current_xact boolean DEFAULT false) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;p trading.crude_parcels;
 ctx_known_at timestamptz;parent_key text;entity_name text;
 grade_row ref_data.crude_grades;qty_row ref_data.quantity_specifications;unit_row ref_data.units;
 orig_fac_name text;orig_pt_name text;dest_fac_name text;dest_pt_name text;
 stages jsonb;splits jsonb;children jsonb;measurements jsonb;governing jsonb;plans jsonb;trades jsonb;
 state_ver integer;known_all_eff_ver integer;
BEGIN
 bound=trading.crude_parcel_bound(catalog);
 SELECT t.known_at INTO STRICT ctx_known_at FROM security.operation_knowledge t WHERE(t.catalog_id,t.id)=(catalog,bound.market_context_id);
 SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,x.publication_order,bound.market_context_id,include_current_xact)
  AND x.effective_at<=bound.trading_as_of;
 IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_source';END IF;
 IF security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 SELECT pp.parcel_key INTO parent_key FROM trading.crude_parcels pp WHERE(pp.catalog_id,pp.id)=(catalog,p.parent_parcel_id)
  AND trading.crude_parcel_known(catalog,pp.publication_order,bound.market_context_id,include_current_xact)
  AND pp.effective_at<=bound.trading_as_of;
 SELECT le.name INTO STRICT entity_name FROM trading.legal_entities le WHERE(le.catalog_id,le.id,le.revision)=(catalog,p.legal_entity_id,p.legal_entity_revision)
  AND trading.crude_parcel_known(catalog,le.publication_order,bound.market_context_id,false)
  AND le.effective_at<=bound.trading_as_of;
 SELECT * INTO STRICT grade_row FROM ref_data.crude_grades g WHERE(g.catalog_id,g.revision_id,g.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.grade_code);
 SELECT * INTO STRICT qty_row FROM ref_data.quantity_specifications q WHERE(q.catalog_id,q.revision_id,q.code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.quantity_code);
 SELECT * INTO STRICT unit_row FROM ref_data.units u WHERE(u.catalog_id,u.revision_id,u.code)=(qty_row.catalog_id,qty_row.revision_id,qty_row.unit_code);
 SELECT name INTO STRICT orig_fac_name FROM ref_data.locations WHERE(catalog_id,revision_id,code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.origin_facility_code);
 SELECT name INTO STRICT orig_pt_name FROM ref_data.locations WHERE(catalog_id,revision_id,code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.origin_custody_point_code);
 SELECT name INTO STRICT dest_fac_name FROM ref_data.locations WHERE(catalog_id,revision_id,code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.destination_facility_code);
 SELECT name INTO STRICT dest_pt_name FROM ref_data.locations WHERE(catalog_id,revision_id,code)=(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.destination_custody_point_code);

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',s.id,'revision',s.revision,'previousId',s.previous_id,'stage',s.stage,
  'liftingFrom',s.lifting_from,'liftingTo',s.lifting_to,'quantity',trim_scale(s.quantity)::text,
  'carrierReference',s.carrier_reference,'discrepancyTolerancePercent',CASE WHEN s.discrepancy_tolerance_percent IS NULL THEN NULL ELSE trim_scale(s.discrepancy_tolerance_percent)::text END,
  'effectiveAt',s.effective_at,'evidence',s.evidence
 ) ORDER BY s.revision),'[]') INTO stages
 FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,s.publication_order,bound.market_context_id,include_current_xact) AND s.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',sp.id,'parentStageId',sp.parent_stage_id,'childParcelId',sp.child_parcel_id,'childParcelKey',cp.parcel_key,
  'quantity',trim_scale(sp.quantity)::text,'effectiveAt',sp.effective_at,'evidence',sp.evidence
 ) ORDER BY sp.effective_at,sp.publication_order,sp.id),'[]') INTO splits
 FROM trading.crude_parcel_splits sp
 JOIN trading.crude_parcels cp ON(cp.catalog_id,cp.id)=(sp.catalog_id,sp.child_parcel_id)
  AND trading.crude_parcel_known(catalog,cp.publication_order,bound.market_context_id,include_current_xact) AND cp.effective_at<=bound.trading_as_of
 WHERE(sp.catalog_id,sp.parent_parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,sp.publication_order,bound.market_context_id,include_current_xact) AND sp.effective_at<=bound.trading_as_of;
 children=splits;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',m.id,'role',m.role,'ticketKey',m.ticket_key,'revision',m.revision,'previousId',m.previous_id,
  'method',m.method,'observedAt',m.observed_at,'commodityGroup',m.commodity_group,
  'grossObservedVolume',CASE WHEN m.gross_observed_volume IS NULL THEN NULL ELSE trim_scale(m.gross_observed_volume)::text END,
  'observedTemperature',CASE WHEN m.observed_temperature IS NULL THEN NULL ELSE trim_scale(m.observed_temperature)::text END,
  'temperatureScale',m.temperature_scale,
  'gaugePressurePsi',CASE WHEN m.gauge_pressure_psi IS NULL THEN NULL ELSE trim_scale(m.gauge_pressure_psi)::text END,
  'densityBasis',m.density_basis,
  'densityInput',CASE WHEN m.density_input IS NULL THEN NULL ELSE trim_scale(m.density_input)::text END,
  'glassHydrometerCorrection',m.glass_hydrometer,
  'bswPercent',CASE WHEN m.bsw_percent IS NULL THEN NULL ELSE trim_scale(m.bsw_percent)::text END,
  'meterFactor',CASE WHEN m.meter_factor IS NULL THEN NULL ELSE trim_scale(m.meter_factor)::text END,
  'vcfDecimalPlaces',m.vcf_decimal_places,'volumeDecimalPlaces',m.volume_decimal_places,
  'obqRobVolume',CASE WHEN m.obq_rob_volume IS NULL THEN NULL ELSE trim_scale(m.obq_rob_volume)::text END,
  'density60',CASE WHEN m.computed_density_60 IS NULL THEN NULL ELSE trim_scale(m.computed_density_60)::text END,
  'api60',CASE WHEN m.computed_api_60 IS NULL THEN NULL ELSE trim_scale(m.computed_api_60)::text END,
  'ctl',CASE WHEN m.computed_ctl IS NULL THEN NULL ELSE trim_scale(m.computed_ctl)::text END,
  'cpl',CASE WHEN m.computed_cpl IS NULL THEN NULL ELSE trim_scale(m.computed_cpl)::text END,
  'vcf',CASE WHEN m.computed_vcf IS NULL THEN NULL ELSE trim_scale(m.computed_vcf)::text END,
  'grossStandardVolume',CASE WHEN m.gross_standard_volume IS NULL THEN NULL ELSE trim_scale(m.gross_standard_volume)::text END,
  'netStandardVolume',trim_scale(m.net_standard_volume)::text,
  'effectiveAt',m.effective_at,'evidence',m.evidence
 ) ORDER BY m.role,m.ticket_key,m.revision),'[]') INTO measurements
 FROM trading.crude_parcel_measurements m WHERE(m.catalog_id,m.parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,m.publication_order,bound.market_context_id,include_current_xact) AND m.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',g.id,'revision',g.revision,'previousId',g.previous_id,
  'supplyBasisKind',g.supply_basis_kind,'supplyMeasurementId',g.supply_measurement_id,
  'dispositionBasisKind',g.disposition_basis_kind,'dispositionMeasurementId',g.disposition_measurement_id,
  'effectiveAt',g.effective_at,'evidence',g.evidence
 ) ORDER BY g.revision),'[]') INTO governing
 FROM trading.crude_parcel_governing_selections g WHERE(g.catalog_id,g.parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,g.publication_order,bound.market_context_id,include_current_xact) AND g.effective_at<=bound.trading_as_of;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'id',ap.id,'revision',ap.revision,'previousId',ap.previous_id,'kind',ap.kind,
  'effectiveAt',ap.effective_at,'evidence',ap.evidence,
  'lines',coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'ordinal',l.ordinal,'role',l.allocation_role,'custodySide',l.custody_side,
    'tradeId',l.trade_id,'tradeRevision',l.trade_revision,
    'tradeReference',CASE WHEN l.trade_id IS NULL THEN NULL ELSE coalesce((SELECT 'TR-'||lpad(tr.reference_number::text,6,'0') FROM trading.trade_references tr WHERE(tr.catalog_id,tr.trade_id)=(l.catalog_id,l.trade_id)),l.trade_id::text) END,
    'quantity',trim_scale(l.quantity)::text,
    'nativeEventId',(SELECT f.native_event_id FROM trading.crude_parcel_fulfillments f
      WHERE(f.catalog_id,f.plan_id,f.ordinal)=(l.catalog_id,l.plan_id,l.ordinal)
       AND trading.crude_parcel_known(catalog,f.publication_order,bound.market_context_id,include_current_xact) AND f.effective_at<=bound.trading_as_of)
   ) ORDER BY l.ordinal) FROM trading.crude_parcel_allocations l WHERE(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
  ),'[]')
 ) ORDER BY ap.revision),'[]') INTO plans
 FROM trading.crude_parcel_allocation_plans ap WHERE(ap.catalog_id,ap.parcel_id)=(catalog,parcel)
  AND trading.crude_parcel_known(catalog,ap.publication_order,bound.market_context_id,include_current_xact) AND ap.effective_at<=bound.trading_as_of;

 -- Verify every trade referenced by any visible allocation plan is currently authorized and visible.
 IF EXISTS(
  SELECT 1 FROM trading.crude_parcel_allocation_plans ap
   JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
   WHERE(ap.catalog_id,ap.parcel_id)=(catalog,parcel) AND l.trade_id IS NOT NULL
    AND trading.crude_parcel_known(catalog,ap.publication_order,bound.market_context_id,include_current_xact) AND ap.effective_at<=bound.trading_as_of
    AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,bound.market_context_id,bound.trading_as_of))
 ) THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;

 -- Compatible latest visible trades plus any non-head trade revisions pinned by visible allocation plans (M2).
 WITH latest_trades AS(
  SELECT DISTINCT ON(r.trade_id)r.trade_id,r.revision
   FROM trading.crude_trade_revisions r
   WHERE r.catalog_id=catalog
    AND(r.legal_entity_id,r.legal_entity_revision)=(p.legal_entity_id,p.legal_entity_revision)
    AND trading.crude_parcel_known(catalog,r.publication_order,bound.market_context_id,false) AND r.effective_at<=bound.trading_as_of
   ORDER BY r.trade_id,r.revision DESC
 ),
 pinned_trades AS(
  SELECT DISTINCT l.trade_id,l.trade_revision AS revision
   FROM trading.crude_parcel_allocation_plans ap
   JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
   WHERE(ap.catalog_id,ap.parcel_id)=(catalog,parcel) AND l.trade_id IS NOT NULL
    AND trading.crude_parcel_known(catalog,ap.publication_order,bound.market_context_id,include_current_xact) AND ap.effective_at<=bound.trading_as_of
 ),
 candidate_trades AS(
  SELECT trade_id,revision,bool_or(is_latest) AS is_latest,bool_or(is_pinned) AS is_pinned FROM(
   SELECT trade_id,revision,true AS is_latest,false AS is_pinned FROM latest_trades
   UNION ALL
   SELECT trade_id,revision,false AS is_latest,true AS is_pinned FROM pinned_trades
  )u GROUP BY trade_id,revision
 ),
 resolved AS(
  SELECT tv.*,ct.is_latest,
   trading.crude_parcel_trade_other_allocated(catalog,tv.trade_id,tv.revision,tv.direction,parcel,bound.market_context_id,bound.trading_as_of,include_current_xact,ct.is_pinned) AS other_allocated
  FROM candidate_trades ct
  CROSS JOIN LATERAL trading.crude_parcel_trade_visible(catalog,ct.trade_id,ct.revision,bound.market_context_id,bound.trading_as_of) tv
  WHERE(tv.delivery_catalog_id,tv.delivery_revision_id,tv.commodity_code,tv.grade_code,tv.quantity_code)=
   (p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.commodity_code,p.grade_code,p.quantity_code)
   AND((tv.facility_code,tv.custody_point_code)=(p.origin_facility_code,p.origin_custody_point_code)
    OR(tv.facility_code,tv.custody_point_code)=(p.destination_facility_code,p.destination_custody_point_code))
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'tradeId',r.trade_id,'tradeRevision',r.revision,'tradeReference',r.trade_reference,'direction',r.direction,
  'isLatest',r.is_latest,
  'ownerLegalEntityId',r.legal_entity_id,'ownerLegalEntityRevision',r.legal_entity_revision,
  'commodityCode',r.commodity_code,'gradeCode',r.grade_code,'quantityCode',r.quantity_code,
  'facilityCode',r.facility_code,'custodyPointCode',r.custody_point_code,
  'matchesOrigin',(r.facility_code,r.custody_point_code)=(p.origin_facility_code,p.origin_custody_point_code),
  'matchesDestination',(r.facility_code,r.custody_point_code)=(p.destination_facility_code,p.destination_custody_point_code),
  'contractQuantity',trim_scale(r.quantity)::text,
  'otherAllocatedQuantity',trim_scale(r.other_allocated)::text,
  'remainingAvailable',trim_scale(greatest(0,r.quantity-r.other_allocated))::text,
  'nativeEvents',trading.crude_parcel_native_events(catalog,r.trade_id,r.revision,r.direction,bound.market_context_id,bound.trading_as_of),
  'effectiveAt',r.effective_at
 ) ORDER BY r.direction DESC,r.trade_reference,r.revision DESC),'[]') INTO trades FROM resolved r WHERE r.other_allocated IS NOT NULL;

 -- D375: hasFutureHeads checks only events KNOWN at or before bound.market_context_id with effective_at > as_of.
 -- Post-cutoff knowledge never leaks into a historical read.
 state_ver=trading.crude_parcel_state_version(catalog,parcel,bound.market_context_id,bound.trading_as_of,include_current_xact);
 known_all_eff_ver=trading.crude_parcel_state_version(catalog,parcel,bound.market_context_id,NULL,include_current_xact);
 RETURN jsonb_build_object(
  'contextId',bound.market_context_id,'asOf',bound.trading_as_of,'knownAt',ctx_known_at,
  'stateVersion',state_ver,'hasFutureHeads',known_all_eff_ver<>state_ver,
  'parcel',jsonb_build_object(
   'id',p.id,'parcelKey',p.parcel_key,'parentParcelId',p.parent_parcel_id,'parentParcelKey',parent_key,'parentSplitId',p.parent_split_id,
   'transportMode',p.transport_mode,'legalEntityId',p.legal_entity_id,'legalEntityRevision',p.legal_entity_revision,'legalEntityName',entity_name,
   'deliveryReferenceCatalogId',p.delivery_reference_catalog_id,'deliveryReferenceRevisionId',p.delivery_reference_revision_id,
   'commodityCode',p.commodity_code,'gradeCode',p.grade_code,'gradeName',grade_row.name,
   'quantityCode',p.quantity_code,'quantityBasis',qty_row.basis_code,'quantityUnit',qty_row.unit_code,'quantityDimension',qty_row.dimension_code,'unitSymbol',unit_row.symbol,
   'originFacilityCode',p.origin_facility_code,'originFacilityName',orig_fac_name,'originCustodyPointCode',p.origin_custody_point_code,'originCustodyPointName',orig_pt_name,
   'destinationFacilityCode',p.destination_facility_code,'destinationFacilityName',dest_fac_name,'destinationCustodyPointCode',p.destination_custody_point_code,'destinationCustodyPointName',dest_pt_name,
   'effectiveAt',p.effective_at
  ),
  'stages',stages,'splits',splits,'children',children,'measurements',measurements,'governingSelections',governing,'allocationPlans',plans,'compatibleTrades',trades
 );
END$$;

-- Full parcel inspection read in the bound context (committed facts only; no include_current_xact exposure).
CREATE FUNCTION security.read_crude_parcel(catalog uuid,parcel uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;snapshot jsonb;
BEGIN
 deadline=security.crude_parcel_authority(catalog,false);
 snapshot=trading.read_crude_parcel_snapshot(catalog,parcel,false);
 PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
 RETURN snapshot||jsonb_build_object('authorityUntil',deadline);
END$$;

-- Actor-private command status lookup for retry and reload recovery.
-- Returns found=false for both unknown IDs and other actors' IDs (no cross-actor existence oracle),
-- and re-checks parcel & linked-trade reference access for owned commands.
CREATE FUNCTION security.crude_parcel_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;prior trading.crude_parcel_commands;actor uuid;p trading.crude_parcels;
BEGIN
 deadline=security.crude_parcel_authority(catalog,false);
 SELECT q.actor_id INTO STRICT actor FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 SELECT * INTO prior FROM trading.crude_parcel_commands c WHERE(c.catalog_id,c.operation_id)=(catalog,operation);
 IF NOT FOUND OR prior.actor_id IS DISTINCT FROM actor THEN
  PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
  RETURN jsonb_build_object('found',false,'authorityUntil',deadline);
 END IF;
 SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,prior.parcel_id);
 IF NOT FOUND OR security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE THEN
  RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';
 END IF;
 IF EXISTS(
  SELECT 1 FROM trading.crude_parcel_allocations l
   JOIN trading.crude_trade_revisions tr ON(tr.catalog_id,tr.trade_id,tr.revision)=(l.catalog_id,l.trade_id,l.trade_revision)
   JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(tr.catalog_id,tr.instrument_id)
   JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
   WHERE(l.catalog_id,l.parcel_id)=(catalog,prior.parcel_id) AND l.trade_id IS NOT NULL
    AND(security.reference_access(a.reference_catalog_id,'ReadMarketData') IS NOT TRUE
     OR security.reference_access(a.delivery_catalog_id,'ReadMarketData') IS NOT TRUE
     OR (a.setup_id IS NOT NULL AND security.crude_setup_visible(catalog,a.setup_id) IS NOT TRUE))
 ) THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
 PERFORM security.require_crude_parcel_commit(catalog,false,deadline);
 RETURN jsonb_build_object('found',true,'parcelId',prior.parcel_id,'kind',prior.command_kind,'command',prior.request->'command',
  'effectiveAt',prior.request->>'effectiveAt','outcome',prior.outcome,'authorityUntil',deadline);
END$$;

-- Managed numerical results are admitted by the separate trusted authenticator,
-- following the transaction-bound clock capture boundary (D434).
CREATE TABLE security.pending_crude_measurement_attestations(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),backend_pid integer NOT NULL,
 transaction_id xid8 NOT NULL,proof bytea NOT NULL
);
ALTER TABLE security.pending_crude_measurement_attestations ENABLE ROW LEVEL SECURITY;
ALTER TABLE security.pending_crude_measurement_attestations FORCE ROW LEVEL SECURITY;
CREATE POLICY attest ON security.pending_crude_measurement_attestations TO openetrm_security_owner USING(true) WITH CHECK(true);
GRANT SELECT,INSERT,DELETE ON security.pending_crude_measurement_attestations TO openetrm_security_owner;

-- This is a transient transaction binding, not publication-time evidence.
-- Preserve its rows in the upgrade data proof; classify only this exact xid8 field.
DO $upgrade_inventory$
DECLARE helper pg_proc;definition text;
 marker text:='(''risk'',''pending_clock_attestations'',''transaction_id'')) THEN CONTINUE;END IF;';
BEGIN
 SELECT * INTO STRICT helper FROM pg_proc WHERE oid='security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure;
 definition=pg_get_functiondef(helper.oid);
 IF encode(sha256(convert_to(definition,'UTF8')),'hex')<>'544c94f773b65d88cc5733f5490c5ea61dfbcf9e88360e0f7538518505df7a83'
 OR helper.proowner<>(SELECT relowner FROM pg_class WHERE oid='security.postgresql_upgrade_source'::regclass)
 OR(SELECT count(*)=1 AND bool_and(grantee=helper.proowner AND grantor=helper.proowner
   AND privilege_type='EXECUTE' AND NOT is_grantable)
   FROM aclexplode(coalesce(helper.proacl,acldefault('f',helper.proowner)))) IS NOT TRUE
 OR(length(definition)-length(replace(definition,marker,'')))/length(marker)<>1
 THEN RAISE EXCEPTION 'crude_parcel_upgrade: unexpected helper security.prepare_postgresql_upgrade(uuid,text,text)';END IF;
 EXECUTE replace(definition,marker,
  '(''risk'',''pending_clock_attestations'',''transaction_id''),(''security'',''pending_crude_measurement_attestations'',''transaction_id'')) THEN CONTINUE;END IF;');
END$upgrade_inventory$;

CREATE FUNCTION trading.crude_parcel_measurement_proof(catalog uuid,context uuid,operation uuid,body jsonb,computed jsonb,effective_at timestamptz)
RETURNS bytea LANGUAGE sql IMMUTABLE STRICT SET search_path=pg_catalog AS $$
 SELECT sha256(convert_to(jsonb_build_array($1,$2,$3,$4,$5,to_char($6 AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))::text,'UTF8'))
$$;
ALTER FUNCTION trading.crude_parcel_measurement_proof(uuid,uuid,uuid,jsonb,jsonb,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.crude_parcel_measurement_proof(uuid,uuid,uuid,jsonb,jsonb,timestamptz) FROM PUBLIC;

CREATE FUNCTION security.attest_crude_parcel_measurement(pid integer,transaction_id xid8,catalog uuid,context uuid,operation uuid,body jsonb,computed jsonb,effective_at timestamptz)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE issued uuid;digest bytea;
BEGIN
 IF NOT pg_has_role(session_user,'openetrm_authenticator','MEMBER') OR pg_has_role(session_user,'openetrm_runtime','MEMBER')
 OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER') THEN RAISE EXCEPTION 'crude_parcel_measurement_issuer' USING ERRCODE='42501';END IF;
 IF pg_xact_status($2) IS DISTINCT FROM 'in progress' OR NOT EXISTS(SELECT 1 FROM pg_locks l WHERE l.pid=$1 AND l.granted
  AND l.locktype='transactionid' AND l.mode='ExclusiveLock' AND l.transactionid=$2::xid)
 THEN RAISE EXCEPTION 'crude_parcel_measurement_issuer' USING ERRCODE='42501';END IF;
 digest=trading.crude_parcel_measurement_proof($3,$4,$5,$6,$7,$8);
 IF digest IS NULL OR $6->>'method' IS DISTINCT FROM 'api_mpms_11_1_2004_ad2_v1' OR pg_column_size($6)>200000 OR pg_column_size($7)>200000
 THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
 DELETE FROM security.pending_crude_measurement_attestations a WHERE pg_xact_status(a.transaction_id) IS DISTINCT FROM 'in progress';
 -- Fresh identities permit preview and retry without colliding with a pending consume.
 INSERT INTO security.pending_crude_measurement_attestations(backend_pid,transaction_id,proof)
 VALUES($1,$2,digest) RETURNING id INTO issued;
 RETURN issued;
END$$;
ALTER FUNCTION security.attest_crude_parcel_measurement(integer,xid8,uuid,uuid,uuid,jsonb,jsonb,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.attest_crude_parcel_measurement(integer,xid8,uuid,uuid,uuid,jsonb,jsonb,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.attest_crude_parcel_measurement(integer,xid8,uuid,uuid,uuid,jsonb,jsonb,timestamptz) TO openetrm_authenticator;

-- Serialized atomic write boundary for all 7 crude parcel operations.
-- Isolates context binding inside rolled-back PZ343 subtransactions so
-- security.request_contexts.market_context_id remains NULL (current_write_context()=true)
-- through require_crude_parcel_commit and transaction commit admission.
CREATE FUNCTION security.record_crude_parcel_command(
 catalog uuid,operation uuid,cmd_kind text,body jsonb,computed jsonb,requested_at timestamptz,context uuid,attestation uuid DEFAULT NULL
) RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;actor uuid;prior trading.crude_parcel_commands;req_envelope jsonb;v_fact jsonb;
 cut_at timestamptz;publication integer;v_parcel_id uuid;p trading.crude_parcels;grade_row ref_data.crude_grades;
 gq record;state_ver integer;vis_ver integer;latest_eff timestamptz;
 v_stage_id uuid;v_gov_id uuid;v_split_id uuid;v_child_id uuid;v_meas_id uuid;v_plan_id uuid;
 prev_meas trading.crude_parcel_measurements;new_rev integer;
 supply_m trading.crude_parcel_measurements;disp_m trading.crude_parcel_measurements;
 new_supply_qty numeric;new_disp_qty numeric;
 item jsonb;idx integer;line_role text;line_side text;line_qty numeric;
 trade_rec record;other_used numeric;expected_fac ref_data.code;expected_pt ref_data.code;
 sum_supply numeric=0;sum_disp numeric=0;
 result jsonb;post_snapshot jsonb;child_snapshot jsonb;
 exact_retry boolean=false;semantic_noop boolean=false;
 existing_p trading.crude_parcels;
 allocated_trades jsonb='[]'::jsonb;
 c_d60 numeric;c_api60 numeric;c_ctl numeric;c_cpl numeric;c_vcf numeric;c_gsv numeric;c_nsv numeric;
 min_rho numeric;vol_step numeric;vcf_step numeric;
BEGIN
 deadline=security.crude_parcel_authority(catalog,true);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'
  OR coalesce(cmd_kind,'') NOT IN('create','stage','split','measure','governing','allocate','release')
  OR body IS NULL OR jsonb_typeof(body)<>'object' OR pg_column_size(body)>200000
  OR body->>'kind' IS DISTINCT FROM cmd_kind
  OR requested_at IS NULL OR NOT isfinite(requested_at)
  OR context IS NULL
 THEN RAISE EXCEPTION 'crude_parcel_input';END IF;

 -- Closed-schema key validation for every command kind (C3)
 IF cmd_kind='create' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelKey','transportMode','legalEntityId','legalEntityRevision',
   'deliveryReferenceCatalogId','deliveryReferenceRevisionId','commodityCode','gradeCode',
   'originFacilityCode','originCustodyPointCode','destinationFacilityCode','destinationCustodyPointCode',
   'stage','liftingFrom','liftingTo','quantity','carrierReference','discrepancyTolerancePercent','evidence']);
  IF body->>'stage'='cancelled' THEN RAISE EXCEPTION 'crude_parcel_stage';END IF;
 ELSIF cmd_kind='stage' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedStateVersion','expectedStageRevision',
   'stage','liftingFrom','liftingTo','quantity','carrierReference','discrepancyTolerancePercent','evidence']);
 ELSIF cmd_kind='split' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedStateVersion','childParcelKey','childTransportMode',
   'childOriginFacilityCode','childOriginCustodyPointCode','childDestinationFacilityCode','childDestinationCustodyPointCode',
   'childLiftingFrom','childLiftingTo','quantity','carrierReference','discrepancyTolerancePercent','evidence']);
 ELSIF cmd_kind='measure' THEN
  IF body->>'method'='direct_certified_nsv_v1' THEN
   PERFORM trading.crude_parcel_require_keys(body,ARRAY[
    'kind','parcelId','expectedStateVersion','role','ticketKey','expectedPreviousMeasurementId',
    'observedAt','method','netStandardVolume','grossStandardVolume','bswPercent','obqRobVolume','evidence']);
  ELSIF body->>'method'='api_mpms_11_1_2004_ad2_v1' THEN
   PERFORM trading.crude_parcel_require_keys(body,ARRAY[
    'kind','parcelId','expectedStateVersion','role','ticketKey','expectedPreviousMeasurementId',
    'observedAt','method','commodityGroup','grossObservedVolume','observedTemperature','temperatureScale',
    'gaugePressurePsi','densityBasis','densityInput','glassHydrometerCorrection','bswPercent','meterFactor',
    'vcfDecimalPlaces','volumeDecimalPlaces','obqRobVolume','evidence']);
  ELSE
   RAISE EXCEPTION 'crude_parcel_input';
  END IF;
  PERFORM trading.crude_parcel_require_keys(computed,ARRAY[
   'density60','api60','ctl','cpl','vcf','grossStandardVolume','netStandardVolume']);
  IF (body->>'observedAt')::timestamptz>requested_at THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
 ELSIF cmd_kind='governing' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedStateVersion','expectedGoverningRevision',
   'supplyBasisKind','supplyMeasurementId','dispositionBasisKind','dispositionMeasurementId','evidence']);
 ELSIF cmd_kind='allocate' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedStateVersion','expectedAllocationPlanId','lines','evidence']);
  IF jsonb_typeof(body->'lines')<>'array' OR jsonb_array_length(body->'lines') NOT BETWEEN 1 AND 256 THEN
   RAISE EXCEPTION 'crude_parcel_allocation';
  END IF;
  FOR item IN SELECT value FROM jsonb_array_elements(body->'lines') LOOP
   PERFORM trading.crude_parcel_require_keys(item,ARRAY['role','custodySide','tradeId','tradeRevision','quantity']||CASE WHEN item?'nativeEventId' THEN ARRAY['nativeEventId'] ELSE ARRAY[]::text[] END);
  END LOOP;
 ELSIF cmd_kind='release' THEN
  PERFORM trading.crude_parcel_require_keys(body,ARRAY[
   'kind','parcelId','expectedStateVersion','expectedAllocationPlanId','evidence']);
 END IF;

 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_crude_parcel_commit(catalog,true,deadline);

 SELECT q.actor_id INTO STRICT actor FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 req_envelope=jsonb_build_object('command',body,'effectiveAt',to_char(requested_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'));
 v_fact=trading.crude_parcel_fact(cmd_kind,body,requested_at);
 cut_at=((requested_at AT TIME ZONE 'UTC')::date+INTERVAL '1 day'-INTERVAL '1 microsecond') AT TIME ZONE 'UTC';

 -- Subtransaction 1: bind certified context temporarily, verify reference/trade authority,
 -- resolve exact retry / historical semantic no-op, and certify all read-only preconditions.
 -- Rolls back context binding via PZ343 while retaining validated PL/pgSQL locals.
 BEGIN
  PERFORM security.use_market_context(catalog,context);
  IF NOT EXISTS(SELECT 1 FROM security.operation_knowledge t JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
   WHERE(t.catalog_id,t.id)=(catalog,context) AND t.effective_on=(requested_at AT TIME ZONE 'UTC')::date)
  THEN RAISE EXCEPTION 'crude_parcel_context';END IF;
  PERFORM security.use_trading_context(catalog,cut_at);
  PERFORM trading.crude_parcel_bound(catalog);

  -- 1. Exact operation_id retry (D238): verify actor, payload, AND current authorization on prior.parcel_id
  SELECT * INTO prior FROM trading.crude_parcel_commands c WHERE(c.catalog_id,c.operation_id)=(catalog,operation);
  IF FOUND THEN
   IF prior.actor_id<>actor OR prior.command_kind<>cmd_kind OR prior.request IS DISTINCT FROM req_envelope
   THEN RAISE EXCEPTION 'crude_parcel_conflict';END IF;
   SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,prior.parcel_id);
   IF NOT FOUND OR security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
   IF EXISTS(
    SELECT 1 FROM trading.crude_parcel_allocation_plans ap
     JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
     WHERE(ap.catalog_id,ap.parcel_id)=(catalog,prior.parcel_id) AND l.trade_id IS NOT NULL
      AND trading.crude_parcel_known(catalog,ap.publication_order,context,false) AND ap.effective_at<=cut_at
      AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,context,cut_at))
   ) THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
   exact_retry=true;
   result=prior.outcome||jsonb_build_object('changed',false);
   RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel retry certified';
  END IF;

  IF cmd_kind='create' THEN
   IF security.reference_access((body->>'deliveryReferenceCatalogId')::uuid,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible((body->>'deliveryReferenceCatalogId')::uuid,(body->>'deliveryReferenceRevisionId')::uuid) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
   IF NOT EXISTS(SELECT 1 FROM trading.legal_entities le WHERE(le.catalog_id,le.id,le.revision)=(catalog,(body->>'legalEntityId')::uuid,(body->>'legalEntityRevision')::integer)
    AND trading.crude_parcel_known(catalog,le.publication_order,context,false) AND le.effective_at<=requested_at)
   THEN RAISE EXCEPTION 'crude_parcel_source';END IF;
   SELECT g.* INTO grade_row FROM ref_data.crude_grades g
    WHERE(g.catalog_id,g.revision_id,g.code,g.commodity_code)=((body->>'deliveryReferenceCatalogId')::uuid,(body->>'deliveryReferenceRevisionId')::uuid,body->>'gradeCode',body->>'commodityCode');
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_source';END IF;

   -- Semantic no-op for create only if the existing parcel with same key is known, authorized, and identical creation fact
   SELECT * INTO existing_p FROM trading.crude_parcels x WHERE(x.catalog_id,x.parcel_key)=(catalog,body->>'parcelKey');
   IF FOUND THEN
    IF trading.crude_parcel_known(catalog,existing_p.publication_order,context,false)
     AND security.reference_access(existing_p.delivery_reference_catalog_id,'ReadMarketData') IS TRUE
     AND security.reference_version_visible(existing_p.delivery_reference_catalog_id,existing_p.delivery_reference_revision_id) IS TRUE
    THEN
     SELECT c.* INTO prior FROM trading.crude_parcel_commands c
      WHERE(c.catalog_id,c.parcel_id,c.command_kind)=(catalog,existing_p.id,'create') AND c.fact=v_fact ORDER BY c.operation_id LIMIT 1;
     IF FOUND THEN
      semantic_noop=true;
      v_parcel_id=existing_p.id;
      result=prior.outcome||jsonb_build_object('changed',false);
      RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel create noop certified';
     END IF;
    END IF;
    RAISE EXCEPTION 'crude_parcel_conflict';
   END IF;
  ELSE
   v_parcel_id=(body->>'parcelId')::uuid;
   SELECT * INTO p FROM trading.crude_parcels x WHERE(x.catalog_id,x.id)=(catalog,v_parcel_id);
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_source';END IF;
   IF security.reference_access(p.delivery_reference_catalog_id,'ReadMarketData') IS NOT TRUE
    OR security.reference_version_visible(p.delivery_reference_catalog_id,p.delivery_reference_revision_id) IS NOT TRUE
   THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;
   IF EXISTS(
    SELECT 1 FROM trading.crude_parcel_allocation_plans ap
     JOIN trading.crude_parcel_allocations l ON(l.catalog_id,l.plan_id)=(ap.catalog_id,ap.id)
     WHERE(ap.catalog_id,ap.parcel_id)=(catalog,v_parcel_id) AND l.trade_id IS NOT NULL
      AND trading.crude_parcel_known(catalog,ap.publication_order,context,false) AND ap.effective_at<=cut_at
      AND NOT EXISTS(SELECT 1 FROM trading.crude_parcel_trade_visible(catalog,l.trade_id,l.trade_revision,context,cut_at))
   ) THEN RAISE EXCEPTION 'crude_parcel_denied' USING ERRCODE='42501';END IF;

   SELECT * INTO STRICT gq FROM trading.crude_parcel_governing_quantities(catalog,v_parcel_id,NULL,NULL,true);
   IF cmd_kind='measure' THEN
    SELECT * INTO prev_meas FROM trading.crude_parcel_measurements m
     WHERE(m.catalog_id,m.parcel_id,m.role,m.ticket_key)=(catalog,v_parcel_id,body->>'role',body->>'ticketKey')
     ORDER BY m.revision DESC LIMIT 1;
   END IF;

   -- D238: a visible historical fact remains the same fact after correction or release.
   -- Return its first outcome without reactivating it or requiring the old optimistic heads.
   SELECT c.* INTO prior FROM trading.crude_parcel_commands c
    WHERE(c.catalog_id,c.parcel_id,c.command_kind)=(catalog,v_parcel_id,cmd_kind) AND c.fact=v_fact
     AND EXISTS(
      SELECT 1 FROM (
       SELECT s.publication_order,s.effective_at FROM trading.crude_parcel_stages s
        WHERE cmd_kind='stage' AND(s.catalog_id,s.id)=(catalog,(c.outcome->>'stageId')::uuid)
       UNION ALL SELECT g.publication_order,g.effective_at FROM trading.crude_parcel_governing_selections g
        WHERE cmd_kind='governing' AND(g.catalog_id,g.id)=(catalog,(c.outcome->>'governingSelectionId')::uuid)
       UNION ALL SELECT ap.publication_order,ap.effective_at FROM trading.crude_parcel_allocation_plans ap
        WHERE cmd_kind IN('allocate','release') AND(ap.catalog_id,ap.id)=(catalog,(c.outcome->>'allocationPlanId')::uuid)
       UNION ALL SELECT m.publication_order,m.effective_at FROM trading.crude_parcel_measurements m
        WHERE cmd_kind='measure' AND(m.catalog_id,m.id)=(catalog,(c.outcome->>'measurementId')::uuid)
       UNION ALL SELECT sp.publication_order,sp.effective_at FROM trading.crude_parcel_splits sp
        WHERE cmd_kind='split' AND(sp.catalog_id,sp.id)=(catalog,(c.outcome->>'splitId')::uuid)
      )fact WHERE trading.crude_parcel_known(catalog,fact.publication_order,context,false) AND fact.effective_at<=cut_at
     )
    ORDER BY c.operation_id LIMIT 1;
   IF FOUND THEN
    semantic_noop=true;
    result=prior.outcome||jsonb_build_object('changed',false);
    RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel historical fact noop certified';
   END IF;

   state_ver=trading.crude_parcel_state_version(catalog,v_parcel_id,NULL,NULL,true);
   vis_ver=trading.crude_parcel_state_version(catalog,v_parcel_id,context,cut_at,false);
   IF state_ver<>(body->>'expectedStateVersion')::integer OR state_ver<>vis_ver THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
   latest_eff=trading.crude_parcel_latest_effective(catalog,v_parcel_id);
   IF latest_eff IS NOT NULL AND requested_at<latest_eff THEN RAISE EXCEPTION 'crude_parcel_backdated_unsupported';END IF;
   IF gq.stage='cancelled' THEN RAISE EXCEPTION 'crude_parcel_stage';END IF;

   IF cmd_kind='governing' THEN
    IF gq.governing_revision<>(body->>'expectedGoverningRevision')::integer THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
    IF body->>'supplyBasisKind'='planned_schedule' THEN
     SELECT s.quantity INTO STRICT new_supply_qty FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.id)=(catalog,gq.stage_id);
    ELSE
     SELECT * INTO supply_m FROM trading.crude_parcel_measurements m
      WHERE(m.catalog_id,m.parcel_id,m.id)=(catalog,v_parcel_id,(body->>'supplyMeasurementId')::uuid)
       AND trading.crude_parcel_known(catalog,m.publication_order,context,false) AND m.effective_at<=requested_at;
     IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_governing';END IF;
     new_supply_qty=supply_m.net_standard_volume;
    END IF;
    IF body->>'dispositionBasisKind'='planned_schedule' THEN
     SELECT s.quantity INTO STRICT new_disp_qty FROM trading.crude_parcel_stages s WHERE(s.catalog_id,s.id)=(catalog,gq.stage_id);
    ELSE
     SELECT * INTO disp_m FROM trading.crude_parcel_measurements m
      WHERE(m.catalog_id,m.parcel_id,m.id)=(catalog,v_parcel_id,(body->>'dispositionMeasurementId')::uuid)
       AND trading.crude_parcel_known(catalog,m.publication_order,context,false) AND m.effective_at<=requested_at;
     IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_governing';END IF;
     new_disp_qty=disp_m.net_standard_volume;
    END IF;
   ELSIF cmd_kind='allocate' THEN
    IF gq.allocation_plan_id IS DISTINCT FROM (CASE WHEN body->'expectedAllocationPlanId'='null'::jsonb THEN NULL ELSE (body->>'expectedAllocationPlanId')::uuid END)
    THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
    idx=0;
    FOR item IN SELECT value FROM jsonb_array_elements(body->'lines') LOOP
     idx=idx+1;
     line_role=item->>'role';line_side=item->>'custodySide';line_qty=(item->>'quantity')::numeric;
     IF line_role='owned_inventory' THEN
      IF item->>'nativeEventId' IS NOT NULL OR item->'tradeId'<>'null'::jsonb OR item->'tradeRevision'<>'null'::jsonb THEN RAISE EXCEPTION 'crude_parcel_allocation';END IF;
      allocated_trades=allocated_trades||jsonb_build_array(jsonb_build_object('ordinal',idx,'role',line_role,'custodySide',line_side,'tradeId',NULL,'tradeRevision',NULL,'instrumentId',NULL,'quantity',line_qty));
     ELSE
      SELECT * INTO trade_rec FROM trading.crude_parcel_trade_visible(catalog,(item->>'tradeId')::uuid,(item->>'tradeRevision')::integer,context,requested_at);
      IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_trade_compatibility';END IF;
      IF trade_rec.revision IS DISTINCT FROM(SELECT max(r.revision) FROM trading.crude_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(catalog,trade_rec.trade_id))
      THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
      expected_fac=CASE WHEN line_side='origin' THEN p.origin_facility_code ELSE p.destination_facility_code END;
      expected_pt=CASE WHEN line_side='origin' THEN p.origin_custody_point_code ELSE p.destination_custody_point_code END;
      IF trade_rec.direction<>(CASE WHEN line_role='supply' THEN 1 ELSE -1 END)
       OR(trade_rec.legal_entity_id,trade_rec.legal_entity_revision) IS DISTINCT FROM(p.legal_entity_id,p.legal_entity_revision)
       OR(trade_rec.delivery_catalog_id,trade_rec.delivery_revision_id,trade_rec.commodity_code,trade_rec.grade_code,trade_rec.quantity_code)
        IS DISTINCT FROM(p.delivery_reference_catalog_id,p.delivery_reference_revision_id,p.commodity_code,p.grade_code,p.quantity_code)
       OR(trade_rec.facility_code,trade_rec.custody_point_code) IS DISTINCT FROM(expected_fac,expected_pt)
      THEN RAISE EXCEPTION 'crude_parcel_trade_compatibility';END IF;
      -- Ensure no competing parcel holds a future-effective or post-cutoff plan/release on this trade.
      IF EXISTS(
       SELECT 1 FROM(
        SELECT DISTINCT ON(h.parcel_id)h.* FROM trading.crude_parcel_allocation_plans h
         WHERE h.catalog_id=catalog AND h.parcel_id<>v_parcel_id ORDER BY h.parcel_id,h.revision DESC
       )head WHERE(head.effective_at>requested_at OR NOT trading.crude_parcel_known(catalog,head.publication_order,context,false))
        AND EXISTS(SELECT 1 FROM trading.crude_parcel_allocation_plans hist JOIN trading.crude_parcel_allocations al ON(al.catalog_id,al.plan_id)=(hist.catalog_id,hist.id)
         WHERE(hist.catalog_id,hist.parcel_id)=(catalog,head.parcel_id) AND(al.trade_id,al.trade_revision)=(trade_rec.trade_id,trade_rec.revision))
      ) THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
      -- Ensure competing legacy events on this trade are known in context and not future-effective.
      IF trade_rec.direction=1 AND EXISTS(
       SELECT 1 FROM trading.crude_receipts r JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
        WHERE(r.catalog_id,r.trade_id)=(catalog,trade_rec.trade_id)
         AND(e.effective_at>requested_at OR NOT trading.crude_parcel_known(catalog,e.publication_order,context,false))
      ) THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
      IF trade_rec.direction=-1 AND(EXISTS(
       SELECT 1 FROM trading.crude_receipts r JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(r.catalog_id,r.id)
        WHERE(r.catalog_id,r.sale_trade_id,r.sale_revision)=(catalog,trade_rec.trade_id,trade_rec.revision)
         AND(e.effective_at>requested_at OR NOT trading.crude_parcel_known(catalog,e.publication_order,context,false))
      ) OR EXISTS(
       SELECT 1 FROM trading.crude_inventory_allocations ia JOIN trading.crude_operational_events e ON(e.catalog_id,e.id)=(ia.catalog_id,ia.id)
        WHERE(ia.catalog_id,ia.sale_trade_id,ia.sale_revision)=(catalog,trade_rec.trade_id,trade_rec.revision)
         AND(e.effective_at>requested_at OR NOT trading.crude_parcel_known(catalog,e.publication_order,context,false))
      )) THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
      -- Also verify cross-trade visibility of any other parcels / legacy receipts sharing this trade
      PERFORM trading.crude_parcel_trade_other_allocated(catalog,trade_rec.trade_id,trade_rec.revision,trade_rec.direction,v_parcel_id,context,cut_at,false);
      allocated_trades=allocated_trades||jsonb_build_array(jsonb_build_object(
       'ordinal',idx,'role',line_role,'custodySide',line_side,'tradeId',trade_rec.trade_id,
       'tradeRevision',trade_rec.revision,'instrumentId',trade_rec.instrument_id,'quantity',line_qty,'nativeEventId',item->>'nativeEventId'));
     END IF;
    END LOOP;
   END IF;
  END IF;
  RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel write preconditions certified';
 EXCEPTION WHEN SQLSTATE 'PZ343' THEN NULL;END;

 -- Outer transaction: request_contexts.market_context_id is NULL (current_write_context()=true).
 IF exact_retry THEN
  PERFORM security.require_crude_parcel_commit(catalog,true,deadline);
  RETURN jsonb_build_object('outcome',result);
 END IF;

 IF semantic_noop THEN
  INSERT INTO trading.crude_parcel_commands VALUES(catalog,operation,actor,v_parcel_id,cmd_kind,req_envelope,v_fact,result,deadline);
  PERFORM security.require_crude_parcel_commit(catalog,true,deadline);
  RETURN jsonb_build_object('outcome',result);
 END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());

 IF cmd_kind='create' THEN
  v_parcel_id=operation;v_stage_id=gen_random_uuid();v_gov_id=gen_random_uuid();
  INSERT INTO trading.crude_parcels VALUES(
   catalog,v_parcel_id,body->>'parcelKey',NULL,NULL,body->>'transportMode',
   (body->>'legalEntityId')::uuid,(body->>'legalEntityRevision')::integer,
   (body->>'deliveryReferenceCatalogId')::uuid,(body->>'deliveryReferenceRevisionId')::uuid,
   body->>'commodityCode',body->>'gradeCode',grade_row.quantity_code,
   body->>'originFacilityCode',body->>'originCustodyPointCode',
   body->>'destinationFacilityCode',body->>'destinationCustodyPointCode',
   context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_stages VALUES(
   catalog,v_stage_id,v_parcel_id,1,NULL,body->>'stage',
   (body->>'liftingFrom')::timestamptz,(body->>'liftingTo')::timestamptz,(body->>'quantity')::numeric,
   body->>'carrierReference',CASE WHEN body->'discrepancyTolerancePercent'='null'::jsonb THEN NULL ELSE (body->>'discrepancyTolerancePercent')::numeric END,
   body->>'evidence',context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_governing_selections VALUES(
   catalog,v_gov_id,v_parcel_id,1,NULL,'planned_schedule',NULL,'planned_schedule',NULL,
   'Initial planned schedule governing basis',context,actor,publication,requested_at);
  result=jsonb_build_object('parcelId',v_parcel_id,'stageId',v_stage_id,'stateVersion',1,'changed',true);

 ELSIF cmd_kind='stage' THEN
  IF gq.stage_revision<>(body->>'expectedStageRevision')::integer THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
  IF (body->>'stage')='cancelled' THEN
   IF gq.split_out>0 OR gq.supply_allocated>0 OR gq.disposition_allocated>0 THEN RAISE EXCEPTION 'crude_parcel_stage';END IF;
  ELSIF trading.crude_parcel_stage_rank(body->>'stage')<trading.crude_parcel_stage_rank(gq.stage) THEN
   RAISE EXCEPTION 'crude_parcel_stage';
  END IF;
  SELECT
   CASE WHEN g.supply_basis_kind='planned_schedule' THEN (body->>'quantity')::numeric ELSE gq.supply_qty END,
   CASE WHEN g.disposition_basis_kind='planned_schedule' THEN (body->>'quantity')::numeric ELSE gq.disposition_qty END
   INTO new_supply_qty,new_disp_qty
   FROM trading.crude_parcel_governing_selections g WHERE(g.catalog_id,g.parcel_id)=(catalog,v_parcel_id) ORDER BY g.revision DESC LIMIT 1;
  IF p.parent_split_id IS NOT NULL AND EXISTS(
   SELECT 1 FROM trading.crude_parcel_splits sp WHERE(sp.catalog_id,sp.id)=(catalog,p.parent_split_id)
    AND (body->>'quantity')::numeric>sp.quantity
  ) THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;
  IF new_supply_qty-gq.split_out<gq.supply_allocated OR new_disp_qty-gq.split_out<gq.disposition_allocated
   OR new_supply_qty-gq.split_out<0 OR new_disp_qty-gq.split_out<0
  THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;
  v_stage_id=operation;
  INSERT INTO trading.crude_parcel_stages VALUES(
   catalog,v_stage_id,v_parcel_id,gq.stage_revision+1,gq.stage_id,body->>'stage',
   (body->>'liftingFrom')::timestamptz,(body->>'liftingTo')::timestamptz,(body->>'quantity')::numeric,
   body->>'carrierReference',CASE WHEN body->'discrepancyTolerancePercent'='null'::jsonb THEN NULL ELSE (body->>'discrepancyTolerancePercent')::numeric END,
   body->>'evidence',context,actor,publication,requested_at);
  result=jsonb_build_object('parcelId',v_parcel_id,'stageId',v_stage_id,'stageRevision',gq.stage_revision+1,'stateVersion',state_ver+1,'changed',true);

 ELSIF cmd_kind='split' THEN
  IF EXISTS(SELECT 1 FROM trading.crude_parcels x WHERE(x.catalog_id,x.parcel_key)=(catalog,body->>'childParcelKey'))
  THEN RAISE EXCEPTION 'crude_parcel_conflict';END IF;
  line_qty=(body->>'quantity')::numeric;
  IF gq.supply_qty-(gq.split_out+line_qty)<gq.supply_allocated OR gq.disposition_qty-(gq.split_out+line_qty)<gq.disposition_allocated
   OR gq.supply_qty-(gq.split_out+line_qty)<0 OR gq.disposition_qty-(gq.split_out+line_qty)<0
  THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;
  v_child_id=gen_random_uuid();v_split_id=operation;v_stage_id=gen_random_uuid();v_gov_id=gen_random_uuid();
  INSERT INTO trading.crude_parcels VALUES(
   catalog,v_child_id,body->>'childParcelKey',v_parcel_id,v_split_id,body->>'childTransportMode',
   p.legal_entity_id,p.legal_entity_revision,p.delivery_reference_catalog_id,p.delivery_reference_revision_id,
   p.commodity_code,p.grade_code,p.quantity_code,
   body->>'childOriginFacilityCode',body->>'childOriginCustodyPointCode',
   body->>'childDestinationFacilityCode',body->>'childDestinationCustodyPointCode',
   context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_splits VALUES(
   catalog,v_split_id,v_parcel_id,gq.stage_id,v_child_id,line_qty,body->>'evidence',context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_stages VALUES(
   catalog,v_stage_id,v_child_id,1,NULL,gq.stage,
   (body->>'childLiftingFrom')::timestamptz,(body->>'childLiftingTo')::timestamptz,line_qty,
   body->>'carrierReference',CASE WHEN body->'discrepancyTolerancePercent'='null'::jsonb THEN NULL ELSE (body->>'discrepancyTolerancePercent')::numeric END,
   body->>'evidence',context,actor,publication,requested_at);
  INSERT INTO trading.crude_parcel_governing_selections VALUES(
   catalog,v_gov_id,v_child_id,1,NULL,'planned_schedule',NULL,'planned_schedule',NULL,
   'Initial planned schedule governing basis for split parcel',context,actor,publication,requested_at);
  result=jsonb_build_object('parcelId',v_parcel_id,'splitId',v_split_id,'childParcelId',v_child_id,'stateVersion',state_ver+1,'changed',true);

 ELSIF cmd_kind='measure' THEN
  IF prev_meas.id IS DISTINCT FROM (CASE WHEN body->'expectedPreviousMeasurementId'='null'::jsonb THEN NULL ELSE (body->>'expectedPreviousMeasurementId')::uuid END)
  THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
  new_rev=coalesce(prev_meas.revision,0)+1;
  v_meas_id=operation;
  IF body->>'method'='direct_certified_nsv_v1' THEN
   IF computed->'density60'<>'null'::jsonb OR computed->'api60'<>'null'::jsonb OR computed->'ctl'<>'null'::jsonb
    OR computed->'cpl'<>'null'::jsonb OR computed->'vcf'<>'null'::jsonb
   THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
   c_nsv=(computed->>'netStandardVolume')::numeric;
   c_gsv=CASE WHEN computed->'grossStandardVolume'='null'::jsonb THEN NULL ELSE (computed->>'grossStandardVolume')::numeric END;
   IF c_nsv IS DISTINCT FROM (body->>'netStandardVolume')::numeric
    OR c_gsv IS DISTINCT FROM (CASE WHEN body->'grossStandardVolume'='null'::jsonb THEN NULL ELSE (body->>'grossStandardVolume')::numeric END)
   THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
   IF body->>'bswPercent' IS NOT NULL AND
    (c_gsv IS NULL OR c_nsv*100<>c_gsv*(100-(body->>'bswPercent')::numeric))
   THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
   INSERT INTO trading.crude_parcel_measurements VALUES(
    catalog,v_meas_id,v_parcel_id,body->>'role',body->>'ticketKey',new_rev,prev_meas.id,body->>'method',(body->>'observedAt')::timestamptz,
    NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,
    CASE WHEN body->'bswPercent'='null'::jsonb THEN NULL ELSE (body->>'bswPercent')::numeric END,
    NULL,NULL,NULL,
    CASE WHEN body->'obqRobVolume'='null'::jsonb THEN NULL ELSE (body->>'obqRobVolume')::numeric END,
    NULL,NULL,NULL,NULL,NULL,c_gsv,c_nsv,
    body->>'evidence',context,actor,publication,requested_at);
  ELSE
   IF coalesce(body->>'commodityGroup','') NOT IN('crude_oil','refined_products','lubricating_oils')
    OR coalesce(body->>'temperatureScale','') NOT IN('fahrenheit','celsius')
    OR coalesce(body->>'densityBasis','') NOT IN('api_60f','density_60f_kg_m3','relative_density_60f','observed_api','observed_density_kg_m3')
    OR jsonb_typeof(body->'vcfDecimalPlaces')<>'number' OR coalesce(body->>'vcfDecimalPlaces','') NOT IN('4','5','6','7','8')
    OR jsonb_typeof(body->'volumeDecimalPlaces')<>'number' OR coalesce(body->>'volumeDecimalPlaces','') NOT IN('0','1','2','3','4','5','6')
    OR body->>'grossObservedVolume' IS NULL OR (body->>'grossObservedVolume')::numeric<=0
    OR body->>'meterFactor' IS NULL OR (body->>'meterFactor')::numeric<0.5 OR (body->>'meterFactor')::numeric>1.5
    OR body->>'bswPercent' IS NULL OR (body->>'bswPercent')::numeric<0 OR (body->>'bswPercent')::numeric>=100
    OR body->>'gaugePressurePsi' IS NULL OR (body->>'gaugePressurePsi')::numeric<0 OR (body->>'gaugePressurePsi')::numeric>1500
    OR jsonb_typeof(body->'glassHydrometerCorrection')<>'boolean'
    OR ((body->>'glassHydrometerCorrection')::boolean AND (body->>'gaugePressurePsi')::numeric<>0)
   THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
   c_d60=(computed->>'density60')::numeric;
   c_api60=(computed->>'api60')::numeric;
   c_ctl=(computed->>'ctl')::numeric;
   c_cpl=(computed->>'cpl')::numeric;
   c_vcf=(computed->>'vcf')::numeric;
   c_gsv=(computed->>'grossStandardVolume')::numeric;
   c_nsv=(computed->>'netStandardVolume')::numeric;
   min_rho=CASE WHEN body->>'commodityGroup'='lubricating_oils' THEN 800.9 ELSE 610.6 END;
   vcf_step=power(10::numeric,-(body->>'vcfDecimalPlaces')::integer);
   vol_step=power(10::numeric,-(body->>'volumeDecimalPlaces')::integer);
   -- Arithmetic defense in depth; exact managed results also require the trusted issuer proof below.
   IF c_d60 IS NULL OR c_d60<min_rho-0.000001 OR c_d60>1163.500001
    OR c_api60 IS NULL OR abs(c_api60-(141.5/(c_d60/999.016)-131.5))>0.0005
    OR c_ctl IS NULL OR c_ctl<=0 OR c_cpl IS NULL OR c_cpl<=0 OR c_vcf IS NULL OR c_vcf<=0
    OR abs(c_vcf-(c_ctl*c_cpl))>vcf_step
    OR c_gsv IS NULL OR abs(c_gsv-((body->>'grossObservedVolume')::numeric*(body->>'meterFactor')::numeric*c_vcf))>vol_step
    OR c_nsv IS NULL OR abs(c_nsv-(c_gsv*(100::numeric-(body->>'bswPercent')::numeric)/100::numeric))>vol_step
   THEN RAISE EXCEPTION 'crude_parcel_measurement';END IF;
   DELETE FROM security.pending_crude_measurement_attestations a WHERE a.id=attestation
    AND a.backend_pid=pg_backend_pid() AND a.transaction_id=pg_current_xact_id_if_assigned()
    AND a.proof=trading.crude_parcel_measurement_proof(catalog,context,operation,body,computed,requested_at);
   IF NOT FOUND THEN RAISE EXCEPTION 'crude_parcel_measurement_issuer' USING ERRCODE='42501';END IF;
   INSERT INTO trading.crude_parcel_measurements VALUES(
    catalog,v_meas_id,v_parcel_id,body->>'role',body->>'ticketKey',new_rev,prev_meas.id,body->>'method',(body->>'observedAt')::timestamptz,
    body->>'commodityGroup',(body->>'grossObservedVolume')::numeric,(body->>'observedTemperature')::numeric,
    body->>'temperatureScale',(body->>'gaugePressurePsi')::numeric,body->>'densityBasis',(body->>'densityInput')::numeric,
    (body->>'glassHydrometerCorrection')::boolean,(body->>'bswPercent')::numeric,(body->>'meterFactor')::numeric,
    (body->>'vcfDecimalPlaces')::integer,(body->>'volumeDecimalPlaces')::integer,
    CASE WHEN body->'obqRobVolume'='null'::jsonb THEN NULL ELSE (body->>'obqRobVolume')::numeric END,
    c_d60,c_api60,c_ctl,c_cpl,c_vcf,c_gsv,c_nsv,
    body->>'evidence',context,actor,publication,requested_at);
  END IF;
  result=jsonb_build_object('parcelId',v_parcel_id,'measurementId',v_meas_id,'measurementRevision',new_rev,'stateVersion',state_ver+1,'changed',true);

 ELSIF cmd_kind='governing' THEN
  IF p.parent_split_id IS NOT NULL AND EXISTS(
   SELECT 1 FROM trading.crude_parcel_splits sp WHERE(sp.catalog_id,sp.id)=(catalog,p.parent_split_id)
    AND greatest(new_supply_qty,new_disp_qty)>sp.quantity
  ) THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;
  IF new_supply_qty-gq.split_out<gq.supply_allocated OR new_disp_qty-gq.split_out<gq.disposition_allocated
   OR new_supply_qty-gq.split_out<0 OR new_disp_qty-gq.split_out<0
  THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;
  v_gov_id=operation;
  INSERT INTO trading.crude_parcel_governing_selections VALUES(
   catalog,v_gov_id,v_parcel_id,gq.governing_revision+1,gq.governing_id,
   body->>'supplyBasisKind',CASE WHEN body->'supplyMeasurementId'='null'::jsonb THEN NULL ELSE (body->>'supplyMeasurementId')::uuid END,
   body->>'dispositionBasisKind',CASE WHEN body->'dispositionMeasurementId'='null'::jsonb THEN NULL ELSE (body->>'dispositionMeasurementId')::uuid END,
   body->>'evidence',context,actor,publication,requested_at);
  result=jsonb_build_object('parcelId',v_parcel_id,'governingSelectionId',v_gov_id,'governingRevision',gq.governing_revision+1,'stateVersion',state_ver+1,'changed',true);

 ELSIF cmd_kind='release' THEN
  IF gq.allocation_plan_id IS NULL OR gq.allocation_plan_id IS DISTINCT FROM (body->>'expectedAllocationPlanId')::uuid
  THEN RAISE EXCEPTION 'crude_parcel_stale';END IF;
  IF gq.allocation_kind IS DISTINCT FROM 'allocate' THEN RAISE EXCEPTION 'crude_parcel_allocation';END IF;
  IF EXISTS(
   SELECT 1 FROM trading.crude_parcel_fulfillments f
   JOIN trading.crude_parcel_allocations a ON(a.catalog_id,a.plan_id,a.ordinal)=(f.catalog_id,f.plan_id,f.ordinal)
   WHERE(a.catalog_id,a.parcel_id)=(catalog,v_parcel_id)
  ) THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;
  v_plan_id=operation;
  INSERT INTO trading.crude_parcel_allocation_plans VALUES(
   catalog,v_plan_id,v_parcel_id,gq.allocation_revision+1,gq.allocation_plan_id,'release',body->>'evidence',context,actor,publication,requested_at);
  result=jsonb_build_object('parcelId',v_parcel_id,'allocationPlanId',v_plan_id,'allocationRevision',gq.allocation_revision+1,'stateVersion',state_ver+1,'changed',true);

 ELSIF cmd_kind='allocate' THEN
  v_plan_id=operation;
  INSERT INTO trading.crude_parcel_allocation_plans VALUES(
   catalog,v_plan_id,v_parcel_id,gq.allocation_revision+1,gq.allocation_plan_id,'allocate',body->>'evidence',context,actor,publication,requested_at);
  FOR item IN SELECT value FROM jsonb_array_elements(allocated_trades) LOOP
   line_role=item->>'role';line_side=item->>'custodySide';line_qty=(item->>'quantity')::numeric;
   IF line_role='owned_inventory' THEN
    sum_disp=sum_disp+line_qty;
    INSERT INTO trading.crude_parcel_allocations VALUES(catalog,v_plan_id,v_parcel_id,(item->>'ordinal')::integer,line_role,line_side,NULL,NULL,NULL,line_qty);
   ELSE
    INSERT INTO trading.crude_parcel_allocations VALUES(
     catalog,v_plan_id,v_parcel_id,(item->>'ordinal')::integer,line_role,line_side,
     (item->>'tradeId')::uuid,(item->>'tradeRevision')::integer,(item->>'instrumentId')::uuid,line_qty);
    IF item->>'nativeEventId' IS NOT NULL THEN
     PERFORM trading.crude_parcel_adopt_event(catalog,v_plan_id,(item->>'ordinal')::integer,(item->>'nativeEventId')::uuid,publication,requested_at,context);
    END IF;
    IF line_role='supply' THEN sum_supply=sum_supply+line_qty;ELSE sum_disp=sum_disp+line_qty;END IF;
   END IF;
  END LOOP;

  -- Replacing planning rows cannot discard actual native quantities or reuse a parcel.
  IF EXISTS(
   SELECT 1 FROM trading.crude_parcel_fulfillments old_fulfillment
   JOIN trading.crude_parcel_allocations old_line ON(old_line.catalog_id,old_line.plan_id,old_line.ordinal)=(old_fulfillment.catalog_id,old_fulfillment.plan_id,old_fulfillment.ordinal)
   WHERE(old_line.catalog_id,old_line.parcel_id)=(catalog,v_parcel_id) AND NOT EXISTS(
    SELECT 1 FROM trading.crude_parcel_fulfillments retained
    JOIN trading.crude_parcel_allocations new_line ON(new_line.catalog_id,new_line.plan_id,new_line.ordinal)=(retained.catalog_id,retained.plan_id,retained.ordinal)
    WHERE(retained.catalog_id,retained.plan_id,retained.native_event_id,retained.source_receipt_id)=(catalog,v_plan_id,old_fulfillment.native_event_id,old_fulfillment.source_receipt_id)
     AND(new_line.allocation_role,new_line.trade_id,new_line.trade_revision,new_line.quantity)=(old_line.allocation_role,old_line.trade_id,old_line.trade_revision,old_line.quantity)
   )
  ) THEN RAISE EXCEPTION 'crude_parcel_fulfillment';END IF;

  PERFORM trading.crude_parcel_require_fulfillment_lineage(catalog,v_plan_id);

  IF sum_supply>(gq.supply_qty-gq.split_out) OR sum_disp>(gq.disposition_qty-gq.split_out)
  THEN RAISE EXCEPTION 'crude_parcel_conservation';END IF;

  FOR trade_rec IN
   SELECT l.trade_id,l.trade_revision,l.allocation_role,sum(l.quantity) AS parcel_total,tr.quantity AS contract_qty
   FROM trading.crude_parcel_allocations l
   JOIN trading.crude_trade_revisions tr ON(tr.catalog_id,tr.trade_id,tr.revision)=(l.catalog_id,l.trade_id,l.trade_revision)
   WHERE(l.catalog_id,l.plan_id)=(catalog,v_plan_id) AND l.trade_id IS NOT NULL
   GROUP BY l.trade_id,l.trade_revision,l.allocation_role,tr.quantity
  LOOP
   other_used=trading.crude_parcel_trade_other_allocated(catalog,trade_rec.trade_id,trade_rec.trade_revision,
    CASE WHEN trade_rec.allocation_role='supply' THEN 1 ELSE -1 END,v_parcel_id,NULL,NULL,true);
   IF other_used+trade_rec.parcel_total>trade_rec.contract_qty THEN RAISE EXCEPTION 'crude_parcel_trade_capacity';END IF;
  END LOOP;

  result=jsonb_build_object('parcelId',v_parcel_id,'allocationPlanId',v_plan_id,'allocationRevision',gq.allocation_revision+1,'stateVersion',state_ver+1,'changed',true);
 END IF;

 result=jsonb_set(result,'{stateVersion}',to_jsonb(trading.crude_parcel_state_version(catalog,v_parcel_id,NULL,NULL,true)));
 INSERT INTO trading.crude_parcel_commands VALUES(catalog,operation,actor,v_parcel_id,cmd_kind,req_envelope,v_fact,result,deadline);

 -- Subtransaction 2: assemble post-write snapshot(s) with temporary context binding so managed
 -- backend re-verifies every rule, then roll back only the context binding via PZ343.
 BEGIN
  PERFORM security.use_market_context(catalog,context);
  PERFORM security.use_trading_context(catalog,cut_at);
  post_snapshot=trading.read_crude_parcel_snapshot(catalog,v_parcel_id,true);
  IF cmd_kind='split' THEN
   child_snapshot=trading.read_crude_parcel_snapshot(catalog,v_child_id,true);
  END IF;
  RAISE EXCEPTION USING ERRCODE='PZ343',MESSAGE='Crude parcel post-write snapshot assembled';
 EXCEPTION WHEN SQLSTATE 'PZ343' THEN NULL;END;

 PERFORM security.require_crude_parcel_commit(catalog,true,deadline);
 RETURN jsonb_build_object('outcome',result,'snapshot',post_snapshot,'childSnapshot',child_snapshot);
END$$;

-- Canonicalize the explicitly selected set of native handoff links for business-fact replay.
DO $$DECLARE source text;marker text=' RETURN result;';BEGIN
 SELECT pg_get_functiondef(p.oid) INTO STRICT source FROM pg_proc p
  WHERE p.oid='trading.crude_operational_fact(jsonb)'::regprocedure AND md5(p.prosrc)='f38fe08776eab2e454ba740506515668';
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_upgrade: native fact anchor changed';END IF;
 EXECUTE replace(source,marker,$patch$ IF body?'parcelAllocations' THEN
  result=result||jsonb_build_object('parcelAllocations',(SELECT jsonb_agg(jsonb_build_object('planId',(x->>'planId')::uuid,'ordinal',(x->>'ordinal')::integer)
   ORDER BY (x->>'planId')::uuid,(x->>'ordinal')::integer) FROM jsonb_array_elements(body->'parcelAllocations') x));
 END IF;
 RETURN result;$patch$);
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'crude_parcel_upgrade: unexpected native fact normalizer';
END$$;

-- Preserve the native writer; admit explicit parcel plan-line links before its quantity insert.
DO $$DECLARE source text;marker text;position integer;replacement text;BEGIN
 SELECT pg_get_functiondef(p.oid) INTO STRICT source FROM pg_proc p
  WHERE p.oid='security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)'::regprocedure
   AND md5(p.prosrc)='76e36aecad387ba7f61c94f42baae62f'
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND p.provolatile='v'
   AND NOT p.proisstrict AND NOT p.proleakproof AND p.proparallel='u'
   AND p.proconfig=ARRAY['search_path=pg_catalog']
   AND p.proacl='{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'::aclitem[];
 marker=$m$WHEN 'receipt' THEN ARRAY['quantity','titleTransferred','disposition','saleTradeId','saleRevision'] WHEN 'allocation' THEN ARRAY['receiptId','quantity','saleTradeId','saleRevision']$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>2 THEN RAISE EXCEPTION 'crude_parcel_upgrade: native schema anchor changed';END IF;
 replacement=$m$WHEN 'receipt' THEN ARRAY['quantity','titleTransferred','disposition','saleTradeId','saleRevision','parcelAllocations'] WHEN 'allocation' THEN ARRAY['receiptId','quantity','saleTradeId','saleRevision','parcelAllocations']$m$;
 position=strpos(source,marker);
 source=overlay(source placing replacement from position for length(marker));
 marker=$m$INSERT INTO trading.crude_operational_events VALUES(catalog,identity,trade,h.revision,version+1,command_kind,btrim(body->>'businessKey'),body->>'profile',at_time,btrim(body->>'evidence'),context,actor,publication,prior.id);$m$;
 IF (length(source)-length(replace(source,marker,'')))/length(marker)<>1 THEN RAISE EXCEPTION 'crude_parcel_upgrade: native event anchor changed';END IF;
 EXECUTE replace(source,marker,marker||E'\n PERFORM trading.crude_parcel_handoff(catalog,identity,body,context);');
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'crude_parcel_upgrade: unexpected helper security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)';
END$$;

DO $$DECLARE f record;BEGIN
 FOR f IN SELECT p.oid::regprocedure signature,n.nspname FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname IN('security','trading')
   AND(p.proname LIKE 'crude_parcel%' OR p.proname IN(
    'read_crude_parcel','read_crude_parcel_snapshot','record_crude_parcel_command','require_crude_parcel_commit',
    'guard_legacy_crude_receipt_parcel_capacity','guard_legacy_crude_allocation_parcel_capacity'
   )) LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
  IF f.nspname='security' THEN EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f.signature);END IF;
 END LOOP;
END$$;

COMMIT;
