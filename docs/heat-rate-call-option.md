# Heat-rate call option (D431)

## Extrinsic modeling scope

The daily European spread-call strip below (`HeatRateCallInstrument`,
`spread_call_kirk_lognormal_v1`) already prices independent daily option time
value from power/fuel volatility and correlation marks (including unified
monthly curve marks and opt-in ATM listed-option surface bindings under D537).
Separately, constrained intertemporal thermal power tolling extrinsic valuation
(Increment 8 Slice 8C,
[D577](decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c))
is implemented on branch `power-tolling-extrinsic-8c` and constrained extrinsic
battery storage optimization (Increment 8 Slice 8D,
[D579](decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d))
is implemented on branch `battery-storage-extrinsic-8d` (both pending review,
merge and deployment); see
[extrinsic thermal tolling](structured-power-trading.md#extrinsic-thermal-tolling-valuation-d577)
and
[extrinsic battery storage](structured-power-trading.md#extrinsic-battery-storage-optimization-d579).

Open **New trade → Structured → Heat-rate call option** to book the daily strip.
Record pair-specific spread marks through the API (or unified monthly curve
volatility and correlation marks through **Markets → Volatility & correlation**),
then open the booked trade in the Blotter to inspect its exercises and valuation.
The Terms tab shows the strip's present value when it is valued, and lists the
exercise days in the shared filterable table with a chart of each day's retained
energy per capacity unit. Select an exercise day's row to open its retained power
or fuel contract in Curves & prices. The read returns the strip's total value
only; values and exercise determinations by delivery day are not returned. Managed, database and HTTP
checks cover the model, booking and risk paths. A dedicated pair-specific
spread-marks editor, premium and capacity-payment cash, exercise determination
and settlement remain open. See [verification](#verification) and
[remaining work](#remaining-work).

## Contract

A generation toll written as an option: the holder may, each delivery day,
receive power at the market price against paying for fuel at a contractual heat
rate plus a strike per unit of energy. It is cash settled. For one delivery day:

```text
Payoff = Energy × max(PowerPrice − HeatRate × FuelPrice − Strike, 0)
```

`HeatRateCallInstrument` is a `SidedInstrument` with one `HeatRateCallSide`
membership at coefficient 1. The external trade quantity is capacity; a positive
quantity owns the option and a negative quantity has written it. Premiums and
capacity payments are separate cash bindings on the trade, as for other
structured contracts. The option Side contains no fee.

`HeatRateCallTerms` are the immutable economic definition:

| Term | Meaning |
| --- | --- |
| `Capacity` | Quantity reference of the external trade quantity |
| `PowerQuote`, `FuelQuote` | Outright quotes in one currency with positive quote multipliers (`> 0`, scaled to major currency via `ScaleByMultiplier` under D553 / migration `0521`) |
| `HeatRate` | `QuantityFactor` from the fuel quantity to the power quantity |
| `Strike` | Nonnegative price in the power price unit |
| `ExerciseStyle` | `daily_automatic_cash_exercise_v1` |
| `Model` | `spread_call_kirk_lognormal_v1` |
| `DayCount` | `act_365_fixed_instant_v1` |
| `Exercises` | Ordered delivery days |

Each `HeatRateCallExercise` states its delivery day, exercise instant, payment
instant, energy per unit of capacity, the exact power and fuel curve requests it
is valued from, and its mark bucket. Nothing is generated from a calendar or a
block name inside the Side: booking expands the period once and retains the rows.

## Exercise schedule

`HeatRateCallSchedule.Expand` turns a delivery period into those rows from
explicit inputs only:

- the delivery clock, interval length and hours block (`DeliveryHours`, with its
  holidays), which give each operating day's energy per MW; a day with no hour
  of the block has no exercise, and a 23- or 25-hour day keeps its actual energy;
- `HeatRateCallExerciseRule` (`business_day_lead_local_cutoff_v1`): the holder
  schedules a day at a local cutoff a stated number of business days before it,
  at least one, on a stated calendar. Days after a non-business day share one
  cutoff;
- the monthly `PaymentRule`, applied to each delivery month;
- each curve's dated contracts. A day needs exactly one contract delivering it
  on each curve; none or several refuses.

Each delivery month is one mark bucket with a stable identity. A period with no
deliverable hour, an uncovered calendar day or a payment before its exercise
refuses with `heat_rate_call_schedule`. Cutoffs, leads, blocks and calendars are
configuration supplied to the operation; none is built in.

The strike is nonnegative so that the fuel cost plus strike stays positive under
every price shock. Negative power prices are outside the lognormal model and
refuse.

## Booking

Migration `0367_heat_rate_call_bookings.sql` retains a booked option in
`trading.heat_rate_call_instruments` (terms, with exact-version references to
the market definition, both curves and quotes, the clock, the hours block, both
calendars and the payment rule), `trading.heat_rate_call_exercises` (one row per
operating day, each bound to the curve member it is valued from) and
`trading.heat_rate_call_trade_revisions` (book, parties and the signed capacity).
Migration `0468_heat_rate_call_instrument_reuse.sql` (D516) adds canonical
economic equivalence (`economic_terms`, `economic_hash`) on
`trading.heat_rate_call_instruments` and separate per-trade `binding_id` /
`trade_facts` on `trading.heat_rate_call_trade_revisions` without altering
historical immutable rows. Rows are immutable and closed to the runtime role.

`security.book_heat_rate_call(catalog, body, prepared, valuation)` takes the
closed `heat_rate_call_trade_v1` command and the expanded exercises. It requires
booking authority and:

- selected `exerciseStyle`, `model`, `dayCount` and exercise rule versions; no
  alternative is substituted;
- two outright curves of different commodities in one currency with positive
  quote multipliers (`> 0`, D553 / migration `0521`), and a capacity quantity
  of the power commodity;
- exercises in strictly increasing delivery order inside the period, each
  exercised after the booking instant and no later than its delivery day, with
  one payment instant per delivery month and positive energy;
- for each day, the contract that is the only member of its curve delivering
  that day.

A retried command returns its first outcome; the same command identity with
different content refuses. The same terms, book, parties and quantity under a
new command identity are the same fact and return the existing trade unchanged
(D238), so a second identical option is not created. A different quantity, book,
counterparty or facility attribution is a new trade with its own `binding_id`;
when its canonical strip terms and exercises match an already-retained
`trading.heat_rate_call_instruments` row in the same catalog, it reuses that
existing `instrument_id` instead of creating a duplicate instrument or duplicate
exercise rows (D516).
The database does not recompute the hours block: energy per day is the managed
schedule's output and is retained as booked.

`security.read_heat_rate_call_positions` returns the retained terms, exercises,
shared `instrument_id` and per-trade `binding_id` for trades visible under the
selected knowledge context, to the runtime and the read-only risk worker.

## Managed operations

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /heat-rate-calls/catalog` | `ReadTrades` | What the entry ticket chooses from under the selected working snapshot: outright curves with their commodity, currency and units, capacity quantities, clocks, calendars, published block products, payment conventions, the supported exercise, model, day-count and exercise-rule versions, and the booking directory. It states whether this account may book. |
| `POST /heat-rate-calls/book` | `BookTrade` | Resolves the clock, hours block, calendars, payment rule and both curves under the selected working snapshot, expands the exercises and calls the native booking. A replayed command returns its first outcome. |
| `POST /heat-rate-calls/status` | `ReadTrades` | The outcome of a booking command. |
| `POST /heat-rate-calls/get` | `ReadTrades` | One booked option as the blotter lists it, with its exercises; valued, or with the reason it is not. |
| `POST /volatility-marks/record` | `ImportObservations` | Records unified monthly volatility marks (`trading.volatility_marks`) effective at the selected working snapshot's instant for both physical gas and heat-rate-call conventions (D537). |
| `POST /correlation-marks/record` | `ImportObservations` | Records unified monthly cross-commodity correlation marks (`trading.correlation_marks`) effective at the selected working snapshot's instant for both physical gas and heat-rate-call conventions (D537). |
| `POST /curve-marks/read` | `ReadMarketData` / `ReadTrades` | Reads unified monthly volatility and correlation marks in force under the selected context (also authored via **Markets → Volatility & correlation**). |
| `POST /spread-marks/record` | `ImportObservations` | Records pair-specific marks effective at the selected working snapshot's instant. |
| `POST /spread-marks/read` | `ReadTrades` | Reads pair-specific marks in force under the selected trading context. |

The published heat-rate policy and ordinary views continue to use pair-specific
marks. The new unified curve source is available only through an explicitly
selected portfolio Risk policy; neither source is inferred from the other.

Booking and marking refuse a historical view. A booked option is an ordinary
position: it is in position facts, the single-position read, the risk trade
directory, portfolio valuation and the blotter, under instrument type
`heat_rate_call` and measure `heat_rate_call_present_value`. `HeatRateCallPortfolio`
deduplicates loaded strips by `instrument_id`, validates them with
`InstrumentIdentityMap.Retain`, and evaluates each shared unit strip once per
affected scenario across trades and books in both portfolio risk and the blotter.
On the blotter, a strip without pair-specific marks for every delivery month,
with an elapsed exercise day, or with a forward at or below zero is isolated and
listed with that reason and no value without withholding other strips. A portfolio
valuation or risk run that includes such an option refuses instead. Risk using
the explicitly selected curve source also refuses an unavailable ATM surface
binding or slice.

### Entry ticket

In **New trade → Structured → Heat-rate call**, the power and fuel references
sit on either side of the cash-settled option terms and stack in a narrow
ticket. An optional thermal facility profile supplies both pricing points and
their curves. On an unlinked call the trader chooses the curves independently.
The trader also chooses the exercise style, model, day count and exercise rule.
A fuel curve must quote another commodity in the power curve’s currency. The
capacity unit must match the power commodity and the block product must use
the chosen clock. Buy or sell gives the sign of the capacity. Every other number is
sent as entered for the booking to judge, and a refusal is shown in the
backend's words. A request whose outcome is unknown is retained per person and
can be checked or retried as sent, never edited. Premium, capacity payment and
discounting are drawn as Coming soon and send nothing. The ticket does not
preview the expanded exercise days before booking; the booked option's detail
view lists them in a table. While the ticket is open the assistant is told a heat-rate
call option is being entered (page identity `blotter_new_heat_rate_call`,
migration `0369_heat_rate_call_entry_page.sql`) and reads none of it.

Booked options are valued undiscounted: no discount binding is retained with
the option yet, and the valuation setup states that explicitly.

## Marks

`HeatRateCallMarks` supply, for exactly each bucket the strip uses, an annualized
log-return volatility for the power forward, one for the fuel forward and their
correlation, under `spread_marks_log_return_held_v1`. They are a pricing binding:
they change `PricingBindingIdentity` and never the economic identity. A strip
without marks is unpriced; a missing, extra or duplicated bucket refuses. No
volatility or correlation is inferred from a price history, a listed option
surface or another product without an explicit binding.

The published portfolio policy, existing Blotter and single-trade views retain
pair-specific `trading.spread_marks` under `spread_marks_log_return_held_v1`;
`/spread-marks/record` and `/spread-marks/read` remain available under their
existing authority and temporal rules. D537 (merged on `master`) adds an
explicit `heat_rate_call_mark_source_v1` selection of
`curve_marks_log_return_held_v1` for portfolio Risk. That mode reads each curve's
volatility from unified marks or its explicitly bound listed surface, and the
pair correlation from unified marks. It never falls back to pair marks when a
selected curve input is missing. No automatic migration of existing pair marks
is selected, since different pairs can state different values for one curve.

In the explicitly selected curve-mark mode, the two volatilities are declared as ordinary `VolatilityInput`s tagged with
their `CurveVolatilityTermStructures.TargetId` (or bound listed surface revision)
and exact `YYYY-MM` `BucketMonth`, so whole-curve, monthly-bucket, listed-surface
(when ATM-bound), and Joint Risk Vanna/Volga/Cross-volga shocks reach them
through the shared scenario layer. Correlation is read from the binding and is
held through every scenario. There is no correlation shock.

## Valuation

Each day ahead of the calculation clock is one European call on the spread,
valued by `KirkSpreadCall` with exact 30-digit decimal arithmetic:

```text
A      = HeatRate × Fuel + Strike
s      = FuelVolatility × HeatRate × Fuel / A
σ²     = (PowerVolatility − ρ·s)² + s²·(1 − ρ²)
d1     = (ln(Power / A) + σ²T / 2) / (σ√T),   d2 = d1 − σ√T
Premium = Power × N(d1) − A × N(d2)
```

`T` is the exact time from the calculation clock to the day's exercise instant
over a 365-day year. The forward premium is rounded once, half-even, to 18
digits, multiplied by the day's energy and discounted with the declared factor
for that day's payment. At a zero strike the formula is the exact exchange
option; with a certain fuel price it is Black-76 at the combined strike.

The Side resolves both forwards from the supplied scenario and declares both
curve requests, both volatilities per bucket and every payment's discount input.
Its time dependence runs from the calculation clock to the first exercise.
Risk is the ordinary base/up/down repricing; nothing allocates exposure between
power and fuel outside it. The model is smooth in both prices and declares no
price step.

A delivery day at or past its exercise instant is a determined cash amount.
This profile does not own that determination, so a strip with an elapsed day
refuses with `heat_rate_call_exercise` rather than valuing the day at zero or at
a forward price.

## Verification

`dotnet run --project tests/OpenEtrm.MarketData.Checks -- --spread-options`
runs 21 checks:

- The model against `tests/fixtures/spread_option_oracle.py`: ten synthetic
  cases agree with an independent 60-digit evaluation within 1e-24, and stay
  within 0.1% of the long price of a conditional numerical integral that does
  not use the approximation (largest observed distance 0.062%, at two years and
  zero correlation). Certain-fuel, zero-variance, monotonic and refusal cases.
- The instrument through the shared risk engine: base value, power and fuel
  shocks, a written strip, a volatility shock by input identity, a later clock,
  the declared inputs, economic versus pricing identity, and refusals for an
  elapsed day, incomplete marks and invalid terms.
- The schedule: a weekday peak block after a holiday, a period across two
  months, an all-hours block across a weekend and a 23-hour day, and refusals.

The default managed suite passes unchanged at 785 checks.

`python3 tools/check_heat_rate_call_storage.py --pg-bin <PostgreSQL 19 bin>`
applies the whole migration chain to an owned database and runs seven checks on
the booking: authority and closed tables, malformed commands, unselected
policies and unknown references, exercise ordering and contract coverage,
request replay, the same-fact no-op, immutability, and position reads at and
before the booking instant.

`python3 tools/check_spread_mark_storage.py --pg-bin <PostgreSQL 19 bin>` runs
five checks covering publication authority, bounded values, request replay,
revision order, immutability, historical reads and mixed batches containing a
superseded mark.

`web/tests/heat-rate-call-ticket.test.mjs` runs nine checks on the ticket's
state: nothing offered ahead of its parent choice, the narrowing of fuel curves,
capacity units and block products, a choice cleared rather than replaced when
it is no longer offered, the exact booking terms a complete entry becomes for
both payment rules and both directions, and each missing value asked for by
name.

`python3 tools/run_preview.py --check --structured-power-check` (via
`tools/check_heat_rate_call_http.py`) exercises HTTP catalog, booking, marking,
Blotter valuation and portfolio risk runs over booked heat-rate call options
(including shared-instrument reuse, price/volatility sensitivities, and D537
unified curve-mark / ATM-bound surface risk). The model's numbers are checked
against the oracle in the managed suite, not recomputed over HTTP. The ticket
and the booked option's blotter detail were looked at once by hand in a browser
against the synthetic preview; no dedicated automated browser check covers them.

## Remaining work

1. A dedicated pair-specific spread-marks editor (unified curve volatility and
   correlation marks are authored via **Markets → Volatility & correlation**,
   `web/src/curve-mark-view.ts`, D537; pair-specific `/spread-marks/*` routes
   remain API-only), a read of pair-specific spread marks and request outcomes
   for an account without trade access, and a preview of expanded exercise days
   on the ticket before booking.
2. Premium and capacity-payment cash bindings at booking.
3. A retained discount binding, so payments are discounted.
4. Recorded daily exercise determinations from published index prices, and the
   resulting settlement cash. Until then an option stops being valued when its
   first exercise instant passes.
5. Dedicated browser verification over booked options; a correlation
   sensitivity, once its shock contract is selected.
6. Amendment and close-out.
7. Intraday or hourly exercise, physical delivery, start costs, minimum run
   times and other unit constraints. The
   [supplied-plan thermal toll](structured-power-products.md) remains the
   contract for those.
