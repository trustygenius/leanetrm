-- Exercise, assignment, instructions and expiry are recorded only through Lifecycle. The direct event producers, without a
-- runtime grant since 0262, are dropped, and the option status read reports booking operations only.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DO $guard$DECLARE p pg_proc;BEGIN
 SELECT * INTO p FROM pg_proc WHERE oid='security.futures_option_operation_status(uuid,uuid)'::regprocedure;
 IF encode(sha256(convert_to(p.prosrc,'UTF8')),'hex')<>'02bdb3307335396e894736b4e2be70d2d693329e937c7b50b81c0b811d1cec7d'
  OR p.proowner<>'openetrm_security_owner'::regrole OR NOT p.prosecdef OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog']
  OR p.provolatile<>'v' OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u'
  OR p.proacl::text IS DISTINCT FROM '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'
  OR p.prolang<>(SELECT oid FROM pg_language WHERE lanname='plpgsql')
 THEN RAISE EXCEPTION 'option_status_upgrade: unexpected helper security.futures_option_operation_status(uuid,uuid)';END IF;
END$guard$;
DROP FUNCTION security.record_futures_option_event(uuid,uuid,uuid,text,numeric,timestamptz);
DROP FUNCTION security.process_futures_option_expiry(uuid,uuid,uuid,uuid,uuid[]);
CREATE OR REPLACE FUNCTION security.futures_option_operation_status(catalog uuid,operation uuid) RETURNS jsonb
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;until_at timestamptz;r trading.futures_option_trade_revisions;result jsonb;BEGIN
 until_at=settlement_data.futures_margin_preview_authority(catalog);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'lifecycle_input';END IF;
 -- Bookings take this fence, so a negative status cannot race a booking still in flight.
 PERFORM pg_advisory_xact_lock(730849102);PERFORM lifecycle.require_read(catalog,until_at);
 SELECT actor_id INTO STRICT actor FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 SELECT * INTO r FROM trading.futures_option_trade_revisions t WHERE(t.catalog_id,t.operation_id,t.actor_id)=(catalog,operation,actor);
 IF r.trade_id IS NULL THEN result=jsonb_build_object('found',false);
 ELSE
  PERFORM lifecycle.require_option_origin(catalog,r.trade_id,r.revision,until_at);
  result=jsonb_build_object('found',true,'operationId',operation,'tradeId',r.trade_id,'revision',r.revision,
   'optionInstrumentId',r.option_instrument_id,'premiumInstrumentId',r.premium_instrument_id);
 END IF;
 PERFORM lifecycle.require_read(catalog,until_at);RETURN result;
END$$;
COMMIT;
