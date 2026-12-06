using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Lng;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

// Independent behavior checks for Phase 2 regional foundations:
// - UK NBP pence/therm (GBP/therm x 0.01) across HRCO, Certified LNG, Gas Storage, and FX+unit conversion
// - Sub-unit Crude indexed cash and receipt/fee cash (USD/gal x 0.01)
// - Captured IANA DST gas-day clocks (AECO America/Edmonton, NAESB America/Chicago, UK NBP Europe/London, EU TTF Europe/Amsterdam)
// - AECO CAD/GJ -> USD/MMBtu and UK NBP GBP/therm x 0.01 -> EUR/MWh exact conversion
internal static class RegionalFoundationsChecks
{
    public static void Run()
    {
        Check("UK spark-spread HRCO with NBP pence/therm fuel matches major-GBP oracle exactly", UkSparkSpreadHrco);
        Check("Certified LNG cargo cash and composition on NBP pence/therm scale per-energy legs and keep FixedPerCargo in major GBP", UkNbpCertifiedLng);
        Check("Sub-unit crude indexed cash and receipt/fee cash apply PriceUnit.Multiplier exactly", SubUnitCrudeCash);
        Check("Captured IANA DST gas-day clocks produce exact 23h/24h/25h operating days for AECO, NAESB, NBP and TTF", CapturedIanaDstGasClocks);
        Check("UK NBP gas storage on Europe/London captured DST clock values in major GBP", UkNbpGasStorage);
        Check("AECO CAD/GJ -> USD/MMBtu and UK NBP GBP/therm x 0.01 -> EUR/MWh exact FX+unit conversions", RegionalFxAndUnitConversions);
    }

    private static ExactDecimal N(string text) => ExactDecimal.Parse(text);

