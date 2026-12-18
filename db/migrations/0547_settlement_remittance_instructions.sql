-- module: core
-- Remittance instructions of one legal entity and currency, printed on every counterparty document it issues (D603,
-- P46 Phase B). One person proposes a revision and a second person approves it. A document prints the approved revision
-- in force at its effective time and pins it (layout v2); migration 0548 makes the gas document assembly do so. Documents
-- issued before this migration keep layout v1 without instructions.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(730849102);
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
INSERT INTO security.permissions VALUES('ManageRemittanceDetails');
INSERT INTO security.roles VALUES(gen_random_uuid(),'remittance_administrator','Remittance instructions');
-- Human trade readers retain the mixed-book read prerequisites selected by D444/D460.
INSERT INTO security.role_permissions SELECT id,p FROM security.roles
 CROSS JOIN unnest(ARRAY['ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings','ManageRemittanceDetails'])p
 WHERE code='remittance_administrator';
-- The role is opt-in; no existing principal receives it.

-- One revision of the instructions, keyed by legal entity, reference catalog and currency code. The currency revision it
-- was proposed under is pinned. Revisions are effective-dated; only an approved revision prints.
CREATE FUNCTION desk.remittance_lines_valid(lines text[]) RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT cardinality(lines) BETWEEN 1 AND 8 AND NOT EXISTS(SELECT FROM unnest(lines) x
  WHERE x IS NULL OR x<>btrim(x) OR length(x) NOT BETWEEN 1 AND 100
   -- control characters, and invisible or direction-changing ones that would print other than what the approver read
   OR x~'[[:cntrl:]\u00ad\u200b-\u200f\u2028-\u202e\u2060-\u2069\ufeff]')
