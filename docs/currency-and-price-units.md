# Exact currency and price units (D438)

The [FX reporting design](fx-reporting-design.md), merged
[D552](decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace)
and merged Phase 4 decisions
[D563–D565](decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes)
add user-supplied observed FX tables, explicit conversion calculators,
persisted `fx_convert` custom curve nodes, durable `risk-worker` FX table
pinning, table-backed Blotter/P&L/risk reporting translation, symmetric
base/up/down FX Delta/Gamma and bookable FX Forward / FX Swap hedges alongside
managed zero-basis CIP FX curves. Cross-currency commodity settlement, basis
calibration and quanto/compo payoffs remain later phases.

## Implemented multi-currency scope and FX boundary

Supported currency-denominated trades select compatible forward/index inputs and
an exact currency-specific discount curve. The [regional preset](regional-seed.md)
adds GBP, EUR and CAD examples alongside USD. Yield/zero-rate definitions retain
explicit day count, compounding, interpolation and extrapolation; payments consume
their own curve's discount factors.

Merged on `master` (PR #531, D552–D553, migrations `0520`–`0521`; deployment qualification remains separate):
- **Explicit FX translation and risk:** Users can author immutable observed FX
  spot/forward tables (JSON or backend-parsed CSV), convert money amounts and
  unit prices across currencies, units and quote multipliers (such as AECO
  `CAD/GJ ↔ USD/MMBtu` and UK NBP `GBP/therm_ec × 0.01 ↔ EUR/MWh`) under explicit
  paths, and opt into reporting-currency totals and base/up/down FX Delta/Gamma
  on the Blotter, Trading P&L and Portfolio Risk previews without mutating
  native totals or instrument PV. A unit price conversion requires explicit
  source and target multipliers; a missing one is refused, never taken as one.
- **Regional commodity foundations:** Positive sub-unit quote multipliers (for
  example UK NBP `GBP/therm_ec × 0.01`) are admitted across heat-rate calls,
  certified LNG cargo cash/composition, crude indexed/receipt cash, gas
  storage, curve/vol marks and power settlement previews. Captured IANA DST
  gas-day clocks (`ref_data.clock_captures`, 23h/24h/25h operating days) are
  admitted for physical gas and gas storage alongside fixed-offset clocks
  (`America/Edmonton`, `America/Chicago`, `Europe/London`, `Europe/Amsterdam`).

Merged on `master` (PR #554, D563–D565, migrations `0529`–`0531`; deployment qualification remains separate):
- **Durable worker FX pinning & persisted `fx_convert` custom curves (D563, `0529`):**
  `risk.job_fx_tables` pins exact D375-visible FX tables (`reporting_fx_v1`,
  `custom_curve_fx_v1`, `instrument_fx_v1`) for `risk-worker` replay with
  bit-for-bit parity, and `fx_convert` custom curve nodes persist and validate
  converted price units in PostgreSQL.
- **Regional exchange intake multipliers, exact therms & EPEX SPOT DST intervals (D564, `0530`):**
  Exchange settlement and STP intake admit positive `quote_multiplier`, refuse
  bare `"therm"` in favour of exact `therm_ec` (`52753/500000 GJ`) or
  `therm_us` (`263701/2500000 GJ`), and add operator-retained regional CSV/JSON
  parsers plus `POST /api/interval-series/import/regional-power` for 60m/15m
  23h/24h/25h DST power interval series.
- **Bookable FX Forward and FX Swap hedges (D565, `0531`):**
  Cross-currency `SidedInstrument` legs (`CurrencyCashSide`) compose scalable
  `FxForwardInstrument` (2 Sides) and `FxSwapInstrument` (4 Sides, exact
  `FarBaseRatio`) hedges with D417/D516 cross-book unit reuse,
  `MultiCurrencyDefaultDiscounting` (independent Base and Quote Rate Rho),
  D542 `trading_ledger.fx_trade_revisions` + official view, `/api/fx/trades/*`,
  Blotter explicit `fxValuation` (`fx_table_not_selected` refusal when omitted),
  FX-only sensitivity risk and presentation-only deal ticket / inspection UI.

Cross-currency commodity settlement, quanto and compo products (Phase 4A) remain
unsupported. A quanto fixes the contractual conversion into the payment
currency. A composite (compo) option instead depends on the FX-converted
underlying with a strike in the payment currency. See [quanto lecture notes](https://www.columbia.edu/~mh2078/ContinuousFE/FX_Quanto.pdf)
and [composite-option treatment](https://faculty.fordham.edu/rchen/afi.pdf).
An index label plus a payment currency does not determine those terms; the exact
FX fixing, payoff, units, cross-currency correlation and model would need a
supported contract. Live licensed exchange/vendor API credentials, scheduled
feed polling and FX maturity settlement lifecycle (`fx_delivery_due`) also
remain separate future work.

Currency identity is the full reference catalogue, revision and code. Display
codes, names and symbols never establish equality. Native money aggregates only
within one exact currency; any translated reporting total requires an explicit
FX table or CIP curve selection, path and numerical policy.

## Front-to-back currency workflows

The intended multi-currency scope extends beyond separately denominated prices
and discount curves. The following remain proposed, not current capabilities:

| Currency responsibility | Required explicit contract |
| --- | --- |
| Trade and settlement | Quote versus payment currency, contractual FX fixing/source/time, conversions, rounding and cross-currency payoff terms |
| Inventory cost | Cost-pool currency, acquisition and subsequent-cost FX evidence, permitted cost allocation and correction treatment |
| Accounting | Legal-entity/book functional currency, transaction recognition, foreign-currency receivable/payable remeasurement, realised/unrealised FX and journal mapping |
| Reporting | Presentation currency, translation policy and retained rate versions; consolidated reporting is separate from converting a screen total |
| Margin and collateral | Calculation, obligation and collateral currencies, eligible assets, FX haircuts, valuation cutoffs and settlement instructions |

Conversion policies cannot be inferred from equal currency labels, an available
FX quote or a yield curve. A reporting conversion does not authorize FX settlement
or cross-currency payment netting. Costing, economic P&L and financial-accounting
FX effects must retain their separately selected meanings.

The [IAS 21 overview](https://www.ifrs.org/issued-standards/list-of-standards/ias-21-the-effects-of-changes-in-foreign-exchange-rates/)
describes functional/presentation-currency responsibilities, and
[FASB standards](https://www.fasb.org/standards) identifies the US GAAP authority.
These references do not select a reporting framework or accounting policy for
the application; see [the accounting design](accounting-policy-boundary.md).

## Ownership and integrity

- Plain monetary price indexes declare a required currency foreign key. Interest
  rates declare currency and their rate convention. Physical quantities and
  dimensionless factors do not acquire a currency.
- Derived prices inherit a complete `PriceUnit`: exact currency, exact quantity
  specification and quote multiplier. Explicit quantity conversion can change
  the denominator while preserving currency. Combining prices requires compatible
  units; independent output positions may retain different currencies.
- Migration 0380 adds a composite discount-default foreign key to the rate curve's
  exact source/currency tuple. Invalid populated configurations refuse the
  migration without inferred repairs or altered business facts.
- Migration 0381 validates native graph unit propagation at publication, including
  direct native calls and exact published parents. A bounded explicit traversal
  stack avoids database recursion. Managed publication also uses the existing
  mark-free topology under the selected snapshot/certified cutoff. Actual pricing
  continues to validate units under each execution context.

## Operations and presentation

`custom-curves/publish` requires `snapshotId` for the topology's business date and the
curve's absolute default price shock, `shockDefault` (D502).
Accepted-command recovery runs before ephemeral snapshot lookup, retaining the
original request outcome under current authority.

Option cash totals partition exact currencies; held lots partition exact series.
The Options chain selects holdings from its surface's exact reference revision.
Blotter price statistics partition price denomination independently of external
lot/capacity quantities. Money, quantities, prices and sensitivities retain their
own display kinds through the managed formatter.

UI prices show complete units such as `GBP/GJ`, including a non-unit multiplier.
Distinct currencies or quantity bases with colliding labels receive source/version
qualifiers. Schedule inspection, calculation steps, publications, P&L and operating
power/REC prices carry their actual units. CSV trade rows retain exact reference
fields; pivot cells retain their native group/reference identities; ladder rows
retain factor IDs and exact price units with an explicit book/measure/currency
column dictionary. Filtering or regrouping does not detach provenance from values.

## Payment rounding

New PPA payment lineages require `roundingTerms` with an exact `currency` reference,
positive decimal-text `increment`, `tieRule` (`to_even` or `away_from_zero`) and
`stage=payment_total`. The version is
`cash_explicit_increment_per_occurrence_v1`. Terms are immutable and participate in
idempotent comparison. Financial rounding occurs once after summing the complete
occurrence and preserves exact rational amounts, including totals outside bounded
working-decimal range. Display precision is independent.

Retained `cash_2dp_half_even_per_occurrence_v1` facts remain readable with their
original declared semantics; new lineages cannot select that policy. Retained terms
are read through the same authorized operation used by the UI and assistant.
Configured-currency cash preview needs its actual meter/index components; an
undiscounted calculation does not consume an interest-rate curve. Qualified USD
external feeds retain their explicit feed contracts. No new currency pricing,
PPA example or rounding convention is seeded by this change.

## Qualification and release

Qualification includes exact-key collisions, quote denominators versus external
capacity, multiplier partitions, signed increment rounding, large retained cash,
API serialization, direct native publication, mixed independent output currencies,
22 nested published parents without marks, populated mapping-upgrade refusal,
current authority, temporal correction replay and idempotent writes. Browser checks
cover managed display, exact held-series selection, explicit post-save knowledge
refresh, immutable controls and stale-response disposal. Executed local results
and their limits are in the [verification record](verification.md#exact-currency-and-price-units-d438);
local verification does not deploy the application.

Apply the additive migrations with the normal write-admission/drain boundary and
coordinate the API/UI release. Preserve existing exact references and financial
facts. No application reset or new generic context storage is required.
