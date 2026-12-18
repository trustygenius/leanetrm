-- module: core
-- Document register over the agreement content store (R1a).
-- Current consumers: the Document register page, the agreement upload, the
-- agreements directory and tools/check_document_register.py.
--
-- 1. Every insert into desk.documents needs a clean scan receipt for that exact
--    digest written in the same transaction. The database cannot run a scanner:
--    it relies on the API process's statement of the verdict.
-- 2. A filed document is a revisioned record with typed links. Each revision
--    takes effect at the instant it is recorded.
-- 3. One download path serves agreement files and filed documents and records
--    each download. desk.document(uuid,uuid) is removed.
-- 4. The agreements directory no longer gives a filename or digest to a reader
--    who cannot download.
BEGIN;
SET LOCAL search_path=pg_catalog;
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

INSERT INTO security.permissions VALUES ('ReadTermSheets'),('FileTermSheets'),('ReadConfirmationDocuments');
-- An opt-in role: no principal holds it until an administrator grants it.
INSERT INTO security.roles VALUES (gen_random_uuid(),'term_sheet_desk','Term sheets');
INSERT INTO security.role_permissions
 SELECT r.id,p FROM security.roles r CROSS JOIN LATERAL unnest(CASE r.code
 -- A human role that reads trades carries the physical, certificate and owned-gas readers its trade reads need.
 WHEN 'term_sheet_desk' THEN ARRAY['ReadMarketData','ReadTrades','ReadTradeParties','ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings','ReadTermSheets','FileTermSheets']
 WHEN 'contracts_officer' THEN ARRAY['ReadTermSheets','FileTermSheets','ReadConfirmationDocuments']
 WHEN 'trade_confirmations' THEN ARRAY['ReadConfirmationDocuments'] END)p
 WHERE r.code IN ('term_sheet_desk','contracts_officer','trade_confirmations');

CREATE TABLE desk.scan_receipts(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),id uuid NOT NULL,
 digest bytea NOT NULL CHECK(octet_length(digest)=32),
 file_kind text NOT NULL CHECK(file_kind='pdf'),
 byte_size integer NOT NULL CHECK(byte_size BETWEEN 10 AND 8388608),
 engine text NOT NULL CHECK(length(btrim(engine)) BETWEEN 1 AND 80),
 engine_version text NOT NULL CHECK(length(btrim(engine_version)) BETWEEN 1 AND 160),
 signature_version text NOT NULL CHECK(length(btrim(signature_version)) BETWEEN 1 AND 160),
 verdict text NOT NULL CHECK(verdict IN('clean','detected')),
 detection text CHECK(length(btrim(detection)) BETWEEN 1 AND 200),
 scanned_at ref_data.instant NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 recorded_xid xid8 NOT NULL,
 PRIMARY KEY(catalog_id,id),
 CHECK((verdict='detected')=(detection IS NOT NULL))
);
CREATE INDEX scan_receipts_digest ON desk.scan_receipts(catalog_id,digest,scanned_at DESC,id);

CREATE FUNCTION desk.document_permissions() RETURNS text[] LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT ARRAY['ManageAgreements','ReadAgreementDocuments','FileTermSheets','ReadTermSheets','ConfirmBilateralTrades','ReadConfirmationDocuments']::text[]
$$;

CREATE FUNCTION desk.record_scan(catalog uuid,body jsonb) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE permission text;actor uuid;identifier uuid=gen_random_uuid();
BEGIN
 SELECT p INTO permission FROM unnest(desk.document_permissions())p WHERE security.trading_access(catalog,p) LIMIT 1;
 actor=desk.document_actor(catalog,coalesce(permission,'ManageAgreements'),false);
 IF trading.rec_keys(body,ARRAY['digest','fileKind','byteSize','engine','engineVersion','signatureVersion','verdict','detection']) IS NOT TRUE
 THEN RAISE EXCEPTION 'desk_scan';END IF;
 BEGIN
  INSERT INTO desk.scan_receipts VALUES(catalog,identifier,decode(body->>'digest','hex'),body->>'fileKind',(body->>'byteSize')::integer,
   body->>'engine',body->>'engineVersion',body->>'signatureVersion',body->>'verdict',body->>'detection',clock_timestamp(),actor,pg_current_xact_id());
 EXCEPTION WHEN check_violation OR not_null_violation OR invalid_parameter_value OR invalid_text_representation OR numeric_value_out_of_range
  THEN RAISE EXCEPTION 'desk_scan';
 END;
 RETURN identifier;
END$$;

-- The bytes scanned are the bytes stored: the receipt names this digest and this transaction.
CREATE FUNCTION desk.require_scan() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 IF NOT EXISTS(SELECT FROM desk.scan_receipts s WHERE(s.catalog_id,s.digest)=(NEW.catalog_id,NEW.digest) AND s.verdict='clean'
  AND s.byte_size=octet_length(NEW.content) AND s.recorded_xid=pg_current_xact_id())
 THEN RAISE EXCEPTION 'desk_document_unscanned';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER scanned_content BEFORE INSERT ON desk.documents FOR EACH ROW EXECUTE FUNCTION desk.require_scan();

-- not_scanned: stored before the gate. detected: the latest scan of stored content reported a detection.
CREATE FUNCTION desk.scan_state(catalog uuid,content_digest bytea) RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce((SELECT jsonb_build_object('state',s.verdict,'engine',s.engine,'engineVersion',s.engine_version,
   'signatureVersion',s.signature_version,'detection',s.detection,'scannedAt',s.scanned_at)
  FROM desk.scan_receipts s WHERE(s.catalog_id,s.digest)=(catalog,content_digest) ORDER BY s.scanned_at DESC,s.id DESC LIMIT 1),
  jsonb_build_object('state','not_scanned'))
$$;

CREATE FUNCTION desk.document_class(class text,OUT reader text,OUT filer text,OUT prefix text,OUT auditor text) LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT v.reader,v.filer,v.prefix,v.auditor FROM (VALUES
  ('agreement_file','ReadAgreementDocuments',NULL,NULL,'ManageAgreements'),
  ('agreement_supporting','ReadAgreementDocuments','ManageAgreements','AS','ManageAgreements'),
  ('term_sheet','ReadTermSheets','FileTermSheets','TS','ManageAgreements'),
  ('trade_confirmation','ReadConfirmationDocuments','ConfirmBilateralTrades','CF','ConfirmBilateralTrades'))v(class,reader,filer,prefix,auditor)
 WHERE v.class=document_class.class
$$;

