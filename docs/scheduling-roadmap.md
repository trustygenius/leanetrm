# Scheduling workflows and contribution areas

Status: the desk navigation and the informational roadmap are implemented
(D461, D462). Every workflow marked **TBD** below is unimplemented. These are
scoping and contribution areas, with no committed delivery dates or selected
financial policies.

Each Scheduling page has a collapsed **Planned workflows** panel for its desk.
Opening it shows descriptions and contribution guidance. It does not open an
operating page, read business data or record a transaction. Available operating
entries still depend on the account's existing permissions.

## What an installer can use today

| Desk | Existing Scheduling entries and their scope | Missing workflows shown as TBD |
| --- | --- | --- |
| Gas | Gas day position; per-trade delivery and billing; nominations, route plans and capacity; shared facility quantities and explicit allocations to booked gas deliveries | Pipeline connections; storage statements |
| Power | REC inventory | Schedules and dispatch; transmission scheduling |
| Crude | Per-trade delivery, receipts, inventory disposition, dispatch and the supported cash lifecycle; Slice 1 independent parcels & movements across marine/landborne modes with API MPMS 11.1 measurement, discrepancies, splits and many-to-many trade allocations (D533, merged in PR #490; see [crude parcels and measurement](crude-parcels-and-measurement.md)); plus F1–F5 operational landed-cost scopes, adoption, statements, late freight adjustment bridges, embedded **Parcels & movements** operational cost UI and `crude_parcels` assistant parity (D544, D554, D566, D573; merged through PR #565, with F6 qualification D599 on branch `codex/parcel-f6-20261214` pending integration) | Pipeline cycle calendars, apportionment & linefill; tank commingling & blending across trades; voyages and freight; time charters; laytime and demurrage; carrier-specific rail/truck manifests & charges |
| LNG | Retained cargo schedules; certified load/discharge evidence and fixed-price cash, freight/handling components, documents and payments | Broader cargo reconciliation; terminal operations; voyage operations; time charters; laytime and demurrage |

**TBD is a missing implementation, not an unconfigured or unlicensed feature.**
No installation setting enables it. User-level navigation grouping is available
via desk perspectives (D545), while installation-level module/desk enablement
remains a separate proposed design. Operating facilities and Lifecycle remain
under Trading. The panel is a focused contribution map, not a complete product
capability or production-readiness declaration.

## Crude and shipping: separate scopes

For parcel ownership, landed cost, inventory/COGS and LNG/NGL component accounting,
see the [practitioner requirements](parcel-cargo-accounting.md). Receipt lots,
certified cash and Slice 1 independent physical parcels, API MPMS 11.1 custody
measurement, splits and many-to-many trade allocations are merged on `master`
(PR #490, D533; see [crude parcels and measurement](crude-parcels-and-measurement.md)).
The [next parcel increment](crude-parcel-plan.md) adds operational landed-cost
scopes, adoption, statements, late freight adjustment bridges, shared embedded
workspace components and operating-date `crude_parcels` assistant parity (F1–F5
merged on `master` through PR #565: D544, D554, D566, D573; migrations `0492`,
`0522`, `0532`, `0536`–`0537`; deployment qualification remains separate; F6
cost-phase qualification D599 implemented on branch `codex/parcel-f6-20261214`,
pending integration), followed by the [shared accounting workflow](accounting-close.md)
through financial close (F7–F11, still unimplemented).
Physical scheduling retains its native actions, with shared
finance detail components linked into the cross-asset Settlements workspace.
No separate commodity matching/journal/close screens or backend engines.
Marine voyages, charters, laytime/demurrage, pipeline apportionment/linefill and
tank blending remain separately open.

A cargo parcel identifies a quantity of a grade being lifted or transported.
It may be part of a vessel's cargo, and an explicit allocation may connect it
to one or more trades. A pipeline batch identifies a movement in a pipeline.
A vessel, its voyage and the agreement to hire or use it have separate
identities. None is automatically the booked Trade or its economic Side.

Time charter concerns use of a vessel for an agreed period, with explicit hire
terms. Voyage charter concerns carriage for a voyage. An implementation must
retain the selected contract's obligations; it cannot assume one standard
allocation of bunkers, expenses, delays or off-hire. The
[IMO port-call guide](https://wwwcdn.imo.org/localresources/en/OurWork/PartnershipsProjects/Documents/GIA-just-in-time-hires.pdf)
describes the distinction. Crude pipelines can carry different grades in
batches; the [pipeline operations study published by PHMSA](https://www.phmsa.dot.gov/sites/phmsa.dot.gov/files/docs/Report%20to%20Congress%20on%20the%20Study%20of%20Diluted%20Bitumen%20-%20August%202014.pdf)
provides background. These references supply terminology, not executable
policies or redistributed reference data.

| TBD area | Records and questions to scope | A useful first contribution |
| --- | --- | --- |
| Cargo parcels & liftings (Slice 1 merged on `master`, D533; broader combinations/voyage links remain open) | Parcel identity, grade, owner, loading window, splits, API MPMS 11.1 / direct custody tickets, discrepancies, governing bases and many-to-many trade allocations (Slice 1 on `master`); parcel combinations, multi-parcel co-loading and voyage links (TBD) | Combine two source parcels into one downstream lifting with conserved lineage and explicit ownership |
| Pipeline movements (batch parcel tracking in Slice 1 on `master`; carrier cycles, apportionment, linefill & tolls remain TBD) | Carrier cycle calendars, nominations, capacity/apportionment, linefill ownership, tariff tolls and loss settlement rules under a selected tariff | One carrier cycle batch from nomination through apportionment, linefill balance and late meter correction |
| Tank inventory & blending | Tank and owner positions across trades, transfers, grade/quality evidence, measurement basis and blends | One tank transfer with independent quantity and ownership reconciliation; blending needs its own quality and conversion contract |
| Voyages & freight | Vessel identity, port calls, loading/discharge windows, cargo allocations, voyage costs and freight agreements | One voyage with one parcel and an explicit freight contract |
| Time charters | Vessel delivery/redelivery, hire periods and rates, payments, off-hire evidence, bunker obligations and cost ownership | One hire period with a disputed off-hire interval; specify payment, correction, currency and valuation rules before calculation |
| Laytime & demurrage | Statements of facts, notice, allowed time, counting rules, exceptions, rates and reviewed claims | One load/discharge event with independently calculated time under a selected contract; no universal clock or rate |
| Rail & truck movements (parcel tracking in Slice 1 on `master`; manifests, consist/car-level tickets & carrier charges remain TBD) | Car/consist or truck manifest tickets, multi-load aggregation, loading/unloading evidence and carrier charges | One rail consist or truck-batch manifest with a corrected unloading ticket and explicit freight tariff |

Shipping work is listed on both Crude and LNG. This does not make shipping
mandatory for either desk, or decide that their quantity and commercial
policies are interchangeable. A pipeline-only installation may contribute to
pipeline movements without implementing marine workflows.

## Other desk contributions

ISO charge-code/statement reconciliation is a separate planned
[power settlement module](iso-settlement-charges.md), not supplied by scheduling
or LMP collection. NGLs have no operating desk consumer yet; the proposed
[component/processing scope](parcel-cargo-accounting.md#ngls-component-and-processing-accounting)
requires qualified product and transformation contracts before UI enablement.

- **Gas pipeline connections — TBD:** external submissions and acknowledgements
  around the existing native nomination stages. Start with one synthetic
  operator protocol, including rejection, duplicate acknowledgement and retry.
- **Gas storage statements — TBD:** imported operator statements reconciled to
  explicit storage rights and recorded quantities. Storage contracts and facility
  ledgers already exist; this item concerns their external statement workflow.
- **Power schedules and dispatch — TBD:** select a market and specify the
  schedule, instruction and metered-delivery records before building submission
  or reconciliation. REC inventory does not implement energy scheduling.
- **Power transmission scheduling — TBD:** choose an explicit reservation,
  interchange and curtailment contract. This does not implement FTR trading.
- **Broader LNG cargo reconciliation — TBD:** the implemented
  [certified cargo cash profile](lng-certified-cash.md) records load/discharge
  certificates, quality disposition and supported energy conversion, then derives
  explicitly selected fixed-price cash. Voyage losses, off-spec acceptance,
  elected tolerances and in-term valuation still require separate contracts.
  A fixed freight charge does not implement voyage operations.
- **LNG terminal operations — TBD:** berth windows, terminal nominations,
  inventory and regasification need a selected terminal contract and qualified
  measurement/conversion policies.

## Contributing one increment

1. Choose one TBD area and describe its users, their authority and the smallest
   useful operation. Include a synthetic example with independently stated
   expected results. Documentation and domain examples are useful contributions.
2. Identify the existing native consumer and any missing operational scope.
   State units, ownership, effective and knowledge times, correction behavior
   and financial terms explicitly. Do not infer defaults from a commodity name.
3. Agree the bounded contract and acceptance checks before implementation.
   Write a meaningful failing check, then add only the behavior it requires.
   Test unauthorized access, retained history, duplicate requests and uncertain
   write recovery where applicable.
4. Reuse the [delivery workbench](delivery-workbench.md),
   [physical lifecycle extension guide](physical-lifecycle-extension-guide.md)
   and [facility quantity ledger](facility-quantity-ledger.md) where their
   contracts fit. Keep each booked physical membership's schedule independent;
   allocate a shared operational record explicitly. Quantity flows, transfer
   events and inventory balances remain distinct.
5. Put calculations and business rules in the managed backend. Financial
   contracts follow [Instrument and Side composition](instrument-contracts.md);
   a shipping cost is not a new browser calculation or an implicit crude-price
   adjustment. Add storage or configuration only when a concrete consumer needs
   it. UI and agents use the same authorized operations.
6. Follow [CONTRIBUTING](../CONTRIBUTING.md), obtain the required independent
   review, and record actual verification and limitations. Change a TBD label
   only when an authorized, tested operating workflow exists. A form, seed row
   or documentation draft alone is not an implemented capability.

The display descriptions live in `web/src/scheduling-roadmap.ts`. Its broad
"Cargo actuals & reconciliation" label predates the certified LNG slice; it is
not evidence that the certificate/cash operations above are absent. Narrowing
that informational label to the remaining reconciliation work is a presentation
follow-up. Keep this guide and the display aligned when a scope changes. No new commodity framework,
table, permission, page identifier or assistant operation is created by adding
an informational roadmap item.
