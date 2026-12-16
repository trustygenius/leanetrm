# PPA overview

A one-page summary of what the power purchase agreement (PPA) feature does today,
where each part lives in the source, and what is not built. The owning documents
are the [design](ppa-design.md), the [coverage record](ppa-phase-c.md),
[break-even pricing](ppa-break-even.md) and
[settlement previews](settlement-preview.md); this page only points into them.

## Contract templates

`PpaUiCatalog.Compositions` (`src/OpenEtrm.Api/PpaUiCatalog.cs`) offers six ways
to start a PPA. Each is a set of delivery and payment sides.

| Template | Sides |
| --- | --- |
| Fixed physical | Energy delivery and a fixed strike payment on the delivered quantity |
| Indexed physical | Energy delivery and an indexed payment on the delivered quantity |
| Virtual fixed for floating | An indexed payment against a fixed strike payment; no energy changes hands |
| Basis cash | Two indexed payments on different curves over the same quantity |
| Capacity agreement | Accredited capacity delivery and its payment |
| Build from sides | Any supported mix of the sides above, up to eight memberships |

The physical templates can add a fixed charge and a certificate (REC) delivery
with its own payment; the virtual template can add the certificate pair.

## Engine classes

| Class | File | What it does |
| --- | --- | --- |
| `PpaInstrument` | `src/OpenEtrm.MarketData/Trading/PpaInstrument.cs` | The instrument: an open set of signed side memberships. Its value is the sum of its sides; it holds no pricing code of its own |
| `PowerPhysicalSide`, `CertificateDeliverySide`, `CapacityDeliverySide` | `src/OpenEtrm.MarketData/Trading/PpaSides.cs` | The delivery sides and their schedule rows |
| `PpaScheduleGraph` | `src/OpenEtrm.MarketData/Trading/PpaScheduleGraph.cs` | Monthly groups of quantity, price and cash for the charts |
| `PpaQuantityPreparation` | `src/OpenEtrm.MarketData/Trading/PpaQuantityPreparation.cs` | Prepares each side's interval quantities once per request |
| `AssetVolumes` | `src/OpenEtrm.MarketData/Power/AssetVolumes.cs` | Asset forecast and meter volumes |
| `BlockShaping` | `src/OpenEtrm.MarketData/Power/BlockShaping.cs` | Hourly prices from block marks and a stored shape |
| `LocationValuation` | `src/OpenEtrm.MarketData/Power/LocationValuation.cs` | The valuation curve and adjustment assigned to a location |
| `PpaBreakEvenPlan` | `src/OpenEtrm.MarketData/Trading/PpaBreakEven.cs` | The break-even strike solver |

## Valuation

- **Physical value and payment stay gross.** The energy received is valued on
  one row and the payment for it on another; they are never netted to zero
  ([design §2](ppa-design.md#2-agreed-decisions)).
- **Physical side:** priced on the valuation curve assigned to its delivery
  location, plus that assignment's single additive adjustment
  (`LocationAssignment.Adjustment`). Basis that varies by month or block belongs
  in the curve itself ([design §7.6](ppa-design.md#76-valuation-risk-and-pl)).
- **Payment side:** a fixed strike (flat, dated steps or anniversary escalation),
  or an index curve with an explicit multiplier and adder.
- **Hourly prices:** block marks (for example a month's peak hours) multiplied or
  offset by a stored shape and calibrated so the block average equals the mark
  exactly ([design §6.3](ppa-design.md#63-shaping-operator)). A curve may also be
  flat within each block.
- **Resolution:** native 15-minute or 60-minute intervals on the contract's
  market clock, including 23-hour and 25-hour days.
- **Primary measure:** `ValueExcludingOverdue`, the value of future dated rows
  plus held certificates. Overdue cash is reported separately, and `CompletePv`
  is unavailable while any overdue row exists
  ([coverage record](ppa-phase-c.md#valuation-measures-and-accounting-boundary)).
- **Missing inputs fail.** A missing mark, shape interval, forecast interval or
  required meter reading refuses the valuation; nothing is filled in.
- **Limits:** 20-second deadline and 8-MiB response for an interactive request.

## Volume

- **Asset forecast** (`AssetVolumes`): forecast capacity factor × interval hours
  × availability × (1 − curtailment) × degradation. Availability and curtailment
  are single factors on the volume source; each is either applied or declared as
  already reflected in the forecast. There is one deterministic forecast.
- **Metered:** delivered intervals use the meter reading. A delivered interval
  with no reading yet follows the request's explicit policy: fail, or estimate
  from the forecast and label the row `Estimated`.
- **Contract profile:** a flat quantity, a peak or off-peak quantity, or 24
  local-hour factors (`local_hour_contractual_mw_factors_v1`), per contract MW.

## Break-even strike

`POST /api/ppa/break-even` values the draft at strike 0 and strike 1 and returns

`strike = -value(0) / (value(1) - value(0))`

in exact arithmetic, with the rounded quote and its residual. It solves one flat
strike of a fixed physical or virtual fixed-for-floating PPA only, and books
nothing ([break-even pricing](ppa-break-even.md)).

## Certificates and settlement

- **RECs:** bundled (the strike pays for energy and certificates) or priced by
  their own payment side. Delivered certificates are held and valued at their
  vintage's current mark (`held_at_current_vintage_mark_v1`); they stay
  unrealised.
- **Settlement:** a monthly gross cash preview for fixed and indexed physical
  PPAs from certified final meter quantities
  ([settlement previews](settlement-preview.md)). It is a calculation only.

## In the application

- **New PPA:** Blotter › New trade › PPA opens the editor. **Price an unbooked
  draft** values terms without booking and shows the break-even charts.
- **Booked PPA:** open the trade from the Blotter and choose **Manage PPA**.
- **Page assistant:** Read trades returns a booked PPA's terms, bindings and
  history (`TradeReads.PpaTrade` in `src/OpenEtrm.Api/TradeReads.cs`), not its
  value. The New PPA page is not a page the assistant reads (`PageReports.cs`),
  and Navigate does not open PPA bookings (D250, `NavigationTargets.cs`).

## Not built

- Collars, price floors and caps, volume caps and negative-price provisions:
  linear terms only ([design §2](ppa-design.md#2-agreed-decisions)).
- Economic or instructed curtailment as contract terms. Curtailment is one
  factor on the forecast.
- Probabilistic volumes (P50/P90).
- A capture-price figure. The break-even charts show quantity-weighted market
  and strike prices by month.
- Valuation under a historical view (`historical_session_valuation` in
  `PpaUiCatalog.UnsupportedFeatures`). Day-over-day comparison uses saved close
  results.
- Invoices, accepted settlement, payment recording and net payment grouping,
  including the single net payment of a virtual PPA (`accepted_settlement`,
  `payment_recording`, `payment_grouping`).
- Cross-currency PPA settlement (`fx`).