-- A register operation is a person's: no agent principal, delegation or scheduled run.
CREATE FUNCTION desk.document_actor(catalog uuid,permission text,writing boolean) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid=desk.authority(catalog,permission,writing);
BEGIN
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.trading_access(catalog,'ReadTradeParties') IS NOT TRUE
  OR NOT EXISTS(SELECT FROM security.principals p WHERE p.id=actor AND p.kind='human')
  OR EXISTS(SELECT FROM security.request_contexts q LEFT JOIN automation.pilot_run_contexts b ON b.context_id=q.id
   WHERE q.backend_pid=pg_backend_pid() AND q.runtime_login=session_user AND q.transaction_id=pg_current_xact_id_if_assigned()
   AND (q.delegation_id IS NOT NULL OR b.context_id IS NOT NULL))
 THEN RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

CREATE TABLE desk.document_records(
 catalog_id uuid NOT NULL,id uuid NOT NULL,record_id uuid NOT NULL,revision integer NOT NULL CHECK(revision>0),
 class text NOT NULL CHECK(class IN('agreement_supporting','term_sheet','trade_confirmation')),
 reference_number integer NOT NULL CHECK(reference_number>0),
 title text NOT NULL CHECK(length(btrim(title)) BETWEEN 1 AND 160),
 document_date date NOT NULL CHECK(document_date BETWEEN DATE '1901-01-01' AND DATE '2199-12-31'),
 status text NOT NULL CHECK(status IN('current','withdrawn')),
 reason text CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 filename text NOT NULL CHECK(length(filename) BETWEEN 5 AND 180 AND filename !~ '[/\\[:cntrl:]]' AND lower(filename) LIKE '%.pdf'),
 digest bytea NOT NULL,
 legal_entity_id uuid NOT NULL,legal_entity_revision integer NOT NULL,counterparty_id uuid NOT NULL,counterparty_revision integer NOT NULL,
 identity_hash bytea NOT NULL,
 filed_at ref_data.instant NOT NULL,actor_id uuid NOT NULL REFERENCES security.principals(id),publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),UNIQUE(catalog_id,record_id,revision),UNIQUE(catalog_id,class,reference_number,revision),
 CHECK((status='withdrawn')=(reason IS NOT NULL)),
 FOREIGN KEY(catalog_id,digest) REFERENCES desk.documents,
 FOREIGN KEY(catalog_id,legal_entity_id,legal_entity_revision) REFERENCES trading.legal_entities(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,counterparty_id,counterparty_revision) REFERENCES trading.counterparties(catalog_id,id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE INDEX document_records_fact ON desk.document_records(catalog_id,class,digest,identity_hash);
CREATE INDEX document_records_filed ON desk.document_records(catalog_id,filed_at DESC,id DESC);

CREATE TABLE desk.document_links(
 catalog_id uuid NOT NULL,document_id uuid NOT NULL,ordinal integer NOT NULL CHECK(ordinal BETWEEN 1 AND 20),
 kind text NOT NULL CHECK(kind IN('agreement','trade','confirmation')),
 agreement_id uuid,trade_id uuid,trade_revision integer,confirmation_id uuid,
 PRIMARY KEY(catalog_id,document_id,ordinal),
 CHECK((kind='agreement')=(agreement_id IS NOT NULL) AND (kind='trade')=(trade_id IS NOT NULL) AND (kind='trade')=(trade_revision IS NOT NULL)
  AND (kind='confirmation')=(confirmation_id IS NOT NULL)),
 FOREIGN KEY(catalog_id,document_id) REFERENCES desk.document_records,
 FOREIGN KEY(catalog_id,agreement_id) REFERENCES desk.agreements,
 FOREIGN KEY(catalog_id,trade_id,trade_revision) REFERENCES desk.admissions,
 FOREIGN KEY(catalog_id,confirmation_id) REFERENCES desk.confirmations
);
CREATE INDEX document_links_agreement ON desk.document_links(catalog_id,agreement_id) WHERE agreement_id IS NOT NULL;
CREATE INDEX document_links_trade ON desk.document_links(catalog_id,trade_id) WHERE trade_id IS NOT NULL;

-- A download is an event: a repeated download is a second entry.
CREATE TABLE desk.document_downloads(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),id uuid NOT NULL,
 document_id uuid,agreement_id uuid,
 actor_id uuid NOT NULL REFERENCES security.principals(id),downloaded_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,id),CHECK((document_id IS NULL)<>(agreement_id IS NULL)),
 FOREIGN KEY(catalog_id,document_id) REFERENCES desk.document_records,
 FOREIGN KEY(catalog_id,agreement_id) REFERENCES desk.agreements
);
CREATE INDEX document_downloads_document ON desk.document_downloads(catalog_id,document_id,downloaded_at DESC) WHERE document_id IS NOT NULL;
CREATE INDEX document_downloads_agreement ON desk.document_downloads(catalog_id,agreement_id,downloaded_at DESC) WHERE agreement_id IS NOT NULL;

CREATE FUNCTION desk.document_reference(class text,number integer) RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT (desk.document_class(class)).prefix||'-'||lpad(number::text,6,'0')
$$;

-- Links as stated become exact rows, the parties they name and the identities the same-fact key compares.
CREATE FUNCTION desk.document_links_resolve(catalog uuid,class text,links jsonb,
 OUT rows jsonb,OUT entity uuid,OUT entity_revision integer,OUT party uuid,OUT party_revision integer,OUT identities text[])
 LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE item jsonb;kind text;agreement desk.agreements;admission desk.admissions;confirmation desk.confirmations;identity text;n integer=0;
