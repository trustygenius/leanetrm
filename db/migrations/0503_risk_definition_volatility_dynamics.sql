-- A saved risk run definition states the option volatility dynamics its runs use where the choice applies. Every version
-- saved before ran with sticky strike wherever the choice applied, so each states sticky strike; its name, preset, books,
-- sizes and save outcome stay as recorded. Risk jobs are left as they are: each runs only on workers with the engine that
-- admitted it.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
-- Adding the column states sticky strike for every recorded version without rewriting a row; a new version names its own.
ALTER TABLE risk.run_definition_versions ADD COLUMN volatility_dynamics text NOT NULL DEFAULT 'sticky_strike_v1'
 CHECK(volatility_dynamics IN('sticky_strike_v1','sticky_moneyness_model_v1'));
ALTER TABLE risk.run_definition_versions ALTER COLUMN volatility_dynamics DROP DEFAULT;
COMMIT;