    private static void UkSparkSpreadHrco()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        var defRev = new DefinitionRevision(Guid.NewGuid(), Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        CurveKey C(string code) => new(defRev, code);
        ContractKey K(int id) => new(defRev, Guid.Parse($"a1000000-0000-0000-0000-{id:000000000000}"));
        SeriesKey S(int id) => new(defRev, Guid.Parse($"a2000000-0000-0000-0000-{id:000000000000}"));
        var at = new DateTimeOffset(2040, 12, 18, 0, 0, 0, TimeSpan.Zero);

        var powerQty = new QuantitySpecification(R("power_mwh"), R("power"), R("energy"), R("mwh"), R("energy"));
        var fuelQty = new QuantitySpecification(R("gas_therm"), R("gas"), R("energy"), R("therm"), R("energy"));
        var powerQuoteMajor = new QuoteSpecification(R("gbp_mwh"), QuoteKind.Outright, R("gbp"), powerQty.Key, N("1"), N("0.01"), N("0.01"), N("-10000"), N("10000"));
        var powerQuotePence = new QuoteSpecification(R("gbp_p_mwh"), QuoteKind.Outright, R("gbp"), powerQty.Key, N("0.01"), N("1"), N("1"), N("-1000000"), N("1000000"));
        var fuelQuoteMajor = new QuoteSpecification(R("gbp_therm"), QuoteKind.Outright, R("gbp"), fuelQty.Key, N("1"), N("0.0001"), N("0.0001"), N("-1000"), N("1000"));
        var fuelQuoteNbp = new QuoteSpecification(R("gbp_p_therm"), QuoteKind.Outright, R("gbp"), fuelQty.Key, N("0.01"), N("0.01"), N("0.01"), N("-100000"), N("100000"));

        MarketContract Contract(int id) => new(K(id), ContractKind.Forward, new(2041, 1, 1), new(2041, 2, 1), new DateTimeOffset(2041, 2, 1, 0, 0, 0, TimeSpan.Zero), null);
        Curve Direct(string code, ContractKey ck, ReferenceKey quote, string idx) => new(C(code), quote, R("uk_hub"), R("uniform"),
            new(SettlementKind.Index, R(idx), null), CurveRule.Direct, [ck], [], ObservationRole.TraderMark, R("source"), null);
        var model = new CurveModel(defRev, refRev, [powerQty, fuelQty], [powerQuoteMajor, powerQuotePence, fuelQuoteMajor, fuelQuoteNbp],
            [Contract(1), Contract(2), Contract(3), Contract(4)],
            [Direct("uk_power_gbp", K(1), powerQuoteMajor.Key, "uk_power"), Direct("uk_power_p", K(2), powerQuotePence.Key, "uk_power"),
             Direct("nbp_gbp", K(3), fuelQuoteMajor.Key, "nbp"), Direct("nbp_p", K(4), fuelQuoteNbp.Key, "nbp")],
            [], [],
            [new(S(1), K(1), powerQuoteMajor.Key, null), new(S(2), K(2), powerQuotePence.Key, null),
             new(S(3), K(3), fuelQuoteMajor.Key, null), new(S(4), K(4), fuelQuoteNbp.Key, null)]);

        SelectedObservation Obs(int sid, string val) => new(new(S(sid), InputUse.Variable),
            new(new(defRev.CatalogId, Guid.NewGuid()), S(sid), R("source"), ObservationRole.TraderMark, PublicationState.Final, at, N(val)));
        // £80/MWh = 8000 p/MWh; £1.10/therm = 110 p/therm
        var snapshot = new MarketSnapshot(Guid.NewGuid(), defRev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [Obs(1, "80"), Obs(2, "8000"), Obs(3, "1.10"), Obs(4, "110")]);

        var bucket = Guid.NewGuid();
        var marks = new HeatRateCallMarks([new(bucket, new(Guid.NewGuid(), "0.35", VolatilityInput.Annualized), new(Guid.NewGuid(), "0.4", VolatilityInput.Annualized), "0.6")],
            HeatRateCallMarks.HeldLogReturn);
        var heatRate = new QuantityFactor(N("70"), fuelQty.Key, powerQty.Key, QuantityFactor.Implementation);
        var exerciseAt = new DateTimeOffset(2041, 1, 5, 15, 0, 0, TimeSpan.Zero);
        var paymentAt = new DateTimeOffset(2041, 2, 20, 0, 0, 0, TimeSpan.Zero);

        HeatRateCallInstrument BuildHrco(string pCurve, int pCid, QuoteSpecification pQuote, string fCurve, int fCid, QuoteSpecification fQuote, string strike) =>
            new(Guid.NewGuid(), new HeatRateCallTerms(R("power_mw"), pQuote, fQuote, heatRate, new(N(strike), pQuote),
                HeatRateCallTerms.DailyAutomaticCash, KirkSpreadCall.Implementation, HeatRateCallTerms.ActualOver365,
                [new(new(2041, 1, 6), exerciseAt, paymentAt, N("16"), new(C(pCurve), K(pCid)), new(C(fCurve), K(fCid)), bucket)]), marks);

        var oracleMajor = BuildHrco("uk_power_gbp", 1, powerQuoteMajor, "nbp_gbp", 3, fuelQuoteMajor, "2");
        var nbpFuelHrco = BuildHrco("uk_power_gbp", 1, powerQuoteMajor, "nbp_p", 4, fuelQuoteNbp, "2");
        var bothSubUnitHrco = BuildHrco("uk_power_p", 2, powerQuotePence, "nbp_p", 4, fuelQuoteNbp, "200");

        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(N("0.98"), DiscountFactorSource.Explicit));
        string Value(Instrument inst)
        {
            var portfolio = ValuationPortfolio.FromTrades(
                [new(Guid.NewGuid(), Guid.NewGuid(), [new(Guid.NewGuid(), inst, new(N("25"), inst.UnitQuantity.Specification))])], setup);
            var run = RiskEngine.CalculateExact(RiskEngine.Prepare(model, snapshot, [portfolio]), [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
            return run.Groups.Single().BaseValues.Single().Value.ToExactString();
        }

        var pvOracle = Value(oracleMajor);
        var pvNbp = Value(nbpFuelHrco);
        var pvBoth = Value(bothSubUnitHrco);
        Equal(pvNbp, pvOracle, "UK spark-spread HRCO with NBP p/therm fuel must match major GBP oracle bit-for-bit");
        Equal(pvBoth, pvOracle, "Sub-unit power + NBP fuel HRCO must match major GBP oracle bit-for-bit");

        // Cross-currency power vs fuel must still be refused explicitly (Phase 4 boundary).
        var eurFuelQuote = fuelQuoteMajor with { Key = R("eur_therm"), Currency = R("eur") };
        Reject("heat_rate_call_terms", () => BuildHrco("uk_power_gbp", 1, powerQuoteMajor, "nbp_gbp", 3, eurFuelQuote, "2"));
    }

    private static void UkNbpCertifiedLng()
    {
        var fixture = new CommodityLookupFixture(31, monthly: true, multiplier: "0.01", commodity: "lng", basis: "gross_energy", dimension: "energy");
        var lookup = fixture.Swap(true, 0).Floating.GenerateSchedule().Rows[0].Prices[0].Lookup!;
        ReferenceKey R(string code) => new(fixture.Quote.Key.Revision, code);
        var energy = new QuantitySpecification(fixture.Quote.Quantity, R("lng"), R("gross_energy"), R("therm"), R("energy"));
        var assignment = new LngValuationAssignment(R("uk_nbp_lng"), R("lng"), energy, R("isle_of_grain"), R("discharge_custody"), R("utc"), lookup);
        var start = new DateTimeOffset(2041, 1, 4, 0, 0, 0, TimeSpan.Zero);
        var cargo = new PhysicalLngCargoSide(Guid.NewGuid(), assignment, R("load"), R("load_custody"), start, start.AddDays(1), start.AddDays(10), start.AddDays(11), SyntheticSideCalendars.Physical());
        FixedSide Cash(string price) => new(Guid.NewGuid(), new FlatPrice(new UnitPrice(N(price), PriceUnit.FromQuote(fixture.Quote))), fixture.Quote, cargo.UnitQuantity,
            [new(cargo.DateFrom, cargo.DateTo, start.AddDays(20), new(1, 1), null) { DeliveryCompletionAt = cargo.DischargeTo }], SyntheticSideCalendars.Dated(false));
        var incoterms = new LngIncoterms(R("2020"), new(R("des"), R("2020")), R("uk_terminal"));
        var contract = new LngCertifiedCashContract(LngCargoStage.Discharge, "full_cargo_certified_energy_v1", "explicit_due_instant_v1",
            "explicit_per_determination_v1", "currency_minor_units_to_even_v1", LngCargoStage.Discharge, LngCargoStage.Discharge,
            [new("freight", LngCargoStage.Discharge, LngCargoCashBasis.FixedPerCargo), new("handling", LngCargoStage.Discharge, LngCargoCashBasis.CertifiedEnergy)]);
        var forecast = new Quantity(N("1000000"), energy.Key);
        var one = N("1"); var minus = N("-1");

        // Consideration = 110 p/therm (-£1,100,000), freight = £20,000 fixed per cargo (-£20,000), handling = 1 p/therm (-£10,000)
        var draft = new CertifiedLngInstrument(Guid.NewGuid(), cargo, Cash("110"), incoterms, one, minus, contract, forecast,
            [new(Cash("20000"), minus), new(Cash("1"), minus)]);
        var members = draft.Sides.Select(m =>
        {
            var definition = ScheduleDefinitionCompiler.Generate(m.Side);
            var bytes = BookedSideProgram.Compile(definition).Write();
            return new RetainedCertifiedLngMember(m.Side.Id, m.Coefficient, BookedSideProgram.Read(bytes,
                new(BookedSideProgram.Digest(bytes), definition.Manifest, definition.Family, definition.EconomicIdentity, definition.PricingBindingIdentity)), m.QuantityRatio);
        }).ToImmutableArray();
        var retained = new RetainedCertifiedLngInstrument(draft.Id, assignment, incoterms, contract, forecast, members);

        // Forward NBP price = 115 p/therm (x 0.01 = £1.15/therm -> cargo = +£1,150,000; net = 1,150,000 - 1,100,000 - 20,000 - 10,000 = +£20,000)
        var snapshot = (fixture.Snapshot with
        {
            Selections = [.. fixture.Snapshot.Selections.Select((s, i) => s with { Observation = s.Observation with { Value = N(i % 2 == 0 ? "115" : "0") } })]
        }).WithKnowledge(Guid.NewGuid(), fixture.Snapshot.ValuationAt);
        var market = fixture.Model.Build(snapshot, cargo.DependenciesAt(snapshot));
        var discount = new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted);
        Equal(draft.PV(SideValuationContext.ForPhysicalLng(market, market, discount, [assignment])).PresentValue.Scale(forecast.Amount).ToExactString(), "20000", "NBP CertifiedLngInstrument draft PV");
        Equal(retained.PV(retained.PrepareValuation(market, market, discount)).PresentValue.Scale(forecast.Amount).ToExactString(), "20000", "NBP RetainedCertifiedLngInstrument PV");

        // Certified cash determinations match PV cash flows exactly:
        var unit = PriceUnit.FromQuote(fixture.Quote);
        var cert = new LngCargoCertificate(Guid.NewGuid(), 1, null, LngCargoStage.Discharge,
            new(new(N("1000000"), energy.Key), energy, null), LngCertificateQuality.Conforming, start.AddDays(11), start.AddDays(12), "Synthetic NBP discharge certificate");
        var due = start.AddDays(20);
        var tradeId = Guid.NewGuid();
        var cComp = new LngCertifiedCashComponent(tradeId, draft.Id, 1, LngCargoStage.Discharge, LngCargoCashBasis.CertifiedEnergy, unit, N("110"), minus, 2, due);
        var fComp = cComp with { Slot = 2, Basis = LngCargoCashBasis.FixedPerCargo, Rate = N("20000") };
        var hComp = cComp with { Slot = 3, Basis = LngCargoCashBasis.CertifiedEnergy, Rate = N("1") };
        Equal(LngCargoCash.Determine(cComp, cert, [], Guid.NewGuid(), cert.EffectiveAt, due).RoundedTotal.Amount.ToString(), "-1100000", "NBP consideration cash");
        Equal(LngCargoCash.Determine(fComp, cert, [], Guid.NewGuid(), cert.EffectiveAt, due).RoundedTotal.Amount.ToString(), "-20000", "NBP fixed per-cargo freight cash");
        Equal(LngCargoCash.Determine(hComp, cert, [], Guid.NewGuid(), cert.EffectiveAt, due).RoundedTotal.Amount.ToString(), "-10000", "NBP per-therm handling cash");
    }

