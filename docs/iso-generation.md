# PJM generation positions and interval facts

A generating unit can sell energy in the day-ahead market and deliver a different
amount in real time. One standing position represents the whole unit over a
half-open range of PJM operating dates. Positive cash is receivable.

The calculation, fact APIs, blotter, portfolio valuation and risk are implemented
on this branch, along with daily determinations and a monthly settlement read.
Trading P&L reconciles determined energy cash and separately lists reported
uplift and make-whole amounts. A thermal position can also report physical fuel coverage.

## Settlement calculation

For each hourly award the day-ahead Side values awarded MWh at the node's total
day-ahead LMP. The deviation Side allocates the MW uniformly by elapsed time
within that hour. It values each five-minute reading less its share of the award
at that interval's physical real-time LMP. For example, 500 MW awarded for an
hour at 50 and 400 MWh delivered at a constant 80 give 25,000 less 8,000, or
17,000. A changing price requires multiplying each deviation separately.
Energy, congestion and loss components explain the total price. They never
generate additional cash. Amounts sum exactly. The settlement page shows
exact amounts, including fractions. The Side's optional display amount rounds
to two decimal places with ties to even.

The PJM clock produces 23, 24 or 25 hours and 276, 288 or 300 readings. A
missing award leaves a delivered interval with a gap. An explicit zero award
puts all actual output in the deviation. An instruction sets expected output
in place of the award, and recorded availability caps that expectation.
An instruction alone cannot fill a missing award. A missing real-time price
after delivery always leaves a gap. Pending readings either leave a gap or use
expected output until the meter deadline, according to the booked policy.
A late reading replaces the estimate or resolves the missing quantity at its
own knowledge time.

The calculation reports individual gaps for any loaded day. Present value
requires complete unpaid months. Each Side discounts one amount per month.
A month leaves present value at UTC midnight on its contractual payment date.
The payment boundary must follow or equal the last delivery instant. The
day-ahead release rule tests price eligibility only after knowledge selection.
Even after delivery, a price recorded after the cutoff is unavailable to that
valuation. The forward mark applies only to nonzero open deviation.

## Portfolio and risk

The blotter shows **Unpaid generation revenue** for one whole position.
Portfolio valuation uses the same two Sides, with an explicit discount factor
of one. The payment date removes that month's revenue even if there is an
unresolved gap in the month. The position stays visible at zero once all
months are due. Trading P&L checks the determination of each due day
independently of this remaining value.

The selected knowledge context fixes the trade, its four series and the price
publications. The read uses one hourly day-ahead source and one native
five-minute real-time source at the exact settlement node. Multiple visible
sources for a role are ambiguous. A correction uses the highest provider
revision visible at the cutoff, with all four price components from one batch.
A hedge at a hub contributes through its own trade.

For an open interval, price expected output less the award at the booked
operating day's mark. For example, an hour awarded at 500 MW and 50 earns
25,000. With available output zero and a mark of 100 the deviation is
−50,000. A unit increase in that mark lowers value by 500. After the interval
ends, native real-time observations replace the forward price. A missing
required fact or price leaves the holding unvalued in the blotter. Valuation
and risk refuse the affected scope with `iso_generation_gap`, identifying the
resource, Side, interval and reason. Selecting other trades remains possible.

## Booking

Use the current workspace and an explicit snapshot. Define each interval
series first with `POST /api/interval-series/define` and market definition
authority. Use the exact sealed PJM clock, reference revision and power or
energy specification. Each series binds to one position only and must be
empty when the position is booked. A series that already holds readings is
refused with 409 `iso_generation_series_conflict`, because those readings have
no generation receipt. Positions booked before migration `0570` keep their
series and readings.

| Booking field | Series kind | Step | Unit |
| --- | --- | --- | --- |
| `awardSeries` | `da_award_power` | 60 minutes | MW |
| `instructionSeries` | `rt_dispatch_power` | 5 minutes | MW |
| `availableSeries` | `available_power` | 5 minutes | MW |
| `meterSeries` | `metered_energy` | 5 minutes | MWh |

`POST /api/iso/generation/book` requires trade reading and booking authority.
Supply a request ID, snapshot, market definition revision, ISO reference
catalog and revision, market `pjm`, settlement node, generator account, book,
trade date and exact legal entity and counterparty versions. Supply the
resource location code, operator resource identifier, inclusive delivery start,
exclusive end and quantity `"1"`. The market power specification identifies
the unit holding. Its quantity cannot scale an award. The resource and operator
identifier cannot have overlapping participation terms. A PPA asset and a
generation position cannot claim the same location in a reference catalog,
including across reference revisions, in either booking order.

