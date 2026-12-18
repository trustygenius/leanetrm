# Document register: design

Status: proposed on 16 December 2026, drafted against `master` at `ed3d23ee`.
R1a is implemented on its pull request branch under D607 and described in the
[contract](../../document-register.md); it is pending review.
R1b, R2 and R3 are not built. One independent adversarial review of this draft
ran on 16 December 2026 and its findings are folded in; see
[Review record](#review-record). The owner approved the scope of the
first increment (R1: agreement supporting documents, term sheets and trade
confirmation files, with received invoices following as R2) on 16 December 2026;
the owner's further selections the same day are recorded under
[Owner selections](#owner-selections), the scanner approach included. Proposed names are not APIs.
Its decision record is D607 and its plan item P49, taken above the numbers that
open pull requests had claimed when it was published.

Owner request, 2026-12-16: "a document repository to store legal documents,
invoices, term sheets, etc."

## What exists today

Verified on `master` at `ed3d23ee`.

| Fact | Where |
| --- | --- |
| A content store exists. `desk.documents` holds file bytes keyed by workspace and SHA-256 digest: PDF only (first five bytes `%PDF-`), 10 bytes to 8 MiB, immutable, no raw access. | Migration `0377_bilateral_agreements.sql` |
| Its one consumer is the agreement revision. `desk.agreements` carries a filename and digest; an executed revision must have a file. Upload is part of recording the agreement (`ManageAgreements`); download is `POST /desk/document` (`ReadAgreementDocuments`). Both belong to `contracts_officer`. | Same migration; `src/OpenEtrm.Api/Program.cs`; `web/src/bilateral-desk.ts` |
| A file's content is reachable only through its agreement, and there is no filter or search across files. The agreements directory (`desk.directory`) does return every agreement revision's filename and content digest to any holder of `ReadTradeParties`, whether or not they may download it. | Same migration |
| A trade confirmation is a record with a reference and up to 1,000 characters of evidence text. It holds no file. | `desk.confirmations`, same migration |
| Issued invoices and net statements are retained records, laid out and printed in the browser from their stored model. No rendered file is stored. | D515, D523 (merged); [contract](../../settlement-documents.md) |
| Received invoices and statements are decided, not built: stored in the database, bitemporal record revisions, content recognized by SHA-256 whatever its filename, no storage-location setting. Interim controls: documents are kept, no delete operation, an agent reads a stored document only where an administrator admitted that use. | D507; [plan](../../plan.md#settlements-view-d507), P46 Phase E |
| The plan proposes that Phase E reuse `desk.documents` with its own reader, writer and permission. | Plan, "Documents." paragraph of the D507 view |
| Term sheets, credit support documents and correspondence: no table, page or plan entry. The plan lists "counterparty master agreements, credit terms and legal documents" as remaining. | Search of `db`, `src`, `docs` |
| Pending, not merged: PR #622 (document dates) and PR #625 (remittance instructions with a second person's approval). | Open pull requests |

So the request is not a new store. The store exists with one consumer. What is
missing is a record of each filed document that says what it is and what it
belongs to, a way to find it, and authority per kind of document.

## Agreed requirements

These come from the owner or from decisions in force. They are not reopened here.

1. Legal documents, invoices and term sheets are kept with the application
   (owner request above; D507 for received invoices and statements).
2. Received documents are stored in the database. There is no
   storage-location setting (D507).
3. A received file is recognized by the SHA-256 of its content, whatever its
   name (D507). Recording a fact that already exists is a no-op that returns the
   existing record (D238).
4. Received-document records keep bitemporal revisions (D507). Every read carries
   business time and a knowledge cutoff and uses current authority (D375).
5. Stored received documents are kept and no delete operation is built, until
   the owner and counsel select a retention rule (D507 interim control).
6. An agent or scheduled run reads a stored document only where an
   administrator has admitted that use (D507 interim control).
7. A document is evidence. It creates no obligation and proves no payment, and
   its text is untrusted data that cannot authorize an action (D507;
   [architecture §10](../../architecture.md#10-ai-and-external-agent-interfaces)).
8. Relationships are exact-version foreign keys, not free text or JSON
   (`AGENTS.md`).
9. A table, value or dependency needs a named current consumer (`AGENTS.md`).
10. Records are shown in the shared filterable tables with paging, a details
    view on row selection, and technical identifiers inside "Audit & technical
    details" (`AGENTS.md`).

D507 made selections 2, 3, 5 and 6 for the received documents of P46 Phase E.
Applying them to every class is part of this proposal, not an existing decision.

Everything below this line is proposed.

## Proposal in brief

- Keep `desk.documents` as the single content store, widened only to admit the
  two file formats the owner selected.
- Add one **document record** above it: what the file is (a closed set of
  classes), its dates, its revisions, and typed links to the things it belongs
  to. A class that has typed fields of its own (a received invoice has an issuer
  number, an amount and a due date) adds its own table beside the record.
- Add a **Document register** page: one filterable, paged list of the documents
  the reader may see, with details and download on row selection.
- Authority is per class. Legal documents and settlement documents have
  different readers.
- Build the register first with the consumers that exist today (agreements and
  trade confirmations) plus term sheets. P46 Phase E then adds received invoices
  on top of it instead of designing a store under settlement pressure.

## 1. Scope and consumers

A class enters the register only with a consumer. "The owner can find it later"
is a real use for a repository, but it does not by itself justify typed fields,
so classes without a workflow get the common record and nothing more.

| Class | Named consumer | Increment |
| --- | --- | --- |
| Agreement file | Agreement revision and bilateral trade admission. Exists. | R1 lists them; no data moves |
| Agreement supporting document: amendment letter, annex, schedule, guarantee or credit support document filed as paper | The agreement's details. Contracts staff file what the one-file-per-revision rule cannot hold today. | R1 |
| Term sheet | Contracts staff and traders, from the counterparty, agreement or trade it led to. No workflow consumes its content; the owner selected it as filed evidence. | R1 |
| Trade confirmation as sent or countersigned | `desk.confirmations`, whose evidence is free text today. | R1 |
| Received invoice or net statement | P46 Phase E matching against expected lines. | R2 (is Phase E) |
| Copy of an issued document as dispatched | P46 dispatch record, which already proposes an optional stored PDF. | R3, with dispatch |
| Futures broker statement | D507 view phase S4. | Plan; needs its parser and format decision |
| ISO, pipeline and operator statements | ISO slice 5 charge reconciliation; gas operator statements. These are data files to parse, not papers to read. | Plan; their consumers choose format and store |
| Credit and collateral instruments as typed records: letter of credit amount, expiry, issuer | Credit terms and the margin plan's collateral phase, both unbuilt. | Plan. The paper can be filed in R1 as an agreement supporting document; the typed record waits |
| Correspondence and email | None. | Not planned; see section 4 |

## 2. One store, one record, typed extensions

**Content.** `desk.documents` stays the only place bytes live, keyed by workspace
and digest. Identical bytes are stored once across every class.

**Record.** One proposed table, `desk.document_records`, with the conventions the
`desk` schema already uses (row-level security, definer functions only,
`immutable_record` trigger, `publication_order` knowledge time, `fact_hash`):

| Field | Meaning |
| --- | --- |
| Record identity and revision | One identity across revisions; each revision is immutable |
| Reference | Allocated at first filing from a sequence per class, inside the filing transaction and after the same-fact check, so a refused or repeated filing consumes none and a reader of one class learns nothing about the volume of another. Never typed |
| Class | From the closed set above. Decides required links and authority |
| Title | Entered by the person filing, 1–160 characters |
| Document date | The date on the document's face. A contractual date: date-only, no time zone |
| Status | `current` or `withdrawn` (filed in error); a withdrawal carries a reason |
| File | Filename as uploaded and the content digest |
| Filed by, filed at | Stamped by the server; read-only. The filing instant is the revision's effective time and its publication is its knowledge time |

No JSON metadata, no free tags. A class that needs more fields gets a typed
table with its own consumer: in R2, the received invoice's issuer, issuer
document number, amount, currency revision, document and due dates.

**Time.** A filed paper has no effective time anyone can state reliably, and no
consumer for one, so none is entered. Each revision takes effect at the instant
the server records it. A read at an earlier business time or an earlier
knowledge cutoff does not see it. Revisions are therefore ordered the same way
in business time and knowledge time, a correction or withdrawal can never sort
behind the revision it replaces, and a record can only pin party revisions that
were in force when it was filed. The date the paper itself bears is the
date-only document date.

**Identity and idempotency.** The same-fact key is the class, the content
digest and the set of things linked, compared by identity and not by pinned
revision.

| Filing matches | Outcome |
| --- | --- |
| A current record, with the same title and document date | The existing record is returned; nothing is written (D238) |
| A current record, with a different title or document date | Refused, naming the existing reference. Nothing entered is silently dropped; the person corrects the existing record instead |
| A withdrawn record | Refused, naming it. Reinstating is its own explicit operation |
| An earlier revision of a record whose file was since replaced | Refused, naming the record |
| Nothing | A new record |

- The same content under different links is a different record sharing one
  stored file.
- A different file for an existing record is a new revision, and only through an
  explicit "Replace file" on that record. Nothing is inferred from a filename.
- A received invoice is identified by receiving legal entity, issuer, class and
  the issuer's document number, as the plan proposes, so a re-scan is a new
  revision of the same document.

**Revisions.** A new revision is written when the file is replaced, the title,
document date or links are corrected, or the record is withdrawn or reinstated.
Reads select the latest revision known at the cutoff and recorded by the
business time. Every earlier revision's file stays downloadable from the
record's history.

**Agreement files are not copied.** The register lists one row per agreement
that has a file on the revision the context selects, class "Agreement file",
read from `desk.agreements`. Its reference is the agreement code and revision,
its title the agreement name, and its status the agreement's own (draft,
executed, terminated); it has no document date. Earlier revisions and their
files are in the row's details, as for any record. The agreement revision
remains the one record of that file; there is no conversion and no second copy.

Rejected: a table per class with a separate list read each (the envelope is
genuinely common, and cross-class search would repeat every visibility rule); a
single table with an open type column and a metadata bag (an untyped dumping
ground); moving agreement files into the new record (it would rewrite what a
business fact means for no gain).

## 3. Links

A record revision carries one or more typed links, each an exact-version foreign
key. Changing links is a new revision, so the history of what a document was
filed against can be replayed.

| Link target | Key | R1 |
| --- | --- | --- |
| Our legal entity | `trading.legal_entities(id, revision)` | On every record |
| Counterparty | `trading.counterparties(id, revision)` | On every R1 record |
| Agreement | `desk.agreements(id)`, one revision | Required for agreement supporting documents; optional for term sheets |
| Trade | The admitted trade revision, `desk.admissions(trade_id, revision)` | Optional for term sheets |
| Trade confirmation | The confirmation revision, `desk.confirmations(id)` | Required for confirmation files |
| Issued settlement document | `settlement_data.counterparty_documents` | R3 |
| Facility, storage or transport contract | — | Plan; no consumer yet |

- Every key above also carries the workspace, as the existing tables' keys do.
- Where a record links to an agreement, a trade or a confirmation, its legal
  entity and counterparty are taken from that link and are not entered. A
  person enters them only for a term sheet linked to nothing else. Links that
  name different parties are refused.
- A reader sees a trade link only if they may see that trade under its own
  product's read rule. Otherwise the link is withheld and the details say that
  some links are not shown.
- One document may link to several things, up to a stated bound (proposed 20).
  A term sheet that led to three trades links to all three.
- A link pins the exact revision it was filed against as evidence. Finding
  documents "for this counterparty" matches the counterparty's identity across
  its revisions, so a later revision of the party does not orphan its documents.
- A link to a trade that has no bilateral admission (booked before migration
  0377, or an exchange-traded position) needs that ledger's own exact key. R1
  refuses it with a named reason; widening it is a decision per ledger.
- Authority is workspace-wide today. A link to a legal entity does not restrict
  who reads the record; restricting by entity or book is a separate
  authorization decision.

## 4. File types, limits and scanning

Selected by the owner, 2026-12-16: PDF and macro-free packaged word-processor
and spreadsheet files (`.docx`, `.xlsx`) are admitted, and no file is stored
without a malware scan. The size limit stays 8 MiB; no increase was asked for.

**Admitted, by class.**

| Class | PDF | `.docx`, `.xlsx` |
| --- | --- | --- |
| Agreement file (through the agreement) | Yes | No |
| Trade confirmation | Yes | No |
| Agreement supporting document | Yes | Yes |
| Term sheet | Yes | Yes |

Refused for every class: macro-enabled files (`.docm`, `.xlsm`), legacy binary
office files, password-protected office files (which are not packaged files at
all and are refused as an unknown kind), email, archives, images and HTML.

**Validating a packaged office file** is the largest new piece of hostile-input
handling in this design. It runs in the managed backend before anything is
written, and each failure is a named refusal.

- The kind is decided from content, never from the filename or the browser's
  stated type, and the extension must agree.
- Container rules, checked by a small project-owned reader of the ZIP headers,
  because the platform's archive reader hides what has to be checked: one disk,
  no ZIP64, stored or deflate entries only, no encrypted entry, no data before
  the first entry or after the directory, no duplicate or case-variant names,
  and local headers that agree with the directory. A file that is at once a
  PDF and a ZIP is refused as both.
- Bounds on entry count and on bytes actually inflated; declared sizes are not
  trusted. XML is parsed with document type definitions prohibited.
- Content is admitted by allowlist, not refused by blocklist: only the part
  types and relationship types a plain document or workbook needs. The one
  external relationship allowed is a hyperlink. That refuses, among others,
  macro projects, embedded objects and controls, custom interface parts, remote
  templates, linked workbooks, data connections and query tables, embedded
  foreign-format chunks and nested packages.
- Field and formula content that fetches or executes is refused: dynamic data
  exchange fields and formulas, and fields that include an external picture or
  text.
- No dependency is added. This is new project-owned parsing code and needs its
  own adversarial test corpus, generated at run time and synthetic.

A new migration replaces the store's PDF-only constraint. The database can only
test a container signature, so that constraint is a coarse backstop; what makes
a stored file an admitted kind is the scan receipt below, which records the kind
the backend validated.

**Scanning.** Every write to the content store passes one gate, the existing
agreement upload included.

- The backend validates and scans the bytes before any database work. It then
  records a scan receipt through its own definer function: content digest,
  validated kind, engine identity, engine and signature versions, verdict and
  instant. Receipts are append-only.
- The store accepts an insert only when a clean receipt for that exact digest
  was written in the same transaction, so the bytes scanned are the bytes
  stored. The database cannot run a scanner; it trusts the API process's
  statement of the verdict, and that is the residual trust.
- **Every filing is scanned, whether or not the content is already stored.**
  With the scanner down, every filing is refused the same way, so a refusal
  never reveals what the store holds. A scanner refusal is not a first outcome
  (D238): nothing was recorded, and the same request retried after the scanner
  returns is processed afresh.
- A detection, an unreachable scanner, a timeout, an engine error or a stream
  over the engine's limit is a refusal. Nothing is stored. No setting turns the
  gate off, and nothing is stored first and scanned later.
- **Files without a receipt.** Agreement files stored before the gate have none
  and show "Not scanned"; nothing invents a verdict. The first download of such
  a file scans it and adds a receipt. The actor is the reader and the authority
  is their existing read permission, so no operator operation is added.
- **A later detection never locks evidence.** If a later scan of stored content
  reports a detection, every record holding that content shows a warning before
  download, with the engine and signature version. The download is still
  allowed after the reader acknowledges the warning. A false positive on an
  executed agreement must not put the agreement out of reach, and blocking
  would need a release operation, a permission and an approver that nothing
  else requires.
- A clean verdict means one engine with one signature set found nothing. It is
  not a statement that a file is safe.

**Never rendered or executed by the application.** Beyond the validation above,
the server does not open, convert, thumbnail or extract text from a stored
file. The browser receives it as a download with the stored filename and
validated kind, never as an inline page.

## 5. Authority and confidentiality

Per class, with existing permissions reused where they already mean the same
thing. Administrative roles get no document access by holding administration
([architecture §9](../../architecture.md#9-administration-and-authorization)).

| Class | Read and download | File, replace, correct, withdraw |
| --- | --- | --- |
| Agreement file | `ReadAgreementDocuments` (exists) | Through the agreement, `ManageAgreements` (exists) |
| Agreement supporting document | `ReadAgreementDocuments` | `ManageAgreements` |
| Term sheet | New `ReadTermSheets` | New `FileTermSheets` |
| Trade confirmation | New `ReadConfirmationDocuments`, for `trade_confirmations` and `contracts_officer` | `ConfirmBilateralTrades` (exists) |
| Received invoice or statement (R2) | `ReadSettlementStatements` (exists) | New `RecordReceivedDocuments`, for `settlement_officer` |

- Every register operation also needs `ReadTrades` and `ReadTradeParties`.
  The existing `desk` reads already require them, because a record's
  visibility and its party names come through the trade reader.
- **The agreements directory changes.** Today it gives filename and digest to
  readers who cannot download. In R1 it tells a reader without
  `ReadAgreementDocuments` only that a file is filed. A digest is shown only
  inside the audit disclosure of a record the reader may read.
- **One download path.** The register's download operation serves agreement
  files too, and the existing `POST /desk/document` is removed in the same
  change, so no path skips the scan status check or the download record.
- Selected by the owner, 2026-12-16: traders file term sheets. Two new
  permissions keep that apart from agreements: a holder cannot change an
  agreement or read agreement files. Filing needs both, since a filer is
  returned the record they filed.
  - Permissions reach people only through roles. `contracts_officer` gains
    both, so everyone who holds that role today gains them with the migration.
  - A new opt-in role, "Term sheets", holds both with `ReadTrades` and
    `ReadTradeParties`. No one holds it until an administrator grants it. The
    existing `trader` role is not changed, so traders do not all gain access to
    every term sheet by upgrade.
  - There is no per-person ownership. Any holder may replace, correct or
    withdraw any term sheet; each step is a revision naming who did it, and
    nothing is lost. Restricting a term sheet to its filer would be record-level
    authority, which the application does not have.
- The register lists only the classes the reader may read. A reader with no
  class permission sees an empty register, including history. Titles and
  counterparties are confidential too, so the list is authorized like the file.
- **Deduplication must not leak.** Content is shared by digest across classes
  with different readers. Every download authorizes against a record and then
  fetches that record's content; no operation answers "is this file already
  stored". Filing bytes that another class already holds succeeds silently.
- **Reclassifying** between classes with different readers changes who can see a
  document. R1 refuses it: withdraw the record and file it again under the right
  class, both recorded. A reclassify operation would need a second person's
  approval, and that mechanism is only on pending PR #625.
- **Second-person control.** Not proposed for filing, replacing or withdrawing:
  nothing is destroyed and every step is a revision. It is required for any
  future disposal, redaction or legal-hold release (section 6).
- **Agents and scheduled runs.** Every register operation, list included,
  refuses agent principals and scheduled runs in R1 and R2. The `desk`
  functions check permissions only today, so this reuses the refusal that
  issuing a settlement document applies to scheduled runs (D523); the exact
  mechanism is confirmed at implementation. The assistant gets
  no document tool. The admitted path arrives with D507 view phase S3 and its
  own qualification.
- **Access record.** Selected by the owner, 2026-12-16: each download is
  recorded (reader, record revision, instant) in an immutable table. It is
  written in every context, a historical one included: it records that a read
  happened and changes no business fact. Who downloaded a document is itself
  sensitive: the full history is shown to holders of `ManageAgreements` for
  the legal classes and of `ConfirmBilateralTrades` for confirmation files.
  Everyone else, term-sheet filers included, sees only their own downloads. A download is
  an event, so a repeated download is a second entry (as D504 treats reads).
  Lists are not recorded. Whether the access administrator's export also carries
  these entries is left to that export's own change; if it does, it carries
  references and never titles.
- Historical contexts are read-only and use current authority.

## 6. Retention

Interim behaviour, unchanged from D507: every stored file and every record
revision is kept. There is no delete. Withdrawing a record hides it from the
default list and keeps its content.

R1 adds no retention fields: they would have no consumer. It records class and
document date on every record, which is what a later rule needs to start from.

What a retention design needs from the owner and counsel, none of it legal
advice:

- A retention period per class and the event it runs from (document date,
  agreement termination, final payment).
- Legal hold: who places and releases one, and that a hold overrides expiry.
- Whether disposal is required at expiry or merely permitted.
- Erasure of personal data inside a retained document, and how that ranks
  against a duty to keep the document.
- Whether a stored copy suffices or an original must also be kept.
- How long backups keep content that has been disposed of.

Consequences the design already fixes:

- Because identical content is stored once, disposal is decided per record.
  Bytes can go only when no retained record of any class references them.
- Disposal is a new privileged operation with a second person's approval. It
  removes content and leaves the record, its digest and a disposal entry, so the
  history still shows that a document existed and when it was removed.
- Redaction never edits stored bytes. A redacted copy is filed as a new
  revision; the unredacted revision is then disposed of under the rule above.

## 7. Finding documents

- **Document register** page. The name avoids the existing Settlements ›
  Documents page, which lists issued documents. Proposed place: beside the
  agreements workspace; R2 also reaches the settlement classes from the
  Settlements group through the same list.
- One shared filterable table with keyset paging. Columns: reference, class,
  title, counterparty, our legal entity, agreement, the trade's reference as the Blotter shows it, document
  date, filed at (in the user's time zone), filed by, status.
- Filters: class, counterparty, legal entity, agreement, trade reference,
  document date range, filed date range, status, and "contains" on title and
  filename. Withdrawn records are excluded unless asked for.
- Selecting a row opens details: its links (each opens the linked record),
  revision history with each revision's file, download history, Download,
  Replace file, Correct details, Withdraw. Digest, identifiers and byte size sit
  inside "Audit & technical details".
- Entry points from where people already are: an agreement's details, a trade's
  confirmation, and a counterparty on the Parties page each show their documents
  in the same table and offer "File a document" with the link prefilled.
- The list read never touches file content.

**Metadata search only.** Full-text search is rejected for now. It needs text
extraction (a parser fed hostile files), recognition for scanned pages, and an
index that is a second copy of confidential text needing the same per-class
authority and the same retention. Revisit when a person can name a search that
metadata cannot answer.

## 8. Issued documents

The retained record stays the only form of an issued invoice or net statement.
It is deterministic: the stored model and digest under a named layout version.
A browser-printed PDF is not reproducible byte for byte, so archiving one at
issue would create a second copy that can disagree with the record, and
rendering on the server would add a dependency.

What is worth keeping is the copy **as sent**. P46 already proposes a dispatch
record with an optional stored PDF. R3: when dispatch is built, the file that
went to the counterparty is stored in `desk.documents`, linked to the issued
document and listed in the register as "Issued document copy".

## 9. Operational bounds

- Files are bounded at 8 MiB and held in memory for one request. Uploads travel
  as base64 in a JSON body, which is why that route's limit is 12 MB.
- Illustrative volume, not a measurement: 2,000 documents a year at 1 MiB is
  about 2 GiB a year; at the 8 MiB limit, 16 GiB a year. PDF content does not
  compress, every upload is written to the write-ahead log, and every backup
  carries all of it.
- R1 ships a benchmark on a disposable database with synthetic files (1,000 at
  1 MiB and 100 at 8 MiB, of all three admitted kinds), reporting database size, upload time with its scan, download time,
  API memory, and full backup and restore time, with its environment stated.
- The benchmark also measures booking latency while 8 MiB files are being
  filed. The upload, validation and scan happen before any database work.
  One transaction then takes the publication lock that trade booking shares,
  stamps the filing instant under it, and writes the receipt, the content and
  the record together. The lock is therefore held for one insert and never for
  an upload or a scan, filings take effect in the order they are published, and
  a refused filing leaves no bytes behind.
- No size read is added to the application. A per-class figure would tell a
  reader of one class about another, and the operator can measure the store in
  the database; the pilot operations guide states the query and the threshold.
- The upload route gets its own stated body limit; the 12 MB above belongs to
  the agreement route.
- **Threshold to reconsider an object store** (provisional until the benchmark
  replaces these numbers): total content above 50 GiB; or documents adding more
  than a quarter to the installation's restore time; or an agreed need for
  single files above 64 MiB. An object store adds a credential, a second
  consistency boundary and separate retention controls, as the plan records.

## 10. Sequencing

| Increment | Deliverable | Gate |
| --- | --- | --- |
| R0 — Selections | Scope, selections and the scanner approach recorded (done, 2026-12-16). Still needed: decision record and plan item numbered from `master`; this design independently reviewed | Owner approval before any migration or code |
| R1a — Scan gate and register | The scan gate on every store write with its receipts, the scanner service and its check stub; document record, links, per-class authority, filing and revision operations (PDF only); the register read including agreement files; the Document register page and its entry points; confirmation files; the one download path and the download record; the narrowed agreements directory; benchmark | Cases DR01–DR15, DR17–DR24; independent adversarial review of authorization, temporal behavior and the deployment boundary; synthetic recording of the GUI flow; contract in `docs/document-register.md`; the D541 transition below |
| R1b — Office formats | `.docx` and `.xlsx` for term sheets and agreement supporting documents: the container reader, the content allowlist, the store constraint | Cases DR16, DR16a; an adversarial test corpus; its own independent review. Until it ships, a term sheet is filed as PDF |
| R2 — Received invoices and statements | This is P46 Phase E, built on R1: the typed received-document record, its identity by issuer number, matching to expected lines, accept and dispute | Phase E's own cases, stated before code. The crude parcel plan's F8 slice of received matching uses the same record |
| R3 — Issued copies | Dispatch stores the file as sent and links it to the issued document | With P46 dispatch |
| Later, separately decided | Agent reads (D507 view S3), broker statements (S4), ISO and operator statements, typed credit instruments, retention and disposal, other file formats, full-text search | Each needs its consumer and decision |

R1 is the owner-approved scope, delivered in two parts. The scan gate has to
come first because nothing may be stored without it. The office-file validator
is separate, hostile-input parsing code that deserves its own review and should
not hold up the register.

R1 is a separate increment from P46, and Phase E's foundation. It converts no
stored data: agreement files stay where they are and migration 0377 is
untouched. It is still a breaking change for an installation (D541), and R1a
ships its transition in the decisions record and the pilot operations guide:

- **Prerequisite.** The scanner service deployed and answering. From the
  release that carries R1a, an agreement PDF cannot be uploaded until it is.
- **Affected interfaces.** The agreement upload (scan gate); the agreements
  directory (filename and digest replaced by a "file is filed" flag for readers
  without `ReadAgreementDocuments`); `POST /desk/document` (removed; its callers
  in `web/src/bilateral-desk.ts`, `src/OpenEtrm.Api/Program.cs` and
  `tools/check_bilateral_desk.py` move to the register's download); the role
  catalogue (`contracts_officer` and `trade_confirmations` gain permissions; a
  new role is added).
- **Tooling.** `tools/preview_fixture.py` inserts into the store directly today
  and must file through the receipt path.
- **Starting releases and recovery.** Stated when R1a is built, against the
  releases that exist then. No stored data changes, so returning to the earlier
  release needs no data recovery beyond the usual pre-upgrade backup.

### Acceptance cases for R1

Independent synthetic examples; expected results stated before code.

| Case | Required observable result |
| --- | --- |
| DR01 same fact twice | Filing the same file under the same class, links, title and document date returns the first record; one record, one revision, one reference consumed. The same filing with another title is refused and names the record. After the counterparty is revised, the same filing still returns the first record |
| DR01a withdrawn and replaced | Filing a file that matches a withdrawn record, or an earlier revision of a record, is refused and names it |
| DR02 filename | The same bytes under another filename are the same content; stored once |
| DR03 no leak across classes | A person who cannot read confirmations files bytes already stored as a confirmation: the response is the same as a first filing, their reference continues their own class's sequence, and each reader sees only their own class |
| DR04 replace file | Replacing the file writes revision 2. A knowledge cutoff or a business time between the two reads revision 1 and its file; a later one reads revision 2. Both files download from history |
| DR05 links | A link pins an exact revision. After the counterparty is revised, the document is still found under that counterparty. A link to a missing record or another workspace's record is refused |
| DR06 several links | A term sheet linked to three trades appears under each trade and once in the register |
| DR07 authority | A reader without the class permission, or without `ReadTrades` and `ReadTradeParties`, reads nothing, history included. A reader of the agreements directory without `ReadAgreementDocuments` sees that a file is filed and neither its name nor its digest. A term sheet linked to a trade its reader may not see shows no link to that trade. Losing the permission ends access at once. An access administrator without it reads nothing |
| DR08 agents and schedules | An agent principal and a scheduled run are refused on list, details and download |
| DR09 refused files | An oversize file, an empty file, an image and a file whose extension disagrees with its content are each refused with a plain reason; nothing is stored |
| DR10 withdraw | A withdrawn record leaves the default list, appears when asked for with its reason, keeps its content and can be reinstated. No operation removes a record or its bytes |
| DR11 history | A historical context is read-only. A record filed later is absent at an earlier cutoff and at an earlier business time. A download from a historical context is still recorded |
| DR12 paging | Pages neither repeat nor skip while filings arrive. The list read loads no file content |
| DR13 agreement files | Each agreement whose selected revision has a file appears once as "Agreement file" with its code, revision and status, to holders of `ReadAgreementDocuments` only; earlier revisions are in its details; no data is converted. Its download goes through the register and is recorded |
| DR14 confirmation file | A file is filed against a recorded confirmation revision as its own operation; its parties come from the trade. It is reachable from the trade and the register. Recording a confirmation is unchanged and its evidence text remains required |
| DR15 display | Filed times show in the user's selected time zone and follow a profile change; the document date is date-only; no raw identifier appears outside the audit disclosure; sizes are shown in plain units |
| DR16 office files (R1b) | A macro-free `.docx` term sheet containing a hyperlink and an `.xlsx` supporting document are filed and download byte for byte. Each of these is refused with its reason: a macro-enabled file; an embedded object; a remote template; a linked workbook; a data connection; a dynamic data exchange field or formula; an included external picture; an embedded foreign-format chunk; a password-protected file. A `.docx` offered as an agreement file or a confirmation file is refused |
| DR16a containers (R1b) | Each of these is refused: a file that is both a PDF and a ZIP; data before the first entry or after the directory; duplicate or case-variant entry names; local headers that disagree with the directory; ZIP64; an encrypted entry; an entry that inflates past the stated bound whatever size it declares |
| DR17 scan gate | A file carrying the industry-standard harmless test signature is refused and not stored. With the scanner stopped, timing out or reporting an error, every filing and the agreement upload are refused with a plain reason and nothing is stored, whether or not the same bytes are already stored. A clean file's receipt names the engine and signature version |
| DR18 store refuses unscanned bytes | An insert into the content store without a clean receipt for that digest in the same transaction is refused by the database |
| DR19 retry after outage | A filing refused because the scanner was down, retried with the same request once it is back, is processed and stored; the refusal was not retained as its outcome |
| DR20 unscanned and later detection | An agreement file stored before the gate shows "Not scanned"; its first download scans it and adds a receipt. Stored content that a later scan flags shows a warning on every record that holds it, in each class to that class's readers only, and still downloads after acknowledgement |
| DR21 downloads | Each download adds one entry to the record's history; a list adds none. A term-sheet filer sees only their own downloads; a holder of `ManageAgreements` sees all |
| DR22 term-sheet authority | A holder of the "Term sheets" role files, replaces and withdraws term sheets and can neither read an agreement file nor change an agreement. A holder of `trader` alone sees no term sheet. A holder of `FileTermSheets` without `ReadTermSheets` is refused |
| DR23 order under concurrency | Two filings and a trade booking submitted together complete; the filings' effective order equals their publication order; the booking does not wait for an upload or a scan |
| DR24 future agreement | A supporting document filed against an agreement revision that takes effect later appears in the register at once; its agreement link is shown only in a context that can see that agreement revision |

## Owner selections

Recorded 2026-12-16.

| Question | Selection |
| --- | --- |
| First increment | R1 (agreement supporting documents, term sheets, confirmation files), then received invoices as R2. As recommended |
| Term sheets in R1 | Yes, as filed evidence. As recommended |
| File types and size | PDF, `.docx` and `.xlsx`; 8 MiB. The recommendation was PDF only |
| Download record | Record every download. As recommended |
| Who files term sheets | Traders too, under a new permission. The recommendation was contracts staff only |
| Malware scan | Required before storage. The recommendation was to leave scanning to the installation |

Not yet answered; the stated interim applies:

- **Retention.** D507's interim control stands: everything is kept and nothing
  is deleted. Section 6 lists what counsel has to decide before disposal work.
- **Issued documents.** No rendered copy at issue; the copy as sent is stored
  when P46 dispatch is built (R3).

### The scanner

Selected by the owner, 2026-12-16: an open-source scanning engine run as its own
container beside the API, with every upload refused when it does not answer.

Proposed implementation of that selection, each point confirmed in R1a's own
decision record before its code:

- **Engine.** ClamAV, run as its unmodified published container image pinned by
  digest, like the database image in `deploy/compose.yaml`. The API speaks the
  daemon's stream-scan protocol and links none of its code. Its licence, its
  trademark owner and the terms of its signature feed are to be verified from
  their published texts and recorded with the other dependency attributions,
  with a statement that no affiliation or endorsement is implied.
- **Networks.** A dedicated internal network joins the API and the scanner and
  nothing else. The scanner is not on the database network and has no
  credentials. It has its own outbound route for signature updates only, or
  reaches a mirror the installation runs. Worker services are not attached.
- **The daemon's port is unauthenticated.** Anything on that network can stop
  the daemon. Only the API is on it, and a stopped scanner fails closed: uploads
  stop, nothing unscanned is stored.
- **Signatures.** The receipt's signature version is the one the engine reports
  with the scan result itself, not a separate query, so a reload between the
  two cannot mislabel a receipt. An installation that allows no updates runs on
  ageing signatures and its receipts show it.
- **Failure.** Proposed timeout of 30 seconds for the 8 MiB bound. Every
  failure is a refusal.
- **Checks and preview.** The verification tools run local database binaries
  with no container runtime, and live signatures are not reproducible. The
  backend therefore reaches the scanner through one small port. Checks and
  local preview run a deterministic stand-in that speaks the same protocol and
  detects only its own synthetic marker. One container-backed check, where a
  container runtime is available, exercises the real engine with the harmless
  industry test file, assembled at run time and never committed. The stand-in is test tooling and is
  not shipped in the release images.
- **Sizing.** The engine holds its signature set in memory: about 1.04 GiB at
  rest in one local measurement of version 1.5.5 on 2026-12-17. That run also
  confirmed the protocol, a detection of the test file and an 8 MiB stream
  within the engine's default limit.

## Draft decision record

Proposed, unnumbered. Text for `docs/decisions.md` once approved.

> **D607 — Document register over the existing content store (proposed)**
>
> Owner request and selections, 2026-12-16. `desk.documents` remains the one
> content store: database storage, content recognized by SHA-256, 8 MiB (D507's
> storage selection, extended from received documents to every class). It admits
> PDF and, for term sheets and agreement supporting documents, macro-free
> `.docx` and `.xlsx` validated from content. Every write to the store passes a
> malware scan and is refused without a clean verdict; a scan receipt is kept
> per content. Traders file term sheets under their own permissions. Every
> download is recorded through one download path; `POST /desk/document` is
> removed and the agreements directory no longer gives filename or digest to
> readers who cannot download.
> A document record above it holds a closed class, title, document date,
> status, revisions that take effect when recorded, and typed
> exact-version links to legal entity, counterparty, agreement and trade.
> Classes in the first increment: agreement supporting document, term sheet and
> trade confirmation; executed agreements are listed from their agreement
> revisions without conversion. Authority is per class; no register operation is
> open to agents or scheduled runs; deduplicated content is reached only through
> an authorized record. Search is by metadata. D507's interim controls apply to
> every class: documents are kept and no delete operation is built. Issued
> documents keep their retained record as the only form until a dispatched copy
> is stored with P46 dispatch. P46 Phase E builds its received-document record
> on this register.
>
> Rejected: a second store or an object store now; a table per class; an open
> type with untyped metadata; moving agreement files; full-text search; email,
> macro-enabled and legacy office formats, and images; storing a file before its
> scan; archiving a rendered copy at issue;
> reclassifying across reader groups without a second person's approval.
>
> Remaining with the owner and counsel: retention periods, legal hold, disposal,
> redaction and backup retention.

## Draft plan entries

Proposed, unnumbered. Text for `docs/plan.md` once approved.

> | P49 | Add a document register over the existing content store | Proposed: [design](superpowers/specs/2026-12-16-document-repository-design.md). R1a scan gate and register, R1b office formats, with cases DR01–DR24; R2 is P46 Phase E; R3 dispatched copies with P46 dispatch. Adds no store and no storage setting |
>
> In the D507 view's "Documents." paragraph: replace "Proposed for Phase E:
> reuse the table that already holds agreement files … with its own reader,
> writer and permission" with a reference to the register, keeping the issuer
> identity rule. In phase S4 and ISO slice 5: other statement formats still need
> their named consumer to widen the store.

## Review record

One independent adversarial review, 2026-12-16, of the draft before the owner's
selections on formats, scanning, term-sheet filing and the download record. It
verified the stated facts about migration 0377, the roles and permissions, the
plan and the P46 design. Its findings and their resolution:

| Finding | Resolution |
| --- | --- |
| The same-fact key was undefined for differing titles, revised parties, withdrawn records and replaced files | Key and outcome table in section 2; DR01, DR01a |
| Read authority omitted `ReadTrades`, `ReadTradeParties` and per-product trade visibility | Section 5 and the link rule in section 3; DR07 |
| The agreements directory already gives filename and digest to readers who cannot download | Directory narrowed in section 5; DR07 |
| An entered effective time could hide a record or sort a correction behind its original | No entered effective time; section 2 "Time"; DR04, DR11 |
| One reference sequence and a per-class size read disclose volumes across classes | Per-class sequence; size read dropped |
| The download record wrote in read-only contexts, disclosed readers to each other and could be bypassed | Section 5; DR11, DR13, DR19 |
| Two download paths for an agreement file | One path; `POST /desk/document` removed |
| The confirmation link and operation were unspecified | Link to the confirmation revision; separate operation; DR14 |
| Entered parties could contradict a linked trade or agreement | Parties derived from the link |
| Agreement rows did not map to the record shape | Mapping in section 2; DR13 |
| Filing large content under the shared publication lock would stall bookings | Content written before the lock; benchmark |
| D507's selections were stated as covering every class | Requirements reworded |

A second independent adversarial review, the same day, covered the parts added
after the owner's selections. Its findings and their resolution:

| Finding | Resolution |
| --- | --- |
| The scan gate lived only in the backend, and scanned bytes were not bound to stored bytes | Receipt and insert bound in the database; residual trust stated; DR18 |
| One receipt per digest made re-filing either an existence oracle or a cross-class lock | Every filing scanned; append-only receipts; DR17, DR19, DR20 |
| Blocking download on a later detection had no release path | Warning, never a block; DR20 |
| The explicit operator scan had no actor | Replaced by scan at first download |
| Checks and preview cannot run a container, and live signatures are not reproducible | Scanner port with a deterministic stand-in; one container-backed check |
| Refusing every external relationship refused hyperlinks and missed active content that is not a relationship | Allowlist of parts and relationships; fields and connections refused; DR16 |
| ZIP handling was underspecified | Container rules and a project-owned header reader; DR16a |
| The store constraint cannot enforce the admitted kinds | Described as a backstop; the receipt carries the validated kind |
| Term-sheet authority contradicted itself, and a grant to an existing role reaches every holder | Filing needs both permissions; new opt-in role; ownership rule stated; DR22 |
| Download history shown to every filer | Narrowed; DR21 |
| A filing instant stamped before the lock could disorder concurrent filings, and a refused filing could leave bytes | One transaction under the lock; DR23 |
| Agreement rows and record rows use different effective times | Rule stated; DR24 |
| Scanner network, unauthenticated port, transition contents and unlisted callers | "The scanner" and the transition list in section 10 |
| Stale statements from the earlier version | Corrected |

The resolutions to the second review have not themselves been independently
reviewed. Each of R1a and R1b gets its own review before publication.

## Remaining limitations of this draft

- The resolutions to the second review are unreviewed.
- The office-file rules name categories, not the exact part and relationship
  types of the allowlist. R1b's contract has to list them.
- How agent principals and scheduled runs are refused is named by precedent,
  not verified in code.
- The trade link is specified only for trades with a bilateral admission.
- Threshold numbers in section 9 are provisional until measured.
- The scanner's licence, trademark notice and signature-feed terms are stated
  from general knowledge and must be verified from their published texts.
- As implemented, the Document register page is in the Trading group, not
  beside the agreements view, because that view has no navigation entry of its
  own. The entry points from an agreement, a confirmation and a counterparty
  are not built.
- The proposed place of the page in the sidebar was not checked against the
  pending navigation changes on open pull requests.
