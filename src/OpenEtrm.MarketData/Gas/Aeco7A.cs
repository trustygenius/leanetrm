using System.Collections.Immutable;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.MarketData.Gas;

public sealed record AecoProduct(string Symbol, string Currency, string Unit, int LotSize, string LotBasis,
    string Settlement, string ReferencePrice);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AecoScreenTrade([property: JsonRequired] string Id, [property: JsonRequired] DateOnly TradeDate,
    [property: JsonRequired] ExactDecimal PriceCadPerGj, [property: JsonRequired] ExactDecimal VolumeGj);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AecoFxBenchmark([property: JsonRequired] string Benchmark, [property: JsonRequired] DateOnly Date,
    [property: JsonRequired] ExactDecimal CadPerUsd, [property: JsonRequired] ReferenceKey Calendar);

public sealed record AecoPhysicalTerms(string Product, DateOnly DeliveryMonth, ImmutableArray<AecoScreenTrade> Observations,
    AecoFxBenchmark? Fx, ExactDecimal Spread, ExactDecimal DailyQuantity);

public sealed record AecoPhysicalPreview(string Method, AecoProduct Product, DateOnly DeliveryMonth,
    ReferenceKey Calendar, string CalendarDigest, int TradeCount, string VolumeGj, AecoFxBenchmark? Fx,
    string? FxCalendarDigest, string IndexPrice, string ContractPrice, string Quantity, string GrossAmount, DateOnly PaymentDate)
{
    public bool CanBook => false;
}

public sealed record AecoOptionTerms(DateOnly DeliveryMonth, string Right, ExactDecimal Strike, string ReferencePrice,
    DateOnly PublicationDate, ExactDecimal PriceUsdPerMmbtu);

public sealed record AecoOptionPreview(string Method, AecoProduct Product, AecoOptionTerms Terms,
    ReferenceKey TradingCalendar, string TradingCalendarDigest, ReferenceKey ClearingCalendar, string ClearingCalendarDigest,
    DateOnly LastTradingDay, DateOnly ExerciseDay, int FuturesContracts, ExactDecimal? FuturesPrice)
{
    public bool CanBook => false;
}

// Scenario arithmetic on a caller-selected population of prompt-month fixed-price
// AB-NIT screen trades. A preview has no publication identity or settlement authority.
public static class Aeco7A
{
    private static readonly AecoProduct Fqn = new("FQN", "USD", "MMBtu", 2500, "per_contract",
        "european_auto_into_ab_nit_fixed_price_future", "ab_nit_7a_usd_mmbtu_first_publication");

    public static ImmutableArray<AecoProduct> Products { get; } =
    [
        new("XAG", "CAD", "GJ", 100, "per_day", "physical", "ab_nit_7a_cad_gj"),
        new("XAH", "USD", "MMBtu", 100, "per_day", "physical", "ab_nit_7a_usd_mmbtu"),
        Fqn
    ];

    public static DateOnly PhysicalPayment(DateOnly month, CalendarDefinition calendar)
    {
        RequireMonth(month);
        return calendar.Adjust(month.AddMonths(1).AddDays(24), DateRoll.Following);
    }