BEGIN
 rows='[]';identities=ARRAY[]::text[];
 IF links IS NULL OR jsonb_typeof(links)<>'array' OR jsonb_array_length(links)>20 THEN RAISE EXCEPTION 'desk_document_links';END IF;
 FOR item IN SELECT value FROM jsonb_array_elements(links) LOOP
  kind=item->>'kind';n=n+1;agreement=NULL;
  IF jsonb_typeof(item)<>'object' THEN RAISE EXCEPTION 'desk_document_links';END IF;
  IF kind='agreement' AND trading.rec_keys(item,ARRAY['kind','id']) THEN
   SELECT * INTO agreement FROM desk.agreements a WHERE(a.catalog_id,a.id)=(catalog,(item->>'id')::uuid)
    AND desk.visible(catalog,a.publication_order,a.effective_at);
   identity='a:'||agreement.code;
   rows=rows||jsonb_build_object('ordinal',n,'kind',kind,'agreementId',agreement.id);
  ELSIF (kind='trade' AND class='term_sheet') OR (kind='confirmation' AND class='trade_confirmation') THEN
   IF kind='trade' AND trading.rec_keys(item,ARRAY['kind','tradeId','revision']) THEN
    SELECT * INTO admission FROM desk.admissions a WHERE(a.catalog_id,a.trade_id,a.revision)=(catalog,(item->>'tradeId')::uuid,(item->>'revision')::integer);
    identity='t:'||admission.trade_id;
    rows=rows||jsonb_build_object('ordinal',n,'kind',kind,'tradeId',admission.trade_id,'tradeRevision',admission.revision);
   ELSIF kind='confirmation' AND trading.rec_keys(item,ARRAY['kind','id']) THEN
    SELECT * INTO confirmation FROM desk.confirmations c WHERE(c.catalog_id,c.id)=(catalog,(item->>'id')::uuid)
     AND desk.visible(catalog,c.publication_order,c.effective_at);
    SELECT * INTO admission FROM desk.admissions a WHERE(a.catalog_id,a.trade_id,a.revision)=(catalog,confirmation.trade_id,confirmation.trade_revision);
    identity='c:'||confirmation.trade_id||':'||confirmation.trade_revision;
    rows=rows||jsonb_build_object('ordinal',n,'kind',kind,'confirmationId',confirmation.id);
   END IF;
   IF admission.trade_id IS NOT NULL AND desk.trade_source(catalog,admission.definition_revision_id,admission.product)
    AND desk.visible(catalog,admission.publication_order,admission.effective_at)
   THEN SELECT * INTO agreement FROM desk.agreements a WHERE(a.catalog_id,a.id)=(catalog,admission.agreement_id);END IF;
  END IF;
  IF agreement.id IS NULL OR identity IS NULL OR identity=ANY(identities) THEN RAISE EXCEPTION 'desk_document_links';END IF;
  IF entity IS NOT NULL AND (entity,party)<>(agreement.legal_entity_id,agreement.counterparty_id) THEN RAISE EXCEPTION 'desk_document_party';END IF;
  IF entity IS NULL THEN
   entity=agreement.legal_entity_id;entity_revision=agreement.legal_entity_revision;
   party=agreement.counterparty_id;party_revision=agreement.counterparty_revision;
  END IF;
  identities=identities||identity;identity=NULL;admission=NULL;
 END LOOP;
 IF (class='agreement_supporting' AND n=0) OR (class='trade_confirmation' AND (n<>1 OR identities[1] NOT LIKE 'c:%')) THEN RAISE EXCEPTION 'desk_document_links';END IF;
 SELECT coalesce(array_agg(x ORDER BY x),ARRAY[]::text[]) INTO identities FROM unnest(identities)x;
END$$;

-- The kind of an admitted file for one kind of document, decided from its content, or NULL when it is not admitted.
CREATE FUNCTION desk.admitted_file(class text,filename text,content bytea) RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN content IS NOT NULL AND octet_length(content) BETWEEN 10 AND 8388608 AND filename IS NOT NULL AND length(filename)<=180
   AND filename !~ '[/\\[:cntrl:]]' AND substring(content FROM 1 FOR 5)=convert_to('%PDF-','UTF8') AND lower(filename) LIKE '%.pdf' THEN 'pdf' END
$$;

CREATE FUNCTION desk.document_head(catalog uuid,record uuid) RETURNS desk.document_records LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT r FROM desk.document_records r WHERE(r.catalog_id,r.record_id)=(catalog,record) ORDER BY r.revision DESC LIMIT 1
$$;