Choose all policies explicitly. The executable request in
[the HTTP check](../tools/check_iso_generation_http.py) shows the field names.

- Settlement uses `iso_energy_two_settlement_v1`, measure `total_lmp`,
  `da_award_flat_within_interval_v1` and `native_interval_meter_v1`.
- Give the monthly payment rule, including the payment calendar code when
  business days or a date adjustment require one. The actual rule specifies
  anchor, offset minutes and either `interval_actual_due_v1` or
  `pjm_da_normal_release_replay_v1`.
- Give a `meter_due_v1` deadline in minutes after the interval and choose
  `net_output_nonnegative_v1` or `signed_net_output_v1`. A signed meter can
  record station draw. All MW facts are nonnegative.
- Choose `instruction_else_award_capped_by_available_v1` and either
  `gap_until_actual_v1` or `estimate_until_meter_deadline_v1`.
- Supply a curve code with `operating_day_contract_v1`, or a null mark with
  `none`. The calculation needs one compatible live dated contract for an open
  deviation that requires a mark.

## Recording and replay

`POST /api/iso/generation/record` requires trade read and amendment authority
and observation import authority. Give a request ID, trade ID, operating date,
reason and one kind (`award`, `instruction`, `available` or `meter`). Supply one
of the following forms.

- `intervals` is a nonempty list of UTC starts and exact decimal string values.
  Each entry covers one native interval. Explicit null withdraws the entry.
- For awards, `notCleared` set to true records zero at every hour of the day.
- For awards, supply `operatorReference` and a UTF-8 CSV string in `document`
  of at most 1,000,000 bytes. Use the literal header `start,occurrence,mw`,
  then one ordered row per market hour. Use an ISO timestamp with an explicit
  offset. Occurrence is 1 except for the second copy of a repeated hour, which
  is 2. Extra columns, quoting and partial files are refused.

The first outcome belongs to the actor, catalog, request ID and original payload.
Retry with the same body. A new request writes only changed intervals in one
revision. A no-change receipt keeps the revision found at comparison, even
after a later correction. Files retain their SHA-256 and operator reference on
the receipt and in the reason of any new revision. After booking, use the
generation route for all four series. A direct revision through
`POST /api/interval-series/revise` fails with 409 `iso_generation_series_conflict`.
The database checks for the matching generation receipt at commit. Unbound
series retain the ordinary catalog import workflow.

`POST /api/iso/generation/read` requires trade and market read authority. Give
`tradeId`, `operatingDate` and a UTC `knownAt`. Each five-minute row gives
award, instruction, availability and expected MW, metered MWh, instructed
energy less metered MWh, and source identities, revisions and knowledge
instants. A withdrawn source keeps its revision. The read uses the same
cutoff for the booking and all four series. It returns quantities only.

## Commitments and fuel coverage

Use working data for these POST routes under
`/api/iso/generation/`. The fuel routes require physical, market and trade
read authority. Writes also require trade amendment and observation import.

1. Use `bind-burn` with `requestId`, `tradeId`, `profileId` and `burnSeries`.
   Choose the thermal desk profile for the resource on the booked definition.
   Its facility version must cover participation. Define an empty 60-minute
   `metered_energy` series on the PJM clock and exact reference revision,
   in the plant's fuel units. Each position and series can be bound once.
   Existing positions retain their four original series.
2. Use `record-burn` with the interval form of `record`, kind `burn`, on a
   PJM operating date. Each nonnegative reading is energy for one elapsed
   hour. Use null to withdraw it. The same first-outcome, correction and
   direct-write protections apply as for generation.
3. Use `fuel-coverage` with `tradeId`, `gasDay`, UTC `effectiveAt` and
   `knownAt`, and an explicit array of `obligationIds` (empty for no
   supply). Choose up to 256 distinct physical receipts that govern the
   requested day on the profile's fuel assignment. Only the selected
   purchases count.
   The comparison does not reserve a purchase for a resource.

The flow day starts at 09:00 on the published America/Chicago clock. It
can span two PJM dates. For example, a January day awarded at 500 MW and
a consumption heat rate of 7 MMBtu/MWh implies 35,000 MMBtu on the preceding
gas day and 49,000 MMBtu on the current one. This commitment omits start and
no-load charges. The five-minute view shows award and availability with
their revisions, remaining MW and unavailable awarded MW. Either missing
input leaves both differences unknown.