$$;
CREATE TABLE desk.remittance_instructions(
 catalog_id uuid NOT NULL,id uuid NOT NULL,legal_entity_id uuid NOT NULL,legal_entity_revision integer NOT NULL,
 reference_catalog_id uuid NOT NULL,reference_revision_id uuid NOT NULL,currency_code ref_data.code NOT NULL,
 revision integer NOT NULL CHECK(revision BETWEEN 1 AND 1000),effective_at ref_data.instant NOT NULL,
 lines text[] NOT NULL CHECK(desk.remittance_lines_valid(lines)),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),publication_order integer NOT NULL,fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,legal_entity_id,reference_catalog_id,currency_code,revision),
 UNIQUE(catalog_id,id,legal_entity_id,reference_catalog_id,currency_code),
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(reference_catalog_id,reference_revision_id,currency_code) REFERENCES ref_data.currencies(catalog_id,revision_id,code),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
-- A proposal is decided once. The proposer may reject (withdraw) it; only another person may approve it.
CREATE TABLE desk.remittance_instruction_decisions(
 catalog_id uuid NOT NULL,instruction_id uuid NOT NULL,outcome text NOT NULL CHECK(outcome IN('approved','rejected')),
 evidence text NOT NULL CHECK(evidence=btrim(evidence) AND length(evidence) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),publication_order integer NOT NULL,fact_hash bytea NOT NULL,
 PRIMARY KEY(catalog_id,instruction_id),
 FOREIGN KEY(catalog_id,instruction_id) REFERENCES desk.remittance_instructions(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['desk.remittance_instructions','desk.remittance_instruction_decisions'] LOOP
  EXECUTE format('ALTER TABLE %s OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON %s TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON %s FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;
-- Whatever inserts it, an approval is a human's other than the human who proposed the revision.
CREATE FUNCTION desk.require_remittance_second_person() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE proposer uuid;BEGIN
 SELECT i.actor_id INTO STRICT proposer FROM desk.remittance_instructions i WHERE(i.catalog_id,i.id)=(NEW.catalog_id,NEW.instruction_id);
 IF NOT EXISTS(SELECT FROM security.principals p WHERE p.id=NEW.actor_id AND p.kind='human')
  OR NEW.outcome='approved' AND(NEW.actor_id=proposer OR NOT EXISTS(SELECT FROM security.principals p WHERE p.id=proposer AND p.kind='human'))
  THEN RAISE EXCEPTION 'settlement_remittance_second_person';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER second_person BEFORE INSERT ON desk.remittance_instruction_decisions FOR EACH ROW EXECUTE FUNCTION desk.require_remittance_second_person();

-- Documents issued from now on print and pin approved instructions (layout v2). Earlier documents keep layout v1 unchanged.
ALTER TABLE settlement_data.counterparty_documents ADD COLUMN remittance_id uuid,
 DROP CONSTRAINT counterparty_documents_layout_version_check,
 ADD CHECK(layout_version IN('counterparty_document_layout_v1','counterparty_document_layout_v2')),
 ADD CHECK((layout_version='counterparty_document_layout_v2')=(remittance_id IS NOT NULL)),
 ADD FOREIGN KEY(catalog_id,remittance_id,legal_entity_id,reference_catalog_id,currency_code)
  REFERENCES desk.remittance_instructions(catalog_id,id,legal_entity_id,reference_catalog_id,currency_code);

-- Only a human request outside a scheduled run states or decides instructions; an agent's delegated request cannot.
CREATE FUNCTION desk.remittance_human() RETURNS boolean LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT EXISTS(SELECT FROM security.request_contexts q JOIN security.principals p ON p.id=q.actor_id AND p.enabled AND p.kind='human'
  WHERE q.backend_pid=pg_backend_pid() AND q.runtime_login=session_user AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND q.expires_at>clock_timestamp() AND q.delegation_id IS NULL AND NOT EXISTS(SELECT FROM automation.pilot_run_contexts b WHERE b.context_id=q.id))
$$;
CREATE FUNCTION desk.remittance_actor(catalog uuid) RETURNS uuid LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE actor uuid=desk.authority(catalog,'ManageRemittanceDetails',true);BEGIN
 IF NOT desk.remittance_human() THEN RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

-- A revision of one key's instructions. The current head stated again returns it unless it was rejected; anything else is
-- the next revision against the expected head, and none is proposed while the head awaits its decision.
CREATE FUNCTION desk.propose_remittance_instruction(catalog uuid,operation uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE uuid_pattern constant text='^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$';actor uuid;original_until timestamptz;
 entity_ref uuid;ref_catalog uuid;ref_revision uuid;ref_code text;effective timestamptz;printed text[];reason text;expected integer;entity_revision integer;
 fact jsonb;fingerprint bytea;request_hash bytea;receipt desk.requests;head desk.remittance_instructions;head_outcome text;
 identifier uuid;next_revision integer;state text;result jsonb;
BEGIN
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 actor=desk.remittance_actor(catalog);original_until=security.authority_until('ManageRemittanceDetails');
 IF NOT trading.rec_keys(body,ARRAY['legalEntityId','currency','effectiveAt','lines','evidence','expectedRevision'])
  OR jsonb_typeof(body->'legalEntityId') IS DISTINCT FROM 'string' OR body->>'legalEntityId'!~*uuid_pattern
  OR jsonb_typeof(body->'currency') IS DISTINCT FROM 'object' OR NOT trading.rec_keys(body->'currency',ARRAY['catalogId','revisionId','code'])
  OR jsonb_typeof(body#>'{currency,catalogId}') IS DISTINCT FROM 'string' OR body#>>'{currency,catalogId}'!~*uuid_pattern
  OR jsonb_typeof(body#>'{currency,revisionId}') IS DISTINCT FROM 'string' OR body#>>'{currency,revisionId}'!~*uuid_pattern
  OR jsonb_typeof(body#>'{currency,code}') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveAt') IS DISTINCT FROM 'string'
  OR body->>'effectiveAt'!~'^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}([.][0-9]{1,6})?)?(Z|[+-][0-9]{2}:[0-9]{2})$'
  OR pg_input_is_valid(body->>'effectiveAt','timestamptz') IS NOT TRUE
  OR jsonb_typeof(body->'lines') IS DISTINCT FROM 'array' OR EXISTS(SELECT FROM jsonb_array_elements(body->'lines') x WHERE jsonb_typeof(x)<>'string')
  OR jsonb_typeof(body->'evidence') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision'!~'^[0-9]{1,4}$'
  THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 entity_ref=(body->>'legalEntityId')::uuid;ref_catalog=(body#>>'{currency,catalogId}')::uuid;ref_revision=(body#>>'{currency,revisionId}')::uuid;
 ref_code=body#>>'{currency,code}';effective=(body->>'effectiveAt')::timestamptz;reason=btrim(body->>'evidence');expected=(body->>'expectedRevision')::integer;
 SELECT array_agg(btrim(x) ORDER BY n) INTO printed FROM jsonb_array_elements_text(body->'lines') WITH ORDINALITY e(x,n);
 IF printed IS NULL OR NOT desk.remittance_lines_valid(printed) OR length(reason) NOT BETWEEN 1 AND 500
  OR NOT isfinite(effective) OR effective<'0001-01-01T00:00:00Z' OR effective>='9999-12-31T00:00:00Z' THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 IF NOT EXISTS(SELECT FROM ref_data.currencies c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed')
   WHERE(c.catalog_id,c.revision_id,c.code::text)=(ref_catalog,ref_revision,ref_code))
  OR NOT security.reference_access(ref_catalog,'ReadMarketData') OR NOT security.reference_version_visible(ref_catalog,ref_revision)
  THEN RAISE EXCEPTION 'settlement_remittance_currency';END IF;
 fact=jsonb_build_object('operation','remittance_instruction_v1','legalEntityId',entity_ref,'currency',jsonb_build_array(ref_catalog,ref_revision,ref_code),
  'effectiveAt',settlement_data.instant_text(effective),'lines',to_jsonb(printed),'evidence',reason);
 fingerprint=sha256(convert_to(fact::text,'UTF8'));request_hash=sha256(fingerprint||int4send(expected));
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM desk.remittance_actor(catalog);
 PERFORM desk.require_authority(catalog,'ManageRemittanceDetails',original_until);
 SELECT * INTO receipt FROM desk.requests WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF receipt.command_hash<>request_hash THEN RAISE EXCEPTION 'desk_request_conflict';END IF;
  RETURN receipt.outcome;
 END IF;
 -- The entity's evidence is its current revision under the lock, so no revision published meanwhile is passed over.
 SELECT e.revision INTO entity_revision FROM trading.legal_entities e WHERE(e.catalog_id,e.id)=(catalog,entity_ref)
  AND desk.visible(catalog,e.publication_order,e.effective_at) ORDER BY e.revision DESC LIMIT 1;
 IF entity_revision IS NULL THEN RAISE EXCEPTION 'settlement_remittance_entity';END IF;
 SELECT * INTO head FROM desk.remittance_instructions i WHERE(i.catalog_id,i.legal_entity_id,i.reference_catalog_id,i.currency_code)=(catalog,entity_ref,ref_catalog,ref_code)
 ORDER BY i.revision DESC LIMIT 1;
 SELECT a.outcome INTO head_outcome FROM desk.remittance_instruction_decisions a WHERE(a.catalog_id,a.instruction_id)=(catalog,head.id);
 IF head.fact_hash=fingerprint AND head_outcome IS DISTINCT FROM 'rejected' THEN
  identifier=head.id;next_revision=head.revision;state=coalesce(head_outcome,'pending');
 ELSE
  IF head.id IS NOT NULL AND head_outcome IS NULL THEN RAISE EXCEPTION 'settlement_remittance_pending';END IF;
  IF expected<>coalesce(head.revision,0) THEN RAISE EXCEPTION 'desk_stale';END IF;
  IF expected>=1000 THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
  identifier=gen_random_uuid();next_revision=expected+1;state='pending';
  INSERT INTO desk.remittance_instructions VALUES(catalog,identifier,entity_ref,entity_revision,ref_catalog,ref_revision,ref_code,next_revision,effective,
   printed,reason,actor,desk.publication(catalog),fingerprint);
 END IF;
 result=jsonb_build_object('id',identifier,'legalEntityId',entity_ref,'currency',jsonb_build_object('catalogId',ref_catalog,'revisionId',ref_revision,'code',ref_code),
  'revision',next_revision,'state',state);
 INSERT INTO desk.requests VALUES(catalog,actor,operation,request_hash,result);
 PERFORM desk.require_authority(catalog,'ManageRemittanceDetails',original_until);
 RETURN result;
END$$;

-- The one decision on a proposal. The same decision stated again returns it; a different one is refused.
CREATE FUNCTION desk.decide_remittance_instruction(catalog uuid,operation uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;original_until timestamptz;reason text;fact jsonb;fingerprint bytea;receipt desk.requests;proposal desk.remittance_instructions;
 decision desk.remittance_instruction_decisions;result jsonb;
BEGIN
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 actor=desk.remittance_actor(catalog);original_until=security.authority_until('ManageRemittanceDetails');
 IF NOT trading.rec_keys(body,ARRAY['proposalId','outcome','evidence'])
  OR jsonb_typeof(body->'proposalId') IS DISTINCT FROM 'string' OR body->>'proposalId'!~*'^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
  OR jsonb_typeof(body->'outcome') IS DISTINCT FROM 'string' OR body->>'outcome' NOT IN('approved','rejected')
  OR jsonb_typeof(body->'evidence') IS DISTINCT FROM 'string' OR length(btrim(body->>'evidence')) NOT BETWEEN 1 AND 500
  THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 reason=btrim(body->>'evidence');
 fact=jsonb_build_object('operation','remittance_decision_v1','proposalId',(body->>'proposalId')::uuid,'outcome',body->>'outcome','evidence',reason);
 fingerprint=sha256(convert_to(fact::text,'UTF8'));
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM desk.remittance_actor(catalog);
 PERFORM desk.require_authority(catalog,'ManageRemittanceDetails',original_until);
 SELECT * INTO receipt FROM desk.requests WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF receipt.command_hash<>fingerprint THEN RAISE EXCEPTION 'desk_request_conflict';END IF;
  RETURN receipt.outcome;
 END IF;
 SELECT * INTO proposal FROM desk.remittance_instructions i WHERE(i.catalog_id,i.id)=(catalog,(body->>'proposalId')::uuid);
 IF proposal.id IS NULL THEN RAISE EXCEPTION 'settlement_remittance_input';END IF;
 SELECT * INTO decision FROM desk.remittance_instruction_decisions a WHERE(a.catalog_id,a.instruction_id)=(catalog,proposal.id);
 -- The proposer never approves, nor receives an approval as their own outcome.
 IF body->>'outcome'='approved' AND proposal.actor_id=actor THEN RAISE EXCEPTION 'settlement_remittance_second_person';END IF;
 IF decision.instruction_id IS NOT NULL THEN
  IF decision.fact_hash<>fingerprint THEN RAISE EXCEPTION 'settlement_remittance_decided';END IF;
 ELSE
  INSERT INTO desk.remittance_instruction_decisions VALUES(catalog,proposal.id,body->>'outcome',reason,actor,desk.publication(catalog),fingerprint);
 END IF;
 result=jsonb_build_object('proposalId',proposal.id,'revision',proposal.revision,'outcome',body->>'outcome');
 INSERT INTO desk.requests VALUES(catalog,actor,operation,fingerprint,result);
 PERFORM desk.require_authority(catalog,'ManageRemittanceDetails',original_until);
 RETURN result;
END$$;

-- Every revision with its state, who proposed and decided it, whether it is the one in force now, and what the reader may
-- do; with the entities and currencies a proposal may name. Working data only, like the billing details directory.
CREATE FUNCTION desk.remittance_instructions_directory(catalog uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid=desk.authority(catalog,'ReadTradeParties',false);reader security.request_contexts;editing boolean;current uuid[];
BEGIN
 -- Per legal entity and currency, the approved revision a document issued now would print: the latest effective at or
 -- before the current instant, then the highest revision.
 SELECT coalesce(array_agg(x.id),'{}') INTO current FROM(
  SELECT DISTINCT ON(i.legal_entity_id,i.reference_catalog_id,i.currency_code) i.id FROM desk.remittance_instructions i
  JOIN desk.remittance_instruction_decisions a ON(a.catalog_id,a.instruction_id,a.outcome)=(i.catalog_id,i.id,'approved')
  WHERE i.catalog_id=catalog AND i.effective_at<=statement_timestamp()
   AND desk.visible(catalog,i.publication_order,'-infinity') AND desk.visible(catalog,a.publication_order,'-infinity')
  ORDER BY i.legal_entity_id,i.reference_catalog_id,i.currency_code,i.effective_at DESC,i.revision DESC)x;
 SELECT * INTO reader FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid() AND q.runtime_login=session_user
  AND q.transaction_id=pg_current_xact_id_if_assigned();
 editing=security.trading_access(catalog,'ManageRemittanceDetails') IS TRUE AND security.current_write_context() IS TRUE AND desk.remittance_human();
 RETURN jsonb_build_object('working',security.current_write_context(),'canEdit',editing,
  'instructions',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',i.id,'revision',i.revision,
    'legalEntity',(SELECT jsonb_build_object('id',e.id,'code',e.code,'name',e.name,'revision',e.revision) FROM trading.legal_entities e
     WHERE(e.catalog_id,e.id)=(i.catalog_id,i.legal_entity_id) AND desk.visible(catalog,e.publication_order,e.effective_at) ORDER BY e.revision DESC LIMIT 1),
    'currency',jsonb_build_object('catalogId',i.reference_catalog_id,'revisionId',i.reference_revision_id,'code',i.currency_code),
    'effectiveAt',settlement_data.instant_text(i.effective_at),'lines',to_jsonb(i.lines),'evidence',i.evidence,'state',coalesce(a.outcome,'pending'),
    'proposedBy',proposer.display_name,'proposedByMe',i.actor_id=actor,'decidedBy',decider.display_name,'decisionEvidence',a.evidence,
    'inForce',i.id=ANY(current),'canApprove',editing AND a.outcome IS NULL AND i.actor_id<>actor,'canReject',editing AND a.outcome IS NULL)
    ORDER BY i.legal_entity_id,i.reference_catalog_id,i.currency_code,i.revision DESC),'[]')
   FROM desk.remittance_instructions i
   LEFT JOIN desk.remittance_instruction_decisions a ON(a.catalog_id,a.instruction_id)=(i.catalog_id,i.id) AND desk.visible(catalog,a.publication_order,'-infinity')
   LEFT JOIN security.workspace_memberships proposer ON(proposer.tenant_id,proposer.workspace_id,proposer.principal_id)=(reader.tenant_id,reader.workspace_id,i.actor_id)
   LEFT JOIN security.workspace_memberships decider ON(decider.tenant_id,decider.workspace_id,decider.principal_id)=(reader.tenant_id,reader.workspace_id,a.actor_id)
   WHERE i.catalog_id=catalog AND desk.visible(catalog,i.publication_order,'-infinity')),
  'entities',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',x.id,'code',x.code,'name',x.name,'revision',x.revision) ORDER BY x.name),'[]') FROM(
   SELECT DISTINCT ON(e.id) e.* FROM trading.legal_entities e WHERE e.catalog_id=catalog AND desk.visible(catalog,e.publication_order,e.effective_at)
   ORDER BY e.id,e.revision DESC)x),
  'currencies',(SELECT coalesce(jsonb_agg(jsonb_build_object('catalogId',c.catalog_id,'revisionId',c.revision_id,'code',c.code,'displayCode',c.display_code,
    'name',c.name) ORDER BY c.code,c.revision_id),'[]')
   FROM ref_data.currencies c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed')
   WHERE security.reference_access(c.catalog_id,'ReadMarketData') AND security.reference_version_visible(c.catalog_id,c.revision_id)));
END$$;

-- The instructions a document prints.
CREATE FUNCTION settlement_data.document_remittance_view(catalog uuid,instruction uuid) RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('id',i.id,'revision',i.revision,'effectiveAt',settlement_data.instant_text(i.effective_at),'lines',to_jsonb(i.lines))
 FROM desk.remittance_instructions i WHERE(i.catalog_id,i.id)=(catalog,instruction)
$$;
-- The digest of layout v2 binds the printed instructions. Only new documents compute a digest, so layout v1's is retired.
DROP FUNCTION settlement_data.counterparty_document_digest(text,uuid,date,uuid,uuid,text,uuid,uuid,date,uuid,integer,uuid,uuid,integer,uuid,text[],text[]);
CREATE FUNCTION settlement_data.counterparty_document_digest(kind text,agreement uuid,month date,reference_catalog uuid,reference_revision uuid,currency text,
 terms uuid,series uuid,document_date date,entity uuid,entity_revision integer,entity_details uuid,party uuid,party_revision integer,party_details uuid,
 remittance uuid,bills text[],exclusions text[]) RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT encode(sha256(convert_to(concat_ws(E'\n','counterparty_document_layout_v2','kind='||kind,'agreement='||agreement,'month='||to_char(month,'YYYY-MM-DD'),
  'currency='||reference_catalog||'/'||reference_revision||'/'||currency,'terms='||terms,'series='||series,'date='||to_char(document_date,'YYYY-MM-DD'),
  'entity='||entity||'/'||entity_revision||'/'||entity_details,'counterparty='||party||'/'||party_revision||'/'||party_details,'remittance='||remittance,
  (SELECT string_agg('bill='||x,E'\n' ORDER BY x) FROM unnest(bills)x),(SELECT string_agg('excluded='||x,E'\n' ORDER BY x) FROM unnest(exclusions)x)),'UTF8')),'hex')
$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY['desk.remittance_lines_valid(text[])','desk.require_remittance_second_person()','desk.remittance_human()',
  'desk.remittance_actor(uuid)','desk.propose_remittance_instruction(uuid,uuid,jsonb)','desk.decide_remittance_instruction(uuid,uuid,jsonb)',
  'desk.remittance_instructions_directory(uuid)','settlement_data.document_remittance_view(uuid,uuid)',
  'settlement_data.counterparty_document_digest(text,uuid,date,uuid,uuid,text,uuid,uuid,date,uuid,integer,uuid,uuid,integer,uuid,uuid,text[],text[])']::regprocedure[] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION desk.propose_remittance_instruction(uuid,uuid,jsonb),desk.decide_remittance_instruction(uuid,uuid,jsonb),
 desk.remittance_instructions_directory(uuid) TO openetrm_runtime;
-- The table constraint uses this immutable helper.
GRANT EXECUTE ON FUNCTION desk.remittance_lines_valid(text[]) TO openetrm_security_owner;
COMMIT;
