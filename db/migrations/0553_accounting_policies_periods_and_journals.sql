-- module: core
-- D608: Shared accounting book ledger extension over accounting.books (F2/core),
-- dual-control accounting policy revisions, explicit chart-of-accounts mappings,
-- fiscal period open/close transitions, and immutable balanced double-entry journals.
-- Core contains zero commodity switches or product-specific foreign keys.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Dedicated opt-in permissions and roles for accounting ledger reads, dual-control
-- book ledger policies, journal posting and fiscal period open/close control.
-- Existing roles and principals (including 0492 crude parcel cost roles) gain no rights.
INSERT INTO security.permissions VALUES
 ('ReadAccountingLedger'),
 ('ProposeLedgerPolicy'),
 ('ApproveLedgerPolicy'),
 ('PostAccountingJournals'),
 ('CloseAccountingPeriods');
INSERT INTO security.roles(id,code,name) VALUES
 (gen_random_uuid(),'accounting_ledger_policy_editor','Accounting ledger policy editor'),
 (gen_random_uuid(),'accounting_ledger_policy_approver','Accounting ledger policy approver'),
 (gen_random_uuid(),'accounting_operator','Accounting ledger and journal posting'),
 (gen_random_uuid(),'accounting_controller','Accounting fiscal period close control');
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r
 CROSS JOIN unnest(ARRAY[
  'ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings',
  'ReadSettlementStatements','ReadAccountingLedger','ProposeLedgerPolicy']) p
 WHERE r.code='accounting_ledger_policy_editor';
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r
 CROSS JOIN unnest(ARRAY[
  'ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings',
  'ReadSettlementStatements','ReadAccountingLedger','ApproveLedgerPolicy']) p
 WHERE r.code='accounting_ledger_policy_approver';
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r
 CROSS JOIN unnest(ARRAY[
  'ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings',
  'ReadSettlementStatements','ReadAccountingLedger','PostAccountingJournals']) p
 WHERE r.code='accounting_operator';
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r
 CROSS JOIN unnest(ARRAY[
  'ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings',
  'ReadSettlementStatements','ReadAccountingLedger','CloseAccountingPeriods']) p
 WHERE r.code='accounting_controller';

-- Exact IEEE/banker's half-to-even rounding to currency minor units, matching
-- managed ExactDecimal / IntegerRounding MidpointRounding.ToEven bit-for-bit.
CREATE FUNCTION accounting.round_half_to_even(val numeric,minor_units integer) RETURNS numeric
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE factor numeric;scaled numeric;lo numeric;rem numeric;abs_rem numeric;sgn integer;BEGIN
 IF val IS NULL OR val='NaN'::numeric OR val='Infinity'::numeric OR val='-Infinity'::numeric
  OR minor_units IS NULL OR minor_units NOT BETWEEN 0 AND 6
 THEN RAISE EXCEPTION 'accounting_input';END IF;
 factor=(ARRAY[1,10,100,1000,10000,100000,1000000])[minor_units+1]::numeric;
 scaled=val*factor;
 lo=trunc(scaled);
 rem=scaled-lo;
 abs_rem=abs(rem);
 sgn=CASE WHEN scaled<0 THEN -1 ELSE 1 END;
 IF abs_rem>0.5 THEN lo=lo+sgn;
 ELSIF abs_rem=0.5 AND mod(abs(lo),2)=1 THEN lo=lo+sgn;END IF;
 RETURN trim_scale(lo/factor);
END$$;

-- Exact rational half-to-even rounding of num/den with ZERO intermediate division rounding,
-- matching managed IntegerRounding.RoundQuotient(..., MidpointRounding.ToEven) bit-for-bit.
CREATE FUNCTION accounting.round_ratio_half_to_even(num numeric,den numeric,minor_units integer) RETURNS numeric
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE factor numeric;scaled_num numeric;q numeric;r numeric;abs_2r numeric;BEGIN
 IF num IS NULL OR den IS NULL OR num='NaN'::numeric OR den='NaN'::numeric
  OR num='Infinity'::numeric OR num='-Infinity'::numeric OR den='Infinity'::numeric OR den='-Infinity'::numeric OR den<=0
  OR minor_units IS NULL OR minor_units NOT BETWEEN 0 AND 6
 THEN RAISE EXCEPTION 'accounting_input';END IF;
 factor=(ARRAY[1,10,100,1000,10000,100000,1000000])[minor_units+1]::numeric;
 scaled_num=num*factor;
 q=div(scaled_num,den);
 r=scaled_num-q*den;
 abs_2r=2*abs(r);
 IF abs_2r>den OR (abs_2r=den AND mod(abs(q),2)=1) THEN
  q=q+CASE WHEN scaled_num<0 THEN -1 ELSE 1 END;
 END IF;
 RETURN trim_scale(q/factor);
END$$;

-- Verify an enabled accountable human for dual-control accounting ledger & policy actions.
CREATE FUNCTION accounting.ledger_accountable_human(actor uuid,delegation uuid,required_permission text) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts;p security.principals;d security.agent_delegations;human uuid;now_at timestamptz=clock_timestamp();BEGIN
 SELECT * INTO STRICT c FROM security.request_contexts x
  WHERE x.backend_pid=pg_backend_pid() AND x.transaction_id=pg_current_xact_id_if_assigned()
   AND x.runtime_login=session_user AND x.expires_at>now_at;
 SELECT * INTO p FROM security.principals x WHERE x.id=actor AND x.enabled;
 IF p.kind='human' AND delegation IS NULL THEN human=actor;
 ELSIF p.kind='agent' AND delegation IS NOT NULL THEN
  SELECT * INTO d FROM security.agent_delegations x
   WHERE(x.id,x.agent_id,x.tenant_id,x.workspace_id)=(delegation,actor,c.tenant_id,c.workspace_id)
    AND NOT x.revoked AND x.granted_from<=now_at AND x.granted_to>now_at;
  IF d.id IS NULL OR NOT EXISTS(SELECT 1 FROM security.delegation_permissions x WHERE(x.delegation_id,x.permission)=(delegation,required_permission))
   OR security.principal_has_permission(d.delegator_id,c.tenant_id,c.workspace_id,'CreateDelegations',now_at) IS NOT TRUE
  THEN RAISE EXCEPTION 'accounting_approval' USING ERRCODE='42501';END IF;
  human=d.delegator_id;
 ELSE RAISE EXCEPTION 'accounting_approval' USING ERRCODE='42501';END IF;
 IF NOT EXISTS(SELECT 1 FROM security.principals x WHERE x.id=human AND x.kind='human' AND x.enabled)
  OR security.principal_has_permission(actor,c.tenant_id,c.workspace_id,required_permission,now_at) IS NOT TRUE
  OR security.principal_has_permission(human,c.tenant_id,c.workspace_id,required_permission,now_at) IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_approval' USING ERRCODE='42501';END IF;
 RETURN human;
END$$;