    private static void SubUnitCrudeCash()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        var gal = new QuantitySpecification(R("products_gal"), R("refined"), R("std_vol"), R("gal"), R("volume"));
        var centsPerGal = new PriceUnit(R("usd"), gal.Key, N("0.01"));
        var at = new DateTimeOffset(2030, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var due = at.AddDays(20);

        // 1. CrudeIndexedCash: 215.5 cents/gal * 10,000 gal = -$21,550.00
        var idxTerms = new CrudeIndexedCashTerms(Guid.NewGuid(), Guid.NewGuid(), 1, new(N("10000"), gal.Key), centsPerGal, N("-1"), 2,
            ExactUnitPrice.FromPrice(new UnitPrice(N("210"), centsPerGal)), due, due.AddDays(10));
        var receipt = new CrudeIndexedReceipt(Guid.NewGuid(), 1, new(N("10000"), gal.Key), at);
        var det = CrudeIndexedCash.Determine(idxTerms, receipt, CrudeDeterminationStage.Final,
            ExactUnitPrice.FromPrice(new UnitPrice(N("215.5"), centsPerGal)), Guid.NewGuid(), [], Guid.NewGuid(), at, due.AddDays(10));
        Equal(det.RoundedTotal.Amount.ToString(), "-21550", "Sub-unit CrudeIndexedCash determination");

        // 2. CrudeReceiptCash & CrudeReceiptFeeCash: 215 cents/gal consideration + 2.5 cents/gal fee on 10,000 gal
        var physicalTerms = new CrudePhysicalCashTerms(CrudeReceiptCash.Implementation, Guid.NewGuid(), Guid.NewGuid(),
            new(R("terminal"), R("rack")), R("rbob"), gal, N("60"), "fahrenheit", new(N("10000"), gal.Key),
            new(at.AddDays(-5), at), due, new(new(N("215"), centsPerGal), N("-1")), new(new(N("2.5"), centsPerGal), N("-1")),
            new(CrudeReceiptCash.RoundingImplementation, 2, CashTieRule.ToEven)) { HandlingFeePaymentAt = due };
        var acceptedAt = at.AddDays(-1);
        var accepted = new CrudeAcceptedReceipt(Guid.NewGuid(), acceptedAt, new(N("10000"), gal.Key), R("rbob"), new(R("terminal"), R("rack")), CrudeReceiptTitle.Transferred);
        var inv1 = new CrudeCashInvoice(Guid.NewGuid(), CrudeCashComponent.Consideration, accepted.Id, 1, null, at);
        var inv2 = new CrudeCashInvoice(Guid.NewGuid(), CrudeCashComponent.HandlingFee, accepted.Id, 1, null, at);
        var cash = CrudeReceiptCash.Reconcile(physicalTerms, [accepted], [], [], [inv1, inv2], [], at);
        Equal(cash.Cash.Single(c => c.Component == CrudeCashComponent.Consideration).Invoiced.Amount.ToString(), "-21500", "Sub-unit CrudeReceiptCash consideration");
        Equal(cash.Cash.Single(c => c.Component == CrudeCashComponent.HandlingFee).Invoiced.Amount.ToString(), "-250", "Sub-unit CrudeReceiptCash handling fee");
        var feeOnly = CrudeReceiptFeeCash.Reconcile(new(new(N("10000"), gal.Key), new(new(N("2.5"), centsPerGal), N("-1")), due, physicalTerms.Rounding),
            [accepted], [inv2], [], at);
        Equal(feeOnly.Cash.Invoiced.Amount.ToString(), "-250", "Sub-unit CrudeReceiptFeeCash");
    }

