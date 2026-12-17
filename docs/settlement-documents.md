# Counterparty documents

D523 implements the first slice of Phase B of the [counterparty statements
design](superpowers/specs/2026-12-02-counterparty-statements-design.md) (P46) for
physical gas. It builds on the [settlement terms and statement read](settlement-statements.md)
(D515) and adds:

- **Document series**: our legal entity's gapless numbering formats.
- **Billing details**: the address, contact and tax registration each party prints.
- **Remittance instructions** (D603): the payment lines our legal entity prints for
  one currency, proposed by one person and approved by another.
- **Issuing**: the numbered invoice or net statement that a statement names next,
  previewed, reviewed and issued exactly as reviewed.
- **The document read**: every document of a delivery month, exactly as issued, with
  a printable page.

A document records which issued gas trade bills it covers. It creates no payable,
moves no payment and changes no determination, bill or valuation. The full credit
note and replacement, and dispatch evidence are later slices of Phase B.

## Document series

A series numbers one legal entity's counterparty documents. It holds:

| Field | Values | Meaning |
| --- | --- | --- |
| `code` | `^[a-z][a-z0-9_]{0,47}$` | Permanent and unique in the catalog. |
| `legalEntityId` | A visible legal entity | The entity whose documents the series numbers. The entity's current revision is pinned as evidence. |
| `prefix` | `^[A-Z0-9/-]{0,16}$`, may be empty | Printed before the number. |
| `width` | 1 to 12 | The number is zero-padded to this width. |
| `firstNumber` | 1 or more, fitting the width | The number of the series' first document. |
| `clock` | One sealed, visible published clock capture | Dates the series' documents. |

**Immutable.** A series never changes. Stating an existing code again with the same
format returns that series; a different format under the same code is refused with
`settlement_series_conflict` (HTTP 409). A changed format is a new series.

**Numbering.** The next number is the largest issued number of the series plus one,
or the first number. It is taken inside the issuing transaction under the billing
lock, so a rolled-back issue consumes nothing and numbers stay consecutive. A series
whose next number would not fit its width is refused with `settlement_series_exhausted`.

**Chronology.** A document's date is the local date of its effective time under the
series' clock capture. An issue dated earlier than the series' latest document is
refused with `settlement_document_date_out_of_order`. A capture's coverage includes
its end instant, as the statement read's clock does; a business time outside it is
refused with `settlement_clock_coverage`.

`POST /api/desk/document-series` takes `{operationId, record}` and needs
`ManageDocumentSeries` on working data. A retried operation returns its first
outcome; the same operation with another record is refused with
`desk_request_conflict`. `POST /api/desk/document-series/read` lists the series
with the legal entities and published clocks a new series may name. It needs
`ReadTradeParties` and offers editing only on working data.

## Billing details

Billing details are revisioned per party, one record for our legal entities and one
for counterparties. Each revision holds:

- an effective instant;
- 1 to 6 address lines, each 1 to 100 trimmed characters;
- a two-letter upper-case country code;
- an invoice contact of 1 to 200 characters;
- an optional tax registration of 1 to 100 characters, printed only. An absent
  registration is stated as `null`, never as an empty string.

Each revision pins the party's current revision as evidence.

**Saving.** `POST /api/desk/billing-details` takes `{operationId, record}` with
`partyKind` (`legal_entity` or `counterparty`), `partyId` and `expectedRevision`,
and needs `ManageBillingDetails` on working data.

- A retried operation returns its first outcome; the same operation with another
  record is refused with `desk_request_conflict`.
- Details identical to the party's current head return that head.
- Any other save is a new revision against `expectedRevision` (0 for the first). A
  stale expected revision is refused with `desk_stale`.
- The refusals are `settlement_billing_details_input` and
  `settlement_billing_details_party`.

**Which revision prints.** A document prints the revision with the latest effective
instant at or before the document's effective time, then the highest revision,
among those known to the issue's context. A revision recorded later, even one
backdated before an issued document, changes nothing on that document. If either
party has no revision in force, issuing is refused with
`settlement_billing_details_required`.

