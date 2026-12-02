-- D503 and D508: the split of a cut swing period, and the budget choice that comes with it, read the swing source's first
-- and last days before the composition validated them. The split cast them to dates, so a running amendment whose source
-- day was not a date, such as "2021-02-31" or "soon", failed with a server error; the budget choice refused a malformed day
-- as a missing choice; and the split and the restatement of a shared budget read a day PostgreSQL reads but the
-- composition does not, such as "infinity" or "today", as a term. They now read a source day only as the composition
-- does, an exact year-month-day date, and leave any other day to the composition's own refusal, so the amendment is
-- refused as a new trade with the same terms is.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);
SELECT 1 FROM security.epoch FOR UPDATE;

-- A gas side's day as the composition reads it: an exact year-month-day date, else null. The form is ISO, so the reading
-- does not depend on the session's date style.
CREATE FUNCTION trading.gas_source_day(day text) RETURNS date
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN day ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' AND pg_input_is_valid(day,'date') THEN day::date END
$$;
-- Whether a gas side names a first or last day the composition does not read, which is the composition's to refuse.
CREATE FUNCTION trading.gas_source_days_unread(side jsonb) RETURNS boolean
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT side->>'deliveryFrom' IS NOT NULL AND trading.gas_source_day(side->>'deliveryFrom') IS NULL
  OR side->>'deliveryTo' IS NOT NULL AND trading.gas_source_day(side->>'deliveryTo') IS NULL
$$;
ALTER FUNCTION trading.gas_source_day(text) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.gas_source_days_unread(jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.gas_source_day(text),trading.gas_source_days_unread(jsonb) FROM PUBLIC;

DO $patch$DECLARE target record;change record;definition text;BEGIN
 FOR target IN SELECT * FROM(VALUES
  -- A successor's first day that the composition does not read names no first-period statement; the composition refuses it.
  ('trading.gas_swing_split_fields(jsonb,jsonb,jsonb)','b50d7927ee1f9bae0f7787a82c4e7eadea1d40d68a1f329cbe5c4e5225a694d5',jsonb_build_array(
    jsonb_build_array($b$   AND (source->>'deliveryFrom')::date<=(cut->>'successorUntil')::date AND extract(day FROM (source->>'deliveryFrom')::date)<>1 THEN$b$,
     $a$   AND trading.gas_source_day(source->>'deliveryFrom')<=(cut->>'successorUntil')::date
   AND extract(day FROM trading.gas_source_day(source->>'deliveryFrom'))<>1 THEN$a$))),
  -- A source day the composition does not read is its refusal, not the split's.
  ('trading.gas_swing_split_refusal(jsonb,jsonb,jsonb,jsonb)','c13c30e4cd4cab9a41050a815ba3686174d65e9a9775dbbc6af1869088c4a758',jsonb_build_array(
    jsonb_build_array($b$BEGIN
 IF jsonb_typeof(successor)='object' AND (source->>'deliveryTo')::date>(cut->>'termThrough')::date+1$b$,
     $a$BEGIN
 -- A swing source's day that the composition does not read is the composition's own refusal, as for a new trade.
 IF trading.gas_source_days_unread(source) THEN RETURN NULL;END IF;
 IF jsonb_typeof(successor)='object' AND trading.gas_source_day(source->>'deliveryTo')>(cut->>'termThrough')::date+1$a$))),
  -- Nor is it a missing or misstated budget choice.
  ('trading.gas_swing_budget_refusal(jsonb,jsonb,jsonb,jsonb,jsonb)','aa0fd0c38f4abd3eb525ef67443061a9023a9e475c84ff1d6abb8ddbe6ad6b48',jsonb_build_array(
    jsonb_build_array($b$BEGIN
 IF split->>'code'='gas_amendment_swing_extension' THEN RETURN split;END IF;$b$,
     $a$BEGIN
 -- A swing source's day that the composition does not read is the composition's own refusal, as for a new trade.
 IF trading.gas_source_days_unread(source) THEN RETURN NULL;END IF;
 IF split->>'code'='gas_amendment_swing_extension' THEN RETURN split;END IF;$a$))),
  -- The restatement check leaves to the composition exactly the days it does not read, "infinity" among them.
  ('trading.gas_swing_restatement_refusal(uuid,uuid,date,jsonb,jsonb)','f84b22ac7639d4fdc079a88c793b9a978415b26a6385e24a4fd383a33ade95e0',jsonb_build_array(
    jsonb_build_array($b$   WHERE pg_input_is_valid(x->>'quantity','numeric') IS FALSE OR pg_input_is_valid(x->>'deliveryFrom','date') IS FALSE
    OR pg_input_is_valid(x->>'deliveryTo','date') IS FALSE)$b$,
     $a$   WHERE pg_input_is_valid(x->>'quantity','numeric') IS FALSE OR trading.gas_source_days_unread(x))$a$)))
 )v(signature,hash,changes) LOOP
  definition=pg_get_functiondef(to_regprocedure(target.signature));
  IF definition IS NULL OR encode(sha256(convert_to(definition,'UTF8')),'hex')<>target.hash
  THEN RAISE EXCEPTION 'gas_swing_source_day_upgrade: unexpected %',target.signature USING ERRCODE='55000';END IF;
  FOR change IN SELECT c->>0 before_text,c->>1 after_text FROM jsonb_array_elements(target.changes) c LOOP
   IF(length(definition)-length(replace(definition,change.before_text,'')))/length(change.before_text)<>1
   THEN RAISE EXCEPTION 'gas_swing_source_day_upgrade: unexpected text in %',target.signature USING ERRCODE='55000';END IF;
   definition=replace(definition,change.before_text,change.after_text);
  END LOOP;
  EXECUTE definition;
 END LOOP;
END$patch$;
COMMIT;
