-- module: core
-- Current consumers: MarketDates, MarketDateInputs, MarketReads, RateCurveResolver
-- and every runtime operation finalizing via security.finish_operation_read.
--
-- 1. Make security.certify_market_publications(uuid) set-based (O(distinct_xids)
--    commit-timestamp checks and one bulk receipt insert instead of row-by-row
--    PL/pgSQL loops over tens of thousands of knowledge events).
-- 2. Add a pure-read fast path to security.finish_operation_read() when no other
--    table participating in a deferrable constraint was modified in the transaction,
--    preserving full seal checks on writes, request_contexts-only deferred triggers
--    and automatic fallback if security.check_operation_seals() drifts.
-- 3. Deduplicate publication source checks and JSON assembly per distinct winning
--    publication in security.read_request_catalogues(uuid, date[]) for current reads,
--    with exact SHA-256 scalar-drift fallback to security.read_request_catalogue.
-- 4. Add set-based security.read_market_close_replaced_counts(uuid, text) and
--    security.read_market_close_header_checks(uuid, uuid[]) mirroring 0482's
--    bounded close visibility, policy attestation and scalar fallback contracts.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';

DO $guard$
DECLARE h record;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR UPDATE;
 PERFORM pg_advisory_xact_lock(730849102);
 FOR h IN SELECT * FROM(VALUES
  ('security.finish_operation_read()',
   '9116aed2d5b92c6db19b1e80894e967e6299c09a4ee53e8017e893188b816c94',
   true,
   '["openetrm_risk_worker=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.check_operation_seals()',
   'ba83ceb596cf6780ce758ad8c5e7b1e045d6994f9e619eb9679f2b1bcf6e382f',
   true,
   '["openetrm_risk_worker=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.certify_market_publications(uuid)',
   'df65467eed2a38005bf07658150897e7790dc3f856c4282dda8c2bd660256964',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.read_request_catalogues(uuid,date[])',
   'e706bd10ead6aba5a5a178b39c9beb7db5f04c675b83e7a1ec14952e241c52d9',
   false,
   '["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.read_request_catalogue(uuid,date)',
   'eec83d6b82f9ff3841ad0ac263c974be75517f114d97bb9ede93161f9f6bae86',
   true,
   '["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.read_current_catalogue(uuid,date)',
   '4609ae0bef33cdb13ea68fb6115e3537f1e3a721df18bce0e36df155e0caadca',
   true,
   '["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.require_catalogue_sources(uuid,uuid)',
   '6052267ee6df997326ddf2473e76548d58c9311f1fa9e589837ee43198435b53',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog']),
  ('security.catalogue_json(uuid,uuid)',
   'daafc2fa4c5e200ad8c1a11c3dcf4b18eb7eae80e69c6e39ed914035e1dd44f9',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   's',
   ARRAY['search_path=pg_catalog']),
  ('security.market_close_visible(uuid,uuid)',
   '1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8',
   true,
   '["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog','jit=off']),
  ('security.market_close_batch_visible(uuid,uuid[])',
   '1f7d99a78e537d17efb0be9495474b37c66f45bc868f4207dab3a6a7cf990075',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog','jit=off']),
  ('security.market_close_batch_authority(uuid,uuid[],timestamptz)',
   'd245a7e094d2a231c42080c6ac506b307c0493a81a3b1bca3c5c10aedb35dec9',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog','jit=off']),
  ('security.close_in_force(uuid,text,date)',
   '4693a0cd1b29c094b4de21027b94aab20e3de2b3fa48fc437309534161c52e03',
   true,
   '["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   's',
   ARRAY['search_path=pg_catalog']),
  ('security.exact_market_closes_policy()',
   '00e1278cd16fbf4fcc0b85a9b0265283634fd7c87de0528d43cb4970711fa0be',
   true,
   '["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   's',
   ARRAY['search_path=pg_catalog']),
  ('security.authority_until(text)',
   '0f5f3876f32b2f491490ae4cd8f5dab663040836d89366a158ec514bf9a3f403',
   true,
   '["openetrm_risk_worker=X/openetrm_security_owner","openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb,
   'v',
   ARRAY['search_path=pg_catalog'])
 ) reviewed(signature,hash,secdef,acl,volatility,config) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(h.signature)
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=h.hash
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef=h.secdef
   AND NOT p.proisstrict AND NOT p.proleakproof AND p.provolatile=h.volatility AND p.proparallel='u'
   AND p.proconfig=h.config
   AND (SELECT count(*) FROM pg_proc q WHERE q.pronamespace=p.pronamespace AND q.proname=p.proname)=1
   AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
       =(SELECT jsonb_agg(x ORDER BY x) FROM jsonb_array_elements_text(h.acl) x))
  THEN RAISE EXCEPTION 'curves_load_upgrade: unexpected helper %',h.signature USING ERRCODE='55000';END IF;
 END LOOP;
 IF security.exact_market_closes_policy() IS NOT TRUE
 THEN RAISE EXCEPTION 'curves_load_upgrade: unexpected market_closes SELECT policies' USING ERRCODE='55000';END IF;
END $guard$;

-- 1. Set-based market publication certification. Evaluates checked_commit_time
-- once per distinct publication_xid in earliest event_order sequence and inserts
-- all contiguous monotonic receipts in one streaming PK-ordered statement.
CREATE OR REPLACE FUNCTION security.certify_market_publications(catalog uuid) RETURNS void
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 clock market_data.knowledge_clocks;
 last_commit timestamptz;
 captured_at timestamptz;
 pending_count bigint:=0;
 first_order bigint;
 last_order bigint;
 prev_last_order bigint;
 interleaved boolean:=false;
 xid_rec record;
 pub_xid xid8;
 xid_list xid8[]:=ARRAY[]::xid8[];
 commit_list timestamptz[]:=ARRAY[]::timestamptz[];
 commit_at timestamptz;
 bad_clock boolean:=false;
 inserted_count bigint;
BEGIN
 IF NOT security.market_access(catalog,'ReadMarketData') THEN RAISE EXCEPTION 'No current temporal read permission' USING ERRCODE='42501';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 SELECT * INTO clock FROM market_data.knowledge_clocks WHERE catalog_id=catalog FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
 IF NOT security.market_access(catalog,'ReadMarketData') THEN RAISE EXCEPTION 'Temporal authority expired during admission' USING ERRCODE='42501';END IF;
 IF current_setting('track_commit_timestamp')<>'on' THEN RAISE EXCEPTION 'knowledge_tracking';END IF;
 IF security.knowledge_source_current(clock.system_identifier,clock.timeline_id) IS NOT TRUE THEN RAISE EXCEPTION 'knowledge_timeline';END IF;
 -- Validate retention without initializing only one half of the shared clock.
 IF clock.coverage_from IS NULL THEN clock.coverage_from=security.checked_commit_time(clock.origin_xid);END IF;
 SELECT known_from INTO last_commit FROM market_data.market_knowledge_receipts WHERE catalog_id=catalog ORDER BY event_order DESC LIMIT 1;
 last_commit=coalesce(last_commit,clock.coverage_from);

 FOR xid_rec IN
  SELECT e.publication_xid,min(e.event_order) AS first_ord,max(e.event_order) AS last_ord,count(*) AS cnt
  FROM market_data.knowledge_events e
  WHERE e.catalog_id=catalog AND e.event_order>clock.market_certified_head
  GROUP BY e.publication_xid
  ORDER BY min(e.event_order)
 LOOP
  IF first_order IS NULL THEN
   first_order=xid_rec.first_ord;
  ELSIF xid_rec.first_ord<=prev_last_order THEN
   interleaved=true;
  END IF;
  prev_last_order=greatest(coalesce(prev_last_order,xid_rec.last_ord),xid_rec.last_ord);
  last_order=prev_last_order;
  pending_count=pending_count+xid_rec.cnt;
  xid_list=array_append(xid_list,xid_rec.publication_xid);
 END LOOP;

 IF pending_count>0 THEN
  IF first_order<>clock.market_certified_head+1 OR last_order<>clock.market_certified_head+pending_count
  THEN RAISE EXCEPTION 'knowledge_coverage';END IF;

  FOREACH pub_xid IN ARRAY xid_list LOOP
   commit_at=security.checked_commit_time(pub_xid);
   IF clock.certified_through IS NOT NULL AND commit_at<=clock.certified_through THEN
    RAISE EXCEPTION 'knowledge_clock';
   END IF;
   IF NOT interleaved THEN
    IF commit_at<last_commit THEN RAISE EXCEPTION 'knowledge_clock';END IF;
    last_commit=commit_at;
   END IF;
   commit_list=array_append(commit_list,commit_at);
  END LOOP;

  IF interleaved THEN
   SELECT bool_or(o.commit_at<coalesce(o.prev_commit,last_commit)),max(o.commit_at)
     INTO bad_clock,last_commit
   FROM(
    SELECT x.commit_at,lag(x.commit_at) OVER(ORDER BY e.event_order) AS prev_commit
    FROM market_data.knowledge_events e
    JOIN unnest(xid_list,commit_list) AS x(publication_xid,commit_at) USING(publication_xid)
    WHERE e.catalog_id=catalog AND e.event_order>clock.market_certified_head AND e.event_order<=last_order
   ) o;
   IF coalesce(bad_clock,false) THEN RAISE EXCEPTION 'knowledge_clock';END IF;
  END IF;

  IF cardinality(xid_list)=1 THEN
   INSERT INTO market_data.market_knowledge_receipts(catalog_id,event_order,publication_xid,known_from)
   SELECT catalog,e.event_order,e.publication_xid,commit_list[1]
   FROM market_data.knowledge_events e
   WHERE e.catalog_id=catalog AND e.event_order>clock.market_certified_head AND e.event_order<=last_order
   ORDER BY e.event_order;
  ELSE
   INSERT INTO market_data.market_knowledge_receipts(catalog_id,event_order,publication_xid,known_from)
   SELECT catalog,e.event_order,e.publication_xid,x.commit_at
   FROM market_data.knowledge_events e
   JOIN unnest(xid_list,commit_list) AS x(publication_xid,commit_at) USING(publication_xid)
   WHERE e.catalog_id=catalog AND e.event_order>clock.market_certified_head AND e.event_order<=last_order
   ORDER BY e.event_order;
  END IF;
  GET DIAGNOSTICS inserted_count=ROW_COUNT;
  IF inserted_count<>pending_count THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
  clock.market_certified_head=last_order;
 END IF;

 captured_at=clock_timestamp();
 IF captured_at<last_commit OR(clock.certified_through IS NOT NULL AND captured_at<clock.certified_through) THEN RAISE EXCEPTION 'knowledge_clock';END IF;
 IF NOT isfinite(captured_at) OR captured_at>=TIMESTAMPTZ '9999-12-31 00:00:00+00' THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
 UPDATE market_data.knowledge_clocks SET market_certified_head=clock.market_certified_head WHERE catalog_id=catalog;
 IF NOT security.market_access(catalog,'ReadMarketData') THEN RAISE EXCEPTION 'Temporal authority expired during certification' USING ERRCODE='42501';END IF;
END$$;
ALTER FUNCTION security.certify_market_publications(uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.certify_market_publications(uuid) FROM PUBLIC;

-- 2. Pure-read fast path in security.finish_operation_read(). Uses the current
-- backend's exact transaction-scoped pg_locks (no cross-transaction stats lag):
-- when this transaction holds no advisory locks, no relation lock stronger than
-- AccessShareLock outside security.request_contexts (plus its TOAST table and
-- indexes) except RowShareLock on tables with no deferrable constraints in
-- pg_constraint, and security.request_contexts has no unexpected deferrable
-- constraints, then no other table was modified and no FK-checked commit-only
-- replay trigger could have been queued. Enforces the non-excluded
-- request_contexts seals directly, clears read sources when present, and
-- enforces read_sources_released without switching commit-deferred constraints
-- to IMMEDIATE for subsequent statements in the same transaction (preserving
-- 0405's commit-seal contract). Any write, advisory lock, RowShareLock on a
-- table with deferrable constraints, unexpected request_contexts constraint, or
-- drift in check_operation_seals() falls back to security.check_operation_seals().
CREATE OR REPLACE FUNCTION security.finish_operation_read() RETURNS void
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE
 rc_oid constant oid:='security.request_contexts'::regclass;
 rc_toast_oid oid;
 q security.request_contexts;
 has_ctx boolean;
 has_sources boolean;
 seals_exact boolean;
 pure_read boolean;
BEGIN
 SELECT * INTO q FROM security.request_contexts
 WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 has_ctx=FOUND;
 has_sources=has_ctx AND (
  q.read_sources IS NOT NULL OR q.calendar_cut IS NOT NULL OR q.market_catalog_id IS NOT NULL
  OR q.market_context_id IS NOT NULL OR q.trading_as_of IS NOT NULL OR q.trading_business_date IS NOT NULL
  OR q.business_source_catalog_id IS NOT NULL OR q.business_source_context_id IS NOT NULL
  OR q.business_source_as_of IS NOT NULL OR q.business_source_on IS NOT NULL OR q.business_source_until IS NOT NULL
 );

 seals_exact=current_setting('session_replication_role')='origin'
  AND EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.check_operation_seals()')
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='ba83ceb596cf6780ce758ad8c5e7b1e045d6994f9e619eb9679f2b1bcf6e382f'
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef
   AND p.proconfig=ARRAY['search_path=pg_catalog']);

 IF seals_exact THEN
  SELECT c.reltoastrelid INTO rc_toast_oid FROM pg_class c WHERE c.oid=rc_oid;
  pure_read=NOT EXISTS(
   SELECT 1 FROM pg_locks l
   WHERE l.pid=pg_backend_pid() AND l.granted
    AND (l.locktype='advisory'
     OR (l.locktype='relation' AND l.mode<>'AccessShareLock'
      AND NOT(has_ctx AND l.mode='RowShareLock'
       AND NOT EXISTS(SELECT 1 FROM pg_constraint c WHERE c.conrelid=l.relation AND c.condeferrable))
      AND NOT(has_ctx AND l.mode IN('RowShareLock','RowExclusiveLock')
       AND (l.relation=rc_oid OR (rc_toast_oid<>0 AND l.relation=rc_toast_oid)
        OR EXISTS(SELECT 1 FROM pg_index i WHERE i.indexrelid=l.relation AND (i.indrelid=rc_oid OR (rc_toast_oid<>0 AND i.indrelid=rc_toast_oid)))))))
  );

  IF pure_read
   AND NOT EXISTS(
    SELECT 1 FROM pg_constraint c
    WHERE c.conrelid=rc_oid AND c.condeferrable
     AND c.conname NOT IN('read_sources_released','commit_swing_replay','cross_net_commit_authority','swing_replay_authority')
   )
  THEN
   SET CONSTRAINTS security.cross_net_commit_authority,security.swing_replay_authority IMMEDIATE;
   IF has_sources THEN
    UPDATE security.request_contexts SET read_sources=NULL,calendar_cut=NULL,market_catalog_id=NULL,market_context_id=NULL,
     trading_as_of=NULL,trading_business_date=NULL,business_source_catalog_id=NULL,business_source_context_id=NULL,
     business_source_as_of=NULL,business_source_on=NULL,business_source_until=NULL
    WHERE id=q.id;
   END IF;
   SET CONSTRAINTS security.read_sources_released IMMEDIATE;
   RETURN;
  END IF;
 END IF;

 PERFORM security.check_operation_seals();
 UPDATE security.request_contexts SET read_sources=NULL,calendar_cut=NULL,market_catalog_id=NULL,market_context_id=NULL,
  trading_as_of=NULL,trading_business_date=NULL,business_source_catalog_id=NULL,business_source_context_id=NULL,
  business_source_as_of=NULL,business_source_on=NULL,business_source_until=NULL
 WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user
  AND (read_sources IS NOT NULL OR calendar_cut IS NOT NULL OR market_catalog_id IS NOT NULL
   OR market_context_id IS NOT NULL OR trading_as_of IS NOT NULL OR trading_business_date IS NOT NULL
   OR business_source_catalog_id IS NOT NULL OR business_source_context_id IS NOT NULL
   OR business_source_as_of IS NOT NULL OR business_source_on IS NOT NULL OR business_source_until IS NOT NULL);
 SET CONSTRAINTS security.read_sources_released IMMEDIATE;
END$$;
ALTER FUNCTION security.finish_operation_read() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.finish_operation_read() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.finish_operation_read() TO openetrm_runtime,openetrm_risk_worker;

-- 3. Deduplicated current-mode catalogue batch reader. Resolves winning
-- publications across all distinct requested dates in one query and runs
-- require_catalogue_sources + catalogue_json once per distinct publication.
-- Returns zero rows when historical context or scalar drift requires the
-- original per-date read_request_catalogue loop.
CREATE FUNCTION security.read_current_catalogues_batch(catalog uuid,days date[])
 RETURNS TABLE(effective_on date,publication jsonb,error text,denied boolean)
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE
 until_at timestamptz;
 selected_ctx uuid;
 rec record;
 pub_id uuid;
 last_pub_id uuid;
 last_pub_json jsonb;
 last_pub_err text;
 last_pub_denied boolean:=false;
 pub_json jsonb;
 pub_err text;
 pub_denied boolean;
 cache jsonb:='{}'::jsonb;
 entry jsonb;
BEGIN
 IF days IS NULL OR cardinality(days) NOT BETWEEN 1 AND 128 OR array_position(days,NULL) IS NOT NULL
 THEN RAISE EXCEPTION 'catalogue_context' USING ERRCODE='P0001';END IF;
 until_at=security.authority_until('ReadMarketData');
 IF until_at IS NULL OR clock_timestamp()>=until_at OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'catalogue_denied' USING ERRCODE='42501';END IF;

 SELECT market_context_id INTO selected_ctx FROM security.request_contexts
 WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 IF NOT FOUND THEN RAISE EXCEPTION 'catalogue_denied' USING ERRCODE='42501';END IF;
 IF selected_ctx IS NOT NULL OR security.current_write_context() IS NOT TRUE THEN RETURN;END IF;

 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.read_request_catalogue(uuid,date)')
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='eec83d6b82f9ff3841ad0ac263c974be75517f114d97bb9ede93161f9f6bae86'
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
   AND p.provolatile='v' AND p.proparallel='u' AND p.proconfig=ARRAY['search_path=pg_catalog']
   AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
       ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb)
  OR NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.read_current_catalogue(uuid,date)')
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='4609ae0bef33cdb13ea68fb6115e3537f1e3a721df18bce0e36df155e0caadca'
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
   AND p.provolatile='v' AND p.proparallel='u' AND p.proconfig=ARRAY['search_path=pg_catalog']
   AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
       ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb)
 THEN RETURN;END IF;

 FOR rec IN
  SELECT q.d AS day,
         (SELECT p.id FROM market_data.catalogue_publications p
          WHERE p.catalog_id=catalog AND p.effective_from<=q.d AND q.d<p.effective_to
          ORDER BY p.publication_order DESC LIMIT 1) AS pub_id
  FROM(SELECT DISTINCT x AS d FROM unnest(days) x ORDER BY x) q
 LOOP
  effective_on=rec.day;
  publication=NULL;error=NULL;denied=false;
  IF rec.pub_id IS NULL THEN
   error='catalogue_missing';
  ELSE
   pub_id=rec.pub_id;
   IF pub_id=last_pub_id THEN
    denied=last_pub_denied;
    error=last_pub_err;
    IF NOT denied AND error IS NULL THEN publication=last_pub_json;END IF;
   ELSE
    IF cache ? pub_id::text THEN
     entry=cache->(pub_id::text);
     pub_denied=(entry->>'denied')::boolean;
     pub_err=entry->>'err';
     pub_json=CASE WHEN NOT pub_denied AND pub_err IS NULL THEN entry->'pub' ELSE NULL END;
    ELSE
     pub_json=NULL;pub_err=NULL;pub_denied=false;
     BEGIN
      PERFORM security.require_catalogue_sources(catalog,pub_id);
      pub_json=security.catalogue_json(catalog,pub_id);
     EXCEPTION WHEN insufficient_privilege THEN
      pub_json=NULL;pub_denied=true;
     WHEN SQLSTATE 'P0001' THEN
      IF SQLERRM NOT IN('catalogue_source','catalogue_context','catalogue_missing','catalogue_conflict','catalogue_publication') THEN RAISE;END IF;
      pub_err=SQLERRM;
     END;
     IF last_pub_id IS NOT NULL THEN
      IF NOT (cache ? last_pub_id::text) THEN
       cache=cache||jsonb_build_object(last_pub_id::text,jsonb_build_object('pub',last_pub_json,'err',last_pub_err,'denied',last_pub_denied));
      END IF;
      cache=cache||jsonb_build_object(pub_id::text,jsonb_build_object('pub',pub_json,'err',pub_err,'denied',pub_denied));
     END IF;
    END IF;
    last_pub_id=pub_id;last_pub_json=pub_json;last_pub_err=pub_err;last_pub_denied=pub_denied;
    denied=pub_denied;
    error=pub_err;
    IF NOT denied AND error IS NULL THEN publication=pub_json;END IF;
   END IF;
  END IF;
  RETURN NEXT;
 END LOOP;

 IF clock_timestamp()>=until_at OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'catalogue_denied' USING ERRCODE='42501';END IF;