`POST /api/desk/billing-details/read` lists every revision with the legal entities
and counterparties that may be named. It needs `ReadTradeParties` and offers editing
only on working data.

## Remittance instructions

Remittance instructions are the bank or payment lines a legal entity prints on its
documents in one currency. Redirecting payment by changing them is a common invoice
fraud, so a revision prints only after a second person approves it (D603, design
policy 6).

**Record.** Revisions are keyed by legal entity, reference catalog and currency code.
Each revision holds:

- an effective instant;
- 1 to 8 printed lines, each 1 to 100 trimmed characters without control
  characters or invisible and direction-changing ones (such as zero-width spaces
  and direction overrides), so a line prints as the approver read it;
- evidence of 1 to 500 characters, such as the letter the instructions come from;
- the proposer, and as evidence the legal entity's current revision and the exact
  currency revision it was proposed under.

**Proposing.** `POST /api/desk/remittance-instructions` takes `{operationId,
record}` with `legalEntityId`, `currency` (`catalogId`, `revisionId`, `code`),
`effectiveAt`, `lines`, `evidence` and `expectedRevision`. It needs
`ManageRemittanceDetails` on working data.

- A retried operation returns its first outcome; the same operation with another
  record is refused with `desk_request_conflict`.
- Instructions identical to the key's current head return that head with its state,
  unless the head was rejected.
- Any other proposal is a new revision against `expectedRevision` (0 for the first),
  in state `pending`. A stale expected revision is refused with `desk_stale`.
- While the head awaits its decision, another proposal for the key is refused with
  `settlement_remittance_pending` (HTTP 409).
- The other refusals are `settlement_remittance_input`,
  `settlement_remittance_currency` (not a currency of a sealed, visible reference
  version the proposer may read) and `settlement_remittance_entity`.

**Deciding.** `POST /api/desk/remittance-instructions/decision` takes `{operationId,
record}` with `proposalId`, `outcome` (`approved` or `rejected`) and `evidence`, and
needs `ManageRemittanceDetails` on working data. A proposal is decided once.

- Only a person other than the proposer approves
  (`settlement_remittance_second_person`). The proposer may reject their own
  proposal, which withdraws it.
- The same decision stated again returns it; a different decision on a decided
  proposal is refused with `settlement_remittance_decided` (HTTP 409).
- A database trigger refuses a self-approval, or a decision by anyone but a human,
  however the row is written.

**Human requests only.** Proposing and deciding are refused (HTTP 403) to an agent's
delegated request and to scheduled runs: the request must be a human's own, outside a
pilot run. The directory offers no editing to either.

**Which revision prints.** A document prints the approved revision of its legal
entity, reference catalog and currency code with the latest effective instant at or
before the document's effective time, then the highest revision, among the
revisions and approvals known to the issue's context. A pending or rejected
revision never prints, and nothing falls back to another currency or an unapproved
revision. If none is in force, issuing is refused with
`settlement_remittance_required`. An approval recorded later, even of a revision
backdated before an issued document, changes nothing on that document; between a
preview and its issue it makes the review stale.

Because the latest effective instant wins, an approved revision takes effect only from
its own effective instant onwards for as long as no later-effective approved revision
exists. A correction of an approved revision must therefore be effective at or after
it: a correction backdated before it prints only on documents dated before the
revision it was meant to correct.

`POST /api/desk/remittance-instructions/read` lists every revision with its state,
who proposed and decided it, `inForce` (the approved revision a document issued now
would print for its legal entity and currency: the latest effective at or before the
current instant, then the highest revision), and, for the reader, `proposedByMe`,
`canApprove` and `canReject`, with the legal entities and currencies a proposal may name. It needs
`ReadTradeParties` and offers editing only to a human with `ManageRemittanceDetails`
on working data.

## Which document comes next

The statement read now names each scope's documents and the next one to issue.

**Kinds.** The governing terms' procedure decides who documents the month:

