# Physical power curves and hourly settlement

## ISO product boundary

The implemented power curves and LMP captures below are inputs to supported
physical/PPA valuation. Slice 1 ISO market contracts, versioned pricing nodes,
exact-rational node remaps, multi-component LMP validation/spreads and
unit-basis-aware auction clearing marks (D548, PR #531, see
[ISO market topology and LMPs](iso-topology-and-lmp.md)), Slice 2 FTR/CRR/TCR/TCC
obligation booking, nodal/path-spread/MTA valuation, generic scenario risk,
award intake and participant-account operating-hour funding (D561, migration
`0527`, PR #554, see [ISO FTR / CRR / TCR / TCC obligations](iso-ftr-obligations.md)),
and Slice 3 FTR/CRR options, ARRs with atomic self-schedule conversion, bid
staging and clean-room PJM/ERCOT ISO credit assessment (D567, migration `0533`,
PR #554, see [ISO FTR / CRR options, ARRs, bid staging and ISO credit](iso-ftr-options-arrs-credit.md))
are merged on `master` (deployment qualification remains separate), leaving
existing `power_data.prices` and PPA settlement unchanged. Slice 4 daily operating-day
ISO virtuals and convergence bids (`INC`, `DEC`, PJM `UTC`, ERCOT `DAM PTP`) is
merged on `master` in PR #560 (D574, migration `0538`; deployment qualification
remains separate; see [ISO virtuals and convergence bids](iso-virtuals-and-utc.md)). ISO charge-code settlement reconciliation
(Slice 5), capacity/ancillary services (Slice 6) and DA/RT physical
schedules/IBTs (Slice 7) remain unimplemented. Virtual PPAs are a different,
supported contract. Transmission scheduling and dispatch remain in the
[Scheduling roadmap](scheduling-roadmap.md).

ISO/RTO charge codes, billing determinants, shadow estimates, resettlements,
disputes and statement/payment reconciliation are planned front-to-back scope
through [market-specific settlement modules](iso-settlement-charges.md).
Their absence here is a current implementation boundary, not a permanent product
exclusion. The price and PV consumers below do not implement those workflows.

D376–D381 implement a bounded forward-to-actual power valuation path. Prices
are synthetic in the executable examples; delivery dates, time zones, TOU masks
and averaging conventions remain explicit. The [booked close comparison](power-booked-roll.md)
records the full-month peak and shaped ATC examples.

## Supported behavior

| Area | Current support | Boundary |
| --- | --- | --- |
| Product forwards | Independent peak/off-peak futures-plus-basis curves using declared native dependencies | An outright mark creates no inferred futures exposure |
| Mixed tenor | A product's daily section splices into monthly contracts at a whole-month boundary | Explicit cutover; no inferred partial-month mark |
| Location lookup | One published power output composes the product curves and supplies the physical location assignment | Exact curve/output and activation versions; ambiguous assignments refuse |
| Market | A location has one day-ahead and one real-time curve; a delivery names the one it settles on | A named market without a curve refuses; new terms must choose where both exist |
| Trade products | All hours, peak and off-peak select the Side's delivery hours on the exact published TOU/calendar | Daily construction products and the trade's delivery product remain distinct |
| Firm hourly quantities | A profile retains 24 local-hour MW factors; linked cash consumes the same exact MWh | Nonnegative, nonzero aggregate, hourly all-hours profile; no automatic normalization |
| Hourly price shape | Explicit additive offsets calibrated over each full native daily 1x16/1x8 block | Monthly sources remain flat; no monthly shaping statistic is inferred |
| Captured prices | Curve-owned PJM hourly DA/RT source with exact publication/index/location/units/clock | Captured prices are not an assertion of official finality |
| Monthly quotes | The saved output declares balance-of-month or whole-month pricing | Whole-month residuals require complete flat monthly products and one settlement rule |
| DA replay | Explicit normal prior-day 13:30 Eastern release rule | Modeled availability; real capture and correction knowledge times remain unchanged |
| Held mark until due | An ended hour keeps its live mark as an estimate until a stated number of minutes after it ends | The lag is a required term of the output; a missing price after it refuses |
| Actual-only history | An activation may enroll a month-start prefix before its forward domain | Selected prefix hours require captured actuals and have no forward dependency |
| Booking and valuation | Future contracts and explicit bounded in-term fixed physical admissions use native Instrument/Side PV | In-term profile is one complete active month with the declared payment rules |
| Close comparison | Fixed contractual value change decomposes into fixing, forward marks and capture corrections | Unchanged holding/model, two exact ordered recorded closes and certified cutoffs, before payment |
| Risk | Existing immutable base/up/down scenarios revalue native Sides and their declared futures/basis dependencies | Graph worker enqueue/replay remains explicitly fenced |

## Physical mapping and graph composition

```text
Physical Side location + delivery product
    -> physical mapper and selected location activation
    -> exact published location curve/output
    -> product/native-contract ownership for each requested hour
    -> forward price or eligible captured LMP
    -> native Side PV using contractual hourly MWh
```

The physical Side retains location, delivery product and quantity terms, and may
name its market, day-ahead or real-time. A location has at most one curve for each
market ([D655](decisions.md#d655--a-power-location-has-a-day-ahead-and-a-real-time-price),
migration 0584; built, not merged). See
[Day-ahead and real-time prices at one location](#day-ahead-and-real-time-prices-at-one-location).
The location curve owns
its physical settlement publication, index, captured-source binding and
eligibility policy. There is no separate Side settlement override. An alternate
requires a distinct supported physical/pricing combination and its own
assignment; an invented ISO node or duplicate ambiguous assignment is not a
pricing selector. Existing gas/crude mapping and independent financial Side
contracts retain their behavior.

Product-specific curves remain useful on their own. Each futures-plus-basis
curve uses the ordinary arithmetic graph and exact contract mappings. Published
product splices may feed a `saved_product_forwards_v1` output. The lookup's graph
edges retain their ordinary dependency meaning; no conditional edge type or
trade-owned dictionary selects prices.

The bounded hourly output admits flat native monthly peak/off-peak branches,
daily native 16/8 branches, and explicit whole-month cutovers. Every demanded
hour has exactly one owner. A daily section takes its sixteen peak hours from the
selected TOU product version: HE08–23 for an Eastern product, HE07–22 for a
Central or Pacific one (D638). A daily block without a product window refuses. A
daily 1x16 source includes its own daily hours on
weekends and holidays; a weekday peak trade still consumes only its independently
selected weekday peak hours. No weekend price branch is added on top of an
already complete off-peak complement.

## Dates, grids and price statistics

Delivery periods, source expiry, publication availability, valuation time and
knowledge time are separate inputs. Native clocks generate half-open UTC
intervals with local operating labels and repeated-hour occurrences. Missing
spring hours are absent; repeated autumn hours have distinct UTC identities.
Exact holiday and TOU versions determine membership rather than labels such as
`pk`, `offpk` or `ATC`.

A workhorse example begins daily delivery on December 19, 2020 and switches to
monthly contracts on March 1, 2021. This uses explicit daily delivery periods for the
December remainder, January and February; it does not reinterpret a monthly
contract as a remaining-month quote. The cutover is selected explicitly. The
historical demo extrapolates current daily product patterns; it does not claim
that these exact contracts were listed historically.

Daily and monthly marks can have different statistics. The current daily
additive shape preserves each native block's duration-weighted mean. ICE monthly
off-peak uses an average of daily averages, which is generally different from a
pooled-hour mean. Monthly shaping therefore remains outside this admission.
The captured-price product inspection reports either statistic on request
(D640): the pooled duration-weighted mean, or the mean of each operating day's
own average with one weight per day. Both are diagnostics over collected
prices; a monthly mark is not converted from one to the other.
The public specifications for [daily peak](https://www.ice.com/api/productguide/spec/6590471/pdf),
[daily off-peak](https://www.ice.com/api/productguide/spec/6590503/pdf) and
[monthly off-peak](https://www.ice.com/api/productguide/spec/6590428/pdf) describe
those product conventions. No external price dataset is distributed.

## Day-ahead and real-time prices at one location

Assign a published output to a location once for each market. The output's own
settlement index has to be that market's. Assigning the same curve again returns the
first result; another curve for that market refuses.

In **New PPA**, the physical delivery has a **Market** choice next to its location, with
**Not stated in the contract** as the last option. Where one curve prices the delivery,
leaving the market open uses that curve. Where both do, unbooked terms cannot be valued,
checked or booked until one is chosen. The form asks by the curves recorded now, also
when it values at an earlier knowledge cutoff. The booked trade shows the market in its terms,
and the valuation evidence lists the market that priced it.

| Delivery names | Location has | Priced by |
| --- | --- | --- |
| Nothing | One curve | That curve |
| Nothing, booked before the second curve | Two curves | The first curve, unchanged |
| Nothing, new terms | Two curves for that delivery | Refused: choose the market |
| Nothing, new terms | Two curves, one or none for that delivery | The first curve or an ordinary assignment, where it covers the delivery |
| Nothing, amending terms that name none | Two curves | The first curve, unchanged |
| Nothing, amending any part that names one | Two curves | Refused: choose the market |
| Day-ahead or real-time | A curve for it | That curve |
| Day-ahead or real-time | No curve for it | Refused; never the other market's curve. A booked one is listed as not valued |

At a synthetic hub with day-ahead and real-time marks of its own, two otherwise
identical November contracts for 1 MW are worth 6,080 on day-ahead and 8,340 on
real-time. An earlier contract that names no market keeps its day-ahead value
after the real-time curve is added. Books, positions and risk take each contract
at its own market.

## Quantity shape and price shape

`local_hour_contractual_mw_factors_v1` retains 24 factors on an exact immutable
physical Side. The factors scale its one-MW contract basis; they are firm
quantities rather than capacity-factor forecasts. The existing schedule
compiler emits native quantity literals and the linked consideration Side uses
the same MWh. Both occurrences of a repeated local hour receive that hour's
factor. Legacy profiles without factors preserve their prior economic identity.

`daily_native_block_additive_v1` instead retains one exact additive interval
series on the curve output. For a block mark F and raw offsets s, the existing
calibration computes `price[h] = F + s[h] - duration_mean(s)`. This mean is
independent of the consuming trade's quantities. The saved output validates the
complete exact daily branch set, quote, references, clock, cadence and series
kind; incompatible or hidden sources refuse publication and read admission.

For 2 MW from 07:00–15:00 Eastern and 1 MW otherwise, raw offsets of +4 in
those eight hours and -4 otherwise give mark+4/mark-4 within daily 1x16 and a
flat daily 1x8 price. December contains 744 intervals and 992 MWh. A flat 1 MW
consumer has no price-shape premium. A nonuniform quantity can have a premium;
mark preservation does not establish unique or market-replicable hourly prices.

## Monthly quote convention

In **Compose power intervals**, select physical settlement and set **Quote
convention for unfixed hours**. One `projectionPolicy` applies to both native
products of that version. The version retains it through save, publication,
activation and valuation. Migration `0566` extends publication validation.
Existing versions keep their original terms. Missing, unknown or combined
conventions on a settled output refuse.

- **Balance of month** (`flat_native_mark_replace_actual_v1`) keeps the native
  forecast on each unfixed hour. Each eligible actual replaces its hour once.
- **Whole month** (`flat_whole_month_residual_v1`) treats each monthly mark as
  the duration-weighted mean of its complete product. Choose flat forwards
  and first-of-month boundaries. Each peak or off-peak source must supply
  one complete contract per month. An optional one-day contract on the same
  source prices the corresponding product hours on that date. Two daily
  marks on the same product date, partial monthly contracts, tenor splices,
  price shapes and actual-only prefixes are incompatible with this policy.

For each live monthly constraint, subtract the price times duration of
eligible actuals and the remaining daily-quoted hours from the monthly mark
times total product duration. Divide by the remaining unquoted duration.
An actual supersedes its daily mark for that hour. A single requested residual
hour still depends on fixings and daily marks elsewhere in the same product
month. The two products calibrate independently. Repeated clock hours count
separately, and a fully fixed product needs no live mark.

For a synthetic January with 320 peak hours, five 16-hour days at 90 and a
whole-month mark of 60 leave `(320 × 60 − 80 × 90) / 240 = 50`. The reconstructed
mean is 60. At 50 MW against a strike of 50, the spread is 160,000 whether
the five days are daily marks or eligible actuals. With just 4 January fixed at
80, the whole-month residual is exactly 1,120/19 and the spread stays 160,000.
Using 60 as the balance-of-month forecast instead gives 176,000.

## Forward-to-actual resolution

`power_captured_hourly_v1` requires matching publication/index, PJM location,
DA/RT statistic, exact reference bundle, hourly clock and quote unit. The curve
replaces an eligible interval's complete forward price with its captured LMP;
it does not add the LMP to futures or basis. Missing selected ended hours refuse.
Whole-month pricing also requires due fixings outside a sparse request when
they contribute to its residual. An unrelated product needs no marks or fixings.

Under `flat_native_mark_replace_actual_v1`, unfixed live hours keep their existing
forecast. A partially fixed shaped block keeps its original full-block
calibration and still requires every calibration cell. A fully fixed block,
actual-only prefix or monthly-only request needs no daily shape cells. An
expired anchor with unfixed hours refuses; there is no frozen-price carry or
whole-period residual recalibration.

The selected captured-at-valuation policy and
`pjm_da_normal_release_replay_v1` are distinct. Replay models normal DA release
at 13:30 civil Eastern on the preceding day, including DST. It selects only
released operating days and the capture revision visible at the explicit
certified cutoff. It does not backdate capture knowledge, assert an observed
release or make revisions final. Later corrections remain new visible facts.

`captured_held_mark_until_due_v1` (D639) is for prices published after
delivery, such as real-time LMPs. It carries `settlementDueMinutes`, from 1 to
10080, with no assumed value. An hour that has ended, whose price is neither
collected nor due, is awaiting its actual: it keeps its live native mark, or
its shaped forecast, as an estimate and stays a dependency of that mark. A
valuation under `estimate_until_actual_v1` values it and labels it estimated;
`require_actuals_v1` refuses. After the due instant a missing price refuses,
and an awaiting hour whose native contract has expired refuses the same way,
because there is no mark to hold. The lag is a fixed number of minutes, not a market
operator's publication timetable.

An actual-only prefix belongs to an exact activation revision. It may be
enrolled for a day-ahead release-replay output or, in either market, for a
held-mark output. A fresh
activation may carry the unchanged enrollment only from its immediate
predecessor after validating the new output. Retries return the first outcome;
incompatible outputs or changed prefix facts refuse atomically.

## Qualification and remaining work

Native checks cover product partitions, sparse demand, genuine 23/25-hour days,
quantity/linked-cash conservation, independent numerical oracles, daily shape
calibration, partial and complete fixing, and shared base/up/down Side PV.
Owned HTTP checks cover publication/source compatibility, saved graph references,
booking/retry, immutable hourly profiles, corrections and historical replay.
The [close comparison](power-booked-roll.md) records additional populated preview
qualification; that is not a production finality or accounting claim.

Still separate: monthly price-shaping statistics, daily marks spanning multiple
monthly products, subhourly graph products, an hourly
quantity-profile authoring screen, observed ISO release/finality integration,
graph worker custody, cash/invoices, physical accounting and futures margin.
The proposed affine owner/gain/offset optimization has not been qualified or
benchmarked. This implementation claims no new latency or throughput result.
