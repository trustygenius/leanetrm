# Document register

Status: R1a of the [design](superpowers/specs/2026-12-16-document-repository-design.md)
is merged under D607, with migration `0555_document_register.sql`; it is not
deployed. R1b, macro-free packaged word-processor and spreadsheet files, is
implemented on its pull request branch (migration
`0556_document_office_files.sql`); it is pending review and is not merged.
Received invoices (R2, P46 Phase E) and copies of issued documents (R3) are not
built.

The register keeps legal papers with the application: agreement files,
agreement supporting documents, term sheets and trade confirmation files. A
filed document is evidence. It creates no obligation and proves no payment, and
its content is never read by the application.

## What is stored

| Record | Meaning |
| --- | --- |
| `desk.documents` | File content, keyed by workspace and SHA-256: 10 bytes to 8 MiB, immutable, a PDF or (R1b) a packaged office file by its signature. Identical content is stored once |
| `desk.scan_receipts` | One entry per scan: content digest, size, engine, engine and signature versions, verdict, instant. Append-only |
| `desk.document_records` | One revision of a filed document: kind, reference, title, document date, status, filename, content digest, parties, who and when |
| `desk.document_links` | What a revision is filed against: an agreement revision, an admitted trade revision or a confirmation revision, by exact key |
| `desk.document_downloads` | One entry per download of a filed document or an agreement file |

No session reads these tables. Every operation is a definer function, and every
table refuses update and delete.

## The scan gate

Nothing enters `desk.documents` without a clean scan of its exact bytes.

- The API validates an offered file (its kind from its content, its size and a
  plain filename whose extension agrees), sends its bytes to the scanner and,
  on a clean verdict, records a receipt naming that kind and stores the file in
  one transaction.
- The database enforces the binding: an insert into `desk.documents` is refused
  (`desk_document_unscanned`) unless a clean receipt for that digest and size
  was written in the same transaction. The database cannot run a scanner. It
  relies on the API process's statement of the verdict.
- Every upload is scanned, including bytes the store already holds, so a
  refusal never reveals what is stored.
- A caller who may not store a file is refused before anything is scanned, and
  an operation that already has its outcome is answered from it without a scan,
  so a retry does not depend on the scanner.
- A detection is recorded as a receipt and the upload is refused
  (`document_detected`). Nothing is stored.
- A scanner that is not configured, does not answer within 30 seconds, reports
  an error, or reloads its signatures during the scan refuses the upload
  (`document_scanner_unavailable`, status 503). Nothing is stored and no outcome is
  retained, so the same request succeeds once the scanner answers. No setting
  turns the gate off.
- The gate covers the agreement upload (`POST /api/desk/agreement`) as well as
  filed documents.
- A file stored before the gate has no receipt and shows **Not scanned**. Its
  first download scans it and adds a receipt; while the scanner does not answer
  it is not handed over.
- If the latest scan of stored content reports a detection, every document
  holding that content shows it. A download request then returns the scan and
  no content, and records nothing; the file is handed over, and the download
  recorded, only when the request is repeated with the reader's
  acknowledgement. It is never blocked outright: a false positive must not put
  an executed agreement out of reach.
- Scan state and download history are current operational facts. They are
  shown as they stand now even in a historical context.
- A clean verdict means one engine with one signature set found nothing. It is
  not a statement that a file is safe.

### The scanner

The API speaks the stream-scan protocol of the ClamAV daemon over TCP
(`src/OpenEtrm.Api/DocumentScanner.cs`) and links none of the engine's code.
The endpoint is `documentScanner` (`host:port`) in the hosted configuration.
`deploy/compose.yaml` runs the engine's published image, unmodified and pinned
by digest, on a network that only the API shares, with a separate outbound
network for its signature updates.

ClamAV is a trademark of Cisco Systems, Inc. This project is not affiliated with
or endorsed by its owner. The engine's licence and the terms of its signature
feed apply to an installation that runs it; they have not yet been reviewed
from their published texts for this project's attribution record.

Checks and local preview use `tools/scanner_stand_in.py`, which speaks the same
protocol and reports a detection only for a file containing a synthetic marker.
It is not a scanner. Its receipts name the engine `PreviewStandIn`, and release
images do not carry it.

## File kinds (R1b)

| Kind of document | PDF | `.docx`, `.xlsx` |
| --- | --- | --- |
| Agreement file | Yes | No |
| Trade confirmation | Yes | No |
| Agreement supporting document | Yes | Yes |
| Term sheet | Yes | Yes |

A packaged office file is admitted by what it contains
(`src/OpenEtrm.Api/OfficeFile.cs`). Nothing opens, renders or converts it.

