using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Trading;

internal static class GasAecoChecks
{
    public static void Run()
    {
        var key = new ReferenceKey(new(Guid.NewGuid(), Guid.NewGuid()), "synthetic_7a");
        var calendar = new CalendarDefinition(key, new(2026, 1, 1), new(2028, 1, 1), 96,
            [new(new(2026, 12, 25), false), new(new(2026, 12, 28), false), new(new(2027, 1, 1), false)],
            CalendarDefinition.Implementation);
        var terms = new AecoPhysicalTerms("XAG", new(2026, 11, 1),
            [new("a", new(2026, 10, 1), D("2"), D("100")),
             new("b", new(2026, 10, 1), D("3"), D("200")),
             new("c", new(2026, 10, 30), D("4"), D("100"))],
            null, D("-0.25"), D("200"));
        var ca = Aeco7A.Preview(terms, calendar, null);
        Require(ca.IndexPrice == "3" && ca.ContractPrice == "2.75" && ca.Quantity == "6000" &&
            ca.GrossAmount == "16500" && ca.PaymentDate == new DateOnly(2026, 12, 29), "holiday roll and volume weighting");
        var wmr = new CalendarDefinition(key with { Code = "synthetic_wmr" }, calendar.From, calendar.To, 96,
            [new(new(2026, 11, 2), false)], CalendarDefinition.Implementation);
        var fx = new AecoFxBenchmark("wmr_noon_est_v1", new(2026, 11, 3), D("1.25"), wmr.Key);
        var usd = terms with { Product = "XAH", Fx = fx, Spread = D("0.01") };
        var us = Aeco7A.Preview(usd, calendar, wmr);
        Require(us.PaymentDate == new DateOnly(2026, 12, 29) && us.CalendarDigest == calendar.Digest &&
            us.FxCalendarDigest == wmr.Digest && ca.FxCalendarDigest is null, "independent publication and payment calendars");
        Refuse(() => Aeco7A.Preview(usd, calendar, null), "aeco_fx");
        Refuse(() => Aeco7A.Preview(usd, calendar, calendar), "aeco_fx");
        Refuse(() => Aeco7A.Preview(terms, calendar, wmr), "aeco_fx");
        Refuse(() => Aeco7A.Preview(usd with { Fx = fx with { Date = new(2026, 11, 2) } }, calendar, wmr), "aeco_fx");
        Require(us.IndexPrice == "2.5321344" && us.ContractPrice == "2.5421344" && us.GrossAmount == "15252.8064",
            "USD price uses the final delivery-month fixing and the differential in USD per MMBtu");
        var split = terms with { Observations = [terms.Observations[0], terms.Observations[1] with { PriceCadPerGj = D("1") }] };
        var repeating = Aeco7A.Preview(split, calendar, null);
        Require(repeating.IndexPrice == "1.333333333333333333" && repeating.GrossAmount == "6500",
            "intermediate values remain exact");
        Require(Aeco7A.PhysicalPayment(new(2027, 3, 1), calendar) == new DateOnly(2027, 4, 26), "Sunday");
        Require(Aeco7A.PhysicalPayment(new(2026, 12, 1), calendar) == new DateOnly(2027, 1, 25), "year boundary");
        foreach (var invalid in new[] {
            terms with { Product = "FQN" }, terms with { DeliveryMonth = new(2026, 11, 2) },
            terms with { Observations = [] }, terms with { Observations = [terms.Observations[0],terms.Observations[0]] },
            terms with { Observations = [terms.Observations[0] with { TradeDate = new(2026, 11, 1) }] },
            terms with { Observations = [terms.Observations[0] with { VolumeGj = default }] },
            terms with { DailyQuantity = default }, terms with { DailyQuantity = D("150") },
            terms with { Spread = D("0.00001") }, terms with { DeliveryMonth = new(9999, 12, 1) },
            terms with { Observations = [terms.Observations[0] with { TradeDate = new(2026, 9, 30) }] },
            terms with { Fx = fx }, usd with { Fx = null },
            usd with { Fx = fx with { CadPerUsd = default } }, usd with { Fx = fx with { Benchmark = "spot" } },
            usd with { Fx = fx with { Date = new(2026, 10, 1) } }, usd with { Fx = fx with { Date = new(2026, 11, 1) } } })
            Refuse(() => Aeco7A.Preview(invalid, calendar, invalid.Fx is null ? null : wmr), "aeco_");
        Refuse(() => Aeco7A.PhysicalPayment(new(2027, 12, 1), calendar), "calendar_coverage");
        var leap = terms with { DeliveryMonth = new(2028, 2, 1), Spread = default,
            Observations = [new("negative", new(2028, 1, 31), D("-0.25"), D("7"))] };
        var leapCalendar = new CalendarDefinition(key with { Code = "synthetic_leap" }, new(2028, 1, 1), new(2028, 5, 1),
            96, [], CalendarDefinition.Implementation);
        Require(Aeco7A.Preview(leap, leapCalendar, null).GrossAmount == "-1450", "negative price over 29 gas days");
        Option(calendar);
        Console.WriteLine("PASS AB-NIT monthly index, unit conversion, business days, exact amounts and refusal cases");
    }

    private static void Option(CalendarDefinition trading)
    {
        var clearing = new CalendarDefinition(trading.Key with { Code = "synthetic_clearing" },
            trading.From, trading.To, 96, [new(new(2026, 11, 2), false)], CalendarDefinition.Implementation);
        var terms = new AecoOptionTerms(new(2026, 11, 1), "call", D("3"), "ab_nit_7a_usd_mmbtu_first_publication",
            new(2026, 11, 2), D("3.001"));
        var call = Aeco7A.Option(terms, trading, clearing);
        Require(call.LastTradingDay == new DateOnly(2026, 10, 30) && call.ExerciseDay == new DateOnly(2026, 11, 4) &&
            call.FuturesContracts == 1 && call.FuturesPrice == D("3"), "long call into the future at strike");
        var put = Aeco7A.Option(terms with { Right = "put", PriceUsdPerMmbtu = D("2.999") }, trading, clearing);
        Require(put.FuturesContracts == -1 && put.FuturesPrice == D("3"), "long put creates a short future");
        foreach (var right in new[] { "call", "put" })
        {
            var expiry = Aeco7A.Option(terms with { Right = right, PriceUsdPerMmbtu = D("3") }, trading, clearing);
            Require(expiry.FuturesContracts == 0 && expiry.FuturesPrice is null, "at-the-money expiry");
        }
        foreach (var invalid in new[] { terms with { Right = "other" }, terms with { Strike = D("3.0001") },
            terms with { ReferencePrice = "preliminary" }, terms with { PublicationDate = new(2026, 11, 5) },
            terms with { PublicationDate = new(2026, 10, 1) } })
            Refuse(() => Aeco7A.Option(invalid, trading, clearing), "aeco_");
    }

    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);
    private static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    private static void Refuse(Action action, string code)
    {
        try { action(); }
        catch (MarketDataException e) when (e.Code.StartsWith(code, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected {code} refusal.");
    }
}
