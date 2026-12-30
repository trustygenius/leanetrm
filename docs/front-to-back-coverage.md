# Front-to-back practitioner coverage

Product scope: an open source ETRM spanning power, gas, crude, LNG, NGLs, and
environmental, carbon and renewable-fuel markets, with multiple currencies, from
trade capture through operational telemetry/metering, physical operations, risk,
settlements, regulatory reporting and accounting. This is the intended product
scope, not a claim that every workflow is implemented. Coverage below was
reviewed against this source tree and its
[feature inventory](../README.md#feature-inventory) on 2026-12-08, with
operational telemetry, practitioner desk terminology and third-party disclaimers
expanded on 2026-12-09 (D580).

**Implemented** means a bounded executable consumer exists; its owning guide
defines qualification and deployment limits. **Partial** means some stages work.
**Planned** means no qualified consumer yet. A proposed adapter, reference row or
market-data feed is not a completed product or operating workflow.

For a visual front-to-back overview across **Built Today**, **In Flight**,
**Upcoming Roadmap**, **Known Unknowns** and **Unknown Unknowns**, see the
[graphical capability and roadmap map](roadmap.md) (generated from
[roadmap-data.json](roadmap-data.json)):

[![LeanETRM front-to-back capability and roadmap heatmap](images/capability-roadmap.svg)](roadmap.md)

## Front office through financial close

| Desk responsibility | Current coverage | Remaining front-to-back work |
| --- | --- | --- |
| Trade capture and commercial control | Supported commodity products, ISO FTR obligations/options and ARRs (D561, D567), bookable FX Forward and FX Swap hedges (D565), persisted CME STP FIXML / ICE FIX 4.4 futures intake (D519, D529, D543), agreements, manual confirmations, credit clearance, amendments and retained terms | Broader product coverage, STP booking for options/swaps, block trades, EFP/EFS, TAS (Trade at Settlement), MOC (Market on Close), give-ups/recaps, FX maturity cash-settlement lifecycle, general novation/termination, legal netting eligibility, electronic confirmation matching (ICE eConfirm, FpML and industry e-confirm protocols) and master-agreement clause/annex engines (ISDA/CSA, NAESB, EEI, EFET) |
| Operational data, metering and market feeds | Audited interval series with CSV import (metered energy, forecasts, shapes, EPEX SPOT 60m/15m DST import), database meter-finality prerequisite, manual facility/gas daily quantity ledgers, crude API MPMS 11.1 tickets and LNG certificates, pilot PJM/ERCOT DA/RT LMP collection, and persisted CME/ICE and AECO/NBP/TTF/EEX settlement intake | SCADA/RTU/EMS and plant/operational time-series historian connectors (such as AVEVA PI System / OSIsoft PI, OPC UA and historian APIs), MDMS and VEE (Validation, Estimation and Editing) quality flags, SQMD and check-vs-revenue meter reconciliation, field custody feeds (EFM, gas chromatographs, LACT meters, run tickets, ATG, CTMS), outage/curtailment/battery-SoC telemetry, live licensed exchange (CME, ICE, EEX, Nodal), market-data/PRA (Bloomberg, LSEG, S&P Global Commodity Insights / Platts, Argus), broker and FX feeds, and weather (HDD/CDD, irradiance, wind) / load-generation forecasts |
| Pricing and market risk | Curves, currency-specific discounting, user-supplied FX tables, persisted `fx_convert` conversion, reporting-currency translation and FX Delta/Gamma (D552), durable worker FX table pinning (D563), cross-currency FX hedge pricing and Base/Quote Rate Rho (D565), scenario repricing, Greeks, governed volatility surfaces with Raw SVI and static-arbitrage checks (D513–D559), covariance, VaR/ES and retained jobs | Cross-currency commodity settlement, quanto/compo/cross-currency HRCO payoffs (Phase 4A), complete P&L explain, broader lifecycle continuation, intrinsic/extrinsic and stochastic operating flexibility (real-options dispatch), risk/VaR/position limits and breach monitoring, VaR backtesting, CFaR/EaR and real-time intraday position/P&L |
| Physical scheduling and quantity accounting | Gas nominations (before-flow, intraday and retro / after-flow imbalance transfers), allocations, facilities, transport routes, crude receipt lots/dispatch and parcels/API MPMS 11.1 measurement (D533), LNG certificates and manual REC serial-range ownership within their contracts | External operator connectivity (NAESB WGQ EDI/EBB pipelines, power e-Tag / OATI webTag and OASIS transmission reservations, ISO/RTO bid/offer and outage portals, regional REC/GO/I-REC registries), gas OBA/PDA/OFOs, full voyage/terminal/tank accounting (book/in-tank transfers, circle-outs, B/L, NOR/SOF, inspector certificates), NGL processing and richer movement reconciliation |
| Settlement operations | Gas final billing; crude purchase/sales cash; certified LNG cash; ISO FTR acquisition billing and participant-account funding (D561); native futures VM and swap cash; cross-trade swap payment netting | Numbered counterparty invoices and cash application ([designed](superpowers/specs/2026-12-02-counterparty-statements-design.md); the gas [statement read and its screens](settlement-statements.md) are merged under D515 and [issued gas invoices and net statements](settlement-documents.md) are merged under D523), one cross-product view of determined obligations and recorded cash ([designed, not built](plan.md#settlements-view-d507)), full physical statement/shadow reconciliation, PPA accepted cash, ISO charge-code processing and wider cross-trade netting |
| Credit, margin and collateral | Booking credit checks, native futures variation-margin lifecycle, live `Risk → Margin` internal estimates (`NativeScenarioScan`, `LocalSpanRiskArray`, `BcbsIoscoSchedule`, `IsoPjmFtrCredit`, `IsoErcotCrrCredit`) and clearing-statement reconciliation (D519, D527, D532, D567) | Counterparty/parent credit limits and breach monitoring, PFE (Potential Future Exposure), CVA, LCs (Letters of Credit) and PCGs (Parent Company Guarantees), certified official IM conformance, persisted bilateral CSAs and margin calls, collateral eligibility/custody and cross-margin programs |
| Inventory and cost accounting | Physical quantity ownership and commercial cash retained separately, plus crude parcel landed-cost stages F1–F5 (cost calculator, book coverage, reviewed acquisition/freight adoption, operational cost statements, late freight replacement bridges and the parcel cost workspace with assistant access, D544, D554, D566, D573) | Consolidated accounting workspace, WACOG, FIFO, LIFO and broader inventory-cost methods, COGS recognition, in-transit cost and cost-based realised margins |
| Financial accounting and treasury | Economic value/cash evidence, crude operational cost statements and proposed accounting-policy boundary | Journals, subledger-to-GL reconciliation, ERP/GL connectors (such as SAP and Oracle ERP), AP/AR close, functional-currency FX journals, qualified US GAAP (ASC 815 / NPNS) and IFRS 9 (Own Use / hedge accounting) policies, commodity taxes (VAT, GST, excise, severance/royalties), period control, cash forecasting, bank reconciliation and payment rails (ACH, wire, ISO 20022) |
| Regulatory reporting and compliance | Immutable audit history, RBAC/PostgreSQL RLS, separate human/AI-agent authority and a recorded reason for roles that defeat a check (D651) | Jurisdiction-specific reporting regimes (CFTC Part 43/45 SDR, Large Trader, speculative position limits; FERC EQR, Form 552; REMIT; EMIR/MiFID II), trade surveillance (wash-trade/spoofing monitoring), KYC/sanctions screening and SOX / Segregation of Duties reporting controls |

Trade date, delivery/service period, custody transfer, title transfer, pricing
fixing, document date, payment due date, bank value date and accounting period
have distinct meanings. The knowledge cutoff determines which revision was known.
A final quantity does not make a price final; a bill does not prove payment.

## Commodity desk vocabulary and actual scope

| Commodity | Implemented foundations | Practitioner workflows still to deliver |
| --- | --- | --- |
| Gas | Baseload/indexed purchases and sales (with basis, BALMO recipes, exercise/swing rights and D508 shared swing budgets across running amendments); manual before-flow, intraday and retro nominations, confirmations, scheduled/allocated quantities; imbalance statements, paired after-flow imbalance transfers and cash-out; transport capacity/routes, park-and-loan, custody, storage, owned gas and printable counterparty invoices | Standalone "yesterday's gas" (prior-day / retroactive physical trades), next-day/intraday/weekend cash deals, bidweek / FOM (First-of-Month) vs Gas Daily workflows, peaking and citygate/burnertip delivery, NAESB WGQ nomination cycles (Timely, Evening, ID1–ID3) and EDI/EBB pipeline connectivity, OBA/PDA, OFOs (Operational Flow Orders) and penalties, pooling/title transfer tracking, capacity release, AMAs (Asset Management Agreements), take-or-pay / make-up, linepack / pack-and-draft, EFM/gas chromatograph (Btu)/LDC meter allocation feeds, operator statement matching, WACOG, inventory/imbalance cost reconciliation, complete shadow P&L and broader storage/transport financial close |
| Power | Physical/virtual PPAs (including hub/node basis), capacity agreements, peak/off-peak/5x16/7x24 (ATC) shaped energy, captured DA/RT prices, CSV interval meters and DB meter-finality prerequisite, thermal/battery (BESS)/solar rights, heat-rate swaps/calls (HRCO) and manual REC inventory, [scenario tolling and dark spread previews](structured-power-trading.md#scenario-tolls-and-dark-spreads), an [explicit clean spark spread calculation](structured-power-trading.md#explicit-clean-spark-spread); Slice 1 7-ISO market contracts, versioned pricing nodes, exact-rational node remaps, multi-component LMP validation/spreads and unit-basis-aware auction clearing normalization (D548; [ISO topology and LMPs](iso-topology-and-lmp.md)); Slice 2 FTR/CRR/TCR/TCC obligation booking, D417/D516 nodal/path-spread/MTA valuation, generic scenario risk, acquisition billing/payments, CSV/JSON award intake and participant-account operating-hour funding (D561, `0527`; [ISO FTR obligations](iso-ftr-obligations.md)); Slice 3 capability-gated FTR/CRR options (30-digit Bachelier spread-option engine, option MTA, ERCOT Hub/LZ vs. §7.9.1.2 RN derating), LSE ARRs with atomic self-schedule conversion, pre-auction bid staging with merit-order reconciliation, and PJM/ERCOT credit estimates in `Risk → Margin` (D567, `0533`; [ISO FTR options, ARRs and credit](iso-ftr-options-arrs-credit.md)); and Slice 4 daily operating-day ISO virtuals & convergence bids (7-ISO INC/DEC, PJM UTC congestion-only vs. +loss, ERCOT DAM PTP 4×15m SPP, CAISO 4×15m FMM, 23h–25h DST + fixed-EST MISO, generic risk/worker parity, 1 MB CSV/JSON daily award intake and immutable DART determinations; D574, `0538`; [ISO virtuals & UTC](iso-virtuals-and-utc.md)) | Bilateral firm/LD and next-day/balance-of-day physical power, slice-of-system/full-requirements/load-following, firming and shaping, proxy/deemed generation, economic vs instructed curtailment and negative-price suspension/floors, dark spread trade booking, settlement and operational dispatch, e-Tag (OATI webTag) and OASIS transmission reservations, SCADA and plant time-series historians (such as AVEVA PI System / OSIsoft PI, OPC UA), MDMS/SQMD metering with VEE and check-vs-revenue tie-out, outage/curtailment and battery-SoC telemetry, ISO settlement statements, transmission/admin/virtual-uplift charge codes and resettlements/disputes (Slice 5), capacity/ancillary products (Slice 6), and DA/RT physical schedules/dispatch/IBTs (Slice 7) |
| Crude | Certified standard-volume receipts, title, owned receipt lots, reservations/dispatch to sales, fixed cash and CMA/assessment-indexed provisional/final purchase cash; Slice 1 independent marine/landborne parcels, monotonic scheduling stages, parent-to-child splits, API MPMS Ch. 11.1-2004 Ad2 observed-to-60°F custody measurement, discrepancy tracking, governing quantity bases and many-to-many trade/owned-inventory allocations (D533; [crude parcels and measurement](crude-parcels-and-measurement.md)); plus landed-cost stages F1–F5 (cost calculator, book coverage, reviewed acquisition/freight adoption, operational cost statements, late freight replacement bridges and the parcel cost workspace with assistant access, D544, D554, D566, D573; [crude parcel cost](crude-parcel-cost.md)) | Parcel combinations, book transfers, in-tank transfers (ITT), circle-outs / daisy chains / flash title, LACT meters, run tickets, ATG feeds, B/L and independent inspector/surveyor certificates, full tank/in-transit inventory accounting, tank bottoms, pipeline carrier cycles/apportionment/linefill/tolls, pumpovers and commingling/blending, quality differentials (API gravity, sulfur, BS&W), shared finance UI/accruals/journals/COGS/close (F7–F11), FOB/CIF/DES/DAP marine economics, laycan, voyages/time charters, bunkers, Worldscale freight, laytime/demurrage/despatch/deadfreight (NOR/SOF), crack spreads and cost-based realised margins |
| LNG | Forecast cargo terms (with Incoterms such as FOB/DES), separate load/discharge certificates, explicit energy conversion, fixed certified cash, freight/handling, documents and allocated payments | Cargo/parcel splits, CTMS and GIIGNL composition/heating-value custody calculations, B/L, laycan, NOR/SOF, demurrage, heel and BOG (boil-off gas) accounting, gas-up/cool-down, ship/shore and energy reconciliation, terminal inventory and slots, regasification/send-out, diversion/reload/STS (ship-to-ship transfer), time charters, voyage costs and cargo cost/P&L |
| NGLs | Non-executable publication placeholder and proposed physical-lifecycle extension points | Qualified Y-grade (raw mix), E/P mix and purity-product (ethane, propane, normal butane, isobutane, natural gasoline) booking, component assay/chromatograph measurement, frac spreads, keep-whole / POP (percent-of-proceeds) / fee-based processing and fractionation yields, ethane rejection/recovery elections, residue gas and fuel/shrink (shrinkage) allocation, cavern storage/pipeline movements, processor statements, settlement and inventory accounting |
| Environmental, carbon and renewable fuels | Manual serial-range REC inventory (receipts, reservations, transfers, retirements) and standalone REC forwards (pre-delivery valuation only) | Automatic issuance and regional REC/GO/REGO/I-REC registry connectivity, compliance vs voluntary markets, carbon and emissions allowances (EU ETS / EUAs, UKAs, RGGI, California CCAs, voluntary carbon offsets), renewable fuel credits (RINs, LCFS), vintage and compliance-period obligation tracking, settlement cash lifecycles and inventory costing |

These remaining terms describe the coverage to specify, not executable contract
defaults or live connectors. F6 qualifies the F1–F5 operational landed-cost
work for crude parcels. Financial cost of sales and book close remain open.
LNG certificates do not create terminal stock or infer voyage loss. NGL
product names in a catalog do not supply composition, conversion or processing
economics. Manual REC serial ranges do not connect to external
registries or implement carbon/renewable-fuel markets. See
[crude parcels and measurement](crude-parcels-and-measurement.md),
[crude parcel cost](crude-parcel-cost.md),
[parcel, cargo and NGL accounting](parcel-cargo-accounting.md) and
[Scheduling contributions](scheduling-roadmap.md).

## From a receipt to a reported result

The [delivery plan](plan.md#physical-inventory-hourly-power-and-accruals)
follows one physical event through valuation, risk and the books. These are
planned checks for the gaps in the tables above.

| Practitioner question | Evidence to reconcile |
| --- | --- |
| What do we own and what can we sell? | Separate custody from title, then show free, committed and in-transit quantities. Preserve shortfalls and the history of corrections. |
| What price risk is left? | Show inventory marks alongside undelivered quantities, outstanding index fixings and hedge allocations. A paid invoice can still leave a price adjustment open. |
| Where do we intend to sell? | Compare [mark to intent and mark to market](plan.md#mark-to-intent-by-commodity) for owned crude first, then LNG and refined products. Assess mixed NGLs separately from their potential outputs. |
| Which power amount belongs in this period? | Distinguish [hourly swap cash flows, contract classification and unbilled deliveries](plan.md#three-different-power-workflows). Trace estimates through revisions, reversals and invoice matching. |
| Why do the desk and the books differ? | Trace each difference to a dated price, movement, loss, cost allocation, accounting decision or correction. Reconcile the same facts independently for each reporting basis. |

## Operational telemetry, metering and historian boundary

LeanETRM **consumes** operational telemetry and meter actuals; it does not
replace a real-time SCADA/EMS control system or a high-frequency plant
time-series historian (such as AVEVA PI System / OSIsoft PI). Sub-second tags,
PLC/AGC control loops and raw telemetry storage remain in SCADA and operational
historians.

The intended ETRM boundary is audited interval, daily or custody-ticket
ingestion with explicit source lineage, measurement/quality state (VEE flags,
check-meter versus revenue-meter reconciliation, SQMD, EFM, LACT, run tickets,
ATG, API MPMS, CTMS), operational status (forced outages, curtailment, battery
SoC) and separate effective, finality and knowledge timestamps. Today only CSV
[interval series](interval-data.md), the database
[meter-finality prerequisite](meter-finality.md), manual
[facility quantities](facility-quantity-ledger.md) and manual/API MPMS delivery
certificates are implemented; live/scheduled SCADA, historian, OPC UA, MDMS and
field-measurement connectors remain planned. Unknown or suspect telemetry must
never silently become zero or overwrite earlier knowledge views.

## Shadow P&L and physical statements

The intended shadow P&L is an estimate of physical economics mapped to anticipated
counterparty/operator statements, then reconciled to received statements. It must
retain expected versus measured/allocated quantities, provisional versus final
prices, charges, cost basis where required by the selected economic view, and
source revisions. A cash estimate alone is not complete trading P&L when
inventory cost or other economic components are missing.

Present the progression explicitly: forecast/accrual, statement received,
matched/unmatched, disputed, accepted determination, invoiced, paid and posted.
These are separate dimensions where appropriate, not one universal status chain.
Reconcile quantity, price, quality, fee/allocation, FX, timing and rounding effects
only where independently calculated; leave unresolved amounts visible.

Today quantity-aware gas valuation, PPA measures/previews and crude/LNG commercial
cash are useful foundations. No complete estimate-to-statement shadow P&L or
inventory-inclusive financial-accounting workflow is implemented. See
[commodity accounting coverage](accounting-policy-boundary.md).

## Market and methodology modules

ISO settlement charges and recognized margin methodologies are in the intended
product scope. Their implementation should be modular because eligibility,
determinants, formulas, versions and source rights differ by market and method.

- [Exchange and clearing connectors](exchange-connectors.md): unified managed
  interfaces, clean-room CME STP FIXML, ICE Trade Capture FIX 4.4, broker
  drop-copy, settlement, ISO interval, reference-capture and clearing-statement
  adapters with synthetic loopback proxies are merged (PR #468, D519).
  Persisted PostgreSQL settlement and clearing-statement staging
  (`0478_exchange_intake.sql`), explicit contract mappings, reviewed atomic
  promotion into native `market_data.observations`, clearing-statement
  reconciliation endpoints and the `Markets → Exchange intake` shared-table
  workspace are merged (PR #471, D527). Persisted trade-capture STP staging
  (`0480_exchange_stp_intake.sql`), explicit external account-to-book mappings,
  strict role separation and reviewed atomic native futures booking via
  `FuturesStore.Book` are merged (PR #477, D529), with post-booking revision
  amendments in `0491_exchange_execution_amendments.sql` (PR #513, D543).
  Hosted-safe retained-file import (`OperatorRetainedFile`) and live
  `InternalBooks` clearing-statement reconciliation
  (`0484_exchange_contract_mappings_read.sql`) are merged (PR #490, D532).
  Regional intake enhancements (`0530`, PR #554, D564) add positive
  `quote_multiplier` staging/promotion/STP parity, exact `therm_ec` and
  `therm_us` (refusing bare `"therm"`), regional settlement CSV/JSON parsers and
  synthetic loopback proxies for AECO/NBP/TTF/EEX, and
  `POST /api/interval-series/import/regional-power` for EPEX SPOT 60m/15m
  23h/24h/25h DST power intervals. STP booking for options/swaps and live
  exchange qualification remain planned.
- [ISO settlement modules](iso-settlement-charges.md): statements, charge codes,
  billing determinants, supported estimates, resettlement, disputes and cash
  reconciliation. Imported amounts and independently calculated amounts retain
  different coverage labels.
- [Margin methodology adapters](margin-adapters.md)
  ([design](cross-trade-netting-margin-design.md#margin-methodology-adapters)):
  managed adapter interfaces, centralized `MarginAssessment` facade, native
  `RiskEngine` futures PV scenario-scan adapter (`NativeScenarioScanMarginAdapter`
  and offline `tools/OpenEtrm.ExchangeDemo`), clean-room local SPAN risk-array /
  BCBS–IOSCO schedule / SIMM evaluators and CME SPAN 2, ICE IRM 1/2 and external
  SIMM HTTP proxy clients with synthetic loopback proxies are merged (PR #468,
  D519); D527 (PR #471) exposes local synthetic CME SPAN 2 / ICE IRM 2
  clearing-statement reconciliation inside `Markets → Exchange intake` (disabled
  in hosted mode); D532 (PR #490) adds the hosted-safe `Risk → Margin` analytics
  workbench across `NativeScenarioScan`, `LocalSpanRiskArray` and
  `BcbsIoscoSchedule`; and D567 (PR #554) adds `IsoPjmFtrCredit` and
  `IsoErcotCrrCredit` `InternalEstimate` methodologies. Persisted margin calls
  and collateral remain planned; certified official CME SPAN 2, ICE IRM and ISDA SIMM conformance depends on licensed exchange and ISDA materials and is outside this repository's plan; the adapters call an installation's own licensed engine.
- [Parcel and cost consumers](parcel-cargo-accounting.md): reuse ownership,
  quantities and documented cash where their contracts fit, then qualify the
  selected movement, costing and accounting policies independently.

These are proposed module boundaries, not an installed plugin framework. Start
with a named market, account/product, operation and synthetic acceptance case.
Financial pricing continues through concrete Instrument/Side contracts; shared
operating scopes and external statements do not become containers of peer trades.
Backend rules, exact-version relationships, temporal evidence, current authority
and idempotent writes apply equally to native and externally integrated methods.

## Multi-currency and accounting close

Separate transaction/quote, settlement, collateral, functional and reporting
currencies. Merged on `master` (PR #531 and PR #554, D552–D553 and D563–D565),
currency-specific yield curves, separate native totals, user-supplied FX
spot/forward tables, explicit direct/triangulated conversion, persisted
`fx_convert` custom curve nodes, durable `risk-worker` FX table pinning,
symmetric FX Delta/Gamma, Blotter/P&L/Risk reporting-currency translation,
**Markets → FX markets**, positive sub-unit quote multipliers (such as NBP
pence/`therm_ec`), captured IANA DST gas-day clocks, regional settlement/DST
power intake and bookable FX Forward / FX Swap hedges with cross-currency
`SidedInstrument` legs are implemented. Cross-currency commodity settlement,
quanto/compo/cross-currency HRCO products (Phase 4A), FX maturity
cash-settlement lifecycle and functional-currency accounting journals remain
unimplemented, so multi-currency coverage is still partial relative to the
complete intended front-to-back close.

Financial close still needs selected recognition and measurement policies,
applicable inventory/COGS, unbilled receivables, goods-received-not-invoiced
accruals, accrued charges, AP/AR, reversals/true-ups, journal mapping, periods,
GL acceptance/reconciliation and controlled late corrections. Hedge designation,
effectiveness, tax and reporting-framework treatment need their own qualified
policies; their applicability is not inferred from a physical product or an
economic hedge report.
See [currency boundaries](currency-and-price-units.md) and
[accounting-policy design](accounting-policy-boundary.md).

The 2026-12-05 [delivery plan](crude-parcel-plan.md) includes a first bounded
crude book through [shared back office and financial close](accounting-close.md).
Operational landed-cost stages F1–F5 are merged. F6 qualification (D599)
merged in PR #600. Shared accruals, matching, AP/AR, recognition, journals,
inventory measurement and close (F7–F11) remain unimplemented acceptance gates.
Common workspace components and typed
book/journal/close contracts apply across asset classes/markets. No commodity
one-off or duplicate commercial ledger qualifies another product by association.
A successful limited subledger close is not complete entity financial reporting.

## What counts as delivering a module

A module records its supported contracts and unsupported cases, independent
quantity/cash oracles, correction history, authority/retry behavior and workload
limits. It must show the ordinary UI and agent operations through the same
authorized backend, plus retained reproduction at the selected historical cutoff.
Market data, proprietary methods and externally provided artifacts require their
own access/distribution rights; open source application code does not grant them.
The [PR documentation requirement](../CONTRIBUTING.md#documentation-is-part-of-every-pr)
keeps this coverage record and the owning guides aligned with shipped behavior.

## Third-party trademarks, copyrights and disclaimers

All third-party company, product, exchange, clearinghouse, market-data vendor,
market-operator, standards-body, protocol and methodology names mentioned in
this document or elsewhere in this repository—including CME, SPAN, SPAN 2, ICE,
ICE eConfirm, ICE IRM, EEX, Nodal, EPEX SPOT, Bloomberg, LSEG, S&P Global
Commodity Insights (Platts), Argus, AVEVA PI System / OSIsoft PI, OPC UA, OATI
webTag, OASIS, SAP, Oracle, ISDA, SIMM, NAESB, EEI, EFET, FpML, API MPMS,
GIIGNL, and ISO/RTO names—are trademarks, registered trademarks or copyrights
of their respective owners.

They are referenced strictly for neutral, descriptive identification of public
markets, open standards and planned interoperability boundaries (D556, D580).
LeanETRM is an independent open source project and is not affiliated with,
sponsored by, certified by or endorsed by any of those organizations.

No third-party software, logos, proprietary SDKs, schemas, parameter files,
copyrighted standards text or licensed market/operational data are distributed
with LeanETRM. Any reference to an external system, protocol, registry,
methodology or regulatory/accounting framework is scope documentation only—not
a claim of implemented integration, standards compliance or
legal/accounting/regulatory advice. Connecting LeanETRM to any external system,
feed, registry or licensed methodology requires the installation's own executed
agreements, software and data licenses, entitlements and credentials.