| Procedure | Our document | What it covers |
| --- | --- | --- |
| `gross_each_payee_invoices_v1` | `invoice` | Receive-direction lines only. Pay-direction lines are the counterparty's invoice to us. |
| `net_we_issue_v1` | `net_statement` | Both directions, with a net per due row. |
| `net_counterparty_issues_v1` | None | The counterparty issues; a preview is refused with `settlement_document_procedure`. |

**Ordinals.** Documents are kept per agreement, delivery month, exact currency
revision and kind.

- Ordinal 1 is the original. It needs every trade of the agreement to hold its issued
  monthly bill; otherwise it is refused with `settlement_statement_incomplete`.
- Each later ordinal is an adjustment that names its predecessor. It covers every
  in-scope gas bill direction that no document covers yet: an adjustment note, or the
  monthly bill of a trade booked or backdated into the month after the original.
- A gas bill's direction is on at most one document, with all its due instants.

**Labels.** An invoice-kind document is labelled `invoice` when its receive total is
positive, `credit_note` when negative and `nil_statement` when zero. A net statement
is always labelled `net_statement`; the sign of its net states who pays.

**Statement states.** D515's states gain two:

| State | Meaning |
| --- | --- |
| `refused` | The statement cannot be stated. `refusal` names why. |
| `incomplete` | Some trade of the agreement has no issued monthly bill for the month. |
| `ready` | Every trade holds its monthly bill and no document is issued yet. `next` is empty when we issue nothing: the counterparty issues, or a gross month has only lines we pay. |
| `documented` | Documents are issued and nothing remains to document. |
| `adjustment_due` | Documents are issued and some line is not on one. |

**Statement refusals.** Two refusals join D515's order:
`agreement_unresolved`, `bill_spans_agreements`, `settlement_terms_required`,
`settlement_statement_later_document`, `settlement_terms_changed_after_issue`,
`currency_revision_mismatch`, `settlement_clock_coverage`.

- `settlement_statement_later_document`: a document of the month takes effect after
  the read's business time. The read cannot state the month without it.
- `settlement_terms_changed_after_issue`: the governing terms differ from those of
  the month's issued documents in procedure, scope policy, products, due grouping,
  clock or tax treatment. Re-stating the same election as a new revision is allowed.

Each statement also returns:

- `documents`: the scope's issued documents the view sees, each with its number,
  kind, label, ordinal, predecessor, currency, date, late flag and totals;
- each line's `documentNumber`, or `null` while no document covers it;
- `next`: one entry per currency with lines to document, naming the kind, ordinal,
  predecessor and any refusal;
- `canIssue`: whether the reader may issue an unrefused next document now, on working
  data with `IssueSettlementDocuments`.

## Preview and issue

**Preview.** `POST /api/settlements/documents/preview` takes `{context, month,
legalEntityId, counterpartyId, agreementCode, currency, seriesId}` and records
nothing. It reads working data only (`historical_read_only` otherwise) and needs
`ReadSettlementStatements` and `ReadTradeParties` beside the trade read, rechecked
before the result is published.

- The statement read is assessed first. A refused statement, a currency the
  statement names no next document for, or a refused next entry is refused with that
  reason.
- The database then assembles the document from the facts the context knows and
  checks it is the one the statement named.
- The result is the document's canonical model, the number the series would
  allocate (`nextNumber`, not reserved), the `contentDigest` and a `previewHash`.

**The digest** covers everything the document prints or is governed by:

- the kind, the agreement revision, the month and the exact currency revision;
- the governing terms revision and the series;
- the document date;
- both parties' revisions and the billing details revisions it prints;
- the remittance instructions revision it prints;
- the set of bill directions covered;
- the payments listed as not included, each with the code and reason it prints.

Covered bills are immutable, so their lines, amounts and due rows follow from that
set and the terms. The **preview hash** binds the request, the working context and
business time, the next kind, ordinal and predecessor, and the digest.

**Issue.** `POST /api/settlements/documents/issue` takes `{preview, operationId,
previewHash, contentDigest, expectedPreviousId, evidence}`. It needs
`IssueSettlementDocuments`, with the reader permissions, on working data, and is
refused to scheduled runs. `expectedPreviousId` is required, `null` for an original.
Evidence is 1 to 500 characters.

