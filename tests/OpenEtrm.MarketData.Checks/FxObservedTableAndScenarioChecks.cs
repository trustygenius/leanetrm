using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.Shared.Numerics;

internal static class FxObservedTableAndScenarioChecks
{
    internal static void Run()
    {
        var passed = 0;
        void Check(string label, Action test) { test(); Console.WriteLine("PASS " + label); passed++; }
        void Reject(string code, Action test)
        {
            try { test(); }
            catch (MarketDataException e) when (e.Code == code) { return; }
            throw new Exception("Expected " + code);
        }

        var catalogId = Guid.NewGuid();
        var refRev = new ReferenceRevision(catalogId, Guid.NewGuid());
        var defRev = new DefinitionRevision(catalogId, Guid.NewGuid());
        ReferenceKey R(string code) => new(refRev, code);
        var usd = R("usd"); var cad = R("cad"); var eur = R("eur"); var gbp = R("gbp");
        var spotDate = new DateOnly(2026, 11, 5);
        var effectiveAt = DateTimeOffset.Parse("2026-11-03T17:00:00Z");
        var knownAt = DateTimeOffset.Parse("2026-11-03T17:05:00Z");

        var table = new FxObservedTable(
            catalogId, Guid.NewGuid(), 1, "desk_fx_table", "Desk FX forward table",
            refRev, spotDate, FxObservedTable.LinearDaysInterpolation, FxObservedTable.NoExtrapolation,
            effectiveAt, knownAt,
            [
                new(usd, cad, new(2026, 11, 5), ExactDecimal.Parse("1.38"), true),
                new(usd, cad, new(2026, 12, 5), ExactDecimal.Parse("1.41"), false),
                new(eur, usd, new(2026, 11, 5), ExactDecimal.Parse("1.10"), true),
                new(eur, usd, new(2026, 12, 5), ExactDecimal.Parse("1.13"), false),
                new(gbp, usd, new(2026, 11, 5), ExactDecimal.Parse("1.25"), true),
                new(gbp, usd, new(2026, 12, 5), ExactDecimal.Parse("1.28"), false),
            ]);

        Check("FX table linear calendar-day interpolation and strict no-extrapolation", () =>
        {
            // 10 days into 30-day span: 1.38 + (1.41 - 1.38) * 10/30 = 1.39 exactly.
            var mid = table.QuotePair(usd, cad, new(2026, 11, 15));
            if (mid.Rate != new SignedRatio(139, 100) || mid.UsedPillars.Length != 2)
                throw new Exception($"Expected 1.39, got {mid.Rate}");
            // Out of range refuses under 'none' extrapolation policy.
            Reject("fx_table_coverage", () => table.QuotePair(usd, cad, new(2026, 11, 4)));
            Reject("fx_table_coverage", () => table.QuotePair(usd, cad, new(2026, 12, 6)));
        });

        Check("FX table refuses contradictory direct and inverse pairs in the same table", () =>
        {
            Reject("fx_table_entries", () => new FxObservedTable(
                catalogId, Guid.NewGuid(), 1, "bad_fx", "Bad FX", refRev, spotDate,
                FxObservedTable.LinearDaysInterpolation, FxObservedTable.NoExtrapolation, effectiveAt, knownAt,
                [
                    new(eur, usd, spotDate, ExactDecimal.Parse("1.10"), true),
                    new(usd, eur, spotDate, ExactDecimal.Parse("0.91"), true),
                ]));
        });

        Check("FX table direct, inverse and 2-leg triangulation paths", () =>
        {
            var paths = table.SuggestPaths(cad, eur);
            if (paths.Length != 1 || paths[0].Legs.Length != 2)
                throw new Exception("Expected single CAD -> USD -> EUR triangulated path.");
            // CAD -> USD (1/1.38) then USD -> EUR (1/1.10) => 1 / (1.38 * 1.10) = 1 / 1.518 = 500 / 759
            var (factor, quotes) = table.Rate(cad, eur, paths[0].Legs, spotDate);
            if (factor != new SignedRatio(500, 759) || quotes.Length != 2)
                throw new Exception($"Expected 500/759, got {factor}");
            var money = table.ConvertMoney(ExactMoney.Parse("1518", cad), eur, paths[0].Legs, spotDate, FxReportingNumerics.Policy);
            if (money.ToExactString() != "1000")
                throw new Exception($"Expected 1000 EUR, got {money.ToExactString()}");
        });

        Check("FX table converts AECO CAD/GJ to USD/MMBtu and UK NBP GBP/therm × 0.01 to EUR/MWh exactly", () =>
        {
            // Unit converter: 1 MMBtu = 1.05505585262 GJ; 1 MWh = 3.6 GJ; 1 therm = 0.1 MMBtu (exact synthetic oracle ratios).
            var energy = R("energy"); var gas = R("natural_gas"); var basis = R("hhv");
            var gj = R("gj"); var mmbtu = R("mmbtu"); var mwh = R("mwh"); var therm = R("therm");
            var qGj = R("gas_gj"); var qMmbtu = R("gas_mmbtu"); var qMwh = R("gas_mwh"); var qTherm = R("gas_therm");
            var converter = new UnitConverter(
                [new(gj, energy, "GJ"), new(mmbtu, energy, "MMBtu"), new(mwh, energy, "MWh"), new(therm, energy, "therm")],
                [
                    new(mmbtu, gj, ExactDecimal.Parse("1.05505585262"), ExactDecimal.Parse("1")),
                    new(mwh, gj, ExactDecimal.Parse("3.6"), ExactDecimal.Parse("1")),
                    new(therm, mmbtu, ExactDecimal.Parse("1"), ExactDecimal.Parse("10")),
                ],
                [
                    new(qGj, gas, basis, gj, energy),
                    new(qMmbtu, gas, basis, mmbtu, energy),
                    new(qMwh, gas, basis, mwh, energy),
                    new(qTherm, gas, basis, therm, energy),
                ]);

            // AECO 3.45 CAD/GJ -> USD/MMBtu at USD/CAD = 1.38
            // Oracle: 3.45 * 1.05505585262 / 1.38 = 2.5 * 1.05505585262 = 2.63763963155 exactly!
            var aecoPrice = ExactUnitPrice.Parse("3.45", new PriceUnit(cad, qGj, ExactDecimal.Parse("1")));
            var targetUsdMmbtu = new PriceUnit(usd, qMmbtu, ExactDecimal.Parse("1"));
            var usdMmbtu = table.ConvertPrice(aecoPrice, targetUsdMmbtu, [new(usd, cad, true)], spotDate, converter);
            if (usdMmbtu.ToExactString() != "2.63763963155")
                throw new Exception($"AECO CAD/GJ -> USD/MMBtu oracle mismatch: got {usdMmbtu.ToExactString()}");

            // UK NBP 110 p/therm (GBP/therm × 0.01) -> EUR/MWh at GBP/USD=1.25, EUR/USD=1.10
            // 110 * 0.01 = 1.10 GBP/therm; GBP->EUR = 1.25 / 1.10 => 1.10 * (1.25 / 1.10) = 1.25 EUR/therm
            // 1 MWh = 3.6 GJ, 1 therm = 0.105505585262 GJ => therms per MWh = 3.6 / 0.105505585262
            // Expected EUR/MWh = 1.25 * 3.6 / 0.105505585262 = 4.5 / 0.105505585262
            var nbpPrice = ExactUnitPrice.Parse("110", new PriceUnit(gbp, qTherm, ExactDecimal.Parse("0.01")));
            var targetEurMwh = new PriceUnit(eur, qMwh, ExactDecimal.Parse("1"));
            var gbpToEur = table.SuggestPaths(gbp, eur).Single().Legs;
            var eurMwh = table.ConvertPrice(nbpPrice, targetEurMwh, gbpToEur, spotDate, converter);
            var expected = new SignedRatio(45, 10) * new SignedRatio(1000000000000, 105505585262);
            if (eurMwh.Numerator != expected.Numerator.ToString() || eurMwh.Denominator != expected.Denominator.ToString())
                throw new Exception($"NBP p/therm -> EUR/MWh oracle mismatch: got {eurMwh.Numerator}/{eurMwh.Denominator}, expected {expected}");
        });

        Check("FX table CSV parser parses pair and 4-column formats strictly", () =>
        {
            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["USD"] = "usd", ["CAD"] = "cad", ["EUR"] = "eur", ["GBP"] = "gbp"
            };
            var parsed = FxObservedTable.ParseCsv(
                "pair,value_date,rate,is_spot\nUSD/CAD,2026-11-05,1.38,spot\nEUR/USD,2026-12-05,1.13,forward\n",
                refRev, lookup, spotDate);
            if (parsed.Length != 2 || !parsed[0].IsSpot || parsed[1].IsSpot || parsed[0].Rate != ExactDecimal.Parse("1.38"))
                throw new Exception("CSV parse mismatch.");
            Reject("fx_table_csv", () => FxObservedTable.ParseCsv("XXX/USD,2026-11-05,1.0", refRev, lookup, spotDate));
        });

