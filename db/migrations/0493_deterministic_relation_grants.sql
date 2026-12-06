-- D542/D463: keep the official views' permissions while making their dumped ACLs
-- independent of role OIDs and hash-aggregate iteration. fx_curves has the same
-- existing ordering defect. Current consumer: strict release schema qualification.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $grants$
DECLARE
 relations constant regclass[]=ARRAY[
  'market_data.fx_curves','trading.trades','trading.trade_instruments','trading.trade_revisions',
  'trading.swap_trade_revisions','trading.ppa_trade_revisions','trading.futures_option_trade_revisions',
  'trading.gas_trade_revisions','trading.gas_storage_trade_revisions','trading.crude_trade_revisions',
  'trading.lng_trade_revisions','trading.rec_forward_trade_revisions','trading.heat_rate_call_trade_revisions',
  'trading.operating_trade_revisions','trading.gas_transport_financial_trades',
  'trading.gas_park_loan_trades','trading.gas_park_custody_trades']::regclass[];
 migrator constant name=current_user;
 relation regclass;item record;holder record;
BEGIN
 -- Relation locks also serialize an administrator's GRANT/REVOKE. Take all
 -- locks before capturing the permissions that the operation must preserve.
 FOR relation IN SELECT r FROM unnest(relations) r ORDER BY r::text COLLATE "C" LOOP
  EXECUTE format('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE',relation);
 END LOOP;
 CREATE TEMP TABLE relation_grant_order_plan ON COMMIT DROP AS
  SELECT c.oid,c.relowner,c.relacl FROM pg_class c WHERE c.oid=ANY(relations);
 IF (SELECT count(*) FROM relation_grant_order_plan)<>17
  OR EXISTS(SELECT FROM pg_class c WHERE c.oid=ANY(relations)
   AND CASE WHEN c.oid='market_data.fx_curves'::regclass THEN c.relkind<>'r' ELSE c.relkind<>'v' END)
  OR EXISTS(SELECT FROM relation_grant_order_plan p CROSS JOIN LATERAL aclexplode(p.relacl) a
   WHERE a.grantor<>p.relowner OR(a.grantee<>p.relowner AND(a.is_grantable OR a.grantee=0)))
  OR EXISTS(SELECT FROM pg_attribute a WHERE a.attrelid=ANY(relations) AND a.attnum>0 AND a.attacl IS NOT NULL)
 THEN RAISE EXCEPTION 'relation_grant_order_unsupported' USING ERRCODE='55000';END IF;

 FOR item IN SELECT * FROM relation_grant_order_plan ORDER BY oid::regclass::text COLLATE "C" LOOP
  -- Each original owner issues its own grants. Preserve its ACL entry; only
  -- plain grants to other roles are removed and reinserted, in role-name order.
  EXECUTE format('SET LOCAL ROLE %I',pg_get_userbyid(item.relowner));
  FOR holder IN
   SELECT pg_get_userbyid(a.grantee) AS role,string_agg(a.privilege_type,',' ORDER BY a.privilege_type COLLATE "C") AS privileges
   FROM aclexplode(item.relacl) a WHERE a.grantee<>item.relowner
   GROUP BY a.grantee ORDER BY pg_get_userbyid(a.grantee) COLLATE "C"
  LOOP
   EXECUTE format('REVOKE ALL ON TABLE %s FROM %I',item.oid::regclass,holder.role);
   EXECUTE format('GRANT %s ON TABLE %s TO %I',holder.privileges,item.oid::regclass,holder.role);
  END LOOP;
  EXECUTE format('SET LOCAL ROLE %I',migrator);
 END LOOP;

 IF EXISTS(SELECT FROM relation_grant_order_plan p JOIN pg_class c ON c.oid=p.oid
  WHERE c.relowner<>p.relowner
   OR(SELECT array_agg(a::text ORDER BY a::text) FROM aclexplode(c.relacl) a)
    IS DISTINCT FROM(SELECT array_agg(a::text ORDER BY a::text) FROM aclexplode(p.relacl) a))
  OR EXISTS(SELECT FROM pg_attribute a WHERE a.attrelid=ANY(relations) AND a.attnum>0 AND a.attacl IS NOT NULL)
 THEN RAISE EXCEPTION 'relation_grant_order_changed_permissions' USING ERRCODE='55000';END IF;
END$grants$;
COMMIT;