Check `awardCoverage` before using totals. Its posted and participating
hours distinguish incomplete future commitments from explicit zero awards.
Only posted awards enter the figures. An ended five-minute interval without
an award refuses the read. `coversWholeGasDay` separately describes the
participation window. Positive `openFuel` means short against confirmations.
Schedules must respect their own confirmations. Partial schedules leave the
cut and supported energy unknown. A fall from 49,000 confirmed to 35,000
scheduled supports 5,000 MWh at 7, leaving 2,000 MWh short of a 7,000 MWh
award. The desk selects the affected hours by recording availability.

For each obligation, gas day and quantity kind, revision numbers increase
and effective and knowledge times must each be nondecreasing. The highest
revision visible at both instants replaces the entire day's quantity,
including withdrawals. There is no intraday gas flow profile. A live
allocation requires a live confirmation on the same obligation. An incomplete
set of allocations leaves the allocated total unknown. An allocation above
its confirmation remains a measured fact. The read lists that obligation
in `aboveConfirmation` without clipping its quantity. Each source head
includes its status, revision and both instants.

Burn uses the latest reading per hour known at the cutoff, including the
effect of withdrawals. Only hours ended by the effective instant contribute.
Missing hours leave actual burn unknown. Burn less allocation requires a
whole participating gas day, complete readings and complete allocation.
A positive difference means excess consumption. The pipeline's reported
statement remains separate.

## Generation settlement

Open **ISO LMPs & auctions** and choose **Generation settlement**. Select a
position, then a PJM operating day. **Read month** loads the portion of that
calendar month in the participation term, including days already paid. Select
a day to inspect its native intervals and receipts. Expand **Hourly reconciliation**
to see each hour of the market clock, including both occurrences of a repeated
hour. Selecting a line shows the source revisions and the components of its
price. Interval starts use
your display time zone. The operating date always belongs to the PJM clock.

The month and each day show revenue for ended lines. Day-ahead plus deviation
equals realised plus estimated. A gap contributes no amount. Treat totals
with gaps as incomplete, even if the other leg has a price. The award total
counts the hourly quantity once. Each deviation line shows its share of the
award, the expected output and the reading, where available. Meter totals
count reported readings. Deviation totals count the quantities priced.
An open day can be inspected before it can be determined.

Choose a reference node to see settled basis. For each realised line multiply
the signed MWh by the settlement node price less the reference price, using
the matching market and native interval. Sum hourly awards and five-minute
deviations. Congestion and loss use the same quantities and their respective
price components. For example, 500 MWh at 48 against 50, with no deviation,
gives −1,000 of basis. Component differences of −1.50 for congestion and
−0.50 for loss explain −750 and −250. Missing comparison prices leave basis
incomplete. The choice never changes revenue, a receipt or its input digest.

**Determine** records the selected ended day using current inputs. An
**Inputs changed** day has a different input digest from its latest receipt.
A read alone leaves the chain unchanged. Select an earlier receipt to see
its own stored lines. **Show current inputs** returns to the month read.
If the month fails to refresh after a confirmed determination, the page keeps
the confirmed receipt visible. Use **Read month** to reload totals and history.

### Settlement API

The following routes are under `/api/iso/generation/`. Reads require market
and trade read authority. Determination also requires trade amendment
authority in working data.

| Method | Route | Inputs and result |
| --- | --- | --- |
| GET | `positions` | Visible units, trade references, books, nodes, terms and determination availability |
| POST | `settlement` | `tradeId`, `operatingDate` and optional `referenceNodeId`. Returns the month and day totals, selected day's hourly totals, native lines and receipt history, newest first |
| POST | `determine` | `requestId`, `tradeId` and `operatingDate`. Returns the complete receipt |
| POST | `receipt` | `tradeId`, `operatingDate` and positive `sequence`. Retrieves the original receipt without repricing |

In working data, settlement and determination accept optional UTC
`knownAt` and `valuationAt`. Knowledge defaults to the current certified
cutoff and valuation defaults to that cutoff. The trade date identifies the
booked market definition even when delivery extends beyond its effective
period. The operating day selects the delivery intervals. A retained read
uses its selected knowledge and business date. A determination requires that the day
has ended by both instants. The input SHA-256 covers the trade revision,
binding, operating day, Side versions and ordered native lines with their
source identities, states and gap reasons. The two instants are recorded
separately. Repeating a request ID with its original body replays the first
result even after a correction. A new request with the latest digest returns
the same receipt. For a different digest, neither instant can move backwards.
If a concurrent determination changed the predecessor, reload before retrying.

