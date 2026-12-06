using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;

internal static class FxTablePortfolioChecks
{
    internal static int Run()
    {
        var passed = 0;
        void Check(string label, Action test) { test(); Console.WriteLine("PASS " + label); passed++; }

        var catalogId = Guid.NewGuid();
        var refRev = new ReferenceRevision(catalogId, Guid.NewGuid());
        var defRev = new DefinitionRevision(catalogId, Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        var usd = R("usd"); var cad = R("cad"); var eur = R("eur");
        var spotDate = new DateOnly(2031, 1, 1);
        var at = DateTimeOffset.Parse("2031-01-01T00:00:00Z");
        var known = at.AddDays(2);

        var table = new FxObservedTable(
            catalogId, Guid.NewGuid(), 1, "desk_fx", "Desk FX Table",
            refRev, spotDate, FxObservedTable.LinearDaysInterpolation, FxObservedTable.NoExtrapolation,
            at, known,
            [
                new(usd, cad, new(2031, 1, 1), ExactDecimal.Parse("1.25"), true),
                new(usd, cad, new(2032, 1, 1), ExactDecimal.Parse("1.30"), false),
                new(eur, usd, new(2031, 1, 1), ExactDecimal.Parse("1.10"), true),
                new(eur, usd, new(2032, 1, 1), ExactDecimal.Parse("1.15"), false),
            ]);

        Check("FxReportingRate.FromTableQuote feeds FxReportingMarket and enforces knowledge cutoff", () =>
        {
            var q = table.QuotePair(eur, usd, spotDate);
            var rate = FxReportingRate.FromTableQuote(q, false, at, known);
            var market = new FxReportingMarket(usd, FxReportingNumerics.Policy,
                [KeyValuePair.Create(new FxPnlRateQuery(eur, at, known, FxPnlRateUse.Endpoint), rate)]);
            var converted = market.Convert(ExactMoney.Parse("200", eur), at, known, FxPnlRateUse.Endpoint);
            if (converted.ToExactString() != "220")
                throw new Exception("Expected 220 USD, got " + converted.ToExactString());
            // Earlier knowledge cutoff must be refused!
            try
            {
                _ = FxReportingRate.FromTableQuote(q, false, at, known.AddSeconds(-1));
                throw new Exception("Accepted FX table revision ahead of knowledge cutoff.");
            }
            catch (MarketDataException e) when (e.Code == "fx_bundle_knowledge") { }
        });

        Check("FxDatedCash.ProjectFromTable separates future forward nominal from spot-translated current PV", () =>
        {
            var owner = new AccountingPositionKey(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var payment = new TimedCashPayment(usd, at.AddDays(365)); // 2032-01-01
            var snapshot = new MarketSnapshot(Guid.NewGuid(), defRev, at, at,
                InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, []).WithKnowledge(Guid.NewGuid(), known);
            var state = new RecordedCashValuation(owner, payment, new(ExactDecimal.Parse("100"), usd), [],
                RecordedCashValuation.Policy, snapshot.Knowledge!.ContextId, known);
            var native = new PnlPositionValue(owner, ExactMoney.Parse("90", usd));
            var projected = FxDatedCash.ProjectFromTable(payment, state, snapshot, native, cad, table,
                [new(usd, cad, false)], FxDatedCash.Policy, FxReportingNumerics.Policy);
            // Future nominal = 100 * 1.30 = 130 CAD; Current PV = 90 * 1.25 = 112.5 CAD!
            if (projected.FutureNominal!.ToExactString() != "130" || projected.PresentValue.ToExactString() != "112.5")
                throw new Exception($"Expected FutureNominal=130, PV=112.5, got {projected.FutureNominal?.ToExactString()} / {projected.PresentValue.ToExactString()}");
        });

        Check("FxPortfolioRisk computes reporting PV and exact inverse-pair FX Delta and non-zero FX Gamma via base/up/down repricing", () =>
        {
            var bookA = Guid.NewGuid();
            var bookB = Guid.NewGuid();
            var positions = ImmutableArray.Create(
                new FxPortfolioPositionInput(Guid.NewGuid(), Guid.NewGuid(), bookA, ExactMoney.Parse("1000", eur)),
                new FxPortfolioPositionInput(Guid.NewGuid(), Guid.NewGuid(), bookB, ExactMoney.Parse("1250", cad)),
                new FxPortfolioPositionInput(Guid.NewGuid(), Guid.NewGuid(), bookA, ExactMoney.Parse("500", usd)));
            var paths = new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>>
            {
                [eur] = [new(eur, usd, false)],
                [cad] = [new(usd, cad, true)],
            };
            var bumps = ImmutableArray.Create(
                new FxBumpSpecification(eur, usd, ExactDecimal.Parse("0.01"), FxBumpSpecification.AbsoluteConvention),
                new FxBumpSpecification(usd, cad, ExactDecimal.Parse("0.05"), FxBumpSpecification.AbsoluteConvention));

            var result = FxPortfolioRisk.Evaluate(usd, table, paths, spotDate, known, positions, bumps);
            // Base total in USD: 1000 * 1.10 + 1250 / 1.25 + 500 = 1100 + 1000 + 500 = 2600 USD
            if (result.PortfolioTotal is null || result.PortfolioTotal.ToExactString() != "2600")
                throw new Exception("Expected 2600 USD base total, got " + result.PortfolioTotal?.ToExactString());

            // EUR/USD bump (+0.01 / -0.01): linear in EUR/USD -> Delta = 1000, Gamma = 0!
            var eurSens = result.FxSensitivities[0].Portfolio!;
            if (eurSens.UpPnl.ToExactString() != "10" || eurSens.DownPnl.ToExactString() != "-10" ||
                eurSens.Delta != ExactDecimal.Parse("1000") || eurSens.Gamma != ExactDecimal.Parse("0"))
                throw new Exception($"EUR/USD sensitivity mismatch: Delta={eurSens.Delta}, Gamma={eurSens.Gamma}");

            // USD/CAD bump (+0.05 / -0.05 around 1.25 -> 1.30 and 1.20):
            // V(1.25) = 1000; V(1.30) = 1250/1.30 = 961.538461538461538462; V(1.20) = 1250/1.20 = 1041.666666666666666667
            // Central Delta = (V(1.30) - V(1.20)) / 0.10 = -801.28205128205128205 (vs analytic -1250 / 1.25^2 = -800)
            // Central Gamma = (V(1.30) - 2*V(1.25) + V(1.20)) / 0.0025 = +1282.0512820512820516 (positive convexity! vs analytic 2*1250/1.25^3 = +1280)
            var cadSens = result.FxSensitivities[1].Portfolio!;
            if (cadSens.Delta.CompareTo(ExactDecimal.Parse("-802")) < 0 || cadSens.Delta.CompareTo(ExactDecimal.Parse("-800")) > 0)
                throw new Exception("USD/CAD FX Delta out of expected exact central-difference band: " + cadSens.Delta);
            if (cadSens.Gamma.CompareTo(ExactDecimal.Parse("1280")) <= 0 || cadSens.Gamma.CompareTo(ExactDecimal.Parse("1285")) > 0)
                throw new Exception("USD/CAD inverse-pair FX Gamma did not capture exact convexity: " + cadSens.Gamma);
        });

        Check("FxPortfolioRisk validates revisions, rejects invalid/duplicate bumps and handles RepriceInScenario + errors cleanly", () =>
        {
            void Reject(string code, Action action)
            {
                try { action(); }
                catch (MarketDataException e) when (e.Code == code) { return; }
                throw new Exception("Expected " + code);
            }
            var bookA = Guid.NewGuid();
            var pos = ImmutableArray.Create(new FxPortfolioPositionInput(Guid.NewGuid(), Guid.NewGuid(), bookA, ExactMoney.Parse("1000", eur)));
            var paths = new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>> { [eur] = [new(eur, usd, false)] };
            var otherRef = new ReferenceRevision(catalogId, Guid.NewGuid());
            // Wrong reportingCurrency reference revision
            Reject("fx_risk_input", () => FxPortfolioRisk.Evaluate(new ReferenceKey(otherRef, "usd"), table, paths, spotDate, known, pos, []));
            // Relative bump >= 1
            Reject("fx_bump", () => FxPortfolioRisk.Evaluate(usd, table, paths, spotDate, known, pos,
                [new FxBumpSpecification(eur, usd, ExactDecimal.Parse("1"), FxBumpSpecification.RelativeConvention)]));
            // Duplicate direct + inverse pair bumps
            Reject("fx_bump", () => FxPortfolioRisk.Evaluate(usd, table, paths, spotDate, known, pos,
                [
                    new FxBumpSpecification(eur, usd, ExactDecimal.Parse("0.01"), FxBumpSpecification.AbsoluteConvention),
                    new FxBumpSpecification(usd, eur, ExactDecimal.Parse("0.01"), FxBumpSpecification.AbsoluteConvention),
                ]));
            // RepriceInScenario (H1): simulate a connected fx_convert position repriced under up/down ConnectedScenario FX shifts
            var aecoCurve = new CurveKey(defRev, "fx_test_curve");
            var contractId = Guid.NewGuid();
            var contract = new MarketContract(new(defRev, contractId), ContractKind.Forward, new(2031, 2, 1), new(2031, 3, 1), at.AddDays(25), null);
            var eurUnit = new PriceUnit(eur, R("gas_mwh"), ExactDecimal.Parse("1"));
            var usdUnit = new PriceUnit(usd, R("gas_mwh"), ExactDecimal.Parse("1"));
            var quote = new QuoteSpecification(R("eur_mwh"), QuoteKind.Outright, eur, R("gas_mwh"), ExactDecimal.Parse("1"),
                ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-100"), ExactDecimal.Parse("1000"));
            var series = new MarketSeries(new(defRev, Guid.NewGuid()), contract.Key, quote.Key, null);
            var obs = new MarketObservation(new(catalogId, Guid.NewGuid()), series.Key, R("source"), ObservationRole.DailySettlement,
                PublicationState.Final, at, ExactDecimal.Parse("100"));
            var srcKey = new CurvePointKey(aecoCurve, contractId);
            var convCurve = new CurveKey(defRev, "fx_conv_curve");
            var convKey = new CurvePointKey(convCurve, contractId);
            var srcPoint = new ConnectedCurvePoint(srcKey, contract.DeliveryFrom, contract.DeliveryTo, eurUnit,
                new ConnectedSource(new(aecoCurve, contract.Key), new InputKey(series.Key, InputUse.Variable), obs, quote, series), contract);
            var convPoint = new ConnectedCurvePoint(convKey, contract.DeliveryFrom, contract.DeliveryTo, usdUnit,
                new ConnectedFxConvert(CurvePointReference.Exact(srcKey), usdUnit,
                    [new ConnectedFxLeg(eur, usd, new SignedRatio(110, 100), false, spotDate, "desk_fx")],
                    new ExactRatio(1, 1), ConnectedFxConvert.Policy));
            var ctx = new ResolvedCalculationContext(Guid.NewGuid(), "fx_risk_reprice", at, known, at, at);
            var plan = ConnectedCurves.Compile([new(aecoCurve, [srcPoint]), new(convCurve, [convPoint])], [srcKey, convKey], ctx, new AllowAllResolver());
            var baseScen = ConnectedScenario.Base(plan);
            // Native USD PV from converted curve: 100 EUR * 1.10 = 110 USD; up (+0.01) => 111 USD; down (-0.01) => 109 USD
            var convPos = ImmutableArray.Create(new FxPortfolioPositionInput(
                Guid.NewGuid(), Guid.NewGuid(), bookA, ExactMoney.Parse("110", usd),
                RepriceInScenario: scen => ExactMoney.Parse(scen.Price(convKey).ToExactString(), usd)));
            var repriced = FxPortfolioRisk.Evaluate(
                usd, table, new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>>(), spotDate, known, convPos,
                [new FxBumpSpecification(eur, usd, ExactDecimal.Parse("0.01"), FxBumpSpecification.AbsoluteConvention)],
                baseScenario: baseScen);
            var sens = repriced.FxSensitivities[0].Portfolio!;
            if (sens.UpPnl.ToExactString() != "1" || sens.DownPnl.ToExactString() != "-1" ||
                sens.Delta != ExactDecimal.Parse("100") || sens.Gamma != ExactDecimal.Parse("0"))
                throw new Exception($"RepriceInScenario FX Delta/Gamma mismatch: Up={sens.UpPnl}, Down={sens.DownPnl}, Delta={sens.Delta}, Gamma={sens.Gamma}");
            // MarketDataException thrown by RepriceInScenario becomes structured UnavailableReason (no unhandled crash)
            var failPos = ImmutableArray.Create(new FxPortfolioPositionInput(
                Guid.NewGuid(), Guid.NewGuid(), bookA, ExactMoney.Parse("110", usd),
                RepriceInScenario: _ => throw new MarketDataException("scenario_fx", "Shifted rate non-positive")));
            var failed = FxPortfolioRisk.Evaluate(
                usd, table, new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>>(), spotDate, known, failPos,
                [new FxBumpSpecification(eur, usd, ExactDecimal.Parse("0.01"), FxBumpSpecification.AbsoluteConvention)],
                baseScenario: baseScen);
            if (failed.FxSensitivities[0].Portfolio is not null || string.IsNullOrEmpty(failed.FxSensitivities[0].UnavailableReason))
                throw new Exception("Expected structured UnavailableReason when RepriceInScenario throws MarketDataException.");
        });

        Console.WriteLine($"PASS {passed} FX table portfolio & FX Delta/Gamma checks.");
        return passed;
    }

    private sealed class AllowAllResolver : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey logical, ResolvedCalculationContext context) => throw new NotSupportedException();
        public void RequireVisible(CurveKey curve, ResolvedCalculationContext context) { }
    }
}
