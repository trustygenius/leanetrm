-- module: power
-- A location has a price curve for each of its markets, day-ahead and real-time, and a contract to deliver power there can
-- name the market it settles on (D655). Until now a location had one curve, whose market every contract there followed.
--
-- A contract that names no market keeps what it had: the location's first curve prices it, also after the location is given
-- a second. The first curve is marked, so nothing is read from the order of the records. Every curve a location has now is
-- its only one and is marked. No contract, curve, activation, request or outcome changes.
-- Current consumers: security.publish_power_location, security.read_power_locations, security.power_location_markets,
-- security.retain_ppa_terms and security.ppa_side_document.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- The functions this migration changes are exactly those it was written against.
DO $guard$
DECLARE spec record;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.publish_power_location(uuid,uuid,text,text,timestamptz,timestamptz,uuid,uuid,text,jsonb)','161ed0bdf5ea5fbad7f5c36a3aef2f85',true,'v',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.read_power_locations(uuid,uuid,uuid,jsonb)','73b5906838d55f5d615ed86486f951ee',true,'v',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.retain_ppa_terms(uuid,jsonb,integer,timestamptz,uuid)','babba6fb1f4f0be8f94ff30654906cb1',true,'v','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.ppa_side_document(uuid,uuid)','8d6614500d5d5e0b3d0b91513bd1292a',false,'s','{openetrm_security_owner=X/openetrm_security_owner}')
 )v(signature,source_hash,definer,volatility,privileges) LOOP
  PERFORM 1 FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature) AND md5(p.prosrc)=spec.source_hash
   AND p.proowner='openetrm_security_owner'::regrole AND p.prosecdef=spec.definer AND p.provolatile=spec.volatility::"char"
   AND p.proconfig=ARRAY['search_path=pg_catalog'] AND p.proacl=spec.privileges::aclitem[];
  IF NOT FOUND THEN RAISE EXCEPTION 'power_location_markets: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
 END LOOP;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='trading.ppa_sides'::regclass AND conname='ppa_sides_check9'
   AND pg_get_constraintdef(oid) LIKE '%definition_version =%WHEN ''energy''::text THEN ''power_physical_side_v3''::text%')
 THEN RAISE EXCEPTION 'power_location_markets: unexpected contract version rule' USING ERRCODE='55000';END IF;
END$guard$;

-- One curve per market of a location. A request keeps its record of the curve it assigned, which identifies the assignment.
ALTER TABLE market_data.power_location_binding_requests DROP CONSTRAINT power_location_binding_reques_catalog_id_definition_revisi_fkey;
ALTER TABLE market_data.power_location_graph_bindings DROP CONSTRAINT power_location_graph_bindings_pkey;
ALTER TABLE market_data.power_location_graph_bindings ADD PRIMARY KEY(catalog_id,definition_revision_id,location_code,market);
ALTER TABLE market_data.power_location_binding_requests ADD COLUMN curve_id uuid GENERATED ALWAYS AS((payload->>'curve')::uuid) STORED;
ALTER TABLE market_data.power_location_binding_requests ALTER COLUMN curve_id SET NOT NULL;
ALTER TABLE market_data.power_location_binding_requests ADD FOREIGN KEY(catalog_id,curve_id) REFERENCES market_data.power_location_graph_bindings(catalog_id,curve_id);

-- Whether the curve prices the contracts at its location that name no market.
ALTER TABLE market_data.power_location_graph_bindings ADD COLUMN prices_unnamed boolean NOT NULL DEFAULT true;
ALTER TABLE market_data.power_location_graph_bindings ALTER COLUMN prices_unnamed DROP DEFAULT;
CREATE UNIQUE INDEX power_location_unnamed_market ON market_data.power_location_graph_bindings(catalog_id,definition_revision_id,location_code) WHERE prices_unnamed;

-- The market a physical delivery settles on, where its contract names one.
ALTER TABLE trading.ppa_sides ADD COLUMN market text CHECK(market IN('DA','RT')),
 ADD CONSTRAINT ppa_side_market CHECK(market IS NULL OR kind='energy');
ALTER TABLE trading.ppa_sides DROP CONSTRAINT ppa_sides_check9;
ALTER TABLE trading.ppa_sides ADD CONSTRAINT ppa_sides_check9 CHECK(definition_version=CASE kind
 WHEN 'fixed' THEN 'FixedSide_v5' WHEN 'indexed' THEN 'FloatingSide_v9'
 WHEN 'energy' THEN CASE WHEN market IS NULL THEN 'power_physical_side_v3' ELSE 'power_physical_side_v4' END
 WHEN 'certificate' THEN 'ppa_certificate_delivery_v3' WHEN 'capacity' THEN 'ppa_capacity_delivery_v3' END) NOT VALID;

