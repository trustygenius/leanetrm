# Regional currency examples

## Product boundary

These examples demonstrate currency-specific prices, yield curves and discounted
bookings, not FX translation. Quanto/compo payoffs and cross-currency commodity
settlement remain unsupported, and this December 2020 preset does not seed an
AECO product or live Canadian/European feeds; see merged
[D552–D553](decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace),
merged Phase 4
[D563–D565](decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes),
and the [currency capability boundary](currency-and-price-units.md#implemented-multi-currency-scope-and-fx-boundary)
for user-supplied FX tables, unit/multiplier conversion, regional CSV/JSON and
EPEX SPOT DST power intake, captured IANA DST gas-day clocks and bookable FX
Forward/Swap hedges.

`regional_currency_examples_v1` is an explicitly selected, bounded synthetic
preset. It extends the standard December 2020 example without replacing its USD
sources, exact references, currency discount default or booked trades.

```sh
python3 tools/run_preview.py --pg-bin /path/to/postgresql/bin \
  --dotnet /path/to/dotnet --with-regional-seed
```

The preset records **NYC Close**, at 16:00 `America/New_York`, and **UK Close**, at
16:30 `Europe/London`. Each uses its own published clock and a Monday–Friday
synthetic calendar without holiday exclusions. Samples cover 15 July and
15–18 December 2020. UK cutoffs are respectively 15:30 and 16:30 UTC; NYC cutoffs
are 20:00 and 21:00 UTC. July has newly authored synthetic observations before
both cutoffs; original December observations are never retimed. They repeat the
values of 15 December. A contract that had settled finally by then may still trade in
July, so its value is recorded as an ordinary price of the curve that marks it, and
that curve lists the contract. A final settlement without exactly one such price role,
and any fixing, is refused with `regional_seed_source`. A contract that had expired by
15 December without a value in that frame has no July price, and the July closes leave
it out although it was still trading.

Each close keeps every observation of its day's example frame, with the custom curve
exception described below, and lists that frame's contracts that are still live at its own
instant. New York's cutoff is hours after the
16:00 UTC example frame, so an hourly contract that expires in between is listed at
the UK close and not at the NYC close. An expired contract stays only where its
curve freezes final settlements and that settlement is among the pins. A curve left
without a contract stays required, and recording that close refuses.

A close must carry every curve of its session. A curve leaves the sessions only once
none of its contracts is live; each session then gets a further version from that
day. A day whose frame lacks a curve that is still live is refused with
`regional_seed_curve`, naming the day and the curve.

The currency directory contains USD, GBP, EUR and CAD. GBP, EUR and CAD each have
their own outright forward, index, observations, exact currency discount default
and interest rate curve. Their three dated zero-rate pillars are 19 December 2020,
3 February 2021 and 3 February 2022. All three curves explicitly use decimal annual
marks, simple compounding, Actual/365 Fixed, log-linear discount interpolation and
no extrapolation. The synthetic marks are independent examples, not benchmark
rates or FX conversions.

Three booked swaps consume these inputs through the ordinary booking operation,
including retained independent Side schedules. Each receives ten units of its
own January 2021 floating price and pays its own fixed price, with discounting
enabled. The declared payment rule is three calendar days after the final delivery
day, unadjusted: 3 February 2021. Quotes reuse the standard example's explicit gas
quantity/unit and location. These are generic synthetic contracts; this preset
does not implement a UK, continental European or Canadian gas market product.
CAD supplies a working pricing example. [AB-NIT 7A scenarios](aeco-7a.md)
are available separately. A bookable regional market setup still requires
authorized reference data, series and calendars.
The trades are economically booked at the July UK sample, so they can be inspected
at every seeded regional close.

Add `--with-ppa` to load the [PPA examples](experimental-ppa-testing.md) as well.
They are booked at the example's 16:00 UTC close before the regional seed retires
that session from discovery. Their catalogue runs past 2022, so the regional
sources take the effective period of the standard definition they extend. That
period is recorded once: a database in which an earlier version of the seed recorded
2020–2022 cannot add these examples to a longer catalogue, and the seed refuses with
`regional_seed_period`. Start a new preview instead.

Add `--with-custom-curves` to load the [custom curve panels](custom-curves.md), with or
without the PPA examples. Recording a regional close prices every listed curve, so with
this preset the 17 December frame includes the published final settlement that the plain
custom curve preview leaves out. The panels' other days, from 18 November to 31 December,
stay in the retired 16:00 UTC session; the regional sessions have the five seeded days
only. The July closes leave out the November 2020 future and the daily forwards of 1–14
December, which have no value on 15 December. The `ng_prompt` and `ng_balmo` recipes work
at the December regional closes and refuse at the July ones, which lack the contracts
they select.

`ng_average` samples earlier days at the close's own UTC time. The monthly panel therefore
has its day's price a second and third time in this preset, at the New York and the London
cutoff of every panel day, weekends included. These are further synthetic observations with
the same value; the 16:00 UTC ones are not retimed. The December closes keep the monthly
prices of their own cutoff instead of the frame's 16:00 UTC ones, so a corrected price of a
close reaches the averages of that session's later closes and not those of the other
session. [Day-end risk history](risk-factor-history.md) takes a day's latest settlement,
which on panel days is then New York's, so it does not see a corrected UK price. The recipe
returns values at all eight December closes. It refuses with
`missing_observation` at the July ones, because the panel starts on 18 November. The other
panels have their 16:00 UTC prices only, so an average of them still refuses.

`tools/regional_seed.py` loads new source revisions and prepares exact source
matrices and stable command IDs. `tools/OpenEtrm.Seed` publishes the catalogue and
close sessions, grants capture authority, records qualified closes and books the
swaps through existing authorized operations. HTTP and seeding share
`SwapBookingOperations`, so retained Side publication is part of both paths.
Hosted loading requires explicitly supplied source/installation, portfolio,
party versions and the owner's current authenticated session. It verifies market
permissions and ownership of the exact reference catalogue before and after each
privileged source phase, including after read/constraint completion. Helpers are
session-local and disappear when the seed connection closes.

Repeated or interrupted runs verify existing exact facts and resume without
duplicating source rows, definitions, observations, closes or trades. Conflicting
terms under the same seed version refuse; changing financial terms requires a new
explicit revision. The source publication gate also serializes concurrent resumes.
Existing financial contexts are never imported or saved. Closes retain their own
input evidence, and each operation/job attempt constructs its runtime context.
No schema migration or new persistence table is required.

The old synthetic UTC bootstrap convention is retired from discovery while its
retained closes stay readable. If any published version of that session has another
calendar or cutoff, it is no longer the bootstrap convention and stays listed; its
earlier closes hold no regional prices, so they cannot value the currency swaps. Fresh preview users move from that known bootstrap
selection to NYC Close. A subsequent seed run preserves UK or another personal
selection. Additive hosted runs leave personal selections unchanged.

## Qualification

```sh
python3 tools/run_preview.py --pg-bin /path/to/postgresql/bin \
  --dotnet /path/to/dotnet --regional-seed-check --check
```

The reference CI group includes this gate. It exercises an interruption after a
committed mapping and two concurrent resumes, native winter/summer close
qualification, independent discount-factor and booked-PV calculations, unchanged
USD holdings, retained-worker parity and a complete repeated seed. Disposable
hosted admission checks cover read-only actors, shared read-only reference scope,
expired sessions, sign-in/role deadlines during a phase and revoked replay.
Successful source phases revoke their temporary-schema runtime grants before
commit; admission checks verify that no such grants remain.
The focused reference demo separately qualifies the shared HTTP booking path.
A separate `--regional-seed-startup-check` in the trading CI group runs the full interactive seed,
including the compiled date schedules and mappings and the demo curve shocks, checks
initial discovery and then removes its owned database. It runs alone: other named checks
and `--check` are refused. It requires both regional
close conventions with five closes each at their own cutoffs, and the selected NYC
convention, while allowing the additional synthetic close and end-of-day sessions
supplied by the standard seed. The PPA CI group repeats it with `--with-ppa` and the
portfolio CI group with `--with-custom-curves`. Each also fails if a regional close leaves out a live curve of its
session, a live contract that the other session lists that day, or a live contract of a
listed curve whose price is among its pins, or if it holds the final settlement of a
contract that still trades. It does not report contracts without a price, as in July.
With custom curves it also checks that each December close holds the monthly prices of its
own cutoff, the `ng_average` values at every close and the reach of a corrected price.
Schedule authoring captures a new context after selecting its author; no read reference crosses a profile change.
Full CI, release packaging and installation activation remain separate gates.

Local qualification passed on .NET SDK 10.0.402 and unmodified PostgreSQL 18.7:
ten regional closes, three currency curves with nine rate pillars, three booked
discounted swaps, exact preservation of 24 USD holdings, independent numerical
oracles, retained-worker parity and unchanged business facts on replay. The
interactive startup, existing reference-demo and scheduled booking/amendment
gates also passed, alongside 178 Python checks. These are bounded functional
results, not capacity measurements.