-- Shared ledger registration extending core accounting.books without creating a second book identity.
CREATE TABLE accounting.book_ledgers(
 catalog_id uuid NOT NULL,
 book_id uuid NOT NULL,
 code ref_data.code NOT NULL,
 name text NOT NULL CHECK(name=btrim(name) AND length(name) BETWEEN 1 AND 128),
 trading_book_id uuid NOT NULL,
 currency_catalog_id uuid NOT NULL,
 currency_revision_id uuid NOT NULL,
 currency_code ref_data.code NOT NULL,
 minor_units integer NOT NULL CHECK(minor_units BETWEEN 0 AND 6),
 clock_catalog_id uuid NOT NULL,
 clock_revision_id uuid NOT NULL,
 clock_code ref_data.code NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,book_id),
 UNIQUE(catalog_id,code),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.books(catalog_id,id),
 FOREIGN KEY(catalog_id,trading_book_id) REFERENCES trading.books(catalog_id,id),
 FOREIGN KEY(currency_catalog_id,currency_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(clock_catalog_id,clock_revision_id,clock_code) REFERENCES ref_data.clock_captures(catalog_id,revision_id,clock_code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Explicit book-scoped chart of accounts. Missing account mapping refuses posting.
CREATE TABLE accounting.book_accounts(
 catalog_id uuid NOT NULL,
 book_id uuid NOT NULL,
 account_code text NOT NULL CHECK(account_code ~ '^[A-Z0-9._-]{1,32}$'),
 account_name text NOT NULL CHECK(account_name=btrim(account_name) AND length(account_name) BETWEEN 1 AND 128),
 account_role text NOT NULL CHECK(account_role IN(
  'inventory_asset','cogs_expense','storage_fee_expense','storage_fee_variance',
  'unbilled_accrual_liability','accounts_payable','inventory_clearing_payable','fuel_loss_expense')),
 normal_side text NOT NULL CHECK(normal_side IN('debit','credit')),
 PRIMARY KEY(catalog_id,book_id,account_code),
 UNIQUE(catalog_id,book_id,account_role),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id)
);

-- Explicit versioned accounting policy revisions per book (zero silent defaults).
CREATE TABLE accounting.book_policy_revisions(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 1000),
 previous_id uuid,
 inventory_costing_method text NOT NULL CHECK(inventory_costing_method IN('wacog_moving_average_v1','specific_identification_v1')),
 storage_capacity_fee_policy text NOT NULL CHECK(storage_capacity_fee_policy IN('expense_as_incurred_v1','capitalize_into_inventory_v1')),
 injection_fee_policy text NOT NULL CHECK(injection_fee_policy IN('capitalize_into_inventory_v1','expense_as_incurred_v1')),
 withdrawal_fee_policy text NOT NULL CHECK(withdrawal_fee_policy IN('expense_as_incurred_v1','cogs_on_withdrawal_v1')),
 fuel_shrinkage_policy text NOT NULL CHECK(fuel_shrinkage_policy IN('absorb_into_remaining_wacog_v1','expense_as_incurred_v1')),
 accrual_reversal_policy text NOT NULL CHECK(accrual_reversal_policy IN('clear_on_matched_invoice_v1')),
 rounding_policy text NOT NULL CHECK(rounding_policy IN('half_to_even_minor_units_v1')),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 proposer_actor_id uuid NOT NULL REFERENCES security.principals(id),
 proposer_human_id uuid NOT NULL REFERENCES security.principals(id),
 delegation_id uuid REFERENCES security.agent_delegations(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,revision),
 UNIQUE(catalog_id,book_id,id),
 UNIQUE(catalog_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id),
 FOREIGN KEY(catalog_id,book_id,previous_id) REFERENCES accounting.book_policy_revisions(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Dual-control policy approval by a distinct accountable human.
CREATE TABLE accounting.book_policy_acceptances(
 catalog_id uuid NOT NULL,
 policy_id uuid NOT NULL,
 book_id uuid NOT NULL,
 id uuid NOT NULL,
 approver_actor_id uuid NOT NULL REFERENCES security.principals(id),
 approver_human_id uuid NOT NULL REFERENCES security.principals(id),
 delegation_id uuid REFERENCES security.agent_delegations(id),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,policy_id),
 UNIQUE(catalog_id,id),
 UNIQUE(catalog_id,book_id,policy_id),
 FOREIGN KEY(catalog_id,book_id,policy_id) REFERENCES accounting.book_policy_revisions(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Immutable append-only fiscal period open/close state transitions per book and month.
CREATE TABLE accounting.period_transitions(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 period_month date NOT NULL CHECK(isfinite(period_month) AND extract(day FROM period_month)=1),
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 1000),
 previous_id uuid,
 state text NOT NULL CHECK(state IN('open','closed')),
 reason text NOT NULL CHECK(reason=btrim(reason) AND length(reason) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,period_month,revision),
 UNIQUE(catalog_id,book_id,period_month,id),
 UNIQUE(catalog_id,previous_id),
 CHECK((revision=1)=(previous_id IS NULL)),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id),
 FOREIGN KEY(catalog_id,book_id,period_month,previous_id) REFERENCES accounting.period_transitions(catalog_id,book_id,period_month,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

-- Immutable balanced double-entry journal batches and lines.
CREATE TABLE accounting.journal_batches(
 catalog_id uuid NOT NULL,
 id uuid NOT NULL,
 book_id uuid NOT NULL,
 policy_id uuid NOT NULL,
 period_month date NOT NULL CHECK(isfinite(period_month) AND extract(day FROM period_month)=1),
 currency_catalog_id uuid NOT NULL,
 currency_revision_id uuid NOT NULL,
 currency_code ref_data.code NOT NULL,
 source_module text NOT NULL CHECK(source_module ~ '^[a-z][a-z0-9_]{0,31}$'),
 purpose text NOT NULL CHECK(purpose ~ '^[a-z][a-z0-9_]{0,63}$'),
 description text NOT NULL CHECK(description=btrim(description) AND length(description) BETWEEN 1 AND 500),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 debit_total ref_data.exact_number NOT NULL CHECK(debit_total>0 AND scale(trim_scale(debit_total))<=6),
 credit_total ref_data.exact_number NOT NULL CHECK(credit_total=debit_total AND scale(trim_scale(credit_total))<=6),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,book_id) REFERENCES accounting.book_ledgers(catalog_id,book_id),
 FOREIGN KEY(catalog_id,book_id,policy_id) REFERENCES accounting.book_policy_acceptances(catalog_id,book_id,policy_id),
 FOREIGN KEY(currency_catalog_id,currency_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE accounting.journal_entries(
 catalog_id uuid NOT NULL,
 batch_id uuid NOT NULL,
 book_id uuid NOT NULL,
 line_number integer NOT NULL CHECK(line_number BETWEEN 1 AND 100),
 account_code text NOT NULL,
 side text NOT NULL CHECK(side IN('debit','credit')),
 amount ref_data.exact_number NOT NULL CHECK(amount>0 AND scale(trim_scale(amount))<=6),
 memo text NOT NULL CHECK(memo=btrim(memo) AND length(memo) BETWEEN 1 AND 500),
 PRIMARY KEY(catalog_id,batch_id,line_number),
 FOREIGN KEY(catalog_id,book_id,batch_id) REFERENCES accounting.journal_batches(catalog_id,book_id,id),
 FOREIGN KEY(catalog_id,book_id,account_code) REFERENCES accounting.book_accounts(catalog_id,book_id,account_code)
);

-- D238 command receipts recording full required permission set and delegation scope.
CREATE TABLE accounting.journal_commands(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,
 delegation_id uuid REFERENCES security.agent_delegations(id),
 action text NOT NULL CHECK(length(btrim(action)) BETWEEN 1 AND 64),
 required_permissions text[] NOT NULL CHECK(cardinality(required_permissions) BETWEEN 1 AND 8),
 command_hash bytea NOT NULL,
 outcome jsonb NOT NULL,
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'accounting.book_ledgers',
  'accounting.book_accounts',
  'accounting.book_policy_revisions',
  'accounting.book_policy_acceptances',
  'accounting.period_transitions',
  'accounting.journal_batches',
  'accounting.journal_entries',
  'accounting.journal_commands'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- Verify every recorded command permission exists in security.permissions (product-agnostic).
CREATE FUNCTION accounting.require_valid_command_permissions() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 IF EXISTS(SELECT 1 FROM unnest(NEW.required_permissions) p
   WHERE p IS NULL OR NOT EXISTS(SELECT 1 FROM security.permissions sp WHERE sp.code=p))
 THEN RAISE EXCEPTION 'accounting_input';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER valid_command_permissions BEFORE INSERT ON accounting.journal_commands
 FOR EACH ROW EXECUTE FUNCTION accounting.require_valid_command_permissions();

-- Same-transaction 64-bit xid8 guard preventing post-commit journal line insertion
-- (safe across subtransactions / SAVEPOINTs and immune to 32-bit xid truncation).
CREATE FUNCTION accounting.require_new_journal_entry() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 IF NOT EXISTS(
  SELECT 1 FROM accounting.journal_batches b
  JOIN trading.publications p ON(p.catalog_id,p.publication_order)=(b.catalog_id,b.publication_order)
  WHERE(b.catalog_id,b.id)=(NEW.catalog_id,NEW.batch_id)
   AND p.publication_xid=pg_current_xact_id())
 THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER new_journal_entry BEFORE INSERT ON accounting.journal_entries
 FOR EACH ROW EXECUTE FUNCTION accounting.require_new_journal_entry();

-- Conservation verifier shared by deferred triggers on BOTH journal_batches AND journal_entries so
-- SET CONSTRAINTS ... IMMEDIATE cannot bypass conservation with subsequent line inserts.
CREATE FUNCTION accounting.check_balanced_journal_batch(catalog uuid,target_batch uuid) RETURNS void
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE b accounting.journal_batches;line_count integer;dr numeric;cr numeric;BEGIN
 SELECT * INTO b FROM accounting.journal_batches x WHERE(x.catalog_id,x.id)=(catalog,target_batch);
 IF b.id IS NULL THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;
 SELECT count(*)::integer,
  coalesce(sum(e.amount) FILTER(WHERE e.side='debit'),0),
  coalesce(sum(e.amount) FILTER(WHERE e.side='credit'),0)
 INTO line_count,dr,cr
 FROM accounting.journal_entries e
 WHERE(e.catalog_id,e.batch_id)=(catalog,target_batch);
 IF line_count<2 OR dr<>b.debit_total OR cr<>b.credit_total OR dr<>cr OR dr<=0
 THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;
END$$;
CREATE FUNCTION accounting.require_balanced_journal_batch() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 PERFORM accounting.check_balanced_journal_batch(NEW.catalog_id,NEW.id);
 RETURN NULL;
END$$;
CREATE FUNCTION accounting.require_balanced_journal_entry() RETURNS trigger
 LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN
 PERFORM accounting.check_balanced_journal_batch(NEW.catalog_id,NEW.batch_id);
 RETURN NULL;
END$$;
CREATE CONSTRAINT TRIGGER balanced_journal_batch AFTER INSERT ON accounting.journal_batches
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounting.require_balanced_journal_batch();
CREATE CONSTRAINT TRIGGER balanced_journal_entry AFTER INSERT ON accounting.journal_entries
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION accounting.require_balanced_journal_entry();

-- Authority guards excluding openetrm_risk_worker and automation.pilot_run_contexts on writes.
CREATE FUNCTION accounting.require_ledger_reader(catalog uuid) RETURNS timestamptz
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.trading_access(catalog,'ReadAccountingLedger') IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 deadline=least(
  security.authority_until('ReadMarketData'),
  security.authority_until('ReadTrades'),
  security.authority_until('ReadAccountingLedger'));
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN deadline;
END$$;

CREATE FUNCTION accounting.require_ledger_writer(catalog uuid,permission text,expected_until timestamptz DEFAULT NULL)
 RETURNS TABLE(actor_id uuid,delegation_id uuid,deadline timestamptz)
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE wd timestamptz;actor uuid;del_id uuid;ctx_id uuid;BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR permission NOT IN('ProposeLedgerPolicy','ApproveLedgerPolicy','PostAccountingJournals','CloseAccountingPeriods')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.trading_access(catalog,permission) IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 wd=least(
  security.authority_until('ReadMarketData'),
  security.authority_until('ReadTrades'),
  security.authority_until(permission));
 IF wd IS NULL OR clock_timestamp()>=wd OR (expected_until IS NOT NULL AND clock_timestamp()>=expected_until)
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 IF security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 SELECT q.id,q.actor_id,q.delegation_id INTO ctx_id,actor,del_id FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL OR EXISTS(SELECT 1 FROM automation.pilot_run_contexts b WHERE b.context_id=ctx_id)
 THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 RETURN QUERY SELECT actor,del_id,wd;
END$$;

-- Shared core helper used by product modules to resolve the active approved policy,
-- verify an open fiscal period (at BOTH current catalog head and effective time),
-- map explicit CoA accounts, and persist one balanced batch.
CREATE FUNCTION accounting.post_balanced_journal_batch(
 catalog uuid,p_book_id uuid,p_period_month date,p_source_module text,p_purpose text,
 p_description text,p_evidence text,p_lines jsonb,actor uuid,pub integer,at_time timestamptz,context uuid)
 RETURNS TABLE(batch_id uuid,policy_id uuid,debit_total numeric,credit_total numeric)
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE ledger accounting.book_ledgers;pol accounting.book_policy_revisions;
 p_tr accounting.period_transitions;b_id uuid;dr numeric=0;cr numeric=0;ln integer=0;item jsonb;
 acct_code text;side_val text;amt numeric;memo_val text;BEGIN
 SELECT * INTO ledger FROM accounting.book_ledgers l
  WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,at_time);
 IF ledger.book_id IS NULL THEN RAISE EXCEPTION 'accounting_book_unavailable';END IF;

 SELECT r.* INTO pol FROM accounting.book_policy_revisions r
  JOIN accounting.book_policy_acceptances a ON(a.catalog_id,a.policy_id)=(r.catalog_id,r.id)
  WHERE(r.catalog_id,r.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,at_time)
   AND security.ppa_visible_at(catalog,a.publication_order,a.effective_at,context,at_time)
  ORDER BY r.revision DESC LIMIT 1;
 IF pol.id IS NULL THEN RAISE EXCEPTION 'accounting_policy_required';END IF;

 -- Check current catalog head of period_transitions so backdated working at_time cannot bypass a period close,
 -- AND verify that the latest open transition is visible at (context, at_time).
 SELECT t.* INTO p_tr FROM accounting.period_transitions t
  WHERE(t.catalog_id,t.book_id,t.period_month)=(catalog,p_book_id,p_period_month)
  ORDER BY t.revision DESC LIMIT 1;
 IF p_tr.id IS NULL OR p_tr.state IS DISTINCT FROM 'open'
  OR NOT security.ppa_visible_at(catalog,p_tr.publication_order,p_tr.effective_at,context,at_time)
 THEN RAISE EXCEPTION 'accounting_period_closed';END IF;

 IF jsonb_typeof(p_lines) IS DISTINCT FROM 'array' OR jsonb_array_length(p_lines)<2
 THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;

 FOR item IN SELECT value FROM jsonb_array_elements(p_lines) value LOOP
  amt=trim_scale((item->>'amount')::numeric);
  IF amt<=0 OR scale(amt)>ledger.minor_units THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;
  side_val=item->>'side';
  IF side_val='debit' THEN dr=dr+amt;
  ELSIF side_val='credit' THEN cr=cr+amt;
  ELSE RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;
 END LOOP;
 IF dr<>cr OR dr<=0 THEN RAISE EXCEPTION 'accounting_journal_unbalanced';END IF;

 b_id=gen_random_uuid();
 INSERT INTO accounting.journal_batches VALUES(
  catalog,b_id,p_book_id,pol.id,p_period_month,
  ledger.currency_catalog_id,ledger.currency_revision_id,ledger.currency_code,
  p_source_module,p_purpose,p_description,p_evidence,dr,cr,actor,pub,at_time);

 FOR item IN SELECT value FROM jsonb_array_elements(p_lines) value LOOP
  ln=ln+1;
  SELECT ba.account_code INTO acct_code FROM accounting.book_accounts ba
   WHERE(ba.catalog_id,ba.book_id,ba.account_role)=(catalog,p_book_id,item->>'accountRole');
  IF acct_code IS NULL THEN RAISE EXCEPTION 'accounting_account_mapping_missing';END IF;
  amt=trim_scale((item->>'amount')::numeric);
  side_val=item->>'side';
  memo_val=btrim(item->>'memo');
  INSERT INTO accounting.journal_entries VALUES(catalog,b_id,p_book_id,ln,acct_code,side_val,amt,memo_val);
 END LOOP;

 RETURN QUERY SELECT b_id,pol.id,dr,cr;
END$$;

-- Register an accounting book ledger (reusing core accounting.books) and its explicit CoA.
CREATE FUNCTION security.register_accounting_book(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['bookId','code','name','legalEntityId','tradingBookId','currency','clock','accounts'];
 p_book_id uuid;b_code text;b_name text;entity_id uuid;tbook_id uuid;
 curr jsonb;c_cat uuid;c_rev uuid;c_code text;c_minor integer;
 clk jsonb;k_cat uuid;k_rev uuid;k_code text;
 ent trading.legal_entities;tb trading.books;
 existing_book accounting.books;existing_ledger accounting.book_ledgers;
 accts jsonb;acct jsonb;norm_accts jsonb='[]';distinct_codes integer;distinct_roles integer;
 canonical jsonb;f_hash bytea;prior accounting.journal_commands;pub integer;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'bookId')<>'string' OR jsonb_typeof(body->'code')<>'string'
  OR jsonb_typeof(body->'name')<>'string' OR jsonb_typeof(body->'legalEntityId')<>'string'
  OR jsonb_typeof(body->'tradingBookId')<>'string' OR jsonb_typeof(body->'currency')<>'object'
  OR jsonb_typeof(body->'clock')<>'object' OR jsonb_typeof(body->'accounts')<>'array'
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 p_book_id=settlement_data.parse_non_empty_uuid(body->>'bookId','accounting_input');
 b_code=btrim(body->>'code');
 b_name=btrim(body->>'name');
 entity_id=settlement_data.parse_non_empty_uuid(body->>'legalEntityId','accounting_input');
 tbook_id=settlement_data.parse_non_empty_uuid(body->>'tradingBookId','accounting_input');
 curr=body->'currency';
 clk=body->'clock';
 IF NOT curr ?& ARRAY['catalogId','revisionId','code'] OR curr-ARRAY['catalogId','revisionId','code']<>'{}'
  OR jsonb_typeof(curr->'catalogId')<>'string' OR jsonb_typeof(curr->'revisionId')<>'string' OR jsonb_typeof(curr->'code')<>'string'
  OR NOT clk ?& ARRAY['catalogId','revisionId','code'] OR clk-ARRAY['catalogId','revisionId','code']<>'{}'
  OR jsonb_typeof(clk->'catalogId')<>'string' OR jsonb_typeof(clk->'revisionId')<>'string' OR jsonb_typeof(clk->'code')<>'string'
  OR b_code !~ '^[a-z][a-z0-9_]{0,47}$' OR length(b_name) NOT BETWEEN 1 AND 128
  OR jsonb_array_length(body->'accounts') NOT BETWEEN 1 AND 16
 THEN RAISE EXCEPTION 'accounting_input';END IF;
 c_cat=settlement_data.parse_non_empty_uuid(curr->>'catalogId','accounting_input');
 c_rev=settlement_data.parse_non_empty_uuid(curr->>'revisionId','accounting_input');
 c_code=btrim(curr->>'code');
 k_cat=settlement_data.parse_non_empty_uuid(clk->>'catalogId','accounting_input');
 k_rev=settlement_data.parse_non_empty_uuid(clk->>'revisionId','accounting_input');
 k_code=btrim(clk->>'code');

 accts=body->'accounts';
 FOR acct IN SELECT value FROM jsonb_array_elements(accts) value LOOP
  IF jsonb_typeof(acct)<>'object' OR NOT acct ?& ARRAY['accountCode','accountName','accountRole','normalSide']
   OR acct-ARRAY['accountCode','accountName','accountRole','normalSide']<>'{}'
   OR jsonb_typeof(acct->'accountCode')<>'string' OR jsonb_typeof(acct->'accountName')<>'string'
   OR jsonb_typeof(acct->'accountRole')<>'string' OR jsonb_typeof(acct->'normalSide')<>'string'
   OR btrim(acct->>'accountCode') !~ '^[A-Z0-9._-]{1,32}$'
   OR length(btrim(acct->>'accountName')) NOT BETWEEN 1 AND 128
   OR (acct->>'accountRole') NOT IN('inventory_asset','cogs_expense','storage_fee_expense','storage_fee_variance',
     'unbilled_accrual_liability','accounts_payable','inventory_clearing_payable','fuel_loss_expense')
   OR (acct->>'normalSide') NOT IN('debit','credit')
  THEN RAISE EXCEPTION 'accounting_input';END IF;
 END LOOP;
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'accountCode',btrim(x->>'accountCode'),'accountName',btrim(x->>'accountName'),
   'accountRole',x->>'accountRole','normalSide',x->>'normalSide') ORDER BY x->>'accountRole'),'[]'),
  count(DISTINCT btrim(x->>'accountCode'))::integer,
  count(DISTINCT x->>'accountRole')::integer
 INTO norm_accts,distinct_codes,distinct_roles FROM jsonb_array_elements(accts) x;
 IF distinct_codes<>jsonb_array_length(accts) OR distinct_roles<>jsonb_array_length(accts)
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 canonical=jsonb_build_object('op','register_book_v1','bookId',p_book_id,'code',b_code,'name',b_name,
  'legalEntityId',entity_id,'tradingBookId',tbook_id,'currency',jsonb_build_array(c_cat,c_rev,c_code),
  'clock',jsonb_build_array(k_cat,k_rev,k_code),'accounts',norm_accts,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy',deadline);
 PERFORM accounting.ledger_accountable_human(actor,del_id,'ProposeLedgerPolicy');

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'register_book' OR prior.command_hash<>f_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 -- Require sealed published currency and clock revisions.
 SELECT c.display_minor_units INTO c_minor FROM ref_data.currencies c
  JOIN ref_data.revisions cr ON(cr.catalog_id,cr.id,cr.state)=(c.catalog_id,c.revision_id,'sealed')
  WHERE(c.catalog_id,c.revision_id,c.code)=(c_cat,c_rev,c_code);
 IF c_minor IS NULL OR security.reference_access(c_cat,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(c_cat,c_rev) IS NOT TRUE
 THEN RAISE EXCEPTION 'accounting_currency_invalid';END IF;

 IF security.reference_access(k_cat,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(k_cat,k_rev) IS NOT TRUE
  OR NOT EXISTS(SELECT FROM ref_data.clock_captures cc JOIN ref_data.revisions rr ON(rr.catalog_id,rr.id,rr.state)=(cc.catalog_id,cc.revision_id,'sealed')
    WHERE(cc.catalog_id,cc.revision_id,cc.clock_code)=(k_cat,k_rev,k_code))
 THEN RAISE EXCEPTION 'accounting_clock_invalid';END IF;

 SELECT * INTO ent FROM trading.legal_entities e
  WHERE(e.catalog_id,e.id)=(catalog,entity_id) AND security.ppa_visible_at(catalog,e.publication_order,e.effective_at,context,at_time)
  ORDER BY e.revision DESC LIMIT 1;
 SELECT * INTO tb FROM trading.books b
  WHERE(b.catalog_id,b.id)=(catalog,tbook_id) AND security.ppa_visible_at(catalog,b.publication_order,b.effective_at,context,at_time);
 IF ent.id IS NULL OR tb.id IS NULL THEN RAISE EXCEPTION 'accounting_scope_unavailable';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing_ledger FROM accounting.book_ledgers l WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id);
 IF FOUND THEN
  IF existing_ledger.fact_hash<>f_hash
   OR NOT security.ppa_visible_at(catalog,existing_ledger.publication_order,existing_ledger.effective_at,context,at_time)
  THEN RAISE EXCEPTION 'accounting_book_conflict';END IF;
  changed=false;
 ELSE
  IF EXISTS(SELECT FROM accounting.book_ledgers l WHERE(l.catalog_id,l.code)=(catalog,b_code))
  THEN RAISE EXCEPTION 'accounting_book_conflict';END IF;
  SELECT * INTO existing_book FROM accounting.books b WHERE(b.catalog_id,b.id)=(catalog,p_book_id);
  IF FOUND THEN
   IF (existing_book.legal_entity_id,existing_book.legal_entity_revision)<>(ent.id,ent.revision)
   THEN RAISE EXCEPTION 'accounting_book_conflict';END IF;
  ELSE
   INSERT INTO accounting.books VALUES(catalog,p_book_id,ent.id,ent.revision);
  END IF;
  INSERT INTO accounting.book_ledgers VALUES(
   catalog,p_book_id,b_code,b_name,tbook_id,c_cat,c_rev,c_code,c_minor,k_cat,k_rev,k_code,actor,pub,at_time,f_hash);
  INSERT INTO accounting.book_accounts
   SELECT catalog,p_book_id,x->>'accountCode',x->>'accountName',x->>'accountRole',x->>'normalSide'
   FROM jsonb_array_elements(norm_accts) x;
  changed=true;
 END IF;

 outcome=jsonb_build_object('bookId',p_book_id,'code',b_code,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'register_book',ARRAY['ProposeLedgerPolicy'],f_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy',deadline);
 PERFORM accounting.ledger_accountable_human(actor,del_id,'ProposeLedgerPolicy');
 RETURN outcome;
END$$;

-- Propose an explicit accounting book policy revision (zero silent defaults).
CREATE FUNCTION security.propose_accounting_book_policy(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;human uuid;
 fields text[]=ARRAY['bookId','expectedRevision','inventoryCostingMethod','storageCapacityFeePolicy',
  'injectionFeePolicy','withdrawalFeePolicy','fuelShrinkagePolicy','accrualReversalPolicy','roundingPolicy','evidence'];
 p_book_id uuid;exp_rev integer;ev_text text;
 latest accounting.book_policy_revisions;canonical jsonb;f_hash bytea;cmd_hash bytea;
 prior accounting.journal_commands;pub integer;pol_id uuid;rev integer;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'bookId')<>'string' OR jsonb_typeof(body->'expectedRevision')<>'number'
  OR (body->>'expectedRevision') !~ '^[0-9]{1,4}$'
  OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 p_book_id=settlement_data.parse_non_empty_uuid(body->>'bookId','accounting_input');
 exp_rev=(body->>'expectedRevision')::integer;
 ev_text=btrim(body->>'evidence');
 IF exp_rev NOT BETWEEN 0 AND 1000 OR length(ev_text) NOT BETWEEN 1 AND 500 THEN RAISE EXCEPTION 'accounting_input';END IF;
 IF jsonb_typeof(body->'inventoryCostingMethod')<>'string'
  OR jsonb_typeof(body->'storageCapacityFeePolicy')<>'string'
  OR jsonb_typeof(body->'injectionFeePolicy')<>'string'
  OR jsonb_typeof(body->'withdrawalFeePolicy')<>'string'
  OR jsonb_typeof(body->'fuelShrinkagePolicy')<>'string'
  OR jsonb_typeof(body->'accrualReversalPolicy')<>'string'
  OR jsonb_typeof(body->'roundingPolicy')<>'string'
  OR (body->>'inventoryCostingMethod') NOT IN('wacog_moving_average_v1','specific_identification_v1')
  OR (body->>'storageCapacityFeePolicy') NOT IN('expense_as_incurred_v1','capitalize_into_inventory_v1')
  OR (body->>'injectionFeePolicy') NOT IN('capitalize_into_inventory_v1','expense_as_incurred_v1')
  OR (body->>'withdrawalFeePolicy') NOT IN('expense_as_incurred_v1','cogs_on_withdrawal_v1')
  OR (body->>'fuelShrinkagePolicy') NOT IN('absorb_into_remaining_wacog_v1','expense_as_incurred_v1')
  OR (body->>'accrualReversalPolicy') IS DISTINCT FROM 'clear_on_matched_invoice_v1'
  OR (body->>'roundingPolicy') IS DISTINCT FROM 'half_to_even_minor_units_v1'
 THEN RAISE EXCEPTION 'accounting_policy_invalid';END IF;

 canonical=jsonb_build_object('op','propose_policy_v1','bookId',p_book_id,
  'inventoryCostingMethod',body->>'inventoryCostingMethod','storageCapacityFeePolicy',body->>'storageCapacityFeePolicy',
  'injectionFeePolicy',body->>'injectionFeePolicy','withdrawalFeePolicy',body->>'withdrawalFeePolicy',
  'fuelShrinkagePolicy',body->>'fuelShrinkagePolicy','accrualReversalPolicy',body->>'accrualReversalPolicy',
  'roundingPolicy',body->>'roundingPolicy','evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=sha256(convert_to((canonical||jsonb_build_object('expectedRevision',exp_rev))::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy',deadline);
 human=accounting.ledger_accountable_human(actor,del_id,'ProposeLedgerPolicy');

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'propose_policy' OR prior.command_hash<>cmd_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 IF NOT EXISTS(SELECT FROM accounting.book_ledgers l WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,at_time))
 THEN RAISE EXCEPTION 'accounting_book_unavailable';END IF;

 SELECT * INTO latest FROM accounting.book_policy_revisions r WHERE(r.catalog_id,r.book_id)=(catalog,p_book_id)
  ORDER BY r.revision DESC LIMIT 1;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 IF latest.id IS NOT NULL AND latest.fact_hash=f_hash
  AND security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time) THEN
  pol_id=latest.id;rev=latest.revision;changed=false;
 ELSE
  IF exp_rev<>coalesce(latest.revision,0)
   OR (latest.id IS NOT NULL AND (latest.effective_at>at_time OR NOT security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time)))
  THEN RAISE EXCEPTION 'accounting_policy_stale';END IF;
  pol_id=gen_random_uuid();rev=coalesce(latest.revision,0)+1;
  INSERT INTO accounting.book_policy_revisions VALUES(
   catalog,pol_id,p_book_id,rev,latest.id,
   body->>'inventoryCostingMethod',body->>'storageCapacityFeePolicy',body->>'injectionFeePolicy',
   body->>'withdrawalFeePolicy',body->>'fuelShrinkagePolicy',body->>'accrualReversalPolicy',
   body->>'roundingPolicy',ev_text,actor,human,del_id,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('policyId',pol_id,'bookId',p_book_id,'revision',rev,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'propose_policy',ARRAY['ProposeLedgerPolicy'],cmd_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'ProposeLedgerPolicy',deadline);
 PERFORM accounting.ledger_accountable_human(actor,del_id,'ProposeLedgerPolicy');
 RETURN outcome;
END$$;

-- Approve the latest proposed accounting book policy revision under strict dual-control separation.
CREATE FUNCTION security.approve_accounting_book_policy(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;human uuid;
 fields text[]=ARRAY['policyId','evidence'];
 p_pol_id uuid;ev_text text;pol accounting.book_policy_revisions;existing accounting.book_policy_acceptances;
 canonical jsonb;f_hash bytea;prior accounting.journal_commands;pub integer;acc_id uuid;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'ApproveLedgerPolicy');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'policyId')<>'string' OR jsonb_typeof(body->'evidence')<>'string'
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 p_pol_id=settlement_data.parse_non_empty_uuid(body->>'policyId','accounting_input');
 ev_text=btrim(body->>'evidence');
 IF length(ev_text) NOT BETWEEN 1 AND 500 THEN RAISE EXCEPTION 'accounting_input';END IF;

 canonical=jsonb_build_object('op','approve_policy_v1','policyId',p_pol_id,'evidence',ev_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'ApproveLedgerPolicy',deadline);
 human=accounting.ledger_accountable_human(actor,del_id,'ApproveLedgerPolicy');

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'approve_policy' OR prior.command_hash<>f_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT * INTO pol FROM accounting.book_policy_revisions r
  WHERE(r.catalog_id,r.id)=(catalog,p_pol_id)
   AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,at_time);
 IF pol.id IS NULL THEN RAISE EXCEPTION 'accounting_policy_unavailable';END IF;

 -- Refuse activating a superseded policy revision.
 IF EXISTS(SELECT 1 FROM accounting.book_policy_revisions newer
   WHERE(newer.catalog_id,newer.book_id)=(catalog,pol.book_id) AND newer.revision>pol.revision)
 THEN RAISE EXCEPTION 'accounting_policy_stale';END IF;

 -- Dual-control maker/checker: approver must be a different accountable human and actor,
 -- AND the proposer must still hold active accountable ProposeLedgerPolicy authority.
 IF human=pol.proposer_human_id OR actor=pol.proposer_actor_id
  OR accounting.ledger_accountable_human(pol.proposer_actor_id,pol.delegation_id,'ProposeLedgerPolicy')<>pol.proposer_human_id
 THEN RAISE EXCEPTION 'accounting_approval' USING ERRCODE='42501';END IF;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 SELECT * INTO existing FROM accounting.book_policy_acceptances a WHERE(a.catalog_id,a.policy_id)=(catalog,p_pol_id);
 IF FOUND THEN
  IF existing.fact_hash<>f_hash
   OR NOT security.ppa_visible_at(catalog,existing.publication_order,existing.effective_at,context,at_time)
  THEN RAISE EXCEPTION 'accounting_policy_conflict';END IF;
  acc_id=existing.id;changed=false;
 ELSE
  acc_id=gen_random_uuid();
  INSERT INTO accounting.book_policy_acceptances VALUES(
   catalog,p_pol_id,pol.book_id,acc_id,actor,human,del_id,ev_text,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('acceptanceId',acc_id,'policyId',p_pol_id,'bookId',pol.book_id,'revision',pol.revision,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'approve_policy',ARRAY['ApproveLedgerPolicy'],f_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'ApproveLedgerPolicy',deadline);
 PERFORM accounting.ledger_accountable_human(actor,del_id,'ApproveLedgerPolicy');
 RETURN outcome;
END$$;

-- Open or close an accounting fiscal period month for a book.
CREATE FUNCTION security.set_accounting_period_state(catalog uuid,operation uuid,body jsonb,at_time timestamptz,context uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE auth record;actor uuid;del_id uuid;deadline timestamptz;
 fields text[]=ARRAY['bookId','periodMonth','state','reason','expectedRevision'];
 p_book_id uuid;p_month date;next_state text;reason_text text;exp_rev integer;
 latest accounting.period_transitions;canonical jsonb;f_hash bytea;cmd_hash bytea;
 prior accounting.journal_commands;pub integer;tr_id uuid;rev integer;changed boolean=false;outcome jsonb;BEGIN
 SELECT * INTO STRICT auth FROM accounting.require_ledger_writer(catalog,'CloseAccountingPeriods');
 actor=auth.actor_id;del_id=auth.delegation_id;deadline=auth.deadline;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
  OR at_time IS NULL OR NOT isfinite(at_time) OR at_time<timestamptz '0001-01-01 00:00:00+00' OR at_time>clock_timestamp()
  OR context IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object'
  OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'bookId')<>'string' OR jsonb_typeof(body->'periodMonth')<>'string'
  OR jsonb_typeof(body->'state')<>'string' OR jsonb_typeof(body->'reason')<>'string'
  OR jsonb_typeof(body->'expectedRevision')<>'number' OR (body->>'expectedRevision') !~ '^[0-9]{1,4}$'
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 p_book_id=settlement_data.parse_non_empty_uuid(body->>'bookId','accounting_input');
 p_month=settlement_data.parse_iso_date(body->>'periodMonth','accounting_input');
 next_state=body->>'state';
 reason_text=btrim(body->>'reason');
 exp_rev=(body->>'expectedRevision')::integer;
 IF extract(day FROM p_month)<>1 OR next_state NOT IN('open','closed')
  OR length(reason_text) NOT BETWEEN 1 AND 500 OR exp_rev NOT BETWEEN 0 AND 1000
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 canonical=jsonb_build_object('op','period_state_v1','bookId',p_book_id,'periodMonth',p_month,
  'state',next_state,'reason',reason_text,'effectiveAt',settlement_data.instant_text(at_time));
 f_hash=sha256(convert_to(canonical::text,'UTF8'));
 cmd_hash=sha256(convert_to((canonical||jsonb_build_object('expectedRevision',exp_rev))::text,'UTF8'));

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM accounting.require_ledger_writer(catalog,'CloseAccountingPeriods',deadline);

 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.action<>'period_state' OR prior.command_hash<>cmd_hash OR prior.delegation_id IS DISTINCT FROM del_id
  THEN RAISE EXCEPTION 'accounting_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(at_time AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 IF NOT EXISTS(SELECT FROM accounting.book_ledgers l WHERE(l.catalog_id,l.book_id)=(catalog,p_book_id)
   AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,at_time))
 THEN RAISE EXCEPTION 'accounting_book_unavailable';END IF;

 SELECT * INTO latest FROM accounting.period_transitions t
  WHERE(t.catalog_id,t.book_id,t.period_month)=(catalog,p_book_id,p_month)
  ORDER BY t.revision DESC LIMIT 1;

 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());

 IF latest.id IS NOT NULL AND latest.fact_hash=f_hash
  AND security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time) THEN
  tr_id=latest.id;rev=latest.revision;changed=false;
 ELSE
  IF exp_rev<>coalesce(latest.revision,0)
   OR (latest.id IS NOT NULL AND (latest.effective_at>at_time OR NOT security.ppa_visible_at(catalog,latest.publication_order,latest.effective_at,context,at_time)))
  THEN RAISE EXCEPTION 'accounting_period_stale';END IF;
  IF latest.id IS NOT NULL AND latest.state=next_state THEN RAISE EXCEPTION 'accounting_period_transition';END IF;
  -- Cannot backdate a period close earlier than already-posted journals in that period.
  IF next_state='closed' AND EXISTS(SELECT 1 FROM accounting.journal_batches jb
    WHERE(jb.catalog_id,jb.book_id,jb.period_month)=(catalog,p_book_id,p_month) AND jb.effective_at>at_time)
  THEN RAISE EXCEPTION 'accounting_period_stale';END IF;
  tr_id=gen_random_uuid();rev=coalesce(latest.revision,0)+1;
  INSERT INTO accounting.period_transitions VALUES(
   catalog,tr_id,p_book_id,p_month,rev,latest.id,next_state,reason_text,actor,pub,at_time,f_hash);
  changed=true;
 END IF;

 outcome=jsonb_build_object('id',tr_id,'bookId',p_book_id,'periodMonth',p_month,'revision',rev,'state',next_state,'changed',changed);
 INSERT INTO accounting.journal_commands VALUES(catalog,actor,operation,del_id,'period_state',ARRAY['CloseAccountingPeriods'],cmd_hash,outcome,pub,at_time);
 PERFORM accounting.require_ledger_writer(catalog,'CloseAccountingPeriods',deadline);
 RETURN outcome;