DO $patch$DECLARE source text;item record;BEGIN
 FOR item IN SELECT * FROM(VALUES
  ('security.retain_ppa_terms(uuid,jsonb,integer,timestamptz,uuid)',
   $a$ARRAY['kind','quantity','paymentRule','location','fixedPrice','indexPrice','attribute','calendarPolicy']);$a$,
   $b$ARRAY['kind','quantity','paymentRule','location','fixedPrice','indexPrice','attribute','calendarPolicy']||CASE WHEN side ? 'market' THEN ARRAY['market'] ELSE ARRAY[]::text[] END);
  IF side ? 'market' AND(side->>'kind' IS DISTINCT FROM 'energy' OR side->>'market' IS NULL OR side->>'market' NOT IN('DA','RT')) THEN RAISE EXCEPTION 'ppa_input' USING ERRCODE='P0001';END IF;$b$),
  ('security.retain_ppa_terms(uuid,jsonb,integer,timestamptz,uuid)',
   $a$WHEN 'energy' THEN 'power_physical_side_v3'$a$,
   $b$WHEN 'energy' THEN CASE WHEN side ? 'market' THEN 'power_physical_side_v4' ELSE 'power_physical_side_v3' END$b$),
  ('security.retain_ppa_terms(uuid,jsonb,integer,timestamptz,uuid)',
   $a$settlement_index,settlement_policy,canonical_side);$a$,$b$settlement_index,settlement_policy,canonical_side,side->>'market');$b$),
  ('security.ppa_side_document(uuid,uuid)',
   $a$'rule',s.capacity_rule) END)
 FROM trading.ppa_sides s$a$,$b$'rule',s.capacity_rule) END)||CASE WHEN s.market IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('market',s.market) END
 FROM trading.ppa_sides s$b$)
 )v(signature,before,after) LOOP
  source=pg_get_functiondef(item.signature::regprocedure);
  IF length(source)-length(replace(source,item.before,''))<>length(item.before) THEN RAISE EXCEPTION 'power_location_markets: % changed',item.signature USING ERRCODE='55000';END IF;
  EXECUTE replace(source,item.before,item.after);
 END LOOP;
END$patch$;