    private static void CapturedIanaDstGasClocks()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        var tzdb = TimeZoneDatabase.Installed();
        var tzVersion = tzdb.Version();
        var gj = R("gas_gj");

        // Verify all 4 major regional gas clocks via captured PowerClock JSON rules (no host TZDB replay):
        var cases = new (string Code, string Zone, int StartMinute, DateOnly From, DateOnly To, DateOnly SpringDay, DateOnly NormalDay, DateOnly FallDay)[]
        {
            ("aeco_edmonton", "America/Edmonton", 480, new(2025, 1, 1), new(2026, 1, 1), new(2025, 3, 9), new(2025, 3, 10), new(2025, 11, 2)),    // 08:00 MT
            ("naesb_chicago", "America/Chicago", 540, new(2026, 1, 1), new(2027, 1, 1), new(2026, 3, 8), new(2026, 3, 9), new(2026, 11, 1)),     // 09:00 CT
            ("nbp_london", "Europe/London", 300, new(2026, 1, 1), new(2027, 1, 1), new(2026, 3, 29), new(2026, 3, 30), new(2026, 10, 25)),       // 05:00 UK
            ("ttf_amsterdam", "Europe/Amsterdam", 360, new(2026, 1, 1), new(2027, 1, 1), new(2026, 3, 29), new(2026, 3, 30), new(2026, 10, 25)), // 06:00 CET/CEST
        };