1. Under the billing lock, a retry of the operation returns its first outcome. The
   same operation with another request is refused with `settlement_document_conflict`.
2. A new operation by the same person over an identical request returns that
   request's document. A new operation over a document already issued after
   `expectedPreviousId` returns it when its digest, evidence and series match, and
   is refused with `settlement_document_conflict` otherwise. No number is allocated.
3. Otherwise the preview is prepared again under a context pinned for the operation.
   A changed hash or digest is refused with `settlement_document_stale_preview`; a
   different predecessor with `settlement_document_conflict`.
4. The database assembles the document once more under that context, requires the
   reviewed digest and predecessor, allocates the number and inserts the document.

The document's effective time is the working business time and its knowledge time is
the issue's publication. A deferred conservation check rejects any document that is
not consistent with what it covers and pins (`settlement_document_integrity`): each
covered bill direction's lines must equal that bill's determinations per due instant
in the document's currency; due groups, due rows, totals, label, late flag, kind,
display number and document date must follow from those lines, the terms and the
series; the predecessor must be the previous ordinal; a new document must be layout
`counterparty_document_layout_v2` and print approved remittance instructions of its
own legal entity and currency, in force at its effective time and approved before it
was published; and the digest must be that of its pinned references. Which bills a document covers, whether an original is
complete and which number it takes are decided by the issue under the billing lock;
the check does not repeat them.

**Late issue.** A document carrying a line already due at its effective time is
allowed and flagged `issuedAfterDue`.

Conflicts and stale previews return HTTP 409; the other refusals return 422.

## Document read

`POST /api/settlements/documents/read` takes `{context, month, legalEntityId,
counterpartyId}`, with both party filters optional, and needs the preview's
permissions. It returns the month's documents visible at the selected business time
and knowledge cutoff, exactly as issued, and `later`: the agreements whose known
documents take effect after that business time. A document's model carries its
number, label, kind, ordinal and predecessor, document date, the late flag, both
parties with the billing details revisions it printed, the remittance instructions
it printed (`remittance`: id, revision, effective time and lines), the agreement,
currency, terms and series, its lines, due rows, totals and the payments not
included, the layout version, digest and evidence.

**Layout versions.** Documents issued since migrations 0545–0546 are
`counterparty_document_layout_v2` and print remittance instructions. Documents issued
before it keep `counterparty_document_layout_v1`, their recorded digest and no
remittance (`remittance` is `null`). They are retained evidence and are never
converted; the read returns them exactly as issued. No layout v1 document is
issued any more. The read is bounded to 500 documents
(`settlement_document_limit`).

## Screens

**Settlements → Statements.** Opening a statement also shows its documents and
each line's document number. Where the backend names a next document and the reader
may issue, the details offer, for each currency:

- a series choice, from the legal entity's series, that starts empty;
- **Preview**, which shows the document laid out as it would print, with the number
  the series would allocate;
- an evidence field and **Issue**. Issue sends exactly what was previewed. A retry
  keeps its operation, so an interrupted issue receives its first outcome.

**Settlements → Documents** lists a chosen month's documents in the shared filterable
table: number, label, date, counterparty, agreement, currency, totals, sequence and
timing. No month is assumed. Opening a document lays it out from its model under
its recorded layout (layout 1 or layout 2) with its evidence and digest; a layout 2
document prints its **Payment instructions**. **Print** prints that document alone.
The page computes no amount and adds nothing to the model.

**Reference Data → Parties** gains three cards. **Document series** lists the series
and, for `ManageDocumentSeries`, creates one; every field starts empty. **Billing
details** lists every revision and, for `ManageBillingDetails`, records the next
revision of the chosen party against its current head. A blank tax registration is
sent as none. **Remittance instructions** lists every revision with its state, whether it is
**In force** now, its proposer and its decider, so a backdated correction that does
not print shows no flag; for `ManageRemittanceDetails` it proposes the next revision
of the chosen legal entity and currency against its current head, every field
starting empty. Opening a pending revision shows its printed lines and evidence and,
with decision evidence, offers **Approve** to another person and **Reject** to them
or **Withdraw** to its proposer. A retried decision keeps its operation.