-- As before, except that another market of a location is another assignment. Only its first curve prices contracts that name none.
CREATE OR REPLACE FUNCTION security.publish_power_location(catalog uuid, definition uuid, location text, market text, first_instant timestamp with time zone, last_instant timestamp with time zone, curve uuid, operation uuid, policy text, contract jsonb)
 RETURNS jsonb
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog'
AS $$
DECLARE b market_data.power_location_graph_bindings;r market_data.revisions;result jsonb;actor uuid;payload jsonb;prior market_data.power_location_binding_requests;
BEGIN
 IF NOT security.current_write_context() OR NOT security.market_access(catalog,'SealMarketDefinitions') OR NOT security.custom_curve_source_visible(catalog,definition)
 THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
 PERFORM security.lock_workspace(730849102,catalog);
 actor=security.custom_curve_actor(catalog,'SealMarketDefinitions');
 IF actor IS NULL THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'power_location_input';END IF;
 payload=jsonb_build_object('definition',definition,'location',location,'market',market,'from',first_instant,'to',last_instant,'curve',curve,'policy',policy,'activation',contract);
 SELECT * INTO prior FROM market_data.power_location_binding_requests q WHERE(q.catalog_id,q.actor_id,q.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.payload<>payload THEN RAISE EXCEPTION 'power_location_conflict';END IF;
  PERFORM security.read_custom_curve_activation(catalog,curve,1);
  IF NOT security.current_write_context() OR NOT security.market_access(catalog,'SealMarketDefinitions') OR NOT security.custom_curve_source_visible(catalog,definition)
  THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
  RETURN prior.response;
 END IF;
 IF policy IS DISTINCT FROM 'follow_location_activation_v1' OR market IS NULL OR market NOT IN('DA','RT') OR location IS NULL
  OR NOT isfinite(first_instant) OR NOT isfinite(last_instant) OR first_instant>=last_instant OR first_instant IS NULL OR last_instant IS NULL
 THEN RAISE EXCEPTION 'power_location_input';END IF;
 SELECT * INTO r FROM market_data.revisions WHERE(catalog_id,id)=(catalog,definition);
 IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM ref_data.locations l WHERE(l.catalog_id,l.revision_id,l.code)=(r.reference_catalog_id,r.reference_revision_id,location))
 THEN RAISE EXCEPTION 'power_location_input';END IF;
 SELECT * INTO b FROM market_data.power_location_graph_bindings g WHERE(g.catalog_id,g.definition_revision_id,g.location_code,g.market)=(catalog,definition,location,publish_power_location.market);
 IF FOUND THEN
  IF(b.policy,b.delivery_from,b.delivery_to,b.curve_id) IS DISTINCT FROM(policy,first_instant,last_instant,curve) THEN RAISE EXCEPTION 'power_location_conflict';END IF;
 ELSE
  IF EXISTS(SELECT 1 FROM market_data.custom_curve_activation_plans p WHERE(p.catalog_id,p.curve_id)=(catalog,curve))
   OR EXISTS(SELECT 1 FROM market_data.location_valuation_assignments a WHERE(a.catalog_id,a.revision_id,a.location_code,a.attribute)=(catalog,definition,location,'energy')
    AND a.effective_from<last_instant AND first_instant<a.effective_to)
  THEN RAISE EXCEPTION 'power_location_conflict';END IF;
 END IF;
 IF b.curve_id IS NULL THEN
  result=security.publish_custom_curve_activation(catalog,curve,operation,0,contract);
 ELSE
  IF NOT EXISTS(SELECT 1 FROM market_data.custom_curve_activation_plans p WHERE(p.catalog_id,p.curve_id,p.revision)=(catalog,curve,1) AND p.payload-'reason'=contract-'reason')
  THEN RAISE EXCEPTION 'power_location_conflict';END IF;
  result=security.read_custom_curve_activation(catalog,curve,1)-'knownFrom';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM market_data.custom_curve_activation_segments s WHERE(s.catalog_id,s.curve_id,s.revision)=(catalog,curve,1))
  OR EXISTS(SELECT 1 FROM market_data.custom_curve_activation_segments s WHERE(s.catalog_id,s.curve_id,s.revision)=(catalog,curve,1)
   AND NOT market_data.power_output_matches(catalog,curve,s.version,s.output_node,definition,location,market))
 THEN RAISE EXCEPTION 'power_location_output';END IF;
 IF b.curve_id IS NULL THEN
  INSERT INTO market_data.power_location_graph_bindings VALUES(catalog,definition,location,r.reference_catalog_id,r.reference_revision_id,market,'energy',policy,first_instant,last_instant,curve,1,
   NOT EXISTS(SELECT 1 FROM market_data.power_location_graph_bindings g WHERE(g.catalog_id,g.definition_revision_id,g.location_code)=(catalog,definition,location)));
 END IF;
 IF NOT security.current_write_context() OR NOT security.market_access(catalog,'SealMarketDefinitions') OR NOT security.custom_curve_source_visible(catalog,definition)
 THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
 INSERT INTO market_data.power_location_binding_requests VALUES(catalog,actor,operation,definition,location,payload,result);
 RETURN result;
END$$;

-- As before, except that a demand can name its market. One that names none reads the curve that prices such contracts.
CREATE OR REPLACE FUNCTION security.read_power_locations(catalog uuid, definition uuid, context uuid, demands jsonb)
 RETURNS SETOF jsonb
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog'
AS $$
DECLARE b market_data.power_location_graph_bindings;plan jsonb;t security.operation_knowledge;r market_data.revisions;
 prefix market_data.power_location_actual_prefixes;first_instant timestamptz;