        Check("ConnectedFxConvert + FxShift propagate through ConnectedScenario and preserve pre-FX digests", () =>
        {
            var aecoCurve = new CurveKey(defRev, "aeco_gas");
            var convCurve = new CurveKey(defRev, "aeco_usd_mmbtu");
            var contractId = Guid.NewGuid();
            var contract = new MarketContract(new(defRev, contractId), ContractKind.Forward, new(2026, 12, 1), new(2027, 1, 1), DateTimeOffset.Parse("2026-11-28T20:00:00Z"), null);
            var cadUnit = new PriceUnit(cad, R("gas_gj"), ExactDecimal.Parse("1"));
            var usdUnit = new PriceUnit(usd, R("gas_mmbtu"), ExactDecimal.Parse("1"));
            var quote = new QuoteSpecification(R("cad_gj"), QuoteKind.Outright, cad, R("gas_gj"), ExactDecimal.Parse("1"),
                ExactDecimal.Parse("0.001"), ExactDecimal.Parse("0.001"), ExactDecimal.Parse("-100"), ExactDecimal.Parse("1000"));
            var series = new MarketSeries(new(defRev, Guid.NewGuid()), contract.Key, quote.Key, null);
            var obs = new MarketObservation(new(catalogId, Guid.NewGuid()), series.Key, R("source"), ObservationRole.DailySettlement,
                PublicationState.Final, effectiveAt, ExactDecimal.Parse("3.45"));
            var inputKey = new InputKey(series.Key, InputUse.Variable);
            var aecoPointKey = new CurvePointKey(aecoCurve, contractId);
            var convPointKey = new CurvePointKey(convCurve, contractId);
            var sourcePoint = new ConnectedCurvePoint(aecoPointKey, contract.DeliveryFrom, contract.DeliveryTo, cadUnit,
                new ConnectedSource(new(aecoCurve, contract.Key), inputKey, obs, quote, series), contract);
            var fxLeg = new ConnectedFxLeg(usd, cad, new SignedRatio(138, 100), Inverse: true, ValueDate: new(2026, 12, 1), SourceCode: "desk_fx_table");
            var qtyScale = new ExactRatio(105505585262, 100000000000); // GJ per MMBtu
            var convPoint = new ConnectedCurvePoint(convPointKey, contract.DeliveryFrom, contract.DeliveryTo, usdUnit,
                new ConnectedFxConvert(CurvePointReference.Exact(aecoPointKey), usdUnit, [fxLeg], qtyScale, ConnectedFxConvert.Policy));

            var context = new ResolvedCalculationContext(Guid.NewGuid(), "fx_scenario_check", effectiveAt, knownAt, effectiveAt, effectiveAt);
            var plan = ConnectedCurves.Compile(
                [new(aecoCurve, [sourcePoint]), new(convCurve, [convPoint])],
                [aecoPointKey, convPointKey], context, new AllowAllResolver());

            var baseScenario = ConnectedScenario.Base(plan);
            if (baseScenario.Price(convPointKey).ToExactString() != "2.63763963155")
                throw new Exception("Unexpected base converted curve price: " + baseScenario.Price(convPointKey).ToExactString());

            // Shift USD/CAD by +0.02 (1.38 -> 1.40): 3.45 * 1.05505585262 / 1.40
            var fxUp = baseScenario.WithFxShifts([new FxShift(usd, cad, ExactDecimal.Parse("0.02"), FxShift.ParentAdditive)]);
            var expectedUp = new SignedRatio(345, 100) * new SignedRatio(105505585262, 100000000000) * new SignedRatio(100, 140);
            var actualUp = fxUp.Price(convPointKey);
            if (actualUp.Numerator != expectedUp.Numerator.ToString() || actualUp.Denominator != expectedUp.Denominator.ToString())
                throw new Exception($"FX up shift mismatch: got {actualUp.Numerator}/{actualUp.Denominator}, expected {expectedUp}");

            // Unaffected source node stays unchanged; affected node set contains ONLY convPointKey (not aecoPointKey)!
            if (fxUp.Price(aecoPointKey).ToExactString() != "3.45")
                throw new Exception("FX shift mutated upstream native CAD/GJ node.");
            var affected = new List<int>();
            if (!fxUp.TryCollectAffectedNodesSince(baseScenario, affected) || !affected.Contains(plan.IndexOf(convPointKey)) || affected.Contains(plan.IndexOf(aecoPointKey)))
                throw new Exception("Affected node tracking under FxShift was incorrect.");

            // Composing a child commodity shift on top of fxUp preserves the parent FX shift (1.40)!
            var both = fxUp.WithShifts([new CurveShift(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(aecoCurve), cadUnit, ExactDecimal.Parse("0.55"), CurveShift.ParentAdditive)]);
            // (3.45 + 0.55) = 4.00 CAD/GJ => 4.00 * 1.05505585262 / 1.40
            var expectedBoth = new SignedRatio(4, 1) * new SignedRatio(105505585262, 100000000000) * new SignedRatio(100, 140);
            var actualBoth = both.Price(convPointKey);
            if (actualBoth.Numerator != expectedBoth.Numerator.ToString() || actualBoth.Denominator != expectedBoth.Denominator.ToString())
                throw new Exception($"Combined FX + curve shift mismatch: got {actualBoth.Numerator}/{actualBoth.Denominator}, expected {expectedBoth}");

            // Verify RecipeEngine fx_convert node validation & compilation (including C2 code@revision and L1 empty fxSource)
            RecipeDefinition MakeFxRecipe(string? fxSourceParam, string targetCcy, string targetQty)
            {
                var p = ImmutableDictionary<string, string>.Empty
                    .Add("targetCurrency", targetCcy).Add("targetQuantity", targetQty).Add("targetMultiplier", "1")
                    .Add("fxDateBasis", RecipeEngine.FxDateDeliveryStart)
                    .Add("conversionPolicy", ConnectedFxConvert.Policy);
                if (fxSourceParam is not null) p = p.Add("fxSource", fxSourceParam);
                return new RecipeDefinition("aeco_to_usd", "AECO in USD per MMBtu",
                    [
                        new("src", "source", ImmutableDictionary<string, string>.Empty.Add("curve", "aeco_gas"), ImmutableDictionary<string, string>.Empty),
                        new("sel", "select", ImmutableDictionary<string, string>.Empty.Add("mode", "positions").Add("first", "1").Add("count", "1").Add("binding", "context"),
                            ImmutableDictionary<string, string>.Empty.Add("source", "src")),
                        new("dt", "dates", ImmutableDictionary<string, string>.Empty.Add("mode", "context"), ImmutableDictionary<string, string>.Empty),
                        new("smp", "sample", ImmutableDictionary<string, string>.Empty,
                            ImmutableDictionary<string, string>.Empty.Add("selection", "sel").Add("dates", "dt")),
                        new("fx", RecipeEngine.FxConvert, p,
                            ImmutableDictionary<string, string>.Empty.Add("values", "smp")),
                        new("out", "output", ImmutableDictionary<string, string>.Empty,
                            ImmutableDictionary<string, string>.Empty.Add("values", "fx")),
                    ], "out");
            }
            var recipe = MakeFxRecipe("desk_fx_table", "usd", "gas_mmbtu");
            RecipeEngine.Validate(recipe);
            var pinnedRevRecipe = MakeFxRecipe("desk_fx_table@1", "usd", "gas_mmbtu");
            RecipeEngine.Validate(pinnedRevRecipe);
            var wrongRevRecipe = MakeFxRecipe("desk_fx_table@2", "usd", "gas_mmbtu");
            RecipeEngine.Validate(wrongRevRecipe);
            var unitOnlyRecipe = MakeFxRecipe(null, "cad", "gas_mmbtu");
            RecipeEngine.Validate(unitOnlyRecipe);
            Reject("recipe_definition", () => RecipeEngine.Validate(MakeFxRecipe("desk_fx_table@0", "usd", "gas_mmbtu")));
            Reject("recipe_definition", () => RecipeEngine.Validate(MakeFxRecipe("desk_fx_table@abc", "usd", "gas_mmbtu")));

            // Verify Topology/Prepare matches code@revision strictly and allows same-currency unit-only fx_convert with null table
            var recipeDay = DateOnly.FromDateTime(effectiveAt.UtcDateTime);
            var recipeSources = ImmutableDictionary<string, RecipeSource>.Empty.Add(
                "src", new RecipeSource(aecoCurve, cadUnit, [new RecipeContract(contract, effectiveAt.AddDays(-10))]));
            var recipeDates = ImmutableDictionary<string, ImmutableArray<DateOnly>>.Empty.Add("dt", [recipeDay]);
            var pinnedBinding = new RecipeFxConversionBinding(usdUnit, table, [new(usd, cad, true)], qtyScale, RecipeEngine.FxDateDeliveryStart);
            var pinnedInputs = new RecipeInputs(recipeDay, effectiveAt, recipeSources, recipeDates)
            {
                FxConversions = ImmutableDictionary<string, RecipeFxConversionBinding>.Empty.Add("fx", pinnedBinding)
            };
            var samplingInstants = ImmutableDictionary<DateOnly, DateTimeOffset>.Empty.Add(recipeDay, effectiveAt);
            var emptyDeps = ImmutableDictionary<string, RecipeTopology>.Empty;
            var pinnedTopo = RecipeEngine.Topology(pinnedRevRecipe, pinnedInputs, emptyDeps, samplingInstants);
            if (pinnedTopo.Outputs.Length != 1)
                throw new Exception("Expected single output for pinned code@1 fx_convert recipe.");
            Reject("recipe_input", () => RecipeEngine.Topology(wrongRevRecipe, pinnedInputs, emptyDeps, samplingInstants));
            var unitOnlyCad = new PriceUnit(cad, R("gas_mmbtu"), ExactDecimal.Parse("1"));
            var unitOnlyInputs = new RecipeInputs(recipeDay, effectiveAt, recipeSources, recipeDates)
            {
                FxConversions = ImmutableDictionary<string, RecipeFxConversionBinding>.Empty.Add(
                    "fx", new RecipeFxConversionBinding(unitOnlyCad, null, [], qtyScale, RecipeEngine.FxDateDeliveryStart))
            };
            var unitOnlyTopo = RecipeEngine.Topology(unitOnlyRecipe, unitOnlyInputs, emptyDeps, samplingInstants);
            if (unitOnlyTopo.Outputs.Length != 1)
                throw new Exception("Expected single output for same-currency unit-only fx_convert recipe.");

            // M2: Overlapping wildcard + date/source-scoped FxShift in the same layer must be refused
            Reject("scenario_fx", () => baseScenario.WithFxShifts([
                new FxShift(usd, cad, ExactDecimal.Parse("0.01"), FxShift.ParentAdditive),
                new FxShift(usd, cad, ExactDecimal.Parse("0.02"), FxShift.ParentAdditive) { ValueDate = new(2026, 12, 1) },
            ]));
            Reject("scenario_fx", () => baseScenario.WithFxShifts([
                new FxShift(usd, cad, ExactDecimal.Parse("0.01"), FxShift.ParentAdditive) { SourceCode = "desk_fx_table" },
                new FxShift(cad, usd, ExactDecimal.Parse("0.02"), FxShift.ParentAdditive),
            ]));

            // L1: Same-currency ConnectedFxConvert must reject non-empty canceling FX legs
            var badSameCcyPoint = new ConnectedCurvePoint(convPointKey, contract.DeliveryFrom, contract.DeliveryTo, unitOnlyCad,
                new ConnectedFxConvert(
                    CurvePointReference.Exact(aecoPointKey),
                    unitOnlyCad,
                    [
                        new ConnectedFxLeg(usd, cad, new SignedRatio(138, 100), Inverse: true, ValueDate: new(2026, 12, 1), SourceCode: "desk_fx_table"),
                        new ConnectedFxLeg(usd, cad, new SignedRatio(138, 100), Inverse: false, ValueDate: new(2026, 12, 1), SourceCode: "desk_fx_table"),
                    ],
                    qtyScale,
                    ConnectedFxConvert.Policy));
            Reject("fx_path", () => ConnectedCurves.Compile(
                [new(aecoCurve, [sourcePoint]), new(convCurve, [badSameCcyPoint])],
                [aecoPointKey, convPointKey], context, new AllowAllResolver()));
        });

