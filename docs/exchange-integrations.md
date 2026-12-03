# Exchange settlement and clearing margin integration

The local D512 implementation exposes two managed interfaces in
`OpenEtrm.MarketData.Integrations`.
They can be implemented in an installation-owned .NET assembly that references
`OpenEtrm.MarketData`. D513 adds a local end-to-end synthetic runner and D514
adds the settlement margin lab to the local Exchange example. Live feed
activation, official margin calculation, statement reconciliation, calls and
collateral remain delivery work.

## Import and compare in local preview

Start the [owned local preview](../README.md#quickstart) with `--with-exchange`.
Choose **CME & ICE futures · synthetic prices** from **Market example**, then
open **Markets → Settlement margin lab**. The lab also has the address
`/?example=exchange#exchange-margin` on the preview's loopback origin.

1. In **Profile → Preview access**, switch to **Market Data Editor**.
2. For CME or ICE, choose **Import original** and read the initial estimate.
3. Choose **Import correction**. Compare the original and corrected estimates,
   or select either revision in **Settlement history** to inspect its receipt,
   source and knowledge times, and native base, down and up scenario PV.

The server retrieves only the embedded fixture rows. The action and receipt share
one transaction in the runner-owned PostgreSQL cluster. The preview-only receipt
table is installed with the Exchange example and scoped by the exchange market
catalog. Repeated imports return the first committed receipt. A correction
requires the original for that venue and business date and appends its own
receipt. Its fixture publication and knowledge coordinates are distinct from
the actual time of import. The earlier revision and estimate remain readable
after correction and after a page reload for the life of the preview.

The lab requires current market-data read authority, with import authority for
writes. It uses independent fictional holdings and its own receipt history.
Business market snapshots, booked holdings, and clearing cash are outside this
workflow. The preview runner installs the schema locally and removes the entire
owned database when it stops. The hosted pilot has no lab API.

Use `--exchange-margin-check` for the owned database and HTTP integration check.
Add `--browser-check --browser /path/to/chromium` for the browser flow.

## Run the synthetic CME and ICE flow

Run both venues and both views from the repository root with the pinned .NET SDK.

```sh
dotnet run --project tools/OpenEtrm.ExchangeDemo -- both both
```

Choose `cme`, `ice`, or `both`, then `original`, `corrected`, or `both`.
The runner uses embedded, independently authored fixtures and needs no database,
credentials, or exchange connection. It prints the selected settlement revision,
price, publication and knowledge evidence, signed lots, scenario PV and the
margin receipt as JSON. Market and account state live entirely in memory.

Each synthetic venue has one fictional cash-settled future and two positions in
one account. Its connector selects the original or corrected daily settlement
at the explicit cutoff. The flow validates the row, resolves it through the
native futures settlement contract, and supplies the selected mark as the
fictional account's settled basis. The proxy reprices the signed holdings through
the native futures PV contract under shared up and down shocks of 10% of that
mark. The `synthetic-two-scenario-loss-v1` estimate is the greatest of zero and
the two portfolio PV losses (`base PV − shocked PV`). The receipt reports base,
up and down PV alongside the estimate for inspection.

| Synthetic venue | Original → corrected mark | Original → corrected estimate (XTS) |
| --- | ---: | ---: |
| CME | 80 → 84 | 160 → 168 |
| ICE | 50 → 55 | 75 → 82.5 |

The example policy covers initial margin estimates for these fictional futures
accounts. The runner processes each venue independently.

## Listed settlement data

Implement `IExchangeSettlementConnector` for one exact source revision and call
it through `ExchangeSettlements.Read`. The caller supplies the exchange business
date, resolved knowledge context, and mappings for the entire requested batch.
Use a distinct source revision for each configured dataset/session. A mapping
pairs an external listing identifier with an exact native contract, series,
settlement role, and price unit. Resolve and approve these mappings against
the native catalogue before requesting data.

Return one revision per mapping, in any order. The row carries the exchange
business date, role, preliminary/final state, exact signed value in the mapped
unit, observation instant, publication instant, known-at instant, and a stable
source revision. The adapter uses retained source and receipt evidence to select
the revision in force at the caller's cutoff. Capture when the revision became
available to the installation independently of when it was published. If the
installation lacks evidence for the requested historical cutoff, return a
structured error. A current-only feed needs authorized retained history to serve
past knowledge views.

The managed boundary rejects incomplete or duplicate batches, unexpected mappings,
and inconsistent date, revision, unit or temporal evidence. Native admission
still checks catalogue links, quote bounds/ticks, finality and current authority.
A future ingestion consumer must record new facts idempotently, retain
corrections, and use the existing reviewed publication path before a price can
enter market snapshots or futures variation margin. The connector interface
covers daily and final listed settlements. Intraday streaming, order entry and
automated catalogue import are separate scopes.

## Cleared portfolio margin calculations

Implement `IClearingMarginCalculator` for one exact connection and method
revision. Call `ClearingMargin.Calculate` with the account and private position
mapping revision, caller-assigned request ID, signed lots for each position in the
complete manifest, requirement type, and exact result currency. Keep distinct
long and short rows when they are separate positions. The caller selects the
method, clearing business date, market cut, engine version and parameter release,
including publication and knowledge evidence. There is no method discovery or
automatic election.

The adapter translates the manifest to authorized provider identifiers, applies
the selected account/program terms, and returns the total and any reported
components with an external result ID. A requested component currency conversion
needs its own explicit supported policy. The interface checks receipt identity,
requirement type, versions, currency and component identities and preserves the
provided total. Retain the validated receipt with the exact request and legally
retainable provider evidence. Use one request ID for one immutable input manifest;
reconcile an uncertain paid or asynchronous submission by that identity before
retrying it. Current authority, entitlement, account eligibility, manifest
completeness, method applicability and provider response evidence are the
responsibility of the calling operation and private adapter.

Choose the exact method that applies to the account and dated products. SPAN
and SPAN 2 have distinct configuration and inputs; ICE IRM 1 and IRM 2 also have
distinct eligibility and data. Mixed-method or cross-margin portfolios need an
explicitly qualified program. Report an unavailable method, required parameter
release, or unsupported contract as a failure. A calculation receipt supports
a what-if assessment. Clearing statements, broker add-ons and customer calls
require independent records and reconciliation. See the [margin design and
qualification gates](cross-trade-netting-margin-design.md#margin-methodology-adapters).

## Provider paths and distribution

| Provider | Settlement data | Clearing margin |
| --- | --- | --- |
| CME Group | [Market Data APIs and subscription portal](https://www.cmegroup.com/tools-information/webhelp/data-services-portal/Content/GettingStarted.html) and [Information License Agreement and policies](https://www.cmegroup.com/market-data/license-data/information-policies.html) | [CME margin services](https://www.cmegroup.com/solutions/risk-management/margin-services.html) for entitled CORE API or deployable software; [SPAN risk parameter file access](https://www.cmegroup.com/notices/clearing/2021/12/Chadv21-471.html) |
| ICE | [Exchange data and redistribution](https://www.ice.com/fixed-income-data-services/data-and-analytics/proprietary-data) and the [Data Services agreement](https://www.ice.com/publicdocs/agreements/ICE_Data_Services_Agreement.pdf) | [ICE Margin API and IRM 2 integration options](https://www.ice.com/clearing/margin-models/irm-2/connecting) and [IRM 1 file information](https://www.ice.com/clear-us/risk-management) |
| Other exchanges, data distributors and clearing providers | Implement the same settlement contract with that provider's exact source and mappings | Implement the same calculation contract with that provider's exact method and applicable portfolio scope |

Review the installation's executed terms for the chosen product and intended use,
including non-display processing, historical storage, derived outputs and
redistribution. Review model, software and parameter rights independently from
market data rights. Public access to a page or download establishes availability
only. Keep private adapters, credentials, restricted protocol materials, market
data, parameter files and provider responses in the entitled installation. The
public examples use invented listings, prices, parameter identities and
positions. The margin scan uses project-owned calculations and synthetic data.

Run the integration checks with
`dotnet run --project tests/OpenEtrm.MarketData.Checks -- --exchange-integrations`.