BEGIN
 IF NOT security.custom_curve_source_visible(catalog,definition) THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO t FROM security.operation_knowledge WHERE(catalog_id,id)=(catalog,context);
 IF NOT FOUND OR jsonb_typeof(demands) IS DISTINCT FROM 'array' OR jsonb_array_length(demands)>4096 THEN RAISE EXCEPTION 'power_location_input';END IF;
 IF EXISTS(SELECT 1 FROM jsonb_array_elements(demands) d WHERE d->>'market' NOT IN('DA','RT')) THEN RAISE EXCEPTION 'power_location_input';END IF;
 SELECT * INTO r FROM market_data.revisions WHERE(catalog_id,id)=(catalog,definition);
 PERFORM security.ppa_require_market(catalog,definition,r.reference_catalog_id,r.reference_revision_id,context,t.effective_on::timestamp AT TIME ZONE 'UTC',ARRAY[]::uuid[]);
 FOR b IN SELECT * FROM market_data.power_location_graph_bindings assigned WHERE(assigned.catalog_id,assigned.definition_revision_id)=(catalog,definition)
  AND EXISTS(SELECT 1 FROM jsonb_array_elements(demands) d WHERE d->>'location'=assigned.location_code
   AND CASE WHEN d->>'market' IS NULL THEN assigned.prices_unnamed ELSE d->>'market'=assigned.market END) LOOP
  IF NOT EXISTS(SELECT 1 FROM market_data.custom_curve_activation_plans p JOIN market_data.custom_curve_activation_receipts k USING(catalog_id,publication_order,publication_xid)
    WHERE(p.catalog_id,p.curve_id,p.revision)=(b.catalog_id,b.curve_id,b.activation_revision) AND k.known_from<=t.known_at) THEN CONTINUE;END IF;
  IF NOT security.reference_version_visible(b.reference_catalog_id,b.reference_revision_id) THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
  plan=security.read_custom_curve_activation_at(catalog,b.curve_id,NULL,t.known_at);
  IF plan IS NULL THEN RAISE EXCEPTION 'power_location_activation';END IF;
  SELECT * INTO prefix FROM market_data.power_location_actual_prefixes p WHERE(p.catalog_id,p.curve_id,p.activation_revision)=(catalog,b.curve_id,(plan->>'revision')::integer);
  first_instant=coalesce(prefix.actual_from,b.delivery_from);
  IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(demands) d WHERE d->>'location'=b.location_code
    AND CASE WHEN d->>'market' IS NULL THEN b.prices_unnamed ELSE d->>'market'=b.market END AND(d->>'from')::timestamptz<b.delivery_to AND first_instant<(d->>'to')::timestamptz) THEN CONTINUE;END IF;
  IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER') THEN RAISE EXCEPTION 'power_location_worker_unsupported';END IF;
  RETURN NEXT to_jsonb(b)||jsonb_build_object('activation',plan,'binding_revision',1,'delivery_from',first_instant,
   'actual_only_from',prefix.actual_from,'actual_only_to',CASE WHEN prefix.curve_id IS NOT NULL THEN b.delivery_from END,'prefix_activation_revision',prefix.activation_revision,'prefix_policy',prefix.policy);
 END LOOP;
 IF NOT security.custom_curve_source_visible(catalog,definition) THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
END$$;

-- The markets each location has a curve for and the delivery that curve prices, as known at a time. Without a time, every
-- curve recorded so far, which is what new terms have to answer for.
CREATE FUNCTION security.power_location_markets(catalog uuid,definition uuid,known timestamptz)
RETURNS TABLE(location text,market text,delivery_from timestamptz,delivery_to timestamptz)
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 IF NOT security.market_access(catalog,'ReadMarketData') OR NOT security.custom_curve_source_visible(catalog,definition)
 THEN RAISE EXCEPTION 'power_location_denied' USING ERRCODE='42501';END IF;
 RETURN QUERY SELECT b.location_code::text,b.market,coalesce(x.actual_from,b.delivery_from)::timestamptz,b.delivery_to::timestamptz
  FROM market_data.power_location_graph_bindings b
  CROSS JOIN LATERAL(SELECT max(p.revision) AS revision FROM market_data.custom_curve_activation_plans p
   WHERE(p.catalog_id,p.curve_id)=(b.catalog_id,b.curve_id) AND(known IS NULL OR EXISTS(SELECT 1 FROM market_data.custom_curve_activation_receipts k
    WHERE(k.catalog_id,k.publication_order,k.publication_xid)=(p.catalog_id,p.publication_order,p.publication_xid) AND k.known_from<=known))) plan
  LEFT JOIN market_data.power_location_actual_prefixes x ON(x.catalog_id,x.curve_id,x.activation_revision)=(b.catalog_id,b.curve_id,plan.revision)
  WHERE(b.catalog_id,b.definition_revision_id)=(catalog,definition) AND plan.revision>=b.activation_revision ORDER BY b.location_code,b.market;
END$$;
ALTER FUNCTION security.power_location_markets(uuid,uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.power_location_markets(uuid,uuid,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.power_location_markets(uuid,uuid,timestamptz) TO openetrm_runtime;
COMMIT;