## Authority

Migration 0474 adds `IssueSettlementDocuments`, `ManageDocumentSeries` and
`ManageBillingDetails`.

- `settlement_officer` gains `IssueSettlementDocuments`.
- A new opt-in `settlement_administrator` role holds `ManageDocumentSeries`,
  `ManageBillingDetails`, `ReadSettlementStatements` and the human trade-reader
  prerequisites: `ReadMarketData`, `ReadTrades`, `ReadTradeParties`, `ReadPhysical`,
  `ReadRecInventory` and `ReadGasOwnedHoldings`.
- No existing principal receives the new role.
- Every operation rechecks current authority before publishing its result. Historical
  reads use the selected business time and knowledge cutoff and never restore old
  permissions.
- Migration 0545 adds `ManageRemittanceDetails` (D603) in a new opt-in
  `remittance_administrator` role with the same human trade-reader prerequisites. No
  principal receives it, and no other role holds the permission. Two people need
  it before documents can be issued: one proposes, the other approves.
- None of these operations is in the assistant's catalog. The design keeps
  remittance instructions out of every assistant read; a document read added to the
  catalog must omit them.

## Departures from the design, decided while building

The [design](superpowers/specs/2026-12-02-counterparty-statements-design.md) has been
updated to match.

- **A series dates by an exact published clock capture**, not an IANA zone name, as
  the terms' due grouping already does.
- **One governing terms revision per document.** Terms take effect by delivery month
  (D515), so a document pins one revision rather than a terms table.
- **A net statement keeps its label** whatever its sign; only invoice-kind documents
  become credit notes or nil statements.
- **Refusal codes keep their operation's prefix**, for example
  `settlement_statement_incomplete` and `settlement_document_stale_preview`.
- **The preview names the series**, so the reviewed number format and document date
  are those issued.
- **Previews read working data only.** A preview reviews an issue, and an issue is on
  working data.
- **Remittance instructions are their own record per legal entity and currency**
  (D603, owner's choice), not part of the legal entity's billing details, so an
  entity paid in two currencies prints the account for each. Their absence is refused
  with `settlement_remittance_required`, not `billing_details_required`.
- **Bill coverage is unique outright.** Without the full credit note, no document
  stops being current, so `(bill, direction)` is unique across all documents.

## Remaining work

- **Phase B, later slices:** the full credit note and replacement (which must relax the outright coverage
  uniqueness to current documents), and dispatch evidence.
- **Remittance instructions:**
  - The refusal of agents' delegated requests and scheduled runs is enforced in the
    database and checked there, not through the HTTP routes: these operations are not
    in the assistant's catalog, so no agent request reaches them over HTTP. The check
    calls both operations in an agent's delegated context that holds the permission,
    and in a human's context recorded as a scheduled run's, and writes a decision
    directly for an agent and a service account. A scheduled run's context holds only
    a run's fixed permissions, so it is denied before the human-request rule; that
    rule's own scheduled-run clause is not exercised separately.
  - No populated upgrade check runs across migrations 0545–0546. They convert nothing;
    a layout v1 document issued before it is read with no remittance, which only
    the browser fixtures exercise.
  - The design's dual review is the only control. There is no call-back workflow or
    notification to the counterparty when instructions change.
- **Later phases:** statement of account, cash application, received invoices and
  disputes, and other products.
- **Assistant:** statement and document reads are not yet in the operation catalog.
- **Document dates follow the working business time.** As the design states, a
  document's effective time, date and late flag are those of the working business time
  it is issued at. Nothing compares that time with the wall clock, so an officer who
  selects an earlier working business time issues a document dated then; only the
  series' date order and the clock's coverage bound it. Whether to bound it further is
  an open policy question.
- **Scale:** no benchmark has been run. The statement read assesses each candidate
  trade separately, up to 256 trades, and each document is assembled from the
  month's visible bills.
