-- module: core
-- Macro-free packaged word-processor and spreadsheet files in the document register (R1b).
-- Current consumers: filing and replacing a term sheet or an agreement supporting document,
-- and tools/check_document_register.py.
--
-- The API validates a packaged file's content before it records the scan receipt that names its
-- kind (src/OpenEtrm.Api/OfficeFile.cs). The database can test only a container signature, so its
-- checks are a backstop: the receipt's kind, written in the storing transaction, is what says a
-- stored package was validated. Agreement files and confirmation files stay PDF.
BEGIN;
SET LOCAL search_path=pg_catalog;
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $$DECLARE held name;BEGIN
 SELECT conname INTO STRICT held FROM pg_constraint WHERE conrelid='desk.documents'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%PDF-%';
 EXECUTE format('ALTER TABLE desk.documents DROP CONSTRAINT %I',held);
 SELECT conname INTO STRICT held FROM pg_constraint WHERE conrelid='desk.scan_receipts'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%file_kind%';
 EXECUTE format('ALTER TABLE desk.scan_receipts DROP CONSTRAINT %I',held);
 SELECT conname INTO STRICT held FROM pg_constraint WHERE conrelid='desk.document_records'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%.pdf%';
 EXECUTE format('ALTER TABLE desk.document_records DROP CONSTRAINT %I',held);
END$$;
ALTER TABLE desk.documents ADD CONSTRAINT documents_signature CHECK(
 substring(content FROM 1 FOR 5)=convert_to('%PDF-','UTF8') OR substring(content FROM 1 FOR 4)='\x504b0304'::bytea);
ALTER TABLE desk.scan_receipts ADD CONSTRAINT scan_receipts_file_kind CHECK(file_kind IN('pdf','docx','xlsx'));
ALTER TABLE desk.document_records ADD CONSTRAINT document_records_filename CHECK(
 length(filename) BETWEEN 5 AND 180 AND filename !~ '[/\\[:cntrl:]]' AND lower(filename) ~ '\.(pdf|docx|xlsx)$');

-- The kind of an admitted file for one kind of document, or NULL. A term sheet and an agreement
-- supporting document may be a packaged office file; every kind may be a PDF.
CREATE OR REPLACE FUNCTION desk.admitted_file(class text,filename text,content bytea) RETURNS text LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN content IS NULL OR octet_length(content) NOT BETWEEN 10 AND 8388608 OR filename IS NULL OR length(filename)>180
   OR filename ~ '[/\\[:cntrl:]]' THEN NULL
  WHEN substring(content FROM 1 FOR 5)=convert_to('%PDF-','UTF8') AND lower(filename) LIKE '%.pdf' THEN 'pdf'
  WHEN class IN('term_sheet','agreement_supporting') AND substring(content FROM 1 FOR 4)='\x504b0304'::bytea
   THEN CASE WHEN lower(filename) LIKE '%.docx' THEN 'docx' WHEN lower(filename) LIKE '%.xlsx' THEN 'xlsx' END
 END
$$;
COMMIT;
