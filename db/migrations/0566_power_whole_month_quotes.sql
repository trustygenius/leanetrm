-- module: power
-- The scalar projectionPolicy already travels with the immutable curve version.
-- Extend only its publication check, retaining the exact source and release rules.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $upgrade$
DECLARE
 body text=pg_get_functiondef('market_data.guard_power_settlement_publication()'::regprocedure);
 prior text=$old$node.parameters->>'projectionPolicy' IS DISTINCT FROM 'flat_native_mark_replace_actual_v1'$old$;
BEGIN
 IF length(body)-length(replace(body,prior,''))<>length(prior) THEN
  RAISE EXCEPTION 'Unexpected power settlement publication guard';
 END IF;
 EXECUTE replace(body,prior,$new$coalesce(node.parameters->>'projectionPolicy','') NOT IN
       ('flat_native_mark_replace_actual_v1','flat_whole_month_residual_v1') OR
     (node.parameters->>'projectionPolicy'='flat_whole_month_residual_v1' AND (
       node.parameters->>'implementation' IS DISTINCT FROM 'flat_forward_only_v1' OR
       node.parameters->>'settlementPolicy' NOT IN ('captured_required_for_ended_v1','pjm_da_normal_release_replay_v1') OR
       node.parameters ? 'shapePolicy' OR
       right(node.parameters->>'from',3) IS DISTINCT FROM '-01' OR
       right(node.parameters->>'to',3) IS DISTINCT FROM '-01' OR
       EXISTS (
        -- Each native product needs one full quote per month. A daily quote
        -- may refine that product once on a given date. Stubs cannot do so.
        SELECT 1 FROM market_data.custom_curve_node_sources s
        CROSS JOIN LATERAL generate_series((node.parameters->>'from')::date::timestamp,
          (node.parameters->>'to')::date - interval '1 month',interval '1 month') AS months(first_day)
        LEFT JOIN market_data.curve_members m ON (m.catalog_id,m.revision_id,m.curve_code)=
          (s.source_catalog_id,s.source_revision_id,s.source_curve_code)
        LEFT JOIN market_data.contracts k ON (k.catalog_id,k.revision_id,k.id)=(m.catalog_id,m.revision_id,m.contract_id)
          AND k.delivery_from<first_day+interval '1 month' AND k.delivery_to>first_day
        WHERE (s.catalog_id,s.curve_id,s.version)=(node.catalog_id,node.curve_id,node.version)
        GROUP BY s.node_id,first_day
        HAVING count(*) FILTER (WHERE k.delivery_from=first_day AND k.delivery_to=first_day+interval '1 month')<>1
           OR count(k.id)<>1+count(DISTINCT k.delivery_from) FILTER (WHERE k.delivery_to=k.delivery_from+1)
       )
     ))$new$);
END
$upgrade$;
COMMIT;