    public static AecoPhysicalPreview Preview(AecoPhysicalTerms terms, CalendarDefinition calendar, CalendarDefinition? fxCalendar)
    {
        var product = Products.SingleOrDefault(p => p.Symbol == terms.Product && p.Settlement == "physical")
            ?? throw new MarketDataException("aeco_product", "Select a physical AB-NIT 7A contract.");
        var month = terms.DeliveryMonth;
        RequireMonth(month);
        if (terms.DailyQuantity.Sign <= 0 || terms.DailyQuantity.ScaledValue % (product.LotSize * ExactDecimal.WorkingScale) != 0)
            throw new MarketDataException("aeco_quantity", "Supply a positive whole number of daily lots in the product unit.");
        if (terms.Spread.ScaledValue % (ExactDecimal.WorkingScale / 10000) != 0)
            throw new MarketDataException("aeco_spread", "Quote the premium or discount in increments of 0.0001.");
        if (terms.Observations.IsDefaultOrEmpty)
            throw new MarketDataException("aeco_trades", "Supply the eligible AB-NIT prompt-month screen trades.");

        var start = month.AddMonths(-1);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var volume = SignedRatio.Zero;
        var value = SignedRatio.Zero;
        foreach (var trade in terms.Observations)
        {
            if (trade is null || string.IsNullOrWhiteSpace(trade.Id) || trade.Id != trade.Id.Trim() || !ids.Add(trade.Id) ||
                trade.TradeDate < start || trade.TradeDate >= month || trade.VolumeGj.Sign <= 0)
                throw new MarketDataException("aeco_trades", "Each trade needs a distinct ID, positive GJ and a date in the preceding calendar month.");
            var weight = Ratio(trade.VolumeGj);
            volume += weight;
            value += weight * Ratio(trade.PriceCadPerGj);
        }

        var index = value * new SignedRatio(volume.Denominator, volume.Numerator);
        if (product.Symbol == "XAH")
        {
            if (terms.Fx is not { Benchmark: "wmr_noon_est_v1" } fx || fx.CadPerUsd.Sign <= 0 ||
                fxCalendar is null || fx.Calendar != fxCalendar.Key ||
                fx.Date != fxCalendar.Adjust(month, DateRoll.Following) || fx.Date >= month.AddMonths(1))
                throw new MarketDataException("aeco_fx", "Supply the WMR noon EST CAD per USD benchmark for the first WMR publication day of the delivery month.");
            // Multiply by GJ per MMBtu, then divide by CAD per USD.
            index *= new SignedRatio(ExactDecimal.Parse("1.055056").ScaledValue, fx.CadPerUsd.ScaledValue);
        }
        else if (terms.Fx is not null || fxCalendar is not null)
            throw new MarketDataException("aeco_fx", "The CAD contract takes no currency conversion.");

        var price = index + Ratio(terms.Spread);
        var quantity = Ratio(terms.DailyQuantity) * new SignedRatio(DateTime.DaysInMonth(month.Year, month.Month), 1);
        return new("ab_nit_7a_scenario_v1", product, month, calendar.Key, calendar.Digest, ids.Count,
            HalfEven18.Report(volume), terms.Fx, fxCalendar?.Digest, HalfEven18.Report(index), HalfEven18.Report(price),
            HalfEven18.Report(quantity), HalfEven18.Report(quantity * price), PhysicalPayment(month, calendar));
    }

    // One long European option. Only a first-publication scenario may be tested.
    // An at-the-money contract lapses under the automatic exercise convention.
    public static AecoOptionPreview Option(AecoOptionTerms terms, CalendarDefinition trading, CalendarDefinition clearing)
    {
        RequireMonth(terms.DeliveryMonth);
        var last = trading.Adjust(terms.DeliveryMonth.AddDays(-1), DateRoll.Preceding);
        var exercise = clearing.Advance(last, 2);
        if (terms.Right is not ("call" or "put") || terms.Strike.ScaledValue % (ExactDecimal.WorkingScale / 1000) != 0 ||
            terms.ReferencePrice != Fqn.ReferencePrice || terms.PublicationDate < terms.DeliveryMonth ||
            terms.PublicationDate >= terms.DeliveryMonth.AddMonths(1) || terms.PublicationDate > exercise)
            throw new MarketDataException("aeco_option", "Select a call or put, a strike in 0.001 increments and the first 7A US publication for the contract month by exercise day.");
        var direction = terms.Right == "call" ? 1 : -1;
        var exercised = terms.PriceUsdPerMmbtu.CompareTo(terms.Strike) * direction > 0;
        return new("ab_nit_fqn_scenario_v1", Fqn, terms, trading.Key, trading.Digest, clearing.Key, clearing.Digest,
            last, exercise, exercised ? direction : 0, exercised ? terms.Strike : null);
    }

    private static SignedRatio Ratio(ExactDecimal amount) => new(amount.ScaledValue, ExactDecimal.WorkingScale);

    private static void RequireMonth(DateOnly month)
    {
        if (month.Day != 1 || month == DateOnly.MinValue || month is { Year: 9999, Month: 12 })
            throw new MarketDataException("aeco_month", "Supply the first of a delivery month with adjacent months in range.");
    }
}
