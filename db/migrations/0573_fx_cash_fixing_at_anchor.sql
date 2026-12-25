-- module: core
-- A second scheduled FX cash fixing policy (D642). An FX curve definition names
-- how the payment instant of a cash flow selects its scheduled bundle:
-- fx_scheduled_final_mid_v1 takes the latest bundle whose scheduled release has
-- passed, fx_scheduled_final_mid_v2 the latest whose scheduled anchor has passed.
-- No row is rewritten. A sealed definition keeps the policy it was sealed with,
-- and a definition adopts the anchor policy in a new definition revision.
-- Current consumers: FxReportingStore, through FxFixingSchedule and
-- FxFixingSelection, and security.read_fx_curves.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
-- The FX operations hold the epoch shared until they commit and take the
-- advisory lock after they have read a definition. Taking the epoch first keeps
-- that order, so the table lock below never waits on a reader that waits here.
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
LOCK TABLE market_data.fx_curves IN ACCESS EXCLUSIVE MODE;

-- A locally changed constraint is never silently replaced. The table lock above
-- makes the constraint read here the one that is dropped.
DO $$DECLARE found text;
BEGIN
 SELECT pg_get_constraintdef(oid) INTO found FROM pg_constraint
  WHERE conrelid='market_data.fx_curves'::regclass AND conname='fx_curves_fixing_policy_check';
 IF found IS DISTINCT FROM $c$CHECK ((fixing_policy = 'fx_scheduled_final_mid_v1'::text))$c$ THEN
  RAISE EXCEPTION 'fx_cash_fixing_policy: unexpected fixing policy constraint %',coalesce(found,'(none)');
 END IF;
END$$;
ALTER TABLE market_data.fx_curves DROP CONSTRAINT fx_curves_fixing_policy_check;
ALTER TABLE market_data.fx_curves ADD CONSTRAINT fx_curves_fixing_policy_check
 CHECK(fixing_policy IN('fx_scheduled_final_mid_v1','fx_scheduled_final_mid_v2'));
COMMIT;
