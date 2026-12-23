-- module: power
-- Captured settlement that holds the native mark on an ended hour until its
-- price is due. The lag is an explicit term of the output; none is assumed.
-- An actual-only prefix admits this policy beside the DA release replay.
-- Drain preview admission before applying this schema change.
BEGIN;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);
DO $guards$DECLARE item record;BEGIN
 FOR item IN SELECT * FROM(VALUES
  ('market_data.guard_power_settlement_publication()','e476aa042d06174b2895d18225f410c5bbfddfe4847a02b6e5cb9ef183916a78'),
  ('market_data.guard_power_interval_publication()','3527622cf727f7603d480048799bf5da59bb530e0eeaec0c45f4260e60cdf198'),
  ('market_data.power_saved_sources(uuid,uuid,integer)','13e1b3a799b682e7728a4a2c68b727058590b548c289fd7cca4b40ca640b2f7a'),
  ('market_data.retain_power_actual_prefix(uuid,uuid,integer,timestamptz)','e8404b44847120445ead0aee6daddd7fbb28da3281b7af61c4fc9db72cc58033')
 ) d(signature,digest) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(item.signature)
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner'
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=item.digest)
  THEN RAISE EXCEPTION 'power_held_mark_upgrade: changed dependency %',item.signature;END IF;
 END LOOP;
END$guards$;

-- Every replacement must find its text exactly once.
CREATE FUNCTION pg_temp.replace_once(body text,needle text,replacement text) RETURNS text
LANGUAGE plpgsql AS $$BEGIN
 IF length(body)-length(replace(body,needle,''))<>length(needle) THEN RAISE EXCEPTION 'power_held_mark_upgrade: %',needle;END IF;
 RETURN replace(body,needle,replacement);
END$$;

DO $upgrade$DECLARE body text;signature regprocedure;BEGIN
 -- The lag is a scalar policy term, validated with its policy below.
 FOREACH signature IN ARRAY ARRAY['market_data.guard_power_interval_publication()'::regprocedure,
  'market_data.power_saved_sources(uuid,uuid,integer)'::regprocedure] LOOP
  EXECUTE pg_temp.replace_once(pg_get_functiondef(signature),
   $old$ARRAY['settlementPolicy','projectionPolicy','shapePolicy']$old$,
   $new$ARRAY['settlementPolicy','settlementDueMinutes','projectionPolicy','shapePolicy']$new$);
 END LOOP;

 body=pg_get_functiondef('market_data.guard_power_settlement_publication()'::regprocedure);
 body=pg_temp.replace_once(body,
  $old$IF node.parameters ?| ARRAY['settlementPolicy','projectionPolicy'] THEN$old$,
  $new$IF node.parameters ?| ARRAY['settlementPolicy','settlementDueMinutes','projectionPolicy'] THEN$new$);
 body=pg_temp.replace_once(body,
  $old$NOT IN('captured_required_for_ended_v1','pjm_da_normal_release_replay_v1')) OR$old$,
  $new$NOT IN('captured_required_for_ended_v1','pjm_da_normal_release_replay_v1','captured_held_mark_until_due_v1')) OR
     (node.parameters->>'settlementPolicy'='captured_held_mark_until_due_v1')<>(node.parameters ? 'settlementDueMinutes') OR
     (CASE WHEN NOT node.parameters ? 'settlementDueMinutes' THEN false
      WHEN jsonb_typeof(node.parameters->'settlementDueMinutes')='string'
       AND node.parameters->>'settlementDueMinutes' ~ '^[1-9][0-9]{0,4}$' THEN (node.parameters->>'settlementDueMinutes')::integer NOT BETWEEN 1 AND 10080
      ELSE true END) OR$new$);
 EXECUTE body;

 body=pg_get_functiondef('market_data.retain_power_actual_prefix(uuid,uuid,integer,timestamptz)'::regprocedure);
 body=pg_temp.replace_once(body,$old$IF NOT FOUND OR b.market<>'DA' OR first_instant IS NULL$old$,$new$IF NOT FOUND OR first_instant IS NULL$new$);
 body=pg_temp.replace_once(body,
  $old$node.parameters->>'settlementPolicy' IS DISTINCT FROM 'pjm_da_normal_release_replay_v1'$old$,
  $new$node.parameters->>'settlementPolicy' IS NULL
   OR node.parameters->>'settlementPolicy' NOT IN('pjm_da_normal_release_replay_v1','captured_held_mark_until_due_v1')
   OR(node.parameters->>'settlementPolicy'='pjm_da_normal_release_replay_v1' AND b.market<>'DA')$new$);
 EXECUTE body;
END$upgrade$;
COMMIT;
