# AECO / AB-NIT month-ahead gas

## Choosing a contract

The physical trade pays for gas delivered at AB-NIT. Its price is a monthly
index plus a premium or discount. The listed option can create a position in
the corresponding AB NIT Fixed Price Future. Its holder receives no gas
through the option exercise.

| Symbol | Contract | Quantity | Reference |
| --- | --- | --- | --- |
| [XAG](https://www.ice.com/products/73447610) | Physical gas | 100 GJ per day per lot | 7A in CAD/GJ |
| [XAH](https://www.ice.com/products/73447614/ICE-NGX-TCPL-Alberta-7A-Index-Monthly) | Physical gas | 100 MMBtu per day per lot | 7A US in USD/MMBtu |
| [FQN](https://www.ice.com/products/69723160) | European option | 2,500 MMBtu per contract | First published 7A US for the delivery month |

`POST /api/gas/catalog` returns these conventions in `aecoProducts`.
A symbol identifies a calculation profile. Booking requires the applicable
authorized market and delivery references. The example catalog supplies
synthetic inputs only. It includes no exchange prices or Canadian holiday feed.

## Booking a monthly physical payment

With a configured delivery point and a matching named monthly index, select
**Index payment**, **Named index, monthly**, the exact index and the signed
spread in the native quote. Select the payment calendar explicitly. For an
NGX physical trade it must capture Canadian weekends and applicable holidays.
Choose **25th or next business day**. Each delivery month has its own payment
date. Selecting **25** keeps the unadjusted date.

In a gas composition the adjusted pair is
`paymentConvention = next_month_25_following_utc_v1` and `paymentDay = 25`
with `observationConvention = named_index_monthly_v1`. A different anchor,
a daily index, point publications or missing calendar coverage refuse the
adjusted convention. Migration 0549 checks the retained rows against the
payment Side's calendar. Original terms and historical schedules stay intact.

For example, if February 25 and 26 are closed and February 27 and 28 form
a weekend, January delivery pays on March 1. The retained UTC midnight
identifies the payment day. Intraday funding deadlines, margin and clearing
netting are outside this rule. See the
[clearing guide, section 4.2.1](https://www.ice.com/publicdocs/ICE_NGX_Clearing_and_Risk_Guidebook.pdf#page=12).

[Indexed billing](gas-cash-billing.md) takes the final authorized publication
for that Side's series, applies the booked spread and uses the accepted
delivery quantity. A USD index already includes conversion. Applying FX again
would double count it. Booking a named index does not certify that a location
or quote matches an exchange product.

## Reconstructing a physical scenario

`POST /api/gas/aeco/preview` takes the same gas read `context` used for the
catalog, one exact payment `calendar` from its Side calendar references, a `product`,
the first day of the `deliveryMonth`, `dailyQuantity`, `spread`, `observations`
and `fx`. Supply exact decimals as text and dates as YYYY-MM-DD. XAH also requires
an exact WMR publication calendar. Select each reference independently.
Use whole daily lots and a differential in steps of 0.0001.

The caller supplies the eligible, complete population of on-screen fixed-price
AB-NIT prompt-month trades from the preceding calendar month. Each record
has a distinct `id`, `tradeDate`, `priceCadPerGj` and positive `volumeGj`.
The operation checks those fields. It cannot establish completeness or
eligibility from a market feed. The CAD index is total price times volume
summed across trades, divided by total GJ. Multiple trades on a day keep
their own weights. XAG requires `fx` to be null.

For XAH supply `fx.benchmark` equal to `wmr_noon_est_v1`, an explicit
`fx.calendar`, the first WMR publication date of the delivery month in
`fx.date` and positive `fx.cadPerUsd`. A WMR closure can delay the fixing
while the payment calendar remains open. Both calendar digests are returned.
The USD price equals
the CAD index times 1.055056 GJ per MMBtu divided by CAD per USD. Add the
native spread after conversion. A preliminary rate, spot substitution or
missing benchmark cannot complete that calculation. The method follows the
[index guide, sections 1.1, 2.4.6 and 2.4.7](https://www.ice.com/publicdocs/ICE_NGX_Natural_Gas_Index_Methodology_Guide.pdf#page=18).

In a synthetic 31-day month, 200 GJ at 2 and 600 GJ at 4 give 3.5 CAD/GJ.
At 1.4 CAD per USD that is 2.63764 USD/MMBtu. Adding 0.10 and multiplying
by 100 MMBtu per day gives a gross 8,486.684 USD. The
`ab_nit_7a_scenario_v1` calculation keeps rational values until reporting
at up to 18 decimal places with ties to even. Gross amounts precede direction,
invoice rounding, taxes and fees. A scenario produces no fixing or bill.

## Testing a listed expiry

`POST /api/gas/aeco/fqn/preview` evaluates one long option. Supply the gas
`context`, separate exact `tradingCalendar` and `clearingCalendar` references,
`deliveryMonth`, `right` (`call` or `put`), `strike` in 0.001 increments,
`referencePrice` equal to `ab_nit_7a_usd_mmbtu_first_publication`,
`publicationDate` and `priceUsdPerMmbtu`. The caller identifies the first
Canadian Gas Price Reporter publication for that month. The strike increment
check does not establish that a particular series is listed or bookable. The scenario requires a date in the month on or
before exercise. A physical estimate never feeds this operation automatically.

The last trading day is the last trading business day before delivery starts.
Exercise follows two clearing business days later. A call above strike or
a put below strike creates one long or short future respectively at strike.
At equality and out of the money the contract expires with no position.
See [rule 18.E.110](https://www.ice.com/publicdocs/rulebooks/futures_us/--Subchapter_18E_Energy_Option_Contracts.pdf#page=156)
and the [automatic exercise rule](https://www.ice.com/publicdocs/rulebooks/futures_us/18._US_Gas_Power_and_Environmental_Contracts.pdf#page=7).

`ab_nit_fqn_scenario_v1` returns signed contracts and the futures entry
price for that hypothetical outcome. It creates no position or exercise
instruction. [Listed options](futures-options.md) require independently
configured series, trading and clearing conventions and expiry sources.
Neither scenario estimates a forward option premium or a joint gas and FX
distribution. Neither needs a gas/FX correlation to settle observed inputs.