- **Container.** One disk, no ZIP64, nothing before the first entry or after
  the directory, entries back to back, local headers that agree with the
  directory, stored or deflated entries only, none encrypted, plain ASCII names
  with no duplicate, case variant or climb out of a folder, and no extra field
  longer than 32 bytes. At most 1,000 entries. Every entry is inflated and
  checked against its declared size and checksum; a package that inflates past
  64 MiB is refused whatever it declares. A file with a PDF header and an
  archive directory record near its end is refused as either.
- **Parts.** Exactly one main part, a document or a workbook, which the
  package's root relationship must lead to. Every other part must be of a
  named kind: styles, settings, fonts, numbering, notes, headers, footers,
  comments, themes, properties, sensitivity labels, custom data items, PNG,
  JPEG and GIF pictures; and for a workbook worksheets, chart sheets, shared
  strings, tables, drawings, charts, comments and printer settings. Anything
  else is refused, which covers macro projects and macro sheets, macro-enabled
  and template files, embedded objects and controls, pivot caches, slicers,
  glossaries, other picture formats and nested packages. A part's name and its
  stated kind must agree on whether it is markup, a picture must be the format
  it is labelled as, relationships are recognised by where they are, and a
  part stated twice is refused.
- **Relationships.** Each must be of a named kind and point at a part inside
  the package. The one outside target allowed is a hyperlink to an `http`,
  `https` or `mailto` address, and only a hyperlink element may use it. That
  refuses remote templates, remote pictures, linked workbooks, data
  connections, query tables and foreign-format chunks.
- **Every piece of markup gets every rule**, by element and attribute name,
  whatever kind, vocabulary or namespace the part claims:
  - A field must be of a kind that computes from the document itself (page
    numbers, dates, references, tables of contents, hyperlinks, document
    properties and similar). A data-exchange, included-picture, included-text
    or linking field is refused, as is one that runs a command, one of an
    unknown kind, and one whose kind another field produces. An instruction is
    read whole when it is split across runs.
  - A formula, in a cell, a defined name, conditional formatting, data
    validation or a table, is refused when it opens a data-exchange channel,
    names another workbook, or calls `WEBSERVICE`, `RTD`, `CALL`, `REGISTER`,
    `EXEC` or `IMAGE`, under any of the prefixes a suite writes. A formula
    longer than 8,192 characters is refused.
  - A picture or drawing that names an outside address, a foreign-format
    chunk and a query definition are refused.
- XML is parsed with document type definitions prohibited. One piece of markup
  is at most 16 MiB and nested at most 256 deep.
- The extension must agree with the content. A password-protected file and a
  legacy binary file are not packages and are refused.

Each refusal says what was found, in plain words. Known limits:

- The formula rule is a list of known fetching functions, not an allowlist,
  and nothing judges what an admitted hyperlink points at.
- Bytes after the compressed data inside an entry are not detected.
- Strict-conformance files are refused, as are pivot tables, slicers,
  glossaries and EMF, WMF, SVG and TIFF pictures, so some ordinary files will
  be turned away. Files saved by Microsoft Word and Excel have not been tested;
  none were available. Files written by LibreOffice and by two open-source
  libraries were admitted.
- Validation holds the inflated package in memory, up to the 64 MiB bound and
  the parser's working space. Before the per-part bound was added a review
  measured about 520 MiB for a crafted 8 MiB upload; the bounded figure has not
  been measured again.
- An end-of-directory record more than about 64 KiB before the end of a PDF is
  not looked for; an archive reader does not find one there either.

Passing these checks means the file carries none of the content named here. It
is not a statement that the file is safe.

The database admits a `.docx` or `.xlsx` only for a term sheet or an agreement
supporting document, only with the container signature, and only with a clean
receipt of that kind from the same transaction.

## Kinds, links and authority

| Kind | Reference | Filed against | Read | File and change |
| --- | --- | --- | --- | --- |
| Agreement file | Agreement code and revision | Its agreement revision | `ReadAgreementDocuments` | Through the agreement, `ManageAgreements` |
| Agreement supporting document | `AS-000001` | One or more agreements | `ReadAgreementDocuments` | `ManageAgreements` |
| Term sheet | `TS-000001` | A legal entity and counterparty, and optionally an agreement and trades (never a confirmation) | `ReadTermSheets` | `FileTermSheets` and `ReadTermSheets` |
| Trade confirmation | `CF-000001` | One recorded confirmation | `ReadConfirmationDocuments` | `ConfirmBilateralTrades` and `ReadConfirmationDocuments` |