END$$;

-- D375-visible read of accounting books, approved policies, open/closed periods,
-- balanced journal batches, and trial-balance account totals.
CREATE FUNCTION security.read_accounting_ledger(
 catalog uuid,context uuid,as_of timestamptz,p_book_id uuid DEFAULT NULL,
 p_period_month date DEFAULT NULL,working_context boolean DEFAULT NULL) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;books_json jsonb;batches_json jsonb;tb_json jsonb;in_pilot boolean;editable boolean;BEGIN
 deadline=accounting.require_ledger_reader(catalog);
 IF context IS NULL OR as_of IS NULL OR NOT isfinite(as_of) OR as_of<timestamptz '0001-01-01 00:00:00+00'
  OR (p_period_month IS NOT NULL AND (NOT isfinite(p_period_month) OR extract(day FROM p_period_month)<>1))
 THEN RAISE EXCEPTION 'accounting_input';END IF;

 IF NOT EXISTS(SELECT FROM security.operation_read_inputs i
   WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date))
 THEN RAISE EXCEPTION 'accounting_context';END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'bookId',l.book_id,'code',l.code,'name',l.name,'legalEntityId',b.legal_entity_id,
   'legalEntityRevision',b.legal_entity_revision,'tradingBookId',l.trading_book_id,
   'currency',jsonb_build_object('catalogId',l.currency_catalog_id,'revisionId',l.currency_revision_id,'code',l.currency_code,'minorUnits',l.minor_units),
   'clock',jsonb_build_object('catalogId',l.clock_catalog_id,'revisionId',l.clock_revision_id,'code',l.clock_code),
   'accounts',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'accountCode',a.account_code,'accountName',a.account_name,'accountRole',a.account_role,'normalSide',a.normal_side)
     ORDER BY a.account_code),'[]') FROM accounting.book_accounts a WHERE(a.catalog_id,a.book_id)=(l.catalog_id,l.book_id)),
   'policies',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'policyId',r.id,'revision',r.revision,'inventoryCostingMethod',r.inventory_costing_method,
     'storageCapacityFeePolicy',r.storage_capacity_fee_policy,'injectionFeePolicy',r.injection_fee_policy,
     'withdrawalFeePolicy',r.withdrawal_fee_policy,'fuelShrinkagePolicy',r.fuel_shrinkage_policy,
     'accrualReversalPolicy',r.accrual_reversal_policy,'roundingPolicy',r.rounding_policy,
     'evidence',r.evidence,'effectiveAt',settlement_data.instant_text(r.effective_at),
     'approved',EXISTS(SELECT FROM accounting.book_policy_acceptances acc
       WHERE(acc.catalog_id,acc.policy_id)=(r.catalog_id,r.id)
        AND security.ppa_visible_at(catalog,acc.publication_order,acc.effective_at,context,as_of)))
     ORDER BY r.revision DESC),'[]') FROM accounting.book_policy_revisions r
     WHERE(r.catalog_id,r.book_id)=(l.catalog_id,l.book_id)
      AND security.ppa_visible_at(catalog,r.publication_order,r.effective_at,context,as_of)),
   'periods',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'periodMonth',p.period_month,'revision',p.revision,'state',p.state,'reason',p.reason,
     'effectiveAt',settlement_data.instant_text(p.effective_at)) ORDER BY p.period_month DESC),'[]')
     FROM(SELECT DISTINCT ON(t.period_month) t.* FROM accounting.period_transitions t
       WHERE(t.catalog_id,t.book_id)=(l.catalog_id,l.book_id)
        AND security.ppa_visible_at(catalog,t.publication_order,t.effective_at,context,as_of)
       ORDER BY t.period_month,t.revision DESC)p))
   ORDER BY l.code),'[]') INTO books_json
 FROM accounting.book_ledgers l
 JOIN accounting.books b ON(b.catalog_id,b.id)=(l.catalog_id,l.book_id)
 WHERE l.catalog_id=catalog AND (p_book_id IS NULL OR l.book_id=p_book_id)
  AND security.ppa_visible_at(catalog,l.publication_order,l.effective_at,context,as_of);

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'batchId',jb.id,'bookId',jb.book_id,'policyId',jb.policy_id,'periodMonth',jb.period_month,
   'currency',jb.currency_code,'sourceModule',jb.source_module,'purpose',jb.purpose,
   'description',jb.description,'evidence',jb.evidence,
   'debitTotal',trim_scale(jb.debit_total)::text,'creditTotal',trim_scale(jb.credit_total)::text,
   'effectiveAt',settlement_data.instant_text(jb.effective_at),
   'entries',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'lineNumber',e.line_number,'accountCode',e.account_code,'accountName',ba.account_name,'accountRole',ba.account_role,
     'side',e.side,'amount',trim_scale(e.amount)::text,'memo',e.memo) ORDER BY e.line_number),'[]')
     FROM accounting.journal_entries e
     JOIN accounting.book_accounts ba ON(ba.catalog_id,ba.book_id,ba.account_code)=(e.catalog_id,e.book_id,e.account_code)
     WHERE(e.catalog_id,e.batch_id)=(jb.catalog_id,jb.id)))
   ORDER BY jb.effective_at DESC,jb.id),'[]') INTO batches_json
 FROM accounting.journal_batches jb
 WHERE jb.catalog_id=catalog
  AND (p_book_id IS NULL OR jb.book_id=p_book_id)
  AND (p_period_month IS NULL OR jb.period_month=p_period_month)
  AND security.ppa_visible_at(catalog,jb.publication_order,jb.effective_at,context,as_of);

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'bookId',t.book_id,'accountCode',t.account_code,'accountName',t.account_name,'accountRole',t.account_role,
   'normalSide',t.normal_side,'debitTotal',trim_scale(t.dr)::text,'creditTotal',trim_scale(t.cr)::text,
   'netBalance',trim_scale(CASE WHEN t.normal_side='debit' THEN t.dr-t.cr ELSE t.cr-t.dr END)::text)
   ORDER BY t.book_id,t.account_code),'[]') INTO tb_json
 FROM(
  SELECT e.book_id,e.account_code,ba.account_name,ba.account_role,ba.normal_side,
   coalesce(sum(e.amount) FILTER(WHERE e.side='debit'),0) AS dr,
   coalesce(sum(e.amount) FILTER(WHERE e.side='credit'),0) AS cr
  FROM accounting.journal_batches jb
  JOIN accounting.journal_entries e ON(e.catalog_id,e.batch_id)=(jb.catalog_id,jb.id)
  JOIN accounting.book_accounts ba ON(ba.catalog_id,ba.book_id,ba.account_code)=(e.catalog_id,e.book_id,e.account_code)
  WHERE jb.catalog_id=catalog
   AND (p_book_id IS NULL OR jb.book_id=p_book_id)
   AND (p_period_month IS NULL OR jb.period_month=p_period_month)
   AND security.ppa_visible_at(catalog,jb.publication_order,jb.effective_at,context,as_of)
  GROUP BY e.book_id,e.account_code,ba.account_name,ba.account_role,ba.normal_side) t;

 in_pilot=EXISTS(SELECT 1 FROM security.request_contexts q JOIN automation.pilot_run_contexts b ON b.context_id=q.id
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp());
 editable=coalesce(working_context,security.current_write_context()) AND NOT in_pilot;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 PERFORM accounting.require_ledger_reader(catalog);
 RETURN jsonb_build_object(
  'books',books_json,'journalBatches',batches_json,'trialBalance',tb_json,
  'canProposePolicy',security.trading_access(catalog,'ProposeLedgerPolicy') AND editable,
  'canApprovePolicy',security.trading_access(catalog,'ApproveLedgerPolicy') AND editable,
  'canPost',security.trading_access(catalog,'PostAccountingJournals') AND editable,
  'canClosePeriods',security.trading_access(catalog,'CloseAccountingPeriods') AND editable);
