# Historical trade migration import

Status: proposed (D596). Nothing here is implemented. It records the design
chosen with the owner so the schema work can be reviewed before it is written.

## Why

A firm adopting the platform has to bring over its open book. Booking stamps
the trader, trade date and execution time on the server when a trade is
booked (D129), so a trade executed months ago would show today's execution and
the booking user as its trader. A migration import keeps the source system's
facts, marked as imported, beside the server's own record of who imported the
trade and when.

## Scope of the first increment

Futures only. A futures contract is a leaf instrument without Sides (D110), so
one row is one trade with one exact contract, signed lots and an execution price.
Swaps, options and physical products follow, each on its own booking contract.

Open positions only. A row whose contract expired before the import's business
instant is refused, because a settled holding needs its settlement history and
variation-margin state, not a forward booking.

## File

Format `historical_futures_migration_v1`, one row per trade:

| Column | Meaning |
| --- | --- |
| `source_trade_id` | The trade's identity in the source system, unique per source system. |
| `book` | Book code, resolved to one exact book. |
| `curve` | Futures curve code. |
| `delivery_from`, `delivery_to` | The contract's delivery period, resolving to one contract. |
| `lots` | Signed exact lots. |
| `execution_price` | Exact price in the contract's quote. |
| `executed_at` | Source execution instant, UTC, ending in `Z`. |
| `trade_date` | Source trade date. |
| `trader` | The source system's trader label, kept as text. |
| `legal_entity`, `counterparty` | Party codes, resolved to exact versions at `executed_at`. |
| `clearing_broker`, `executing_broker`, `position_effect` | Optional. A blank cell is no broker, as on the ticket. |

The import body names the source system, the evidence and the certified
working context, as the curve import does (D595). Every row is checked and
reported by file line. Review previews; record books the whole file in one
transaction or nothing.

## Facts kept

- Economic effective time is the source `executed_at`, so valuation and P&L
  start where the source says the position started.
- Knowledge time is the import's commit. A historical view known before the
  import does not show the trade, and no earlier knowledge view is rewritten.
- `trading.booking_facts` keeps the importing member and the import time under a
  new implementation, `migrated_source_v1`. The booker foreign key to a workspace
  member therefore still holds.
- A new immutable table keeps the source facts: source system, source trade id,
  source trader label, source execution instant and trade date, import operation
  and evidence. It is keyed by catalog, source system and source trade id.
- Blotter and ticket reads show the source execution, trade date and trader with
  an Imported label, and the importing member separately.

## Idempotency and corrections

Importing the same source trade with the same values returns the existing trade
(D238). A different value for the same source trade is refused with
`trade_migration_conflict`. Corrections after import are ordinary amendments.

## Size of the opening book

An earlier draft named a blocker here: a futures booking was refused once the
workspace held 256 trades. D534 raised that ceiling to 100,000, and the
[large-book benchmark](large-book-benchmark.md) measures the trade list and risk
on growing books. The import itself is still unmeasured: it books a whole file in
one transaction, so its size limit has to come from its own measurement.

## Verification needed

Native PostgreSQL 19 checks of the new writer, facts table and historical cuts;
a populated-upgrade check; HTTP checks of review and record; and independent
adversarial review, because the change touches temporal behavior and certified
booking history.