Each subsequent receipt lists changes to line states or amounts with the old
and new values, exact difference and the inputs that changed. Cash differences
use zero for an absent amount while the line retains its gap reason. A state
change alone can have zero difference. Changes to both price and quantity on
one line produce a single difference with both causes. A new provider revision
with identical prices changes the input digest. If all line states and amounts
are unchanged, the next receipt has no adjustments.

| From | To | Change |
| --- | --- | --- |
| Realised | Realised with a changed amount | Adjustment |
| Realised | Estimated or gap | Realised amount withdrawn |
| Estimated | Estimated with a changed amount | Estimate restated |
| Estimated | Realised | Estimate settled |
| Estimated | Gap | Estimate withdrawn |
| Gap | Estimated or realised | Gap resolved |

For the 17,000 example above, correcting one meter reading by +10 MWh at
80 adds 800. The new receipt totals 17,800. The original still reads 17,000.
The settlement read covers energy revenue only.

## Trading P&L

Choose the book or its generation positions in the Risk scope. In **Trading
P&L**, choose the prior and current dates. Use **As known at each endpoint**
to see the effect of corrections. **Restated at one cutoff** uses the same
knowledge for both valuations and both cash balances.

Each determined day without gaps has one energy allocation in the booked currency. Its identity
is the first determination ID. Its revision is the latest sequence visible
at the selected cutoff. The publication time of the receipt establishes when
the amount was known. Changing a meter reading alone leaves determined cash
unchanged. Publish the next determination to revise cash.

The booked payment rule applies to the calendar month of the PJM operating
day, including a partial month. A known determination is included in the
ledger before payment. It contributes to cash from UTC midnight on the
payment date, when the month leaves remaining value. If the latest visible
determination is absent or contains gaps on a due day, the report refuses
with `iso_generation_determination_required`, identifying the resource and
operating date. Resolve gaps and determine the day before running again.
An earlier complete receipt cannot replace a later one with gaps.

For example, a 30 November determination for 24,000 pays on 18 December
under a rule of 18 calendar days after month end. A later determination
adds 800. Each row below compares two dates with the stated knowledge.

| Comparison | Opening PV | Closing PV | Period cash | Prior cash adjustment | Economic P&L |
| --- | ---: | ---: | ---: | ---: | ---: |
| Before payment | 24,000 | 24,000 | 0 | 0 | 0 |
| Across payment, original receipt | 24,000 | 0 | 24,000 | 0 | 0 |
| After payment, correction learned in the period | 0 | 0 | 0 | 800 | 800 |
| Across payment, restated with the correction | 24,800 | 0 | 24,800 | 0 | 0 |

The settlement page classifies realised and estimated lines by delivery
and evidence. The P&L page reconciles changes in unpaid value with contractual
cash. A gap-free determination may include estimates under the booked meter
rule. Contractual cash does not establish that funds were received.

### Operator-supplied amounts

Use `POST /api/iso/generation/operator-amount` with trade read and amendment
authority in the current workspace. Supply `requestId`, `tradeId`,
`operatingDate`, `kind` (`uplift` or `make_whole`) and `amount` as an exact
signed decimal string in the position currency. Positive amounts are
receivable. Choose an ended day in the participation term. The route records
the operator's figure as received. It performs no charge estimation.

Each item has its own revision history for that position and day. The same
amount returns the current record. A different amount with a new request ID
appends a revision. Retrying an earlier request returns its original result.
The report uses the same monthly boundary as energy and shows each stated
amount, revision and change from opening. For example, uplift of 75 and a
make-whole charge of −10 show a separate change of 65. Revising uplift to
70 after payment shows a change of −5. These figures stay in native currency,
outside energy revenue, commissions, estimated amounts and economic P&L.
The generation instrument has no declared reporting-currency conversion
basis. Use the native results when translated P&L is unavailable.

## Verification

The managed power acceptance suite exercises the two Sides, cutoff refusals,
monthly payment boundaries, file validation and clock changes. The `ppa`
check group includes the isolated PostgreSQL 19 HTTP check for booking,
location conflicts, protected writes, corrections, withdrawals, retained
valuation, hub separation, payment dates, open price risk, scope refusals, exact
settlement reconciliation, basis, determination history, P&L corrections,
saved report replay and signed operator amounts. The P&L model and browser
checks cover separate presentation and offsetting items.
