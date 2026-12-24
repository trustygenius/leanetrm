# PJM generation positions and interval facts

A generating unit can sell energy in the day-ahead market and deliver a different
amount in real time. One standing position represents the whole unit over a
half-open range of PJM operating dates. Positive cash is receivable.

The calculation, fact APIs, blotter, portfolio valuation and risk are implemented
on this branch. Settlement determinations, adjustments, accounting, fuel and
operator charges remain separate work. Energy revenue excludes operator charges.

## Settlement calculation

For each hourly award the day-ahead Side values awarded MWh at the node's total
day-ahead LMP. The deviation Side allocates the MW uniformly by elapsed time
within that hour. It values each five-minute reading less its share of the award
at that interval's physical real-time LMP. For example, 500 MW awarded for an
hour at 50 and 400 MWh delivered at a constant 80 give 25,000 less 8,000, or
17,000. A changing price requires multiplying each deviation separately.
Energy, congestion and loss components explain the total price. They never
generate additional cash. Amounts sum exactly. Display rounds to two decimal
places with ties to even.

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
months are due. Until generation accounting is available, trading P&L refuses
a scope containing the position. A decline in unpaid revenue on the payment
date does not measure a trading loss.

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
energy specification. Each series binds to one position only.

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

## Verification

The managed power acceptance suite exercises the two Sides, cutoff refusals,
monthly payment boundaries, file validation and clock changes. The `ppa`
check group includes the isolated PostgreSQL 19 HTTP check for booking,
location conflicts, protected writes, corrections, withdrawals, retained
valuation, hub separation, payment dates, open price risk and scope refusals.