END$$;

-- Anti-oracle D375-aware accounting command status lookup enforcing all required
-- permissions and matching delegation scope.
CREATE FUNCTION security.accounting_command_status(catalog uuid,operation uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE deadline timestamptz;actor uuid;del_id uuid;prior accounting.journal_commands;rp text;BEGIN
 deadline=accounting.require_ledger_reader(catalog);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'accounting_input';END IF;
 SELECT q.actor_id,q.delegation_id INTO actor,del_id FROM security.request_contexts q
  WHERE q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO prior FROM accounting.journal_commands r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF NOT FOUND
  OR prior.delegation_id IS DISTINCT FROM del_id
  OR (security.current_write_context() IS NOT TRUE AND NOT security.trading_visible(catalog,prior.publication_order,prior.effective_at))
  OR EXISTS(SELECT 1 FROM unnest(prior.required_permissions) p WHERE security.trading_access(catalog,p) IS NOT TRUE)
 THEN
  PERFORM accounting.require_ledger_reader(catalog);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
  RETURN jsonb_build_object('found',false);
 END IF;
 FOREACH rp IN ARRAY prior.required_permissions LOOP
  deadline=least(deadline,security.authority_until(rp));
 END LOOP;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'accounting_denied' USING ERRCODE='42501';END IF;
 PERFORM accounting.require_ledger_reader(catalog);
 RETURN jsonb_build_object('found',true,'action',prior.action,'outcome',prior.outcome);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'accounting.round_half_to_even(numeric,integer)',
  'accounting.round_ratio_half_to_even(numeric,numeric,integer)',
  'accounting.ledger_accountable_human(uuid,uuid,text)',
  'accounting.require_valid_command_permissions()',
  'accounting.require_new_journal_entry()',
  'accounting.check_balanced_journal_batch(uuid,uuid)',
  'accounting.require_balanced_journal_batch()',
  'accounting.require_balanced_journal_entry()',
  'accounting.require_ledger_reader(uuid)',
  'accounting.require_ledger_writer(uuid,text,timestamptz)',
  'accounting.post_balanced_journal_batch(uuid,uuid,date,text,text,text,text,jsonb,uuid,integer,timestamptz,uuid)',
  'security.register_accounting_book(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.propose_accounting_book_policy(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.approve_accounting_book_policy(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.set_accounting_period_state(uuid,uuid,jsonb,timestamptz,uuid)',
  'security.read_accounting_ledger(uuid,uuid,timestamptz,uuid,date,boolean)',
  'security.accounting_command_status(uuid,uuid)']::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION
 security.register_accounting_book(uuid,uuid,jsonb,timestamptz,uuid),
 security.propose_accounting_book_policy(uuid,uuid,jsonb,timestamptz,uuid),
 security.approve_accounting_book_policy(uuid,uuid,jsonb,timestamptz,uuid),
 security.set_accounting_period_state(uuid,uuid,jsonb,timestamptz,uuid),
 security.read_accounting_ledger(uuid,uuid,timestamptz,uuid,date,boolean),
 security.accounting_command_status(uuid,uuid)
 TO openetrm_runtime;
COMMIT;