- Every register operation, recording a scan included, also needs `ReadTrades`
  and `ReadTradeParties`, and is refused to agent principals, delegated contexts
  and scheduled runs. An agreement upload is therefore a person's as well.
- `contracts_officer` gains `ReadTermSheets`, `FileTermSheets` and
  `ReadConfirmationDocuments`; `trade_confirmations` gains
  `ReadConfirmationDocuments`. Everyone who holds those roles gains them with
  the migration. A new role, **Term sheets** (`term_sheet_desk`), holds the two
  term-sheet permissions with the reader permissions every human trade
  reader carries (`ReadTrades`, `ReadTradeParties`, `ReadPhysical`,
  `ReadRecInventory`, `ReadGasOwnedHoldings`); no one holds it until
  an administrator grants it. The `trader` role is unchanged.
- There is no per-person ownership. Any holder of a kind's filing permission
  may replace, correct, withdraw or reinstate any document of that kind.
- Where a document links to an agreement, trade or confirmation, its legal
  entity and counterparty are taken from that link. Links that name different
  parties, a link named twice, and a link the filer cannot see are refused.
- A reader sees a link only where its target is visible to them in the selected
  context. The details say how many links are not shown.
- Agreement files are not copied. The register lists one row per agreement
  whose latest visible revision has a file, read from `desk.agreements`.
- The agreements directory (`POST /api/desk/directory`) gives `has_file` for
  every agreement and a filename only to holders of `ReadAgreementDocuments`.
  It no longer gives a content digest. `POST /api/desk/document` is removed.

## Operations

| Route | Operation |
| --- | --- |
| `POST /api/documents/register` | One page of the list, newest first, with keyset paging (`limit` 1–200, `after`). Filters: kinds, counterparty, legal entity, agreement, trade, document date range, filed range, withdrawn, and text in the title, reference or filename. The response names the kinds the reader may read and may file |
| `POST /api/documents/details` | One document: its revisions and their files, its links, its scan state, its size and digest, and its downloads |
| `POST /api/documents/download` | One revision's file, with its scan state. Records the download |
| `POST /api/documents/file` | `file`, `replace`, `correct`, `withdraw` or `reinstate`, under an operation identifier. Working data only. Body limit 12 MiB |

- A revision takes effect at the instant it is recorded, stamped under the
  publication lock, so revisions take effect in the order they are published.
  The date a paper bears is its date-only document date.
- **The same fact.** A filing whose kind, content and linked things match a
  current document, with the same title and document date, returns that
  document and writes nothing. With a different title or date it is refused
  (`desk_document_filed`); if the match is withdrawn, `desk_document_withdrawn`;
  if it is an earlier revision whose file was replaced,
  `desk_document_replaced`. Each refusal names the existing reference. Links are
  compared by identity, so a later revision of the same counterparty is the same
  counterparty, and a filename is not part of the fact.
- A retried command with its operation identifier returns its first outcome.
- **Correcting.** A correction that states no links changes the title or date
  and keeps every link and both parties exactly as recorded; the page offers
  only this. A correction that restates the links replaces all of them, and is
  refused (`desk_document_links_hidden`) when the document has a link the
  caller cannot see. Once links are corrected away, the earlier set no longer
  claims the file under the same-fact rule.
- A reference is allocated per kind inside the filing transaction, after the
  same-fact check.
- Withdrawing needs a reason, hides the document from the default list and
  keeps its file. Nothing removes a document, a file, a receipt or a download.
- The full download history of a document is shown to holders of
  `ManageAgreements` (legal kinds) or `ConfirmBilateralTrades` (confirmation
  files). Anyone else sees their own downloads.

## Screens

**Document register**, in the Trading group, lists documents in the shared
table. Selecting a row shows its facts, links, revisions with a download each,
and downloads, with the digest, identifiers and scan details under "Audit &
technical details". "File a document", "Replace file", "Correct title or date",
"Withdraw" and "Reinstate" appear on working data for a holder of the kind's
filing permission. Times are shown in the profile time zone. The agreements view
downloads through the same path.

## Upgrade

An installation that takes this change must deploy the scanner first. From this
release an agreement PDF cannot be uploaded until the scanner answers.

- Add the `scanner` service and its networks from `deploy/compose.yaml`, set
  `documentScanner` to `scanner:3310` in the hosted configuration, and allow
  the scanner's signature feed or point it at a mirror.
- The engine used about 1.04 GiB at rest in one measurement here; the service
  is limited to 3 GiB to hold a signature reload. Size the host accordingly.
- Re-render the gateway from `deploy/nginx.conf.template` for the new route's
  body limit.