END$$;
ALTER FUNCTION security.read_current_catalogues_batch(uuid,date[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_current_catalogues_batch(uuid,date[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_current_catalogues_batch(uuid,date[]) TO openetrm_runtime;

CREATE OR REPLACE FUNCTION security.read_request_catalogues(catalog uuid,days date[])
 RETURNS TABLE(effective_on date,publication jsonb,error text,denied boolean)
 LANGUAGE plpgsql VOLATILE SECURITY INVOKER SET search_path=pg_catalog AS $$
DECLARE until_at timestamptz;emitted boolean:=false;row record;
BEGIN
 IF days IS NULL OR cardinality(days) NOT BETWEEN 1 AND 128 OR array_position(days,NULL) IS NOT NULL
 THEN RAISE EXCEPTION 'catalogue_context' USING ERRCODE='P0001';END IF;
 until_at=security.authority_until('ReadMarketData');
 IF until_at IS NULL OR clock_timestamp()>=until_at OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'catalogue_denied' USING ERRCODE='42501';END IF;

 FOR row IN SELECT * FROM security.read_current_catalogues_batch(catalog,days) LOOP
  effective_on=row.effective_on;publication=row.publication;error=row.error;denied=row.denied;
  emitted=true;
  RETURN NEXT;
 END LOOP;

 IF NOT emitted THEN
  FOR effective_on IN SELECT DISTINCT d FROM unnest(days) d ORDER BY d LOOP
   publication=NULL;error=NULL;denied=false;
   BEGIN
    publication=security.read_request_catalogue(catalog,effective_on);
   EXCEPTION WHEN insufficient_privilege THEN
    -- A prefetched date is not a consumed choice. Return no protected payload;
    -- the caller raises the denial only if its limited walk reaches this date.
    publication=NULL;denied=true;
   WHEN SQLSTATE 'P0001' THEN
    IF SQLERRM NOT IN('catalogue_source','catalogue_context','catalogue_missing','catalogue_conflict','catalogue_publication') THEN RAISE;END IF;
    error=SQLERRM;
   END;
   RETURN NEXT;
  END LOOP;
 END IF;

 -- Source-specific refusals may be tagged, but global expiry never publishes
 -- even the earlier successful payloads of this native operation.
 IF clock_timestamp()>=until_at OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'catalogue_denied' USING ERRCODE='42501';END IF;
END;$$;
ALTER FUNCTION security.read_request_catalogues(uuid,date[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_request_catalogues(uuid,date[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_request_catalogues(uuid,date[]) TO openetrm_runtime;

-- 4. Set-based close replaced-counts reader for MarketDates.ReplacedCounts,
-- mirroring 0482's read_market_close_headers visibility and policy attestation.
CREATE FUNCTION security.read_market_close_replaced_counts(
 requested_catalog uuid,
 requested_session text
) RETURNS TABLE(business_date date,replaced integer)
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE
 request security.request_contexts;
 cut record;
 until_at timestamptz;
 scalar_exact boolean;
 candidates uuid[];
 selected uuid[];
 resolved boolean:=false;
BEGIN
 IF requested_catalog IS NULL OR requested_session IS NULL
 THEN RAISE EXCEPTION 'A close replaced-counts read requires catalog and session' USING ERRCODE='22023';END IF;

 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 until_at=security.authority_until('ReadMarketData');
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp()
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;

 scalar_exact=EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.market_close_visible(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  AND p.provolatile='v' AND p.proparallel='u' AND p.prokind='f' AND NOT p.proretset AND p.prorettype='boolean'::regtype
  AND p.prosupport=0 AND p.proconfig=ARRAY['search_path=pg_catalog','jit=off']
  AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
      ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb);

 IF scalar_exact THEN
  IF request.market_context_id IS NOT NULL THEN
   SELECT t.catalog_id,t.effective_on,t.known_at,m.known_through INTO cut FROM security.operation_knowledge t
    JOIN security.operation_markets m ON(m.catalog_id,m.context_id)=(t.catalog_id,t.id)
    WHERE(t.catalog_id,t.id)=(request.market_catalog_id,request.market_context_id);
   IF FOUND AND cut.catalog_id=requested_catalog THEN
    SELECT coalesce(array_agg(c.id ORDER BY c.id),ARRAY[]::uuid[]) INTO candidates
    FROM market_data.market_closes c
    WHERE c.catalog_id=requested_catalog AND c.session_code=requested_session
     AND c.business_date<=cut.effective_on
     AND EXISTS(SELECT 1 FROM market_data.market_close_receipts r
      WHERE(r.catalog_id,r.publication_order,r.publication_xid)=(c.catalog_id,c.publication_order,c.publication_xid)
      AND r.known_from<=cut.known_at);
   ELSE
    candidates=ARRAY[]::uuid[];
   END IF;
  ELSE
   SELECT coalesce(array_agg(c.id ORDER BY c.id),ARRAY[]::uuid[]) INTO candidates
   FROM market_data.market_closes c
   WHERE c.catalog_id=requested_catalog AND c.session_code=requested_session;
  END IF;

  IF cardinality(candidates)=0 THEN
   selected=ARRAY[]::uuid[];resolved=true;
  ELSIF security.market_close_batch_visible(requested_catalog,candidates) IS TRUE THEN
   selected=candidates;
   resolved=true;
  END IF;
 END IF;

 IF NOT resolved THEN
  selected=ARRAY(
   SELECT c.id FROM market_data.market_closes c
   WHERE c.catalog_id=requested_catalog AND c.session_code=requested_session
    AND security.market_close_visible(c.catalog_id,c.id) IS TRUE
  );
 END IF;

 IF cardinality(selected)>0 THEN
  RETURN QUERY
  SELECT c.business_date::date,(count(*)-1)::integer
  FROM market_data.market_closes c
  WHERE c.catalog_id=requested_catalog AND c.id=ANY(selected)
  GROUP BY c.business_date
  ORDER BY c.business_date;
 END IF;

 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
  AND (q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM (request.market_catalog_id,request.market_context_id))
  OR until_at IS NULL OR clock_timestamp()>=until_at
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
  OR (cardinality(selected)>0 AND security.market_close_batch_authority(requested_catalog,selected,until_at) IS NOT TRUE)
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;
END$$;
ALTER FUNCTION security.read_market_close_replaced_counts(uuid,text) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_market_close_replaced_counts(uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_market_close_replaced_counts(uuid,text) TO openetrm_runtime;

-- 5. Set-based close header check reader for MarketDates.AnswerCheck,
-- matching market_data.market_closes RLS visibility and policy attestation.
CREATE FUNCTION security.read_market_close_header_checks(
 requested_catalog uuid,
 close_ids uuid[]
) RETURNS TABLE(
 id uuid,
 at timestamptz,
 business_date date,
 session_code text,
 session_version integer,
 current_close_id uuid
)
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE
 request security.request_contexts;
 cut record;
 until_at timestamptz;
 scalar_exact boolean;
 candidates uuid[];
 selected uuid[];
 resolved boolean:=false;
BEGIN
 IF requested_catalog IS NULL OR close_ids IS NULL OR array_ndims(close_ids) IS DISTINCT FROM 1
  OR cardinality(close_ids) NOT BETWEEN 1 AND 128 OR array_position(close_ids,NULL) IS NOT NULL
  OR (SELECT count(DISTINCT u.id) FROM unnest(close_ids) u(id))<>cardinality(close_ids)
 THEN RAISE EXCEPTION 'A close header check requires a catalog and 1 to 128 distinct close ids' USING ERRCODE='22023';END IF;

 SELECT * INTO request FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user;
 until_at=security.authority_until('ReadMarketData');
 IF request.id IS NULL OR until_at IS NULL OR clock_timestamp()>=until_at OR request.expires_at<=clock_timestamp()
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;

 scalar_exact=EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('security.market_close_visible(uuid,uuid)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='1807f58eac45bca1100a9e44a9f255bd7e1faa725630e25a6b87356058b214b8'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner' AND p.prosecdef AND NOT p.proisstrict AND NOT p.proleakproof
  AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  AND p.provolatile='v' AND p.proparallel='u' AND p.prokind='f' AND NOT p.proretset AND p.prorettype='boolean'::regtype
  AND p.prosupport=0 AND p.proconfig=ARRAY['search_path=pg_catalog','jit=off']
  AND (SELECT jsonb_agg(a::text ORDER BY a::text) FROM unnest(p.proacl) a)
      ='["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]'::jsonb);

 IF scalar_exact THEN
  IF request.market_context_id IS NOT NULL THEN
   SELECT t.catalog_id,t.effective_on,t.known_at,m.known_through INTO cut FROM security.operation_knowledge t
    JOIN security.operation_markets m ON(m.catalog_id,m.context_id)=(t.catalog_id,t.id)
    WHERE(t.catalog_id,t.id)=(request.market_catalog_id,request.market_context_id);
   IF FOUND AND cut.catalog_id=requested_catalog THEN
    SELECT coalesce(array_agg(c.id ORDER BY c.id),ARRAY[]::uuid[])
      INTO candidates
    FROM market_data.market_closes c
    WHERE c.catalog_id=requested_catalog AND c.id=ANY(close_ids)
     AND c.business_date<=cut.effective_on
     AND EXISTS(SELECT 1 FROM market_data.market_close_receipts r
      WHERE(r.catalog_id,r.publication_order,r.publication_xid)=(c.catalog_id,c.publication_order,c.publication_xid)
      AND r.known_from<=cut.known_at);
   ELSE
    candidates=ARRAY[]::uuid[];
   END IF;
  ELSE
   SELECT coalesce(array_agg(c.id ORDER BY c.id),ARRAY[]::uuid[])
     INTO candidates
   FROM market_data.market_closes c
   WHERE c.catalog_id=requested_catalog AND c.id=ANY(close_ids);
  END IF;

  IF cardinality(candidates)=0 THEN
   selected=ARRAY[]::uuid[];resolved=true;
  ELSIF security.market_close_batch_visible(requested_catalog,candidates) IS TRUE THEN
   selected=candidates;
   resolved=true;
  END IF;
 END IF;

 IF NOT resolved THEN
  selected=ARRAY(
   SELECT c.id FROM market_data.market_closes c
   WHERE c.catalog_id=requested_catalog AND c.id=ANY(close_ids)
    AND security.market_close_visible(c.catalog_id,c.id) IS TRUE
  );
 END IF;

 IF cardinality(selected)>0 THEN
  RETURN QUERY
  SELECT c.id::uuid,c.at::timestamptz,c.business_date::date,c.session_code::text,c.session_version::integer,
         security.close_in_force(c.catalog_id,c.session_code,c.business_date)::uuid
  FROM market_data.market_closes c
  WHERE c.catalog_id=requested_catalog AND c.id=ANY(selected)
  ORDER BY c.id;
 END IF;

 IF NOT EXISTS(SELECT 1 FROM security.request_contexts q WHERE q.id=request.id AND q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp()
  AND (q.market_catalog_id,q.market_context_id) IS NOT DISTINCT FROM (request.market_catalog_id,request.market_context_id))
  OR until_at IS NULL OR clock_timestamp()>=until_at
  OR NOT has_table_privilege(session_user,'market_data.market_closes'::regclass,'SELECT')
  OR security.exact_market_closes_policy() IS NOT TRUE
  OR security.market_access(requested_catalog,'ReadMarketData') IS NOT TRUE
  OR (cardinality(selected)>0 AND security.market_close_batch_authority(requested_catalog,selected,until_at) IS NOT TRUE)
 THEN RAISE EXCEPTION 'pilot_close_denied' USING ERRCODE='42501';END IF;
END$$;
ALTER FUNCTION security.read_market_close_header_checks(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_market_close_header_checks(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_market_close_header_checks(uuid,uuid[]) TO openetrm_runtime;
COMMIT;