        foreach (var c in cases)
        {
            var captured = PowerClock.FromRule(new(c.Code, "iana", null, c.Zone, tzVersion), tzdb)
                .CaptureForDelivery(c.From, c.To);
            var gasClock = new GasDayClock(R(c.Code), captured.Rules, c.StartMinute);

            // Spring-forward: DST transition happens at 01:00/02:00/03:00 local, BEFORE gas-day start (05:00/06:00/08:00/09:00),
            // so the gas day starting on (SpringDay - 1) spans the transition and is 23 hours!
            var springGasDay = c.SpringDay.AddDays(-1);
            var springSched = GasQuantitySchedule.Generate(new(gasClock, springGasDay, springGasDay.AddDays(2),
                GasQuantityBasis.PerElapsedHour, new(N("100"), gj), GasFuelConvention.None, default));
            Equal((springSched.Rows[0].End - springSched.Rows[0].Start).TotalHours.ToString(), "23", $"{c.Code} spring gas day hours");
            Equal(springSched.Rows[0].Receipt.ToExactString(), "2300", $"{c.Code} spring PerElapsedHour receipt");
            Equal((springSched.Rows[1].End - springSched.Rows[1].Start).TotalHours.ToString(), "24", $"{c.Code} normal gas day hours");
            Equal(springSched.Rows[1].Receipt.ToExactString(), "2400", $"{c.Code} normal PerElapsedHour receipt");

            // Fall-back: 25-hour gas day!
            var fallGasDay = c.FallDay.AddDays(-1);
            var fallSched = GasQuantitySchedule.Generate(new(gasClock, fallGasDay, fallGasDay.AddDays(1),
                GasQuantityBasis.PerElapsedHour, new(N("100"), gj), GasFuelConvention.None, default));
            Equal((fallSched.Rows[0].End - fallSched.Rows[0].Start).TotalHours.ToString(), "25", $"{c.Code} fall-back gas day hours");
            Equal(fallSched.Rows[0].Receipt.ToExactString(), "2500", $"{c.Code} fall-back PerElapsedHour receipt");

            // Out-of-coverage boundary must fail explicitly with gas_day_boundary
            Reject("gas_day_boundary", () => gasClock.Boundary(new(2028, 1, 1)));

            // M3 parity with SQL 0494 gas_lump_sum_end_day: payment at coverage_to steps cleanly past uncovered boundary
            var lumpFirst = GasChargeSides.LumpSumDay(gasClock, new DateTimeOffset(c.To.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            Equal(lumpFirst.ToString("yyyy-MM-dd"), c.To.AddDays(-2).ToString("yyyy-MM-dd"), $"{c.Code} LumpSumDay at coverage_to");
        }

        // Ambiguous gas-day start minute on fall-back day (01:30 America/Chicago occurs twice on 2026-11-01) must fail explicitly
        var chicago = PowerClock.FromRule(new("naesb", "iana", null, "America/Chicago", tzVersion), tzdb)
            .CaptureForDelivery(new(2026, 1, 1), new(2027, 1, 1));
        var badStart = new GasDayClock(R("naesb"), chicago.Rules, 90); // 01:30 local
        Reject("gas_day_boundary", () => badStart.Boundary(new(2026, 11, 1)));
    }

    private static void UkNbpGasStorage()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        var defRev = new DefinitionRevision(Guid.NewGuid(), Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        CurveKey C(string code) => new(defRev, code);
        ContractKey K(int id) => new(defRev, Guid.Parse($"b1000000-0000-0000-0000-{id:000000000000}"));
        SeriesKey S(int id) => new(defRev, Guid.Parse($"b2000000-0000-0000-0000-{id:000000000000}"));

        var therm = new QuantitySpecification(R("gas_therm"), R("gas"), R("energy"), R("therm"), R("energy"));
        var nbpQuote = new QuoteSpecification(R("gbp_p_therm"), QuoteKind.Outright, R("gbp"), therm.Key, N("0.01"), N("0.01"), N("0.01"), N("-100000"), N("100000"));
        var tzdb = TimeZoneDatabase.Installed();
        var ukCapture = PowerClock.FromRule(new("nbp_london", "iana", null, "Europe/London", tzdb.Version()), tzdb)
            .CaptureForDelivery(new(2026, 3, 1), new(2026, 4, 5));
        var clock = new GasDayClock(R("nbp_london"), ukCapture.Rules, 300); // 05:00 UK

        var d1 = new DateOnly(2026, 3, 28); // 23h spring-forward UK gas day!
        var d2 = new DateOnly(2026, 3, 29); // 24h BST day
        var b0 = clock.Boundary(d1); var b1 = clock.Boundary(d2); var b2 = clock.Boundary(d2.AddDays(1));
        Equal((b1 - b0).TotalHours.ToString(), "23", "UK NBP storage spring day hours");

        var ent = new GasStorageEntitlement(defRev, "uk_rough", therm.Key, new(N("0"), therm.Key), new(N("10000"), therm.Key),
            [new(new(N("0"), therm.Key), new(N("10000"), therm.Key), new(N("5000"), therm.Key), new(N("5000"), therm.Key))],
            N("0"), N("0"), GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 20, null, PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
        var charges = new GasStorageCharges(new(N("1"), nbpQuote), new(N("2"), nbpQuote), new(N("0"), nbpQuote)); // 1 p/therm inj, 2 p/therm wdr
        var c1 = new MarketContract(K(1), ContractKind.Forward, d1, d2, b1, null);
        var c2 = new MarketContract(K(2), ContractKind.Forward, d2, d2.AddDays(1), b2, null);
        var days = ImmutableArray.Create(
            new GasStorageContractDay(new(b0, b1, d1, 5, 0, 1), new(2026, 3, 1), new(2026, 4, 1), new(C("nbp"), K(1)), new(C("nbp"), K(1))),
            new GasStorageContractDay(new(b1, b2, d2, 5, 0, 1), new(2026, 3, 1), new(2026, 4, 1), new(C("nbp"), K(2)), new(C("nbp"), K(2))));
        // Inject 5000 therms on day 1 @ 100 p/therm + 1 p/therm charge = -£5,050; withdraw 5000 therms on day 2 @ 120 p/therm - 2 p/therm charge = +£5,900 -> net +£850
        var plan = ImmutableArray.Create(
            new GasStorageDay(days[0].GasDay, new(N("5000"), therm.Key), new(N("0"), therm.Key)),
            new GasStorageDay(days[1].GasDay, new(N("0"), therm.Key), new(N("5000"), therm.Key)));
        var inst = GasStorageInstrument.Compose(Guid.NewGuid(), ent, new(b0, ExactQuantity.FromQuantity(new(N("0"), therm.Key))),
            new(new(N("0"), therm.Key), new(N("0"), therm.Key)), nbpQuote, payment, charges, days, plan);

        var at = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        var curve = new Curve(C("nbp"), nbpQuote.Key, R("uk_nbp"), R("uniform"), new(SettlementKind.Index, R("nbp"), null),
            CurveRule.Direct, [K(1), K(2)], [], ObservationRole.TraderMark, R("source"), null);
        var model = new CurveModel(defRev, refRev, [therm], [nbpQuote], [c1, c2], [curve], [], [],
            [new(S(1), K(1), nbpQuote.Key, null), new(S(2), K(2), nbpQuote.Key, null)]);
        var snapshot = new MarketSnapshot(Guid.NewGuid(), defRev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [new(new(S(1), InputUse.Variable), new(new(defRev.CatalogId, Guid.NewGuid()), S(1), R("source"), ObservationRole.TraderMark, PublicationState.Final, at, N("100"))),
             new(new(S(2), InputUse.Variable), new(new(defRev.CatalogId, Guid.NewGuid()), S(2), R("source"), ObservationRole.TraderMark, PublicationState.Final, at, N("120")))]);
        var build = model.Build(snapshot, [new(C("nbp"), K(1)), new(C("nbp"), K(2))]);
        var pv = inst.PV(new SideValuationContext(build, new ExplicitDiscounting(N("1"), DiscountFactorSource.Undiscounted)));
        Equal(pv.PresentValue.ToExactString(), "850", "UK NBP GasStorageInstrument PV in major GBP");
    }

    private static void RegionalFxAndUnitConversions()
    {
        var catalogId = Guid.NewGuid();
        var refRev = new ReferenceRevision(catalogId, Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        var energy = R("energy"); var gas = R("natural_gas"); var basis = R("hhv");
        var gj = R("gj"); var mmbtu = R("mmbtu"); var mwh = R("mwh"); var therm = R("therm");
        var qGj = R("gas_gj"); var qMmbtu = R("gas_mmbtu"); var qMwh = R("gas_mwh"); var qTherm = R("gas_therm");
        var converter = new UnitConverter(
            [new(gj, energy, "GJ"), new(mmbtu, energy, "MMBtu"), new(mwh, energy, "MWh"), new(therm, energy, "therm")],
            [
                new(mmbtu, gj, N("1.05505585262"), N("1")),
                new(mwh, gj, N("3.6"), N("1")),
                new(therm, mmbtu, N("1"), N("10")),
            ],
            [
                new(qGj, gas, basis, gj, energy),
                new(qMmbtu, gas, basis, mmbtu, energy),
                new(qMwh, gas, basis, mwh, energy),
                new(qTherm, gas, basis, therm, energy),
            ]);

        var spot = new DateOnly(2026, 11, 5);
        var eff = new DateTimeOffset(2026, 11, 5, 16, 0, 0, TimeSpan.Zero);
        var known = new DateTimeOffset(2026, 11, 5, 16, 5, 0, TimeSpan.Zero);
        var table = new FxObservedTable(catalogId, Guid.NewGuid(), 1, "desk_regional_fx", "Desk Regional FX", refRev, spot,
            FxObservedTable.LinearDaysInterpolation, FxObservedTable.NoExtrapolation, eff, known,
            [
                new(R("usd"), R("cad"), spot, N("1.38"), true),
                new(R("gbp"), R("usd"), spot, N("1.25"), true),
                new(R("eur"), R("usd"), spot, N("1.1"), true),
            ]);

        // 1. AECO 3.45 CAD/GJ -> USD/MMBtu at USD/CAD = 1.38: 3.45 * 1.05505585262 / 1.38 = 2.63763963155
        var aeco = ExactUnitPrice.FromPrice(new UnitPrice(N("3.45"), new PriceUnit(R("cad"), qGj, N("1"))));
        var aecoUsdMmbtu = table.ConvertPrice(aeco, new PriceUnit(R("usd"), qMmbtu, N("1")),
            [new(R("usd"), R("cad"), true)], spot, converter);
        Equal(aecoUsdMmbtu.ToExactString(), "2.63763963155", "AECO CAD/GJ -> USD/MMBtu exact rational");

        // 2. UK NBP 110 p/therm (GBP/therm x 0.01) -> EUR/MWh via GBP/USD (1.25) -> inverse EUR/USD (1/1.1)
        // Oracle: 110 * 0.01 * 1.25 / 1.1 * (3.6 / 0.105505585262) = 1.25 * 3600000000000 / 105505585262
        var nbp = ExactUnitPrice.FromPrice(new UnitPrice(N("110"), new PriceUnit(R("gbp"), qTherm, N("0.01"))));
        var nbpEurMwh = table.ConvertPrice(nbp, new PriceUnit(R("eur"), qMwh, N("1")),
            [new(R("gbp"), R("usd"), false), new(R("eur"), R("usd"), true)], spot, converter);
        var expectedNbp = ExactUnitPrice.FromFraction(5 * 3600000000000L, 4 * 105505585262L, new PriceUnit(R("eur"), qMwh, N("1")));
        Equal(nbpEurMwh.ToExactString(), expectedNbp.ToExactString(), "UK NBP p/therm -> EUR/MWh exact rational");
    }

    private static void Check(string name, Action body)
    {
        body();
        Console.WriteLine($"PASS regional foundations: {name}");
    }

    private static void Equal(string actual, string expected, string context)
    {
        if (actual != expected) throw new Exception($"{context}: expected {expected}, received {actual}.");
    }

    private static void Reject(string code, Action body)
    {
        try { body(); }
        catch (MarketDataException ex) when (ex.Code == code) { return; }
        throw new Exception($"Expected MarketDataException('{code}').");
    }
}
