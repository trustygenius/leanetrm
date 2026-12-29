# Saved operating rights, price hedges and REC inventory

D412 extends [operating facilities](operating-facilities.md) with saved trades,
ordinary retained Side valuation, a price hedge report and manually evidenced
certificate inventory. The implementation has separate native admission and
managed calculation contracts. A saved facility alone creates no trade.

The merged D551 hedge integration selects configured curve settings, with an
explicit factor override and reset action. The report shows effective native
bumps and retains their settings provenance. Gross operating, hedge and net
values continue to use the same shared scenario PV calculations. See
[curve risk settings](curve-risk-settings.md) for its qualification status.

## Explicit Side assembly (D417)

Status: the operating assembly and universal gas, cash and service Side
implementation pass bounded combined local qualification. The earlier power/REC
checkpoint below retains its own artifact identity; the final combined results
are recorded in [verification](verification.md#instrument-and-side-alignment-qualification-d417).

The optional preview `composition` selects `operating_side_composition_v2` while
legacy `valuation` is null. It explicitly states perspective, measure, currency,
complete-right quantity and discounting policy, then one to eight ordered
Sides. Each Side has a stable key, name, quantity source, coefficient,
`payment`/`delivery` kind, price and its own payment rule or explicit null for a
delivery. The legacy valuation request remains a separate unchanged version.
No price, direction or payment convention is inferred from resource kind, role
name or slot. Several Sides may price the same source with different terms.
The bounded complete-right profile admits coefficients `1` and `-1` and requires
at least one Side linked to a plan output. `horizon_right` supplies one literal
complete-right quantity, consumed once in the first native interval, for an
independently priced payment Side; delivery kind is refused for this source.
Its monthly payment uses the first operating month's end and the Side's explicit
payment rule. It is not a periodic capacity fee. A composition containing only
those payments is not admitted.

| Plan | Admitted quantity sources |
| --- | --- |
| Battery | `charging_energy`, `discharging_energy`, `grid_throughput` |
| Thermal toll | `energy_output`, `guaranteed_fuel`, `consumption_fuel` |
| Solar | `energy_output`, `payment_energy` |
| Whole-horizon payment | `horizon_right`, exactly once per selected Side |

Guaranteed and modeled consumption use distinct typed ports even when they have
the same native unit. Several Sides consuming one output do not create additional
physical production, fuel use or stored energy. Valuation is explicitly
undiscounted. Payment Sides use monthly, unadjusted calendar-day rules and
delivery Sides use native interval ends. Fixed and selected-contract flat
prices are available across resources. Thermal fuel also supports a dated
curve selected by gas day.

Every member is a concrete subclass of abstract `Side`, owns its complete
immutable schedule and implements Side PV. Shared fixed/floating mechanics may
be reused; the instrument combines only signed Side contributions. A retained
program is executed by its concrete Side. Common feasibility outputs supply
typed quantities to all members without invoking a Side or Instrument PV.

The GUI prepares this same explicit contract and invalidates review after
composition or context edits. Native saved-v2 admission validates each original
member against its sealed quantity, price, sign, roots and independent value date.
Ordinary reopen, Side inspection and portfolio valuation execute concrete
`RetainedProgramSide` members. Feasibility-only reconstruction clears both
financial request versions and cannot reprice or regenerate those saved Sides.
Existing v1 commands, identities and first outcomes remain unchanged.

The owned HTTP workflow books and reopens five independent Sides, including two
same-source fees with the same display name and different payment dates, at an
independently expected value of `550.7`. Native checks preserve distinct thermal
guaranteed and consumption sources, reject malformed compositions and match
managed label whitespace/length rules. A delayed native receipt insertion that
expires the caller's authority refuses and rolls back, including semantic no-ops.
These are bounded qualification results, not production capacity evidence.

Independent Side dates do not enable started delivery, shared-resource pooling,
optimization, invoices or payment processing. The legacy profile and its
existing numerical oracles remain documented below. Populated installation
upgrade and release qualification remain explicit activation gates.

### D417 qualification

Independent operating-assembly verification on 2026-11-16 covered power, REC and
the required common adapters before the universal-Side integration. These counts
describe that verified workload, not the later merged artifact, broader products
or production capacity:

| Check | Verified result |
| --- | --- |
| Managed domain | 775 core checks pass, including concrete retained Sides, independent signed assembly, exact legacy identities, concurrent first access and context/scenario/discount isolation. |
| Managed API and builds | Default API suite emits 98 PASS records; four structured-power groups and one hedge group pass. Core, API and worker builds have zero warnings/errors. |
| Frontend | 1,961 checks pass, including actual Chrome component checks for independent Side entry, repeated sources, presets, allowed kinds and review invalidation. |
| Native storage | The complete 349-migration chain and native workflows pass on stock PostgreSQL 16.14 and 18.1, including malformed composition, exact source quantities, label parity, replay and current authority. |
| Saved trading HTTP | Five independent Sides reopen at `550.7`; an explicit sixth repeated-source membership gives `532.6`. All six native Side pages and calculation details pass. Legacy/v2 booking, expiry refusal, REC forwards and inventory remain green. |
| Populated operating upgrade | On PostgreSQL 16.14 and 18.1, exact predecessor helpers reproduce saved battery, thermal toll and solar quantities and admit their retained programs. Committed migration-body application preserves 30 history/program/relationship sets; original API commands reopen, reprice and replay unchanged. |
| Live API-backed browser | 27 checks pass: 15 facility/plan checks and 12 saved trading/REC checks. The run removes its owned disposable resources. |
| Repository | 142 Python checks pass. |

The subsequent combined Side packet also passes 16 operating and 19 saved
trading/REC actual browser checks, exact five/six-Side values of `550.7`/`532.6`,
30-set populated legacy preservation, both original ReadPhysical timers and native
semantic-receipt expiry refusal. Its compiled outputs are unchanged by the later
scoped-presence SQL correction. These results do not authorize deployment, schema
activation or operations on an existing database. Installation-specific populated
upgrade and release checks remain separate gates; no optimizer, pooled resource
operation or new physical/cash lifecycle is qualified by Side assembly.

### Populated operating upgrade compatibility

The owned API workflow books legacy battery, thermal toll and solar agreements
before exercising migration 0356 over their populated state. It restores the
tracked predecessor functions and constraints, verifies all four function
contracts against the migration's complete metadata guards, and uses the
predecessor quantity kernel and schedule admission to
validate the original plans and retained records. Original request outcomes must
also replay under the predecessor contract.

The migration body is committed before the subsequent API reads. Complete-row
digests cover 30 native history, identity, request, program and relationship sets,
including executable bytes and command hashes. The original trades reopen and
reprice at their independent values of 610, 760 and 500, with unchanged first
outcomes. Separate rolled-back probes detect altered helper metadata and a
corrupted synthetic fuel quantity without changing retained history.

This checks populated function/constraint and retained-record compatibility in a
disposable fixture. It does not exercise deployment bookkeeping, backup/restore
or an installation's migration runner, and it changes no migration journal.

## Operating-right booking

`supplied_operating_right_trade_v1` books one complete specified thermal toll,
battery operating right or solar output right. The command explicitly selects
the book, exact legal parties, immutable facility version, opening state,
supplied interval plan, contractual guarantees/entitlement, prices, payment rule,
economic perspective and fees. The server records its UTC booking date under
`server_booking_utc_v1`; this profile does not admit an invented execution date.

The external binding is exactly one complete right. Quantity scaling is disabled:
doubling a right would otherwise duplicate startup budgets, output limits or
stored energy. Serialized native admission refuses overlapping rights on the
same facility/window. Shared rights and pooled solar/storage constraints require
a separate allocation contract. Owned facilities do not acquire a synthetic
external counterparty merely to appear as a trade; internal entitlement admission
remains future work.

Each independent Side retains its own structural schedule and declared output
bindings from the same feasible plan. The instrument sums signed Side values;
the shared operating calculation supplies quantities without adding another PV.
Stored programs include exact reference and price dependencies. Fixed prices
have no curve exposure. `selected_contract_flat_v1` reads only the explicitly
selected native quote/curve/contract, which must cover every operating date and
have compatible exact quantity/currency references. There is no inferred price
curve, fixing source or spread dependency.

For guaranteed or consumption fuel, select **Dated fuel curve** and a gas
curve. The API price mode `gas_day_0900_central_v1` requires `curveCode` and
`quoteCode`, with `fixedPrice` and `contractId` both null. Each gas day starts
at 09:00 in the reference revision's captured `America/Chicago` clock.
Each power interval must lie wholly within one gas day. Each flow date must
have exactly one covering dated contract on that curve. A missing or ambiguous
clock or contract stops valuation. Saved Sides retain the selection policy and
each interval's contract. Reopening shows the curve and boundary. Extrinsic
valuation applies the same mapping to the booked plan.

For example, a January power day beginning at midnight Eastern uses ten hours
of the previous gas day and fourteen of the current one. At 500 MW and
7 MMBtu/MWh, the fuel quantities are 35,000 and 49,000 MMBtu. Prices of $3
and $5 per MMBtu give a $350,000 expense. The spring and autumn clock changes
give nine and eleven hours respectively before the boundary. Power delivery
and payment dates stay on the original grid.

For a [daily heat-rate call](heat-rate-call-option.md), select the gas-day
convention in **Fuel date** to set `exerciseRule.fuelDateMode` to
`gas_day_0900_central_v1`. Without a lag, all selected hours of a daily
exercise must resolve to one fuel contract. If the block spans two contracts,
specify `exerciseRule.gasIndexLagDays` or the booking is refused. This
nonnegative calendar-day lag counts back from the power delivery date.
Zero explicitly selects that date and one selects the preceding date.
The option retains the rule and the resolved fuel contract for each exercise.
Omitting both fields preserves power-delivery-date pricing. The fuel choice
leaves the exercise cutoff, energy and payment schedule unchanged.

Saved rights cover up to 1,024 future intervals and report undiscounted
remaining operating value for the holder. Valuation stops at delivery start
because the supplied plan cannot establish actual generation. Thermal fuel
valuation explicitly chooses guaranteed or modeled consumption. Solar priced
output rights use as-produced entitlement. Firm-profile residual quantities
remain a preview until balancing price Sides are supported. Opening storage
supplies usable future energy without an inferred historical cost basis.

**Thermal operating clocks.** Choose the facility location and operating
kind before selecting the operating clock. A location with a specified
clock requires that clock. For a saved thermal right, choose fixed UTC or
an IANA clock published in the facility's exact reference revision.
The catalog lists these in `thermalPlanClockCodes`. Battery and solar
bookings use `operatingBookingClockCodes` and require fixed UTC.
The selector marks other choices **Preview only** and disables trade review
for those versions.

The first interval is a one-based position in the local operating day.
In New York, 01:00 is followed by 03:00 on the spring transition. On the
autumn transition, 01:00 occurs twice with separate UTC starts and
occurrence numbers. The two days have 23 and 25 hourly intervals, or 92
and 100 quarter-hours. At 10 MW this yields 230 and 250 MWh.
The operating month determines the payment period even when the UTC date
falls in the next month. Payment dates remain at midnight UTC.

Booking and extrinsic replay use the published offsets for the full plan.
A missing capture, invalid interval or plan outside the capture stops booking.
Each retained Side keeps the elapsed start and end together with the local
date, hour, minute and occurrence. The last hour of March in New York starts
in April UTC and still uses March flat price contracts and March billing.
The separate Central gas-day rule still applies when explicitly selected.
Migration `0568` leaves existing UTC rights and their receipts unchanged.
Facility activity counts planned output and fuel by the same operating day
(migration `0571`).

**Thermal valuation preview.** For an unstarted right, `monthly_capacity_v1`
charges the nonnegative `accessPrice` per complete right once per operating
month touched, including partial months and outages. `preview_horizon_once_v1`
charges once for the entire horizon. `resource_right_writer_v1` reverses
each signed contribution while preserving dispatch, gross amounts and
payment dates. Saved trades retain the holder perspective and the one-time
access fee convention.

Under **Inspect saved operating trades**, choosing a book (or all authorized
books) lists its saved operating trades at once in the shared filterable table;
**More operating trades** adds the directory's next page. An empty book says
"No operating trades in" that book. Selecting a row opens the trade's retained
Sides; the opened trade stays selected while it is still listed. **Reprice saved
operating trade** remains an explicit action because it runs a valuation. Its
result uses the same presentation as the supplied-plan preview: value summary,
signed contribution by Side, gross present value by interval, interval-flow and
stored-energy charts, and the interval quantities table. Stored-energy limits are
drawn only when the trade's exact facility version is in the facility table.

`/physical/power-trades` exposes catalog, preview, book, status, directory, get,
valuation and hedges operations. New booking prepares and seals owned programs,
then rechecks current authority and selected sources at final admission. Ordinary
Blotter, position facts, Side inspection and portfolio valuation consume the same
saved identities. There is no amendment, dispatch execution, metered performance,
fuel nomination, invoice or payment operation for this profile.

## Saved thermal toll delivery

Use the delivery report to compare one complete thermal holder with a PJM
generation position in the same book and legal entity. Both trades must be
visible. The generation term must cover every hour of the toll, including
both occurrences of a repeated hour. Bind the generation fuel meter and desk
profile to the exact facility version first. The meter must measure
nonnegative output. Choose a flat guaranteed heat rate and zero guaranteed
startup and no-load fuel. Four consecutive quarter-hours can form one hour.

All operations below use POST under `/api/physical/power-trades/delivery/`.
Supply `tollId` and `generationId` on every call. Writes require `AmendTrade`,
reads require `ReadTrades`, and both require access to the physical and
market data. Each write takes a new `requestId` and the last `expectedVersion`
for that operation on this pair, initially zero. Retry the identical command
to recover the first receipt. A correction needs a new request ID.

| Operation | Additional fields and effect |
| --- | --- |
| `link` | Specify `contractedMw`, `monthlyFee`, nullable `creditRate`, `fuelRule` and `supply`. Each supply entry selects a `gasDay` and `obligationId` at the bound point. An empty array selects none. A new version replaces the terms and selection for the whole original span. The two trade identities stay fixed. |
| `outage` | Give a UTC five-minute aligned span `[from,to)`, a nonblank `source`, a `cause` and owner-only available MW in `value`. Causes are `owner_forced`, `planned`, `fuel_supply`, `dispatch` and `unspecified`. The latest assessment on each slot supersedes earlier evidence. A null value withdraws it. |
| `start` | Give one covered UTC hour in `[from,to)`, a nonblank `source`, null `cause` and the charge in `value`. The latest amount applies once. A null amount withdraws it. |
| `read` | Specify `valuationAt` and `knownAt` in working data. Optionally supply an earlier `compareKnownAt` for signed adjustments at the same valuation instant and a `snapshotId` for curve marks at that instant. |

Amounts and quantities use exact decimal strings on input. The toll retains
its booked currency, payment rule, variable cost and price selections. A
one-time access fee precludes linking. Monthly capacity charges apply once
per local month touched, including partial months. Only ended slots with a
forced owner outage and an operational derate earn credit. For each slot,
multiply its duration in hours by
`max(0, contracted MW − max(operational MW, owner-only MW))`.
Multiply the monthly sum by the elected rate and cap the credit at the fee.
A null rate elects no credit.

On open hours the toll keeps uninstructed plan headroom. Generation owns the
award and its signed deviations. An instruction without an award leaves
planning quantities visible and suppresses value. An explicit zero award is
a fact. After delivery, only twelve actual readings and measured burn close
an hour. Under `guaranteed`, the owner supplies the signed difference between
burn and contractual fuel. Under `metered`, the holder supplies the burn.
The report values that obligation in kind. It creates no fuel invoice.

A gas-day commitment comparison requires identical participation spans,
resource revision, point, heat rate, obligations and cutoff. Shorter spans
show their own requirement and the separate generation commitment. A
missing schedule leaves coverage against confirmation provisional. Selected
supply quantities establish neither title allocation nor purchase value.
Combined and cash totals are withheld for those selections. Plant margin
and combined totals are withheld once any covered generation month is due.

The report preserves the planned output and modelled burn separately from
meter readings, alongside native lines, gaps, sources and determination identity.
A stale determination requires separate review in generation settlement.
The comparison reports signed changes per span and charge, including
withdrawals. It never writes a determination or posts cash. Portfolio,
risk, ordinary operating valuation and extrinsic calculations retain their
existing contracts. Do not add this report to their values.

## Financial hedge comparison

`operating_right_price_hedge_v1` requires one saved operating trade, explicit
financial hedge trade IDs (futures, swaps, heat-rate swaps, listed futures options or heat-rate calls), selected books, a certified context,
nonempty shared factor bumps and explicit numerical/pricing/aggregation policies.
Listed option hedges use the portfolio model’s minimum shock size for delta and gamma.
All selected positions must price; excluded holdings cannot produce a successful
net report. Ordinary futures retain their native execution/variation-margin
measure rather than becoming forwards.

The common portfolio engine evaluates base/up/down PV under immutable shared
market scenarios. `shared_price_changes_v1` reports operating, hedge and net
up/down P&L, delta and gamma by exact factor and currency reference. Base values
remain separate by measure and currency. No FX conversion, exposure allocation,
cross-measure base sum, hedge ratio or hedge-accounting designation is inferred.
A supplied-plan price shock holds the plan fixed; it does not measure weather,
outage, redispatch or unexercised flexibility. Financial hedges create no physical
delivery, fuel requirement, stored energy or certificates.

## Scenario tolls and dark spreads

These read-only Power previews use an authorized trading workspace. Both require
the same `context` as the operating-right valuation screen and the current
physical, market data and trade read permissions. Prices and scenario weights
are supplied for analysis. They create no trade, valuation policy, market mark,
settlement instruction, risk position or operating schedule.

### Thermal dispatch with binding notice

POST `/api/physical/power-trades/extrinsic/scenarios` with `context`, a booked
`tradeId` and `inputs`. The model `thermal_toll_binding_notice_tree_v1` values
an eligible, pre-delivery thermal right on its retained 15- or 60-minute grid.
The example shows the inputs for a two-hour horizon. For a longer booking,
supply every native interval in ascending order.

```json
{
  "dispatchLevels": 5,
  "startupCost": 80,
  "shutdownCost": 10,
  "rampUpMinutes": 90,
  "rampDownMinutes": 120,
  "steps": [
    {
      "start": "2041-02-01T00:00:00Z",
      "powerDiscount": 0.99, "fuelDiscount": 0.99,
      "powerLossFraction": 0.02, "fuelTransportFraction": 0.01, "fuelAdder": 0.2,
      "nodes": [{"parent": -1, "probability": 1, "powerPerMwh": 30, "fuelPerUnit": 4}]
    },
    {
      "start": "2041-02-01T01:00:00Z",
      "powerDiscount": 0.99, "fuelDiscount": 0.99,
      "powerLossFraction": 0.02, "fuelTransportFraction": 0.01, "fuelAdder": 0.2,
      "nodes": [
        {"parent": 0, "probability": 0.4, "powerPerMwh": -5, "fuelPerUnit": 3},
        {"parent": 0, "probability": 0.6, "powerPerMwh": 95, "fuelPerUnit": 5}
      ]
    }
  ]
}
```

Every node is an information state observed at the start of that interval.
Children reference the previous interval's zero-based node index. Root nodes
use `-1`. Conditional pricing weights must be positive and sum to one for each
parent. Keep indistinguishable histories together until new information is
available. The caller supplies the joint distribution and discounts.

Backward induction compares feasible actions at each observed node. A start
requires a binding instruction a whole number of intervals in advance. The
unit remains offline until the start, which is mandatory in every descendant
of that instruction. Startup output can respond to the price then observed.
There is no outstanding notice at inception. Minimum downtime precedes notice.
With zero downtime, a stop can also issue a new notice. The optimizer can run
through a loss when avoiding a shutdown and subsequent restart is worth more.

The plant retains its opening condition, availability, minimum up/down times,
start budget, output limits and terminal obligations. Optional positive
`rampUpMinutes` and `rampDownMinutes` specify minimum full traversal times
between minimum and maximum online targets in each direction. Both the
facility rate and each supplied duration must permit a move. Startup and
shutdown have their own boundary caps. Dispatch uses 2–9 requested ladder
levels plus physical anchors. Coarse ladders can omit feasible intermediate
outputs. Targets are interval averages without a continuous startup trajectory.

Operating PV discounts delivered power after transmission loss, less variable
cost on generated MWh and cash start/stop costs, using the power discount.
Fuel PV uses the selected guaranteed or consumption basis, including no-load
and startup fuel, times one plus transport fraction, times the sum of commodity
price and fuel adder, times the fuel discount. All cash amounts use the booked
currency. The result excludes fixed access fees. Compare operating PV with
intrinsic PV from the same optimizer on unconditional mean prices. The signed
difference is extrinsic PV. Expected MWh, delivered MWh, purchased fuel, starts
and stops are probability-weighted totals.

The shared physical graph tests exact ramp inequalities. Physical flows enter
the decimal valuation from that graph's binary64 quantities. The preview
rejects partial grids, invalid probabilities, probabilities below decimal
precision, more than 2,976 intervals, more than 65,536 price nodes or more
than one million combinations of nodes, physical states and notice counters.
The existing graph limits also apply.

### Dark spread and clean dark spread products

POST `/api/physical/power-trades/dark-spread/preview` with `context` and
`trade`. The model `dark_spread_joint_cases_v1` supports a single cash fixing
on the coal-to-power margin. This example is the `trade` object.

```json
{
  "kind": "CleanDark", "payoff": "Call", "currency": "EUR",
  "signedMwh": 2, "strikePerMwh": 0, "discountFactor": 1,
  "thermalMwhPerTonne": 5, "efficiency": 0.4, "tonnesCo2PerMwh": 1,
  "cases": [
    {"probability": 1, "powerPerMwh": 100, "coalPerTonne": 120, "carbonPerTonneCo2": 30}
  ]
}
```

- `Dark` subtracts delivered coal cost per electric MWh from power. Divide the
  coal price per metric tonne by thermal MWh per tonne times net electrical
  efficiency. Omit carbon terms.
- `CleanDark` also deducts the carbon allowance price times tonnes of CO2 per
  electric MWh. In the example the spread is 100 − 60 − 30 = 10 EUR/MWh
  and the two-MWh call pays EUR 20.
- `Swap` pays the spread less strike, `Call` pays the positive part of that
  difference, and `Put` pays the positive part of the reverse difference.
  Evaluate each case before weighting. Scale by signed MWh and the discount
  factor. A negative quantity represents a short position.

Supply 1–16,384 joint cases with positive pricing probabilities summing to one.
Convert all prices into one currency before calling. There is no implicit FX
or freight conversion. The result includes average coal and carbon costs,
forward spread, expected payoff, PV, and the split between payoff on the
forward spread and incremental option value, all before premium.

## Explicit clean spark spread

`CleanSparkSpread.Calculate` gives the gas-to-power margin per electrical MWh
at supplied prices. The model is `clean_spark_spread_explicit_v1`. It is a
managed calculation in `OpenEtrm.MarketData` with its own checks. No HTTP
route, screen, trade, market mark, risk position or settlement uses it yet.

Every input carries its own declarations. Nothing is defaulted.

| Input | Declared with the value |
| --- | --- |
| Power price | Reference, currency, unit `MWh`, first and last delivery day |
| Gas price | Reference, currency, unit `MMBtu`, first and last delivery day, fuel location, whether the price includes delivery |
| Heat rate | Fuel unit `MMBtu` per power unit `MWh` |
| Carbon allowance price | Reference, currency, unit `tCO2` (metric tonne of CO2) |
| Emissions intensity | Emissions unit `tCO2` per power unit `MWh` |
| Delivery alignment | `SameDeliveryDays` or `GasCoversPowerDeliveryDays` |

```text
FuelCostPerMwh      = GasPrice × HeatRate
GrossSparkPerMwh    = PowerPrice − FuelCostPerMwh
CarbonCostPerMwh    = CarbonAllowancePrice × EmissionsIntensity
NetCleanSparkPerMwh = GrossSparkPerMwh − CarbonCostPerMwh
```

With synthetic power at 80 USD/MWh, delivered gas at 5 USD/MMBtu, a heat rate
of 7 MMBtu/MWh, allowances at 30 USD/tCO2 and 0.4 tCO2/MWh, fuel costs 35,
gross spark is 45, carbon costs 12 and net clean spark is 33 USD/MWh. With
power at 30 USD/MWh the same inputs give −5 gross and −17 net. Results are
signed and never floored at zero.

- **References.** A reference is the caller's name for the price it supplies.
  The calculation repeats the names in its result. It does not look a price
  up, resolve a curve or check the value against market data.
- **Currency.** The power, gas and allowance prices must be in the same
  three-letter currency, which becomes the result currency. No price is
  converted.
- **Units.** Only the units in the table are accepted, and none is converted.
  A gas price per GJ, a heat rate in another fuel unit or an allowance price
  per short ton is refused. The heating-value basis is not declared. The gas
  price and the heat rate must already be on the same basis.
- **Delivery alignment.** Delivery days are inclusive and are each market's
  own labelled days. `SameDeliveryDays` requires the gas days to equal the
  power days. `GasCoversPowerDeliveryDays` requires the gas days to include
  every power day, such as a monthly gas price against one power day. The
  calculation does not reconcile gas-day and power-day clock hours, and it
  does not shape or average a price within its period.
- **Fuel location and delivery.** The gas price names the location it applies
  at and states whether it already includes delivery to the generating unit.
  The result repeats both. No transport charge, fuel retention or delivery
  adder is inferred or added. With an undelivered price, the fuel cost and
  both spreads are before delivery cost.
- **Values.** Power and gas prices can be negative. The heat rate and the
  emissions intensity must be positive. The allowance price can be zero but
  not negative.

The refusal code is `clean_spark_spread_input`. It covers a missing value,
reference or declaration, mixed currencies, other units, delivery days that
are reversed or do not match the declared alignment, and values outside the
ranges above. Amounts are exact decimals. A result needing more than 18
fractional digits, or reaching 10^24, is refused rather than rounded.

This spread is not a product. It has no quantity, strike, volatility,
exercise, discounting or present value, so it is not a
[heat-rate call](heat-rate-call-option.md) payoff or a dark spread swap or
option. It applies no plant limit, startup, ramp or commitment decision, so
it is not thermal dispatch. It books nothing and settles nothing. The thermal
toll, gas transport, heat-rate swap and heat-rate call calculations are
unchanged.

Remaining work: an HTTP preview and screen entry, prices resolved from
selected curves instead of supplied values, other fuel and emissions units, a
declared heating-value basis, explicit delivery charges and variable
operating cost.

## Extrinsic thermal tolling valuation (D577)

Merged on `master` in PR #572 (deployment qualification remains separate),
booked thermal power tolling trades support opt-in stochastic
extrinsic valuation with **zero silent model or parameter default**. Existing
and newly booked thermal tolls carry zero backfilled valuation-policy rows and
remain valued by their supplied feasible operating plan
(`operating_contractual_present_value`, `Supplied operating-right PV`) until an
authorized actor records an explicit stochastic valuation policy.

The dispatch ladder keeps the opening output available in every interval
where capacity allows it. This matters for a unit that cannot ramp or shut
down.

A startup lead is a binding notice. The optimizer commits each start that many
intervals ahead, on the prices known at that time. The minimum offline period
runs before the notice. Releases before migration `0569` chose the start on the
prices of the starting interval. Values for tolls with a startup lead changed
with that release and were lower in every case measured. Tolls without a lead
keep their values.

The lead must be a whole number of dispatch intervals. Saving a stochastic
policy for another lead is refused with `thermal_toll_extrinsic_terms`. A toll
that already has such a policy shows no value and gives that reason, and
Portfolio Risk refuses a scope that includes it. Record
`thermal_toll_supplied_plan_v1` to return it to its supplied dispatch.

A lattice needs one price block for each notice period, so a short lead limits
the horizon it can price. These cases were measured with two dispatch levels,
four-hour minimum times and a plant that reaches full output in one hour:

| Startup lead | Two-factor lattice, value in Blotter and risk | Two-factor lattice, trade detail | One-factor lattice, both |
| --- | --- | --- | --- |
| None | 336 hours priced | 336 hours priced | 336 hours priced |
| 1 hour | 72 hours priced, 96 refused | 48 hours priced, 72 refused | 336 hours priced |
| 4 hours | 96 hours priced, 120 refused | 72 hours priced, 96 refused | 336 hours priced |

The detail also prices waiting at the opening, which doubles its work when a
start can be committed before delivery. A toll near the limit can therefore
have a value in the Blotter while its detail is refused.

Slower ramps add output states and shorten these limits. With a ramp of 30 MW
per hour to 100 MW, five dispatch levels and a one-hour lead, the two-factor
lattice valued 48 hours and refused 72, and the one-factor lattice refused the
detail at 336 hours. `thermal_toll_2f_lsmc_v1` priced that 336-hour detail with
4,096 paths. A refused valuation returns `thermal_toll_extrinsic_work`. Use the
LSMC model for those horizons.

### Selectable versioned models

| Model identifier | Numerical policy | Required explicit parameters |
| --- | --- | --- |
| `thermal_toll_2f_lattice_dp_v1` | `thermal_toll_2f_lattice_dp_exact_v1` | `powerMeanReversionRate` ($\alpha_P \in [0, 50]$), `fuelMeanReversionRate` ($\alpha_F \in [0, 50]$), `dispatchLevels` (`2..9`). 2-factor correlated power and fuel recombining mean-reverting lattice DP with exact Fréchet–Hoeffding $3\times 3$ coupling, discrete martingale forward calibration, unattenuated Gaussian midpoint lead quadrature over $[0, T_0]$ (OU decay on delivery steps $t > 0$), deterministic parallel summation (`DeterministicBinary64.CanonicalSum`), and exact DP over commitment, elapsed up/down time, anchored output levels (`StartupMaximumOutput`, `ShutdownMaximumOutput`, availability, opening `PreviousOutput`), and remaining starts. |
| `thermal_toll_2f_lsmc_v1` | `thermal_toll_2f_lsmc_antithetic_v1` | `powerMeanReversionRate`, `fuelMeanReversionRate`, `dispatchLevels` (`2..9`), even `pathCount` (`64..16384`), JS-safe integer `seed` (`±9,007,199,254,740,991`), `basisOrder` (`1 \| 2`). 2-factor correlated power and fuel deterministic-seed antithetic LSMC with Marsaglia polar normals, ridge-stabilized Cholesky OLS regression per state, and an independent out-of-sample antithetic Pass 2 forward policy evaluation (`evalSeed = seed ^ 0x517CC1B727220A95`) eliminating in-sample foresight bias while keeping CRN determinism. |
| `thermal_toll_1f_spark_lattice_dp_v1` | `thermal_toll_1f_spark_lattice_dp_exact_v1` | `meanReversionRate` ($\alpha \in [0, 50]$), `dispatchLevels` (`2..9`). 1-factor forward-calibrated arithmetic Ornstein–Uhlenbeck (Hull–White) spark-spread trinomial lattice DP over the complete commitment/output/starts state graph. Handles negative spark spreads ($S < 0$) natively while requiring strictly positive power and fuel forwards ($F_P > 0, F_F > 0$, refusing non-positive forwards with `thermal_toll_extrinsic_price`) under relative log-return volatility marks (`curve_marks_log_return_held_v1`). |
| `thermal_toll_supplied_plan_v1` | — (`parameters: null`) | Explicit reversion back to deterministic supplied-plan valuation. |

### Instrument composition, volatility market and risk integration

`ThermalTollExtrinsicInstrument` composes concrete `ValueSide`s under D417:

- `+1` `ThermalTollExtrinsicSide`: stochastic optimal dispatch cash flows across
  power output, variable O&M/delivery charges (supporting both legacy `v1` and
  explicit `operating_side_composition_v2` bookings), and guaranteed or modeled
  fuel consumption (respecting the booked fuel basis).
- Optional `+1` `ThermalTollAccessFeeSide`: whole-horizon fixed access fee(s)
  under `ValueTimingKind.UtcPaymentDay` and `PricingInputs.Discounts`.

Volatilities and cross-curve power/fuel correlations are resolved exclusively
through Slice 8A `PortfolioVolatilityMarket` (`direct_curve_marks_v1` monthly
curve marks in `trading.volatility_marks`, or certified `listed_surface_atm_v1`
ATM $k=0$ surface bindings in `trading.curve_vol_surface_bindings`, plus
`trading.correlation_marks`) and enter the pricer strictly via
`PricingInputs.Volatility`. Economic parameters carry `[EconomicDefinition]` /
`[IdentityField]` (including `FeeCurrency` and `SuppliedDispatchIdentities`),
volatility/correlation bindings sit in `PricingBindingIdentity`, and
`ValuationTimeDependency.To` bounds the earliest of delivery start, payment
slots, and upfront fee overdue boundaries. Active extrinsic thermal tolls report
distinct measure `thermal_toll_extrinsic_present_value`
(`Thermal toll extrinsic PV`) across Blotter rows, KPI tiles, charts,
`/trading/position`, `/physical/power-trades/get` and Portfolio Risk — never
commingled with `Supplied operating-right PV` — and participate natively in
`RiskEngine` Power and upstream Fuel Delta/Gamma, whole-curve and monthly-bucket
Vegas, Joint Vanna/Volga, and `RiskWorker` queued replay with pinned
`curveVolSurfaceBindings`.

### Valuation-policy persistence and endpoints (`0542_thermal_tolling_extrinsic_valuation.sql`)

Migration `0542_thermal_tolling_extrinsic_valuation.sql` (`-- module: power`)
creates closed, RLS-enforced, owner-immutable append-only tables
`trading.thermal_toll_valuation_policies` and
`trading.thermal_toll_valuation_policy_requests` (including `effective_at` for
D238 conflict checks), shared scope guard `trading.thermal_toll_require_scope`,
and six `SECURITY DEFINER` (`search_path=pg_catalog`) functions:
`record_thermal_toll_valuation_policy`,
`thermal_toll_valuation_policy_replay`,
`thermal_toll_valuation_policy_status`,
`thermal_toll_valuation_policy_history`,
`read_thermal_toll_valuation_policies`, and `read_thermal_toll_facility` (the
latter two granted to both `openetrm_runtime` and `openetrm_risk_worker` so
`TradeValuation`-scoped Portfolio Risk and queued workers materialize facility
terms and DB-certified location clock codes without raw `physical` schema ACLs).
Policy recording enforces `BookTrade` + `ReadPhysical` authority,
`expectedRevision` optimistic concurrency, monotonic `effective_at`, started
delivery / elapsed fee refusal (`operating_delivery_lifecycle`), and head-only
D238 same-fact idempotency permitting `A -> B -> A` reversion.

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /api/physical/power-trades/extrinsic` | `ReadTrades` + `ReadPhysical` | Evaluates any of the three stochastic models side-by-side without mutating state, returning value decomposition (`intrinsic`, `extrinsic`, `total`, `suppliedPlan`), volatility & correlation sources, optional deterministic repricing Power/Fuel Delta, Gamma & monthly vega ladder, expected hourly dispatch schedule, and solver work counters. |
| `POST /api/physical/power-trades/valuation-policy` | `BookTrade` + `ReadPhysical` | Persists an explicit valuation-policy revision (stochastic model or `thermal_toll_supplied_plan_v1` reversion) with D238 idempotency and `503 thermal_toll_outcome_unknown` recovery tagging. |
| `POST /api/physical/power-trades/valuation-policy/history` | `ReadTrades` + `ReadPhysical` | Returns paged D375-visible valuation-policy revisions (`offset`, `limit`, `hasMore`). |
| `POST /api/physical/power-trades/valuation-policy/status` | `ReadTrades` + `ReadPhysical` | Returns the recorded first outcome for a policy `operationId`. |

In the Workbench, opening any booked thermal toll in the Blotter (or detached
position window, or **Trading → Operating facilities** saved-trade inspector)
displays the presentation-only **Extrinsic valuation and stochastic models**
panel with zero silent default, dynamic model parameters, facility constraint
ribbon, interactive additive PV waterfall, expected hourly dispatch SVG chart
with click- and keyboard-accessible crosshair inspection HUD, side-by-side
session model comparison board, Power/Fuel sensitivities & monthly vega ladder,
hoisted `PendingCommand` recovery, paginated Valuation policy history with live
display-timezone refresh, and collapsible **Audit & technical details**. Started
in-term metered dispatch lifecycle and explicit correlation-shock axes in
`RiskEngine` remain separate work.

## Extrinsic battery storage optimization (D579)

Merged on `master` in PR #573 (building on D577 / PR #572; deployment
qualification remains separate),
booked battery operating rights (`resourceKind == "battery"`) support opt-in
stochastic energy-arbitrage optimization and explicit cycling degradation
governance with **zero silent model, parameter, or degradation default**.
Existing and newly booked battery rights carry zero backfilled valuation-policy
rows and remain valued under their supplied feasible operating plan
(`operating_contractual_present_value`, `Supplied operating-right PV`) until an
authorized actor records an explicit stochastic valuation policy.

### Selectable versioned models and cycling degradation policy

| Model identifier | Numerical policy | Required explicit parameters |
| --- | --- | --- |
| `battery_1f_ou_lattice_dp_v1` | `battery_1f_ou_lattice_dp_exact_v1` | `meanReversionRate` ($\alpha \in [0, 50]$), `socLevels` (`5..65`), `throughputLevels` (`1` if uncapped, else `2..17`), and explicit `degradation`. 1-factor forward-calibrated arithmetic Ornstein–Uhlenbeck (Hull–White) trinomial lattice DP over `(SoC, cumulativeThroughput)`. Models negative realized lattice power prices natively while requiring strictly positive forward curve marks ($F_t > 0$, refusing non-positive forwards with `battery_extrinsic_price`) under `curve_marks_log_return_held_v1`; refuses distinct charge/discharge curves with $\rho \ne 1$ (`battery_extrinsic_correlation`). |
| `battery_2f_lsmc_v1` | `battery_2f_lsmc_antithetic_v1` | `shortMeanReversionRate` ($\alpha_S \in [0, 50]$), `longMeanReversionRate` ($\alpha_L \in [0, 50]$, $\alpha_S \ge \alpha_L$), `shortFactorWeight` ($w_S \ge 0$), `longFactorWeight` ($w_L \ge 0$, $w_S + w_L > 0$), `shortLongCorrelation` ($\rho_{SL} \in [-1, 1]$, rejecting cancelling $\alpha_S = \alpha_L \land w_S = w_L \land \rho_{SL} = -1$), `socLevels`, `throughputLevels`, even `pathCount` (`64..16384`), JS-safe integer `seed` (`±9,007,199,254,740,991`), `basisOrder` (`1 \| 2`), and explicit `degradation`. 2-factor short/long mean-reverting deterministic-seed antithetic LSMC supporting distinct charge/discharge curves via `trading.correlation_marks`, hoisted per-interval Cholesky OLS regression, and an independent out-of-sample antithetic Pass 2 forward policy rollout (`evalSeed = seed ^ 0x517CC1B727220A95`). |
| `battery_rolling_intrinsic_spread_v1` | `battery_rolling_intrinsic_spread_exact_v1` | `socLevels`, `throughputLevels`, `spreadOptionModel` (`bachelier_normal_v1 \| kirk_lognormal_v1`), `correlationDecayRate` ($\lambda \ge 0$ per hour under `exponential_decay_v1`), `pairingPolicy` (`intraday_greedy_envelope_v1`), and explicit `degradation`. Exact deterministic intrinsic DP baseline plus a physically capacity-conserving two-phase spread option replicating basket (Phase A matched intrinsic unwind options + Phase B residual cycles strictly within remaining power, SoC headroom, efficiency $\eta_c, \eta_d$, terminal bounds, and remaining grid-throughput capacity). |
| `battery_supplied_plan_v1` | — (`parameters: null`) | Explicit reversion back to static supplied-plan valuation. |

The spread basket reports expected grid energy and state of charge using the
same exercise probabilities as expected degradation. A matched cycle replaces
its scheduled energy with the probability-weighted amount. A residual cycle
adds the probability-weighted amount. Grid throughput includes both metered
legs. Interval balances include opening throughput, while the horizon total
counts only transfers within the horizon.

Every stochastic battery policy requires an explicit `degradation` block:
- `none_v1`: zero marginal cycling wear beyond any booked `grid_throughput`
  variable fee Side (`costPerMwh`, `basis`, and `valuationMode` all null).
- `linear_throughput_v1`: explicit nonnegative `costPerMwh`, explicit `basis`
  (`grid_charge_plus_discharge` | `discharged_energy` |
  `full_cycle_equivalent`), and explicit `valuationMode`:
  - `deduct_from_pv`: cycling wear governs optimal dispatch and is deducted
    from total PV (discounted on the variable-fee payment timing), with
    `expectedDegradationCost` reported separately.
  - `dispatch_hurdle_only`: cycling wear acts strictly as an operational hurdle
    preventing uneconomic micro-cycling while reported PV equals pure
    contractual cash flows and `expectedDegradationCost` is shown as an
    informational wear figure.

### Instrument composition, volatility market and risk integration

`BatteryExtrinsicInstrument` composes concrete `ValueSide`s under D417:

- `+1` `BatteryExtrinsicSide`: stochastic optimal charge and discharge cash
  flows across both legacy `v1` and explicit `operating_side_composition_v2`
  battery bookings, enforcing `BatteryResource`, `BatteryState`,
  `BatteryTerminalConstraint`, and `BatteryThroughputConstraint` pathwise
  (asymmetric $\eta_c, \eta_d$, per-interval `AvailableFraction`, prohibited
  simultaneous charge/discharge, anchored SoC and throughput grids, and
  explicit cycling degradation).
- Optional `+1` `BatteryAccessFeeSide`: whole-horizon fixed access fee(s) under
  `ValueTimingKind.UtcPaymentDay` and `PricingInputs.Discounts`.

Monthly power curve volatilities (`direct_curve_marks_v1` in
`trading.volatility_marks` or certified `listed_surface_atm_v1` ATM $k=0$
surface bindings in `trading.curve_vol_surface_bindings`) and optional distinct
charge/discharge curve correlations (`trading.correlation_marks`) resolve
exclusively through Slice 8A `PortfolioVolatilityMarket` and enter strictly via
`PricingInputs.Volatility`. Active extrinsic batteries report distinct measure
`battery_extrinsic_present_value` (`Battery extrinsic PV`) across Blotter rows,
KPI tiles, charts, `/trading/position`, `/physical/power-trades/get`, and
Portfolio Risk — never commingled with `Supplied operating-right PV` or
`Thermal toll extrinsic PV` — and participate natively in `RiskEngine` charge
and discharge Power Delta/Gamma, whole-curve and monthly-bucket Vegas, Joint
Vanna/Volga, and `RiskWorker` queued replay with pinned
`curveVolSurfaceBindings`.

### Valuation-policy persistence and endpoints (`0543_battery_extrinsic_valuation.sql`)

Migration `0543_battery_extrinsic_valuation.sql` (`-- module: power`) creates
closed, RLS-enforced, owner-immutable append-only tables
`trading.battery_valuation_policies` and
`trading.battery_valuation_policy_requests` (including `effective_at` for D238
conflict checks and the publication lock, since D649 the workspace's own), scope guard
`trading.battery_require_scope`, and six `SECURITY DEFINER`
(`search_path=pg_catalog`) functions: `record_battery_valuation_policy`,
`battery_valuation_policy_replay`, `battery_valuation_policy_status`,
`battery_valuation_policy_history`, `read_battery_valuation_policies`, and
`read_battery_facility` (the latter two granted to both `openetrm_runtime` and
`openetrm_risk_worker`).

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /api/physical/power-trades/battery/extrinsic` | `ReadTrades` + `ReadPhysical` | Evaluates any of the three stochastic battery models side-by-side without mutating state, returning value decomposition (`intrinsic`, `extrinsic`, `total`, `suppliedPlan`, `accessFee`, `expectedDegradationCost`), volatility & correlation sources, optional deterministic repricing Power Delta/Gamma & monthly vega ladder, expected interval SoC/charge/discharge/wear profile, spread option replicating basket (when applicable), and solver work counters. |
| `POST /api/physical/power-trades/battery/valuation-policy` | `BookTrade` + `ReadPhysical` | Persists an explicit valuation-policy revision (stochastic model + degradation policy or `battery_supplied_plan_v1` reversion) with D238 idempotency and `503 battery_outcome_unknown` recovery tagging. |
| `POST /api/physical/power-trades/battery/valuation-policy/history` | `ReadTrades` + `ReadPhysical` | Returns paged D375-visible valuation-policy revisions (`offset`, `limit`, `hasMore`). |
| `POST /api/physical/power-trades/battery/valuation-policy/status` | `ReadTrades` + `ReadPhysical` | Returns the recorded first outcome for a policy `operationId`. |

In the Workbench, opening any booked battery storage right in the Blotter (or
detached position window, or **Trading → Operating facilities** saved-trade
inspector) displays the presentation-only **Extrinsic valuation and stochastic
models** panel with zero silent default, explicit degradation controls,
facility spec ribbon, additive PV waterfall with cycling wear footnote,
dual-track SoC/power-price/charge-discharge SVG chart with click- and
keyboard-accessible crosshair inspection HUD, side-by-side session model
comparison board, replicating spread basket, Power sensitivities & monthly vega
ladder, hoisted `PendingCommand` recovery, paginated Valuation policy history
with live display-timezone refresh, and collapsible **Audit & technical
details**. ISO ancillary services reserve co-optimization (coupled to ISO Slice
6), started in-term metered battery dispatch lifecycle, non-linear cycle-life
degradation, and explicit correlation-shock axes in `RiskEngine` remain
separate work.

## Standalone REC forwards

`rec_forward_v1` books an explicit whole certificate count, product/program/class
and generation vintage, exact parties and one future UTC delivery day. The
versioned assignment and physical mark contract must cover the complete delivery
window. Physical receipt/delivery and consideration have opposite directions
and independent retained Sides. Consideration explicitly uses a fixed price or
selected flat contract; monthly calendar-day, unadjusted payment rules and
undiscounted valuation are required. Payment cannot precede delivery completion.

The physical Side values the specified certificate asset; consideration values
the agreed payment. Both carry the whole count through a single external unit
binding. Migration `0469_rec_forward_instrument_reuse.sql` (D516) adds canonical
economic equivalence (`economic_terms`, `economic_hash`) on
`trading.rec_forward_instruments` and separate per-trade `binding_id` /
`trade_facts` on `trading.rec_forward_trade_revisions`: certificate forwards
with identical canonical economic terms (excluding trade quantity, book, trade
date and parties) and identical retained Side memberships and schedules reuse
one `instrument_id` across trades while each trade keeps its own `binding_id`
and its own `trading.rec_deliveries` row for inventory fulfillment.
`RecPortfolio` validates loaded instruments with `InstrumentIdentityMap.Retain`
and shares unit valuation across trades in both portfolio risk and the Blotter.
`/rec/trades` provides catalog, preview, book, status, get and valuation;
ordinary Blotter, Side inspection and portfolio risk use the same native records.
Booking creates an exact delivery obligation, not issued inventory. Neither a
solar forecast nor a battery discharge creates certificate ownership.

This forward profile supports future contractual value only. Started delivery,
trade amendments, inventory cost accounting, recorded cash settlement and
automatic purchase fulfillment remain separate work. An incoming inventory
receipt records manual evidence without automatically matching a purchase
forward. Outgoing delivery allocations and transfers use the exact booked
delivery capacity described below.

## Evidence-backed inventory

Migration 0344 adds the current manual inventory consumer, not an external
registry client. Accounts bind exact books, legal entities and registry account
references. Destinations bind exact counterparty versions and registry accounts.
Registry, product, class, program, eligibility assignment, evidence source and
retirement purpose references are typed and versioned. Public examples are
explicitly synthetic. Migration 0344 grants its capabilities to no role;
migration 0411 grants them to installed roles (D460).

Serial bounds are integer strings describing half-open ranges `[from,to)`.
Receipt evidence establishes ownership; allocation reserves an eligible range
against an exact native outgoing delivery. Release names the exact allocation
fact/revision. Transfer consumes that reserved range against the designated
counterparty destination within the booked delivery window. Retirement consumes
an available range with an explicit beneficiary, purpose and evidence. Quantity,
registry/program/class/vintage eligibility and aggregate delivery capacity are
checked before publication. Automatic lot selection is unavailable.

Natural registry lot identity cannot be duplicated by submitting another local
UUID or reference revision. Overlapping ownership, reserved retirement,
over-transfer and conflicting concurrent writes refuse atomically. Native locks
cover both account generations and shared delivery capacity. Corrections append
a new knowledge revision of the same business fact; replay resolves the whole
state and refuses a correction that invalidates dependent evidence. Stable
business order breaks equal-effective-time ties without inventing timestamps or
sorting random UUIDs (`latest_knowledge_revision_effective_then_business_order_v2`).

`rec_business_date_end_utc_v1` requires an explicit business date and current or
certified retained knowledge. Effective time and knowledge time remain distinct.
Historical reads preserve original evidence while using current authorization.
The `/rec` directory, read, account, destination, record and status operations
use authorized native storage and publication. Certified reads replay the retained
facts through the managed evaluator; selected history shows the latest eligible
revision of each business fact at that cutoff. Inventory values are counts, not
MTM or historical cost.

## Authority, history and recovery

All new tables use forced RLS and bounded authorized functions. Booking requires
current trade authority; operating reads also require physical-read authority.
Inventory read, evidence recording and account/destination configuration have
separate `ReadRecInventory`, `RecordRecInventory` and `ConfigureRecInventory`
capabilities. As installed (D460/D497), every human role that reads trades holds the
read: Trader, Risk analyst, Facility operations, Facility operating limits, Gas
delivery operations, Gas service setup, Contracts administration, Counterparty
credit, Trade confirmations, Trade supervisor, Netting agreement setup and Net
settlement operations. The netting roles only read inventory. Facility operations records
evidence. Contracts administration sets up accounts and transfer destinations,
because that form lists legal entities and counterparties only to a holder of
`ReadTradeParties`, which the facility roles do not hold. The retirement form
takes its beneficiary from the same lists, so a person who holds Facility
operations alone is offered none and needs a second role that reads trade
parties to record a retirement on the page. Trader records and sets up
nothing. Book and exact party scopes remain enforced. Worker reads retain
their lease/custody restrictions. Waiting or calculation cannot extend authority;
sources and permissions are checked again before returning/publishing.

Every write carries an actor-owned request identity. An exact retry returns its
first outcome before fresh market/facility validation. Reusing the identity with
different content refuses. A new request for the same business fact returns the
original identity without another fact/publication. Changed supported inventory
facts append revisions under an expected account generation. Unknown outcomes
retain the exact command and expose status/retry recovery. Historical views
cannot create facts or reinterpret present command receipts as historical data.

## User interfaces and qualification

Trading → Operating facilities contains consumed physical fields, supplied
plans, reviewed trade booking, saved-trade selection/repricing and the price
hedge report. Scheduling → Power → REC inventory contains account/destination setup,
exact serial evidence, per-product balances/history and standalone forward
booking. New Trade → REC forward reuses that editor. Saved trades open in the
ordinary Blotter and independent Side inspector. Inventory has its own explicit
working business date without replacing the selected financial market close;
retained views remain read-only. Unsupported planned facility controls display
disabled **Coming soon** states and persist no unused parameters.

The assistant accepts identity-only context on these new pages and saved-product
inspectors. It does not read their financial forms, submit their commands or
reinterpret them as an existing swap product. An explicitly reported background
Blotter view keeps its existing authorized numerical overview under the selected
frame and knowledge context. That overview reads ordinary server positions;
unsupported saved-product details and unsaved form terms remain unread.

Managed checks use independent numerical expectations and malformed-program
refusals. Disposable PostgreSQL checks cover reference admission, helper drift,
publication/replay, overlap/conservation, corrections and current authorization.
The owned API/browser suite exercises native saved trades, shared hedge scenarios,
REC delivery/inventory and desktop/phone forms, using only its own disposable
database. Run the combined workflow from this repository:

```sh
python3 tools/run_preview.py --check --structured-power-check \
  --pg-bin /path/to/postgresql/bin --dotnet /path/to/dotnet \
  --browser-check --browser /path/to/chromium
```

Local qualification on 2026-11-16 used the pinned .NET 10.0.402 SDK and Node
24.7.0, stock PostgreSQL 16.14 and 18.1, and an owned Chrome profile. These results
record the D412 legacy profile; they do not qualify the D417 assembly increment:

| Check | Verified result |
| --- | --- |
| Managed core and targeted API checks | 773 core checks; retained operating/REC programs, independent Side selection and exact hedge-result checks pass. |
| Facility persistence | 44 native cases, including capped storage, concurrent retries, stale heads, certified reads and authority expiry after waits. |
| Retained program upgrade | Sixteen predecessor helpers reject altered execution/security metadata; supplied-plan source grammar admits only the explicit flat-contract profile. |
| Operating native admission | 30 behavior groups pass, including exact fuel/storage/solar quantities and closed parameter types. |
| REC inventory | 27 native behavior groups pass, including certified corrections, original-fact reassertion and concurrent first-outcome replay. |
| REC forward native admission | Authority, raw-table denial, exact assignment coverage, JSON shape, payment timing and sealed-program requirements pass. |
| Owned API workflow | Thermal 760, solar 500 and fixed battery 610 reopen at their independent expected PVs. The selected outright battery returns 34.495 with price delta 8.1. REC evidence conserves 100 issued as 60 transferred plus 40 retired; cross-account delivery-capacity admission and release pass. |
| User interface | 1,942 frontend checks and 25 live API-backed browser checks pass; financial desktop/phone screenshots were inspected. |
| Repository checks | 142 Python checks and the standalone dependency boundary pass. |

Optimization, stochastic flexibility, external registry submission, automatic
issuance, shared-resource dispatch and broader settlement remain separate
qualification gates. The implementation and local checks do not establish
production capacity or authorize schema/application activation.