CREATE FUNCTION desk.file_document(catalog uuid,operation uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
<<entry>>
DECLARE action text=body->>'action';class text=body->>'class';target uuid=(body->>'recordId')::uuid;expected integer=(body->>'expectedRevision')::integer;
 rule record;actor uuid;original_until timestamptz;request_hash bytea;receipt desk.requests;
 head desk.document_records;same desk.document_records;draft desk.document_records;
 content bytea;resolved record;entity uuid;er integer;party uuid;pr integer;restated boolean;
 link jsonb;allocated integer;now_at timestamptz;result jsonb;carried boolean=false;held jsonb;stated jsonb;candidate uuid;file_kind text;
BEGIN
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000' OR action IS NULL
  OR action NOT IN('file','replace','correct','withdraw','reinstate') THEN RAISE EXCEPTION 'desk_terms';END IF;
 IF pg_column_size(body)>12000000 THEN RAISE EXCEPTION 'desk_document_size';END IF;
 IF action<>'file' THEN
  IF target IS NULL OR expected IS NULL THEN RAISE EXCEPTION 'desk_terms';END IF;
  SELECT r.class INTO class FROM desk.document_records r WHERE(r.catalog_id,r.record_id)=(catalog,target) LIMIT 1;
 END IF;
 SELECT * INTO rule FROM desk.document_class(class);
 -- An unknown class or record is refused as an operation the caller may not perform, so neither is disclosed.
 IF rule.filer IS NULL THEN PERFORM desk.document_actor(catalog,'ManageAgreements',true);RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';END IF;
 actor=desk.document_actor(catalog,rule.filer,true);original_until=security.authority_until(rule.filer);
 PERFORM desk.authority(catalog,rule.reader,true);
 IF trading.rec_keys(body,CASE action
   WHEN 'file' THEN ARRAY['action','class','title','documentDate','filename','content','links','legalEntityId','legalEntityRevision','counterpartyId','counterpartyRevision']
   WHEN 'replace' THEN ARRAY['action','recordId','expectedRevision','filename','content']
   WHEN 'correct' THEN ARRAY['action','recordId','expectedRevision','title','documentDate','links','legalEntityId','legalEntityRevision','counterpartyId','counterpartyRevision']
   WHEN 'withdraw' THEN ARRAY['action','recordId','expectedRevision','reason']
   ELSE ARRAY['action','recordId','expectedRevision'] END) IS NOT TRUE
 THEN RAISE EXCEPTION 'desk_terms';END IF;
 IF action IN('file','replace') THEN
  content=decode(body->>'content','base64');
  file_kind=desk.admitted_file(class,body->>'filename',content);
  IF file_kind IS NULL THEN RAISE EXCEPTION 'desk_document';END IF;
 END IF;
 request_hash=sha256(convert_to((body-'content')::text,'UTF8')||coalesce(sha256(content),''::bytea));
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM desk.document_actor(catalog,rule.filer,true);
 PERFORM desk.require_authority(catalog,rule.filer,original_until);
 SELECT * INTO receipt FROM desk.requests WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF receipt.command_hash<>request_hash THEN RAISE EXCEPTION 'desk_request_conflict';END IF;
  RETURN receipt.outcome;
 END IF;
 -- Stamped under the publication lock, so revisions take effect in the order they are published.
 now_at=clock_timestamp();
 IF action<>'file' THEN
  head=desk.document_head(catalog,target);
  IF head.revision<>expected THEN RAISE EXCEPTION 'desk_stale';END IF;
  IF (action='reinstate')<>(head.status='withdrawn') THEN RAISE EXCEPTION 'desk_document_status';END IF;
 END IF;
 draft=head;
 -- A correction that states no links keeps every link and both parties exactly as they are.
 carried=action='correct' AND jsonb_typeof(body->'links')='null';
 IF carried THEN
  IF body->>'legalEntityId' IS NOT NULL OR body->>'legalEntityRevision' IS NOT NULL OR body->>'counterpartyId' IS NOT NULL OR body->>'counterpartyRevision' IS NOT NULL
   OR body->>'title' IS NULL OR body->>'documentDate' IS NULL THEN RAISE EXCEPTION 'desk_terms';END IF;
  draft.title=body->>'title';draft.document_date=(body->>'documentDate')::date;
 ELSIF action IN('file','correct') THEN
  -- Restating the links replaces all of them, so the person must be able to see all of them.
  IF action='correct' AND (SELECT s.withheld FROM desk.document_links_shown(catalog,head.id)s)>0 THEN RAISE EXCEPTION 'desk_document_links_hidden';END IF;
  SELECT * INTO resolved FROM desk.document_links_resolve(catalog,class,body->'links');
  stated=resolved.rows;
  restated=body->>'legalEntityId' IS NOT NULL OR body->>'legalEntityRevision' IS NOT NULL OR body->>'counterpartyId' IS NOT NULL OR body->>'counterpartyRevision' IS NOT NULL;
  entity=resolved.entity;er=resolved.entity_revision;party=resolved.party;pr=resolved.party_revision;
  IF restated THEN
   entity=(body->>'legalEntityId')::uuid;er=(body->>'legalEntityRevision')::integer;party=(body->>'counterpartyId')::uuid;pr=(body->>'counterpartyRevision')::integer;
   IF resolved.entity IS NOT NULL AND (resolved.entity,resolved.party)<>(entity,party) THEN RAISE EXCEPTION 'desk_document_party';END IF;
   BEGIN
    PERFORM security.require_trade_parties(catalog,jsonb_build_object('legalEntityId',entity,'legalEntityRevision',er,
     'counterpartyId',party,'counterpartyRevision',pr,'tradeDate',(now_at AT TIME ZONE 'UTC')::date),now_at);
   EXCEPTION WHEN raise_exception THEN RAISE EXCEPTION 'desk_document_party';
   END;
  ELSIF entity IS NULL THEN RAISE EXCEPTION 'desk_document_party';
  END IF;
  draft.title=body->>'title';draft.document_date=(body->>'documentDate')::date;
  draft.legal_entity_id=entity;draft.legal_entity_revision=er;draft.counterparty_id=party;draft.counterparty_revision=pr;
  draft.identity_hash=sha256(convert_to(class||'|'||entity||'|'||party||'|'||array_to_string(resolved.identities,','),'UTF8'));
  IF draft.title IS NULL OR draft.document_date IS NULL THEN RAISE EXCEPTION 'desk_terms';END IF;
 END IF;
 IF action IN('file','replace') THEN draft.digest=sha256(content);draft.filename=body->>'filename';END IF;
 IF action='withdraw' THEN draft.status='withdrawn';draft.reason=body->>'reason';
 ELSE draft.status='current';draft.reason=NULL;END IF;
 -- The same fact: class, content and the set of things linked, by identity.
 IF action IN('file','replace','correct') THEN
  -- Only a document that is still filed against these things counts: one whose links were since corrected does not.
  FOR candidate IN SELECT DISTINCT r.record_id FROM desk.document_records r
   WHERE(r.catalog_id,r.class,r.digest,r.identity_hash)=(catalog,entry.class,draft.digest,draft.identity_hash) AND r.record_id IS DISTINCT FROM target LOOP
   head=desk.document_head(catalog,candidate);
   CONTINUE WHEN head.identity_hash<>draft.identity_hash;
   IF action='file' AND head.digest=draft.digest AND head.status='current' AND (head.title,head.document_date)=(draft.title,draft.document_date) THEN
    result=jsonb_build_object('id',head.id,'recordId',head.record_id,'revision',head.revision,'reference',desk.document_reference(class,head.reference_number));
    INSERT INTO desk.requests VALUES(catalog,actor,operation,request_hash,result);
    RETURN result;
   END IF;
   RAISE EXCEPTION '%',CASE WHEN head.digest<>draft.digest THEN 'desk_document_replaced' WHEN head.status='withdrawn' THEN 'desk_document_withdrawn' ELSE 'desk_document_filed' END
    -- The driver redacts DETAIL; the hint carries the reference the refusal names.
    USING HINT=desk.document_reference(class,head.reference_number);
  END LOOP;
 END IF;
 IF action='file' THEN
  draft.record_id=gen_random_uuid();draft.revision=1;draft.class=class;
  SELECT coalesce(max(r.reference_number),0)+1 INTO allocated FROM desk.document_records r WHERE(r.catalog_id,r.class)=(catalog,entry.class);
  draft.reference_number=allocated;
 ELSE
  head=desk.document_head(catalog,target);
  -- A restatement of the head is no new fact.
  SELECT coalesce(jsonb_agg(jsonb_strip_nulls(jsonb_build_object('ordinal',l.ordinal,'kind',l.kind,'agreementId',l.agreement_id,'tradeId',l.trade_id,
    'tradeRevision',l.trade_revision,'confirmationId',l.confirmation_id)) ORDER BY l.ordinal),'[]') INTO held
   FROM desk.document_links l WHERE(l.catalog_id,l.document_id)=(catalog,head.id);
  IF action IN('replace','correct') AND (carried OR action='replace' OR held=stated) AND (draft.digest,draft.filename,draft.title,draft.document_date,draft.identity_hash,draft.legal_entity_revision,draft.counterparty_revision)
    =(head.digest,head.filename,head.title,head.document_date,head.identity_hash,head.legal_entity_revision,head.counterparty_revision) THEN
   result=jsonb_build_object('id',head.id,'recordId',head.record_id,'revision',head.revision,'reference',desk.document_reference(class,head.reference_number));
   INSERT INTO desk.requests VALUES(catalog,actor,operation,request_hash,result);
   RETURN result;
  END IF;
  draft.revision=head.revision+1;
 END IF;
 draft.catalog_id=catalog;draft.id=gen_random_uuid();draft.filed_at=now_at;draft.actor_id=actor;draft.publication_order=desk.publication(catalog);
 BEGIN
  IF content IS NOT NULL THEN
   -- The receipt states the kind the scan and validation were made for; it must be this file's.
   IF NOT EXISTS(SELECT FROM desk.scan_receipts s WHERE(s.catalog_id,s.digest,s.file_kind)=(catalog,draft.digest,entry.file_kind)
    AND s.verdict='clean' AND s.recorded_xid=pg_current_xact_id()) THEN RAISE EXCEPTION 'desk_document_unscanned';END IF;
   INSERT INTO desk.documents VALUES(catalog,draft.digest,content) ON CONFLICT DO NOTHING;
  END IF;
  INSERT INTO desk.document_records SELECT (draft).*;
 EXCEPTION WHEN check_violation THEN RAISE EXCEPTION 'desk_terms';
 END;
 IF action IN('file','correct') AND NOT carried THEN
  FOR link IN SELECT value FROM jsonb_array_elements(stated) LOOP
   INSERT INTO desk.document_links VALUES(catalog,draft.id,(link->>'ordinal')::integer,link->>'kind',(link->>'agreementId')::uuid,
    (link->>'tradeId')::uuid,(link->>'tradeRevision')::integer,(link->>'confirmationId')::uuid);
  END LOOP;
 ELSE
  INSERT INTO desk.document_links SELECT l.catalog_id,draft.id,l.ordinal,l.kind,l.agreement_id,l.trade_id,l.trade_revision,l.confirmation_id
   FROM desk.document_links l WHERE(l.catalog_id,l.document_id)=(catalog,head.id);
 END IF;
 result=jsonb_build_object('id',draft.id,'recordId',draft.record_id,'revision',draft.revision,'reference',desk.document_reference(class,draft.reference_number));
 INSERT INTO desk.requests VALUES(catalog,actor,operation,request_hash,result);
 PERFORM desk.require_authority(catalog,rule.filer,original_until);
 RETURN result;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow OR numeric_value_out_of_range OR invalid_parameter_value
 THEN RAISE EXCEPTION 'desk_terms';
END$$;

CREATE FUNCTION desk.member_name(actor uuid) RETURNS text LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT m.display_name FROM security.request_contexts q JOIN security.workspace_memberships m
  ON(m.tenant_id,m.workspace_id,m.principal_id)=(q.tenant_id,q.workspace_id,actor)
 WHERE q.backend_pid=pg_backend_pid() AND q.runtime_login=session_user AND q.transaction_id=pg_current_xact_id_if_assigned()
$$;

-- A link is shown only where its target is visible to this reader in this context.
CREATE FUNCTION desk.document_links_shown(catalog uuid,document uuid,OUT links jsonb,OUT withheld integer)
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 WITH shown AS(
  SELECT l.ordinal,CASE l.kind
   WHEN 'agreement' THEN (SELECT jsonb_build_object('kind','agreement','id',a.id,'code',a.code,'name',a.name,'revision',a.revision)
    FROM desk.agreements a WHERE(a.catalog_id,a.id)=(l.catalog_id,l.agreement_id) AND desk.visible(catalog,a.publication_order,a.effective_at))
   WHEN 'trade' THEN (SELECT jsonb_build_object('kind','trade','tradeId',a.trade_id,'revision',a.revision,'product',a.product,'executedAt',a.executed_at)
    FROM desk.admissions a WHERE(a.catalog_id,a.trade_id,a.revision)=(l.catalog_id,l.trade_id,l.trade_revision)
     AND desk.trade_source(catalog,a.definition_revision_id,a.product) AND desk.visible(catalog,a.publication_order,a.effective_at))
   ELSE (SELECT jsonb_build_object('kind','confirmation','id',c.id,'reference',c.reference,'status',c.status,'tradeId',a.trade_id,'revision',a.revision,'product',a.product)
    FROM desk.confirmations c JOIN desk.admissions a ON(a.catalog_id,a.trade_id,a.revision)=(c.catalog_id,c.trade_id,c.trade_revision)
    WHERE(c.catalog_id,c.id)=(l.catalog_id,l.confirmation_id) AND desk.trade_source(catalog,a.definition_revision_id,a.product)
     AND desk.visible(catalog,c.publication_order,c.effective_at)) END shown
  FROM desk.document_links l WHERE(l.catalog_id,l.document_id)=(catalog,document))
 SELECT coalesce(jsonb_agg(shown ORDER BY ordinal) FILTER(WHERE shown IS NOT NULL),'[]'),(count(*) FILTER(WHERE shown IS NULL))::integer FROM shown
$$;

-- One row per filed document (its latest visible revision) and per agreement whose selected revision has a file.
CREATE TYPE desk.document_listing AS(source text,id uuid,record_id uuid,revision integer,class text,reference text,title text,
 status text,reason text,document_date date,sort_at timestamptz,filed_at timestamptz,filename text,digest bytea,actor_id uuid,
 legal_entity_id uuid,legal_entity_revision integer,counterparty_id uuid,counterparty_revision integer);
CREATE FUNCTION desk.document_rows(catalog uuid) RETURNS SETOF desk.document_listing
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT 'record',h.id,h.record_id,h.revision,h.class,desk.document_reference(h.class,h.reference_number),h.title,h.status,h.reason,h.document_date,
  h.filed_at::timestamptz,h.filed_at::timestamptz,h.filename,h.digest,h.actor_id,h.legal_entity_id,h.legal_entity_revision,h.counterparty_id,h.counterparty_revision
 FROM(SELECT DISTINCT ON(r.record_id) r.* FROM desk.document_records r
  WHERE r.catalog_id=catalog AND security.trading_access(catalog,(desk.document_class(r.class)).reader)
   AND desk.visible(catalog,r.publication_order,r.filed_at) ORDER BY r.record_id,r.revision DESC)h
 UNION ALL
 SELECT 'agreement',h.id,NULL,h.revision,'agreement_file',h.code||' · revision '||h.revision,h.name,h.status,NULL,NULL,
  h.effective_at::timestamptz,NULL,h.filename,h.digest,h.actor_id,h.legal_entity_id,h.legal_entity_revision,h.counterparty_id,h.counterparty_revision
 FROM(SELECT DISTINCT ON(a.code) a.* FROM desk.agreements a
  WHERE a.catalog_id=catalog AND security.trading_access(catalog,'ReadAgreementDocuments')
   AND desk.visible(catalog,a.publication_order,a.effective_at) ORDER BY a.code,a.revision DESC)h
 WHERE h.digest IS NOT NULL
$$;

CREATE FUNCTION desk.document_row(catalog uuid,r desk.document_listing) RETURNS jsonb LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('source',r.source,'id',r.id,'recordId',r.record_id,'revision',r.revision,'class',r.class,'reference',r.reference,
  'title',r.title,'status',r.status,'reason',r.reason,'documentDate',r.document_date,'sortAt',r.sort_at,'filedAt',r.filed_at,'filename',r.filename,
  'filedBy',desk.member_name(r.actor_id),
  'legalEntity',(SELECT jsonb_build_object('id',e.id,'name',e.name) FROM trading.legal_entities e
   WHERE(e.catalog_id,e.id,e.revision)=(catalog,r.legal_entity_id,r.legal_entity_revision)),
  'counterparty',(SELECT jsonb_build_object('id',p.id,'name',p.name) FROM trading.counterparties p
   WHERE(p.catalog_id,p.id,p.revision)=(catalog,r.counterparty_id,r.counterparty_revision)),
  'scan',desk.scan_state(catalog,r.digest))
  ||CASE r.source WHEN 'record' THEN (SELECT jsonb_build_object('links',s.links,'linksWithheld',s.withheld) FROM desk.document_links_shown(catalog,r.id)s)
    ELSE jsonb_build_object('links','[]'::jsonb,'linksWithheld',0) END
$$;

CREATE FUNCTION desk.document_register(catalog uuid,filter jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE page integer;classes text[];needle text=nullif(lower(btrim(filter->>'text')),'');
 after_at timestamptz=(filter#>>'{after,sortAt}')::timestamptz;after_id uuid=(filter#>>'{after,id}')::uuid;rows jsonb;result jsonb;
BEGIN
 PERFORM desk.document_actor(catalog,'ReadTradeParties',false);
 page=coalesce((filter->>'limit')::integer,50);
 IF filter IS NULL OR jsonb_typeof(filter)<>'object' OR EXISTS(SELECT FROM jsonb_object_keys(filter)k WHERE k<>ALL(ARRAY['limit','classes','text',
   'counterpartyId','legalEntityId','agreementId','tradeId','documentFrom','documentTo','filedFrom','filedTo','withdrawn','after'])) OR page NOT BETWEEN 1 AND 200 OR length(needle)>160
  OR ((filter->'after') IS NOT NULL AND jsonb_typeof(filter->'after')<>'null' AND (after_at IS NULL OR after_id IS NULL))
 THEN RAISE EXCEPTION 'desk_terms';END IF;
 IF filter->'classes' IS NOT NULL AND jsonb_typeof(filter->'classes')<>'null' THEN
  SELECT array_agg(x) INTO classes FROM jsonb_array_elements_text(filter->'classes')x;
 END IF;
 WITH matched AS(
  SELECT r listing,r.sort_at,r.id FROM desk.document_rows(catalog) r
  WHERE(classes IS NULL OR r.class=ANY(classes))
   AND (coalesce((filter->>'withdrawn')::boolean,false) OR r.status<>'withdrawn')
   AND (needle IS NULL OR position(needle IN lower(r.title))>0 OR position(needle IN lower(r.filename))>0 OR position(needle IN lower(r.reference))>0)
   AND (filter->>'counterpartyId' IS NULL OR r.counterparty_id=(filter->>'counterpartyId')::uuid)
   AND (filter->>'legalEntityId' IS NULL OR r.legal_entity_id=(filter->>'legalEntityId')::uuid)
   AND (filter->>'documentFrom' IS NULL OR r.document_date>=(filter->>'documentFrom')::date)
   AND (filter->>'documentTo' IS NULL OR r.document_date<=(filter->>'documentTo')::date)
   AND (filter->>'filedFrom' IS NULL OR r.filed_at>=(filter->>'filedFrom')::timestamptz)
   AND (filter->>'filedTo' IS NULL OR r.filed_at<(filter->>'filedTo')::timestamptz)
   -- An agreement is matched across its revisions, and a trade across its revisions, by identity.
   AND (filter->>'agreementId' IS NULL OR EXISTS(SELECT FROM desk.agreements chosen JOIN desk.agreements a ON(a.catalog_id,a.code)=(chosen.catalog_id,chosen.code)
     WHERE(chosen.catalog_id,chosen.id)=(catalog,(filter->>'agreementId')::uuid) AND desk.visible(catalog,chosen.publication_order,chosen.effective_at)
      AND (a.id=r.id OR EXISTS(SELECT FROM desk.document_links l WHERE(l.catalog_id,l.document_id,l.agreement_id)=(catalog,r.id,a.id)))))
   AND (filter->>'tradeId' IS NULL OR EXISTS(SELECT FROM desk.document_links l
     LEFT JOIN desk.confirmations c ON(c.catalog_id,c.id)=(l.catalog_id,l.confirmation_id)
     JOIN desk.admissions a ON(a.catalog_id,a.trade_id,a.revision)=(l.catalog_id,coalesce(l.trade_id,c.trade_id),coalesce(l.trade_revision,c.trade_revision))
     WHERE(l.catalog_id,l.document_id)=(catalog,r.id) AND a.trade_id=(filter->>'tradeId')::uuid
      AND desk.trade_source(catalog,a.definition_revision_id,a.product) AND desk.visible(catalog,a.publication_order,a.effective_at)))
   AND (after_at IS NULL OR (r.sort_at,r.id)<(after_at,after_id))
  ORDER BY r.sort_at DESC,r.id DESC LIMIT page+1)
 SELECT coalesce(jsonb_agg(desk.document_row(catalog,m.listing) ORDER BY m.sort_at DESC,m.id DESC),'[]') INTO rows FROM matched m;
 result=jsonb_build_object('working',security.current_write_context(),
  'classes',(SELECT coalesce(jsonb_agg(jsonb_build_object('class',c,'canFile',(desk.document_class(c)).filer IS NOT NULL
    AND security.trading_access(catalog,(desk.document_class(c)).filer)) ORDER BY o),'[]')
   FROM unnest(ARRAY['agreement_file','agreement_supporting','term_sheet','trade_confirmation']) WITH ORDINALITY x(c,o)
   WHERE security.trading_access(catalog,(desk.document_class(c)).reader)));
 IF jsonb_array_length(rows)>page THEN
  rows=rows-page;
  result=result||jsonb_build_object('next',jsonb_build_object('sortAt',rows->(page-1)->'sortAt','id',rows->(page-1)->'id'));
 END IF;
 RETURN result||jsonb_build_object('rows',rows);
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow OR numeric_value_out_of_range
 THEN RAISE EXCEPTION 'desk_terms';
END$$;

-- Earlier revisions, their files and the download history of one register row.
CREATE FUNCTION desk.document_details(catalog uuid,source text,document uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid=desk.document_actor(catalog,'ReadTradeParties',false);chosen desk.document_listing;full_history boolean;result jsonb;
BEGIN
 -- Any revision names its document.
 SELECT r.* INTO chosen FROM desk.document_rows(catalog) r WHERE r.source=document_details.source AND (r.id=document
  OR r.record_id=(SELECT d.record_id FROM desk.document_records d WHERE(d.catalog_id,d.id)=(catalog,document))
  OR (r.source='agreement' AND EXISTS(SELECT FROM desk.agreements a JOIN desk.agreements h ON(h.catalog_id,h.code)=(a.catalog_id,a.code)
   WHERE(a.catalog_id,a.id)=(catalog,document) AND h.id=r.id)));
 IF chosen.id IS NULL THEN RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';END IF;
 full_history=security.trading_access(catalog,(desk.document_class(chosen.class)).auditor);
 result=desk.document_row(catalog,chosen)||jsonb_build_object('sha256',encode(chosen.digest,'hex'),
  'byteSize',(SELECT octet_length(d.content) FROM desk.documents d WHERE(d.catalog_id,d.digest)=(catalog,chosen.digest)),
  'downloadsComplete',full_history);
 IF source='record' THEN
  result=result||jsonb_build_object(
   'revisions',(SELECT jsonb_agg(jsonb_build_object('id',r.id,'revision',r.revision,'title',r.title,'status',r.status,'reason',r.reason,
     'documentDate',r.document_date,'filedAt',r.filed_at,'filedBy',desk.member_name(r.actor_id),'filename',r.filename,
     'sha256',encode(r.digest,'hex'),'scan',desk.scan_state(catalog,r.digest)) ORDER BY r.revision DESC)
    FROM desk.document_records r WHERE(r.catalog_id,r.record_id)=(catalog,chosen.record_id) AND desk.visible(catalog,r.publication_order,r.filed_at)),
   'downloads',(SELECT coalesce(jsonb_agg(jsonb_build_object('at',d.downloaded_at,'by',desk.member_name(d.actor_id),'revision',r.revision) ORDER BY d.downloaded_at DESC,d.id),'[]')
    FROM desk.document_downloads d JOIN desk.document_records r ON(r.catalog_id,r.id)=(d.catalog_id,d.document_id)
    WHERE(r.catalog_id,r.record_id)=(catalog,chosen.record_id) AND (full_history OR d.actor_id=actor)));
 ELSE
  result=result||jsonb_build_object(
   'revisions',(SELECT jsonb_agg(jsonb_build_object('id',a.id,'revision',a.revision,'title',a.name,'status',a.status,'effectiveAt',a.effective_at,
     'filename',a.filename,'sha256',encode(a.digest,'hex'),'scan',CASE WHEN a.digest IS NULL THEN NULL ELSE desk.scan_state(catalog,a.digest) END) ORDER BY a.revision DESC)
    FROM desk.agreements a JOIN desk.agreements h ON(h.catalog_id,h.code)=(a.catalog_id,a.code)
    WHERE(h.catalog_id,h.id)=(catalog,chosen.id) AND desk.visible(catalog,a.publication_order,a.effective_at)),
   'downloads',(SELECT coalesce(jsonb_agg(jsonb_build_object('at',d.downloaded_at,'by',desk.member_name(d.actor_id),'revision',a.revision) ORDER BY d.downloaded_at DESC,d.id),'[]')
    FROM desk.document_downloads d JOIN desk.agreements a ON(a.catalog_id,a.id)=(d.catalog_id,d.agreement_id)
    JOIN desk.agreements h ON(h.catalog_id,h.code)=(a.catalog_id,a.code)
    WHERE(h.catalog_id,h.id)=(catalog,chosen.id) AND (full_history OR d.actor_id=actor)));
 END IF;
 RETURN result;
END$$;

-- The one download path. `document` names one revision of a filed document or of an agreement.
-- `handed` false gives the API the bytes of a file it must scan before anyone reads it, and records no download.
-- `handed` true records the download; content whose latest scan reported a detection needs the reader's acknowledgement.
CREATE FUNCTION desk.document_content(catalog uuid,source text,document uuid,handed boolean,acknowledged boolean)
 RETURNS TABLE(filename text,content bytea,scan jsonb)
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid=desk.document_actor(catalog,'ReadTradeParties',false);name text;held bytea;state jsonb;
BEGIN
 IF source='record' THEN
  SELECT r.filename,r.digest INTO name,held FROM desk.document_records r WHERE(r.catalog_id,r.id)=(catalog,document)
   AND security.trading_access(catalog,(desk.document_class(r.class)).reader) AND desk.visible(catalog,r.publication_order,r.filed_at);
 ELSIF source='agreement' THEN
  SELECT a.filename,a.digest INTO name,held FROM desk.agreements a WHERE(a.catalog_id,a.id)=(catalog,document)
   AND security.trading_access(catalog,'ReadAgreementDocuments') AND desk.visible(catalog,a.publication_order,a.effective_at);
 END IF;
 IF held IS NULL OR handed IS NULL THEN RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';END IF;
 state=desk.scan_state(catalog,held);
 IF handed THEN
  IF state->>'state'='not_scanned' THEN RAISE EXCEPTION 'desk_document_unscanned';END IF;
  IF state->>'state'='detected' AND acknowledged IS NOT TRUE THEN RAISE EXCEPTION 'desk_document_detected';END IF;
  INSERT INTO desk.document_downloads VALUES(catalog,gen_random_uuid(),CASE source WHEN 'record' THEN document END,
   CASE source WHEN 'agreement' THEN document END,actor,clock_timestamp());
 ELSIF state->>'state'<>'not_scanned' THEN RAISE EXCEPTION 'desk_denied' USING ERRCODE='42501';
 END IF;
 RETURN QUERY SELECT name,d.content,state FROM desk.documents d WHERE(d.catalog_id,d.digest)=(catalog,held);
END$$;

-- Before any scan: the caller may store a file, and whether this operation already has its outcome.
CREATE FUNCTION desk.upload_admission(catalog uuid,kind text,operation uuid) RETURNS boolean
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE permission text;actor uuid;
BEGIN
 IF kind='agreement' THEN actor=desk.authority(catalog,'ManageAgreements',true);
 ELSIF kind='document' THEN
  SELECT p INTO permission FROM unnest(ARRAY['ManageAgreements','FileTermSheets','ConfirmBilateralTrades'])p WHERE security.trading_access(catalog,p) LIMIT 1;
  actor=desk.document_actor(catalog,coalesce(permission,'ManageAgreements'),true);
 ELSE RAISE EXCEPTION 'desk_terms';
 END IF;
 RETURN EXISTS(SELECT FROM desk.requests r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation));
END$$;

DROP FUNCTION desk.document(uuid,uuid);

-- A reader who cannot download learns that a file is filed, not its name or digest.
CREATE OR REPLACE FUNCTION desk.directory(catalog uuid) RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE result jsonb;
BEGIN
 PERFORM desk.authority(catalog,'ReadTradeParties',false);
 SELECT jsonb_build_object('products',desk.products(),'working',security.current_write_context(),
 'entities',(SELECT coalesce(jsonb_agg(to_jsonb(x) ORDER BY x.name),'[]') FROM (SELECT DISTINCT ON (id) id,name,revision FROM trading.legal_entities p
  WHERE p.catalog_id=catalog AND desk.visible(catalog,p.publication_order,p.effective_at) AND p.effective_at<=clock_timestamp() ORDER BY id,p.effective_at DESC,revision DESC)x),
 'parties',(SELECT coalesce(jsonb_agg(to_jsonb(x) ORDER BY x.name),'[]') FROM (SELECT DISTINCT ON (id) id,name,revision FROM trading.counterparties p
  WHERE p.catalog_id=catalog AND desk.visible(catalog,p.publication_order,p.effective_at) AND p.effective_at<=clock_timestamp() ORDER BY id,p.effective_at DESC,revision DESC)x),
 'agreements',(SELECT coalesce(jsonb_agg(to_jsonb(a)-ARRAY['fact_hash','catalog_id','publication_order','actor_id','digest','provisions','filename'] ||CASE WHEN security.trading_access(catalog,'ManageAgreements') THEN jsonb_build_object('provisions',a.provisions) ELSE '{}'::jsonb END
  ||CASE WHEN security.trading_access(catalog,'ReadAgreementDocuments') THEN jsonb_build_object('filename',a.filename) ELSE '{}'::jsonb END
  ||jsonb_build_object('has_file',a.digest IS NOT NULL) ORDER BY a.code,a.revision DESC),'[]') FROM desk.agreements a
  WHERE a.catalog_id=catalog AND desk.visible(catalog,a.publication_order,a.effective_at)),
 'clearances',(SELECT coalesce(jsonb_agg(to_jsonb(c)-ARRAY['fact_hash','catalog_id','publication_order','actor_id','reason'] ||CASE WHEN security.trading_access(catalog,'ManageCounterpartyCredit') THEN jsonb_build_object('reason',c.reason) ELSE '{}'::jsonb END ORDER BY c.product,c.revision DESC),'[]') FROM desk.clearances c
  WHERE c.catalog_id=catalog AND desk.visible(catalog,c.publication_order,c.effective_at)),
 'trades',(SELECT coalesce(jsonb_agg(to_jsonb(x) ORDER BY x.executed_at DESC,x.trade_id,x.revision DESC),'[]') FROM (
   SELECT a.trade_id,a.revision,a.carried_from,a.book_id,a.product,a.agreement_id,a.clearance_id,a.executed_at,coalesce((
    SELECT jsonb_agg(to_jsonb(c)-ARRAY['catalog_id','actor_id','fact_hash','publication_order'] ORDER BY c.revision DESC)
    FROM desk.confirmations c WHERE (c.catalog_id,c.trade_id,c.trade_revision)=(a.catalog_id,a.trade_id,coalesce(a.carried_from,a.revision))
    AND desk.visible(catalog,c.publication_order,c.effective_at)),'[]') confirmations
   FROM desk.admissions a WHERE a.catalog_id=catalog AND security.trading_access(catalog,'ReadTrades') AND desk.trade_source(catalog,a.definition_revision_id,a.product)
    AND desk.visible(catalog,a.publication_order,a.effective_at)
   ORDER BY a.publication_order DESC LIMIT 256)x),
 'canEdit',security.trading_access(catalog,'ManageAgreements'),'canCredit',security.trading_access(catalog,'ManageCounterpartyCredit'),
 'canDownload',security.trading_access(catalog,'ReadAgreementDocuments'),'canConfirm',security.trading_access(catalog,'ConfirmBilateralTrades')) INTO result;
 RETURN result;
END$$;

-- No session has raw access to scan receipts, filed documents or the download record.
DO $$DECLARE t text;f text;BEGIN
 ALTER TYPE desk.document_listing OWNER TO openetrm_security_owner;
 FOREACH t IN ARRAY ARRAY['scan_receipts','document_records','document_links','document_downloads'] LOOP
  EXECUTE format('ALTER TABLE desk.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE desk.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE desk.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON desk.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON desk.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
 FOREACH f IN ARRAY ARRAY['desk.document_permissions()','desk.record_scan(uuid,jsonb)','desk.require_scan()','desk.scan_state(uuid,bytea)',
  'desk.document_class(text)','desk.document_actor(uuid,text,boolean)','desk.document_reference(text,integer)',
  'desk.document_links_resolve(uuid,text,jsonb)','desk.admitted_file(text,text,bytea)','desk.document_head(uuid,uuid)','desk.file_document(uuid,uuid,jsonb)','desk.member_name(uuid)',
  'desk.document_links_shown(uuid,uuid)','desk.document_rows(uuid)','desk.document_row(uuid,desk.document_listing)','desk.document_register(uuid,jsonb)',
  'desk.document_details(uuid,text,uuid)','desk.document_content(uuid,text,uuid,boolean,boolean)','desk.upload_admission(uuid,text,uuid)','desk.directory(uuid)'] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;
-- A scan receipt's transaction id binds it to the transaction that stores the
-- file and has no meaning after that transaction ends, so the upgrade inventory
-- treats it like the other transaction bindings and retains no time for it.
DO $scan_binding$
DECLARE
 def text;
 listed text:='(''security'',''pending_crude_measurement_attestations'',''transaction_id'')) THEN CONTINUE;END IF;';
BEGIN
 def:=pg_get_functiondef('security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure);
 IF(length(def)-length(replace(def,listed,'')))/length(listed)<>1
 THEN RAISE EXCEPTION 'document_register_upgrade: unexpected prepare_postgresql_upgrade body';END IF;
 EXECUTE replace(def,listed,'(''security'',''pending_crude_measurement_attestations'',''transaction_id''),'
  ||'(''desk'',''scan_receipts'',''recorded_xid'')) THEN CONTINUE;END IF;');
END$scan_binding$;
GRANT EXECUTE ON FUNCTION desk.record_scan(uuid,jsonb),desk.file_document(uuid,uuid,jsonb),desk.document_register(uuid,jsonb),
 desk.document_details(uuid,text,uuid),desk.document_content(uuid,text,uuid,boolean,boolean),desk.upload_admission(uuid,text,uuid),desk.directory(uuid) TO openetrm_runtime;
COMMIT;