        Check("FX table SpotRate supports mixed T+1/T+2 spot dates and SpotOnly respects extrapolation policy", () =>
        {
            var mixedSpot = new FxObservedTable(
                catalogId, Guid.NewGuid(), 1, "mixed_spot_fx", "Mixed T+1/T+2 FX table",
                refRev, new DateOnly(2026, 11, 5), FxObservedTable.SpotOnly, FxObservedTable.NoExtrapolation,
                effectiveAt, knownAt,
                [
                    new(usd, cad, new(2026, 11, 4), ExactDecimal.Parse("1.38"), true), // T+1 spot
                    new(eur, usd, new(2026, 11, 5), ExactDecimal.Parse("1.10"), true), // T+2 spot
                ]);
            var (spotFactor, spotQuotes) = mixedSpot.SpotRate(cad, eur, [new(usd, cad, true), new(eur, usd, true)]);
            if (spotFactor != new SignedRatio(500, 759) || spotQuotes[0].ValueDate != new DateOnly(2026, 11, 4) || spotQuotes[1].ValueDate != new DateOnly(2026, 11, 5))
                throw new Exception($"Mixed T+1/T+2 SpotRate mismatch: {spotFactor}");
            // SpotOnly + NoExtrapolation refuses non-spot date
            Reject("fx_table_coverage", () => mixedSpot.QuotePair(eur, usd, new(2026, 12, 5)));
            // SpotOnly + FlatNearestPillar serves spot rate on non-spot dates explicitly
            var flatSpot = new FxObservedTable(
                catalogId, Guid.NewGuid(), 1, "flat_spot_fx", "Flat Spot FX table",
                refRev, new DateOnly(2026, 11, 5), FxObservedTable.SpotOnly, FxObservedTable.FlatNearestPillar,
                effectiveAt, knownAt,
                [new(eur, usd, new(2026, 11, 5), ExactDecimal.Parse("1.10"), true)]);
            var flatQ = flatSpot.QuotePair(eur, usd, new(2026, 12, 5));
            if (flatQ.Rate != new SignedRatio(11, 10) || flatQ.ValueDate != new DateOnly(2026, 12, 5))
                throw new Exception($"FlatNearestPillar spot mismatch: {flatQ.Rate}");
        });

        Console.WriteLine($"PASS {passed} FX table & connected FX scenario checks.");
    }

    private sealed class AllowAllResolver : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey logical, ResolvedCalculationContext context) => throw new NotSupportedException();
        public void RequireVisible(CurveKey curve, ResolvedCalculationContext context) { }
    }
}