- No stored data changes. Agreement files stored earlier stay as they are and
  show "Not scanned" until first downloaded.
- Supported starting releases and recovery steps are to be stated against the
  releases that exist when this is published.

## Checks performed

On the pull request branch before publication, with PostgreSQL 19.0 and .NET SDK 10.0.402:

- `tools/check_document_register.py`: the scan binding (no receipt, a receipt
  from an earlier transaction, one for other bytes, a wrong size, a detection),
  link-preserving and link-replacing corrections, the same-fact rules,
  per-kind authority, the narrowed directory, links, a confirmation file,
  shared bytes across kinds, revisions and immutability, refused files, paging,
  downloads, unscanned content and a later detection.
- `tests/OpenEtrm.Api.Checks --document-scanner`: the scanner client against an
  independent in-process daemon, including errors, malformed answers, a
  signature reload, a timeout and an absent scanner.
- `tests/OpenEtrm.Api.Checks --document-scanner-live`: the client against the
  published engine image (ClamAV 1.5.5) in a local container: a clean PDF, the
  harmless industry test file reported as a detection, and an 8 MiB file.
- `tools/check_document_register_api.py` (`tools/run_preview.py --check
  --document-register-check`): through the API with the stand-in, an upload
  stored only after a clean scan, a recorded detection, a scanner outage and a
  retry after it, the register, details and download, a second filing naming
  the first, a file stored before the gate, and the 8 MiB bound.
- `tests/browser/document-register-flow.mjs`, run by
  `tools/record_feature_video.py --flow document-register` in an owned browser:
  the register lists agreement files; a term sheet is filed, opens and shows
  its scan; identifiers stay inside the audit disclosure; a withdrawn document
  leaves the default list and returns when asked for. A recording was produced
  locally; the Feature video workflow run of the branch is the published evidence.
- `tools/check_bilateral_desk.py` with the agreement upload behind the gate.
- R1b: `tests/OpenEtrm.Api.Checks --office-files` (ordinary documents and
  workbooks admitted with and without data descriptors; each refusal rule; the
  disguises an independent review got past the first version; container
  cases); the office cases of `tools/check_document_register.py` and
  `tools/check_document_register_api.py`.
- R1b, not kept in the repository: an independent adversarial review executed
  about ninety crafted files and a fuzzer against the first version of the
  validator; after the rework every one of its attack files is refused and its
  ordinary files are admitted. Its second pass, about a million further fuzzed
  inputs and new constructions against the rework, found no admitted file with
  fetching content and no exception other than a refusal; its remaining finding,
  memory use, led to the per-part and depth bounds, which it has not re-measured. Documents and workbooks saved by LibreOffice,
  including a round trip of a workbook with a chart and comments, and files
  written by two open-source libraries, were admitted.

Not run: the full verification suite (`tools/check_all.py`), the complete
browser acceptance suite with this flow in place, and the web unit tests.

## Remaining limitations

- One independent adversarial review of the code ran on 2026-12-17. Its blocker
  (a correction could drop links the editor cannot see) and its findings on
  scanning before authorization, replay behind the scanner, statuses and
  messages, the restated-head and same-fact rules, the unacknowledged download,
  agent-recorded scans and the hosted scanner setting are fixed. The fixes have
  not been reviewed again.
- Known and not fixed: the scan of a file stored before the gate runs inside
  its database transaction and can hold a connection for up to 30 seconds; the
  list's sort key is a document's latest revision time, so a reader paging
  while a revision is filed can miss that row; the list evaluates visibility
  for every revision in the workspace on each page; the scanner service has no
  container hardening or health check and its update network is not restricted
  to the signature feed; correcting links has no screen.
- Not yet covered by a check: a read at a historical knowledge cutoff or
  business time; refusal of an agent principal and a scheduled run; a link
  withheld from a reader; concurrent filings and bookings; a document filed
  against an agreement that takes effect later.
- The browser flow covers filing and withdrawing a term sheet only. Replacing
  a file, correcting details, links, downloads, confirmation files and the
  refusal messages have not been exercised in a browser. The filter form's
  layout and a truncated "Filed" column need attention.
- The entry points from an agreement, a confirmation and a counterparty are
  not built; the page is reached from the Trading group only.
- No benchmark of store size, backup and restore time, or booking latency
  during uploads has been run.
- The `scanner` service in `deploy/compose.yaml` has not been deployed through
  the release tooling; only the image and the client were exercised.
- A trade is shown by its product and execution time. A trade without a
  bilateral admission cannot be linked.
- The download record is not in the access administrator's export.
