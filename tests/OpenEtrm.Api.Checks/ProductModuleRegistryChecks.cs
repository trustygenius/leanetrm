using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.Api;
using OpenEtrm.Api.Modules;
using OpenEtrm.Api.Power;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;

internal static class ProductModuleRegistryChecks
{
    private sealed class SyntheticFamily(
        string code,
        string moduleId,
        string? measureCode = null,
        string? measureLabel = null,
        string? tradingConvention = null,
        IProductValuationContribution? valuation = null) : IProductFamily
    {
        public string Code => code;
        public string DisplayName => code;
        public string ModuleId => moduleId;
        public string? MeasureCode => measureCode;
        public string? MeasureLabel => measureLabel;
        public string? TradingConvention => tradingConvention;
        public IProductValuationContribution? Valuation => valuation;
    }

    private sealed class SyntheticValuation(string key, int evidenceOrder = 0, bool afterSwaps = false) : IProductValuationContribution
    {
        public string Key => key;
        public int EvidenceOrder => evidenceOrder;
        public bool AfterSwaps => afterSwaps;
        public void ValidatePolicy(PortfolioValuationPolicy policy) { }
        public Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct) =>
            Task.FromResult<ProductPortfolioPreparation?>(null);
    }

    private sealed class SyntheticCollectionJob(string key) : IProductCollectionJobContribution
    {
        public string Key => key;
        public Task<JsonNode?> ReadDirectoryAsync(NpgsqlConnection connection, int collectionPage, CancellationToken ct) =>
            Task.FromResult<JsonNode?>(null);
        public Task<JsonElement> UpdateAsync(NpgsqlConnection connection, CollectionJobUpdate request, CancellationToken ct) =>
            Task.FromResult(default(JsonElement));
    }

    private sealed class SyntheticActualPriceSource(string key) : IIntervalActualPriceSource
    {
        public string Key => key;
        public Task<IntervalActualSourceInfo> ReadSourceAsync(NpgsqlConnection connection, Guid sourceId, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<(ImmutableArray<IntervalActual> Rows, Guid ContextId)> ReadPricesAsync(
            NpgsqlConnection connection, Guid sourceId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset knownAt, CancellationToken ct) =>
            throw new NotImplementedException();
    }

    private sealed class SyntheticSchedulePreview(string key) : IProductSchedulePreviewContribution
    {
        public string Key => key;
        public Task<object> ReadPublishedProductsAsync(NpgsqlConnection connection, TouProductStore products, PinnedContext pin, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<object> ReadCatalogAsync(NpgsqlConnection connection, PreviewDatabase database, TouProductStore products, PinnedContext pin, CancellationToken ct) =>
            throw new NotImplementedException();
        public ImmutableArray<string> EligibleCurveCodes(PreviewData data) => [];
    }

    private sealed class SyntheticDashboardWidget(string kind, int order = 40) : IProductDashboardWidgetContribution
    {
        public string Kind => kind;
        public string Name => kind;
        public string Description => kind;
        public int CatalogOrder => order;
        public ImmutableArray<string> AllowedItems => ["market"];
    }

    private sealed class SyntheticMarginMethodology(ImmutableArray<string> methodologies) : IProductMarginMethodologyContribution
    {
        public ImmutableArray<string> Methodologies => methodologies;
        public Task<MarginEvaluateResponse> EvaluateAsync(
            PreviewDatabase database, NpgsqlConnection connection, InputFrame frame,
            ScheduleContext exactContext, MarginEvaluateRequest request, CancellationToken ct) =>
            throw new NotImplementedException();
    }

    private sealed class SyntheticModule(
        string id,
        ImmutableArray<IProductFamily> families,
        ImmutableArray<(string Path, long MaxBytes)> bodyLimits = default,
        ImmutableArray<IProductCollectionJobContribution> collectionJobs = default,
        ImmutableArray<IIntervalActualPriceSource> actualPriceSources = default,
        ImmutableArray<IProductSchedulePreviewContribution> schedulePreviews = default,
        ImmutableArray<IProductDashboardWidgetContribution> dashboardWidgets = default,
        ImmutableArray<IProductMarginMethodologyContribution> marginMethodologies = default) : IProductModule
    {
        public string Id => id;
        public string DisplayName => id;
        public ImmutableArray<IProductFamily> Families => families;
        public ImmutableArray<(string Path, long MaxBytes)> RequestBodySizeLimits => bodyLimits.IsDefault ? [] : bodyLimits;
        public ImmutableArray<IProductCollectionJobContribution> CollectionJobs => collectionJobs.IsDefault ? [] : collectionJobs;
        public ImmutableArray<IIntervalActualPriceSource> ActualPriceSources => actualPriceSources.IsDefault ? [] : actualPriceSources;
        public ImmutableArray<IProductSchedulePreviewContribution> SchedulePreviews => schedulePreviews.IsDefault ? [] : schedulePreviews;
        public ImmutableArray<IProductDashboardWidgetContribution> DashboardWidgets => dashboardWidgets.IsDefault ? [] : dashboardWidgets;
        public ImmutableArray<IProductMarginMethodologyContribution> MarginMethodologies => marginMethodologies.IsDefault ? [] : marginMethodologies;
        public void MapRoutes(ProductRouteHost host) { }
    }

    internal static void Run()
    {
        var forward = new PowerModule();
        var reversed = new PowerModule([.. forward.Families.Reverse()]);

        var regForward = new ProductModuleRegistry([forward]);
        var regReversed = new ProductModuleRegistry([reversed]);

        if (!regForward.Families.Select(f => f.Code).SequenceEqual(regReversed.Families.Select(f => f.Code)))
            throw new Exception("Family registration order leaked into canonical registry order.");
        if (!regForward.BlotterContributions.Select(b => (b.Order, b.Key)).SequenceEqual(regReversed.BlotterContributions.Select(b => (b.Order, b.Key))))
            throw new Exception("Blotter contribution ordering depended on family registration order.");
        if (!regForward.PositionContributions.Select(p => p.Key).SequenceEqual(regReversed.PositionContributions.Select(p => p.Key)))
            throw new Exception("Position contribution ordering depended on family registration order.");
        if (!regForward.ValuationContributions.Select(v => v.Key).SequenceEqual(regReversed.ValuationContributions.Select(v => v.Key)))
            throw new Exception("Valuation contribution ordering depended on family registration order.");
        if (!regForward.ScheduleSources.Select(s => s.Key).SequenceEqual(regReversed.ScheduleSources.Select(s => s.Key)))
            throw new Exception("Schedule source ordering depended on family registration order.");
        if (!regForward.TradeReads.Select(t => t.InstrumentType).SequenceEqual(regReversed.TradeReads.Select(t => t.InstrumentType)))
            throw new Exception("Trade read ordering depended on family registration order.");
        if (!regForward.MeasureLabels.OrderBy(kv => kv.Key, StringComparer.Ordinal).SequenceEqual(regReversed.MeasureLabels.OrderBy(kv => kv.Key, StringComparer.Ordinal)))
            throw new Exception("Measure labels differed across registration orders.");
        if (!regForward.TradingConventions.SetEquals(regReversed.TradingConventions) ||
            !regForward.CurveMarkConventions.SetEquals(regReversed.CurveMarkConventions))
            throw new Exception("Conventions differed across registration orders.");

        // Module order independence across multiple modules
        var modA = new SyntheticModule("alpha", [new SyntheticFamily("alpha_one", "alpha", "m_a", "Alpha")], [("/api/alpha/upload", 1024)]);
        var modB = new SyntheticModule("beta", [new SyntheticFamily("beta_one", "beta", "m_b", "Beta")], [("/api/beta/upload", 2048)]);
        var ab = new ProductModuleRegistry([modA, modB]);
        var ba = new ProductModuleRegistry([modB, modA]);
        if (!ab.Modules.Select(m => m.Id).SequenceEqual(ba.Modules.Select(m => m.Id)) ||
            !ab.Families.Select(f => f.Code).SequenceEqual(ba.Families.Select(f => f.Code)))
            throw new Exception("Module registration order leaked into canonical registry order.");

        // Duplicate refusal checks
        void RequireInvalidOp(Action action, string label)
        {
            try
            {
                action();
                throw new Exception($"Registry failed to refuse {label}.");
            }
            catch (InvalidOperationException)
            {
            }
        }

        void RequireMarketDataError(Action action, string expectedCode, string label)
        {
            try
            {
                action();
                throw new Exception($"Check failed to refuse {label}.");
            }
            catch (MarketDataException ex) when (ex.Code == expectedCode)
            {
            }
        }

        RequireInvalidOp(() => _ = new ProductModuleRegistry([forward, new PowerModule()]), "duplicate module id");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("dup_fam", [new SyntheticFamily("same", "dup_fam"), new SyntheticFamily("same", "dup_fam")])
        ]), "duplicate family code");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("wrong_owner", [new SyntheticFamily("f1", "other_module")])
        ]), "mismatched family module id");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("dup_measure", [
                new SyntheticFamily("f1", "dup_measure", "same_measure", "A"),
                new SyntheticFamily("f2", "dup_measure", "same_measure", "B")
            ])
        ]), "duplicate measure code");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("dup_conv", [
                new SyntheticFamily("f1", "dup_conv", tradingConvention: "shared_v1"),
                new SyntheticFamily("f2", "dup_conv", tradingConvention: "shared_v1")
            ])
        ]), "duplicate trading convention");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("dup_val", [
                new SyntheticFamily("f1", "dup_val", valuation: new SyntheticValuation("same_val")),
                new SyntheticFamily("f2", "dup_val", valuation: new SyntheticValuation("same_val"))
            ])
        ]), "duplicate valuation contribution key");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], [("/api/shared/upload", 1024)]),
            new SyntheticModule("m2", [], [("/api/shared/upload", 2048)])
        ]), "duplicate request body size limit");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], collectionJobs: [new SyntheticCollectionJob("dup_job")]),
            new SyntheticModule("m2", [], collectionJobs: [new SyntheticCollectionJob("dup_job")])
        ]), "duplicate collection job key");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], actualPriceSources: [new SyntheticActualPriceSource("dup_src")]),
            new SyntheticModule("m2", [], actualPriceSources: [new SyntheticActualPriceSource("dup_src")])
        ]), "duplicate actual price source key");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], schedulePreviews: [new SyntheticSchedulePreview("dup_prev")]),
            new SyntheticModule("m2", [], schedulePreviews: [new SyntheticSchedulePreview("dup_prev")])
        ]), "duplicate schedule preview key");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], dashboardWidgets: [new SyntheticDashboardWidget("dup_widget")]),
            new SyntheticModule("m2", [], dashboardWidgets: [new SyntheticDashboardWidget("dup_widget")])
        ]), "duplicate dashboard widget kind");
        RequireInvalidOp(() => _ = new ProductModuleRegistry([
            new SyntheticModule("m1", [], marginMethodologies: [new SyntheticMarginMethodology(["DupMethod"])]),
            new SyntheticModule("m2", [], marginMethodologies: [new SyntheticMarginMethodology(["DupMethod"])])
        ]), "duplicate margin methodology");

        // Single-provider ambiguity refusal checks (no silent FirstOrDefault on multi-module registries)
        var emptyRegistry = new ProductModuleRegistry([]);
        if (emptyRegistry.SingleCollectionJob() is not null ||
            emptyRegistry.SingleActualPriceSource() is not null ||
            emptyRegistry.SingleSchedulePreview() is not null)
            throw new Exception("Empty registry returned a single-provider contribution.");

        var dualRegistry = new ProductModuleRegistry([
            new SyntheticModule("m1", [],
                collectionJobs: [new SyntheticCollectionJob("j1")],
                actualPriceSources: [new SyntheticActualPriceSource("s1")],
                schedulePreviews: [new SyntheticSchedulePreview("p1")]),
            new SyntheticModule("m2", [],
                collectionJobs: [new SyntheticCollectionJob("j2")],
                actualPriceSources: [new SyntheticActualPriceSource("s2")],
                schedulePreviews: [new SyntheticSchedulePreview("p2")])
        ]);
        RequireInvalidOp(() => _ = dualRegistry.SingleCollectionJob(), "ambiguous collection job providers");
        RequireInvalidOp(() => _ = dualRegistry.SingleActualPriceSource(), "ambiguous actual price source providers");
        RequireInvalidOp(() => _ = dualRegistry.SingleSchedulePreview(), "ambiguous schedule preview providers");

        // Verify PpaPositionContribution.ParseBindingFact matches PostgreSQL to_jsonb numeric & UTC "O" contract
        var tradeId = Guid.NewGuid();
        var bindingId = Guid.NewGuid();
        var bookId = Guid.NewGuid();
        var refCatalogId = Guid.NewGuid();
        var refRevisionId = Guid.NewGuid();
        var bindingJson = JsonSerializer.SerializeToElement(new
        {
            trade_id = tradeId,
            binding_id = bindingId,
            revision = 2,
            reference_catalog_id = refCatalogId,
            reference_revision_id = refRevisionId,
            coverage_from = "2028-01-01T00:00:00Z",
            coverage_to = "2028-02-01T00:00:00Z",
            quantity = 125.5m
        });
        var headJson = JsonSerializer.SerializeToElement(new { revision = 2, book_id = bookId });
        var headerJson = JsonSerializer.SerializeToElement(new
        {
            reference_catalog_id = refCatalogId,
            reference_revision_id = refRevisionId,
            unit = "MWh"
        });
        var aliasJson = JsonSerializer.SerializeToElement(new { trade_reference = 1042 });

        var parsed = PpaPositionContribution.ParseBindingFact(bindingJson, headJson, headerJson, aliasJson);
        if (parsed.Quantity != "125.5" || parsed.Unit != "MWh")
            throw new Exception($"Numeric to_jsonb PPA quantity/unit failed: '{parsed.Quantity}' '{parsed.Unit}'.");
        if (parsed.DeliveryFrom != "2028-01-01T00:00:00.0000000+00:00" || parsed.DeliveryTo != "2028-02-01T00:00:00.0000000+00:00")
            throw new Exception($"PPA delivery instant format drifted from ISO-8601 'O': '{parsed.DeliveryFrom}' -> '{parsed.DeliveryTo}'.");
        if (parsed.Row.Id("trade_id") != tradeId || parsed.Row.Id("binding_id") != bindingId || parsed.Row.Id("book_id") != bookId ||
            parsed.Row.GetProperty("revision").GetInt32() != 2 || parsed.Row.GetProperty("trade_reference").GetInt32() != 1042)
            throw new Exception("Parsed PPA binding row fields did not match inputs.");

        var stringQtyBinding = JsonSerializer.SerializeToElement(new
        {
            trade_id = tradeId,
            binding_id = bindingId,
            revision = 2,
            reference_catalog_id = refCatalogId,
            reference_revision_id = refRevisionId,
            coverage_from = "2028-01-01T00:00:00Z",
            coverage_to = "2028-02-01T00:00:00Z",
            quantity = "42.25"
        });
        if (PpaPositionContribution.ParseBindingFact(stringQtyBinding, headJson, headerJson, aliasJson).Quantity != "42.25")
            throw new Exception("String PPA quantity failed.");

        RequireMarketDataError(
            () => _ = TradePositionFacts.RequiredId(JsonSerializer.SerializeToElement(new { id = Guid.Empty }), "id"),
            "position_facts", "empty GUID in TradePositionFacts.RequiredId");
        RequireMarketDataError(
            () => _ = TradePositionFacts.Integer(JsonSerializer.SerializeToElement(new { rev = "+1" }), "rev"),
            "position_facts", "signed integer string in TradePositionFacts.Integer");
        RequireMarketDataError(
            () => _ = TradePositionFacts.Integer(JsonSerializer.SerializeToElement(new { rev = " 1 " }), "rev"),
            "position_facts", "whitespace integer string in TradePositionFacts.Integer");
        RequireMarketDataError(
            () => _ = PpaPositionContribution.ParseBindingFact(
                bindingJson, JsonSerializer.SerializeToElement(new { revision = 3, book_id = bookId }), headerJson, aliasJson),
            "position_facts", "revision mismatch in PpaPositionContribution.ParseBindingFact");

        // Check Power families, valuation order, dashboard widgets, margin methodologies and assistant operations.
        var host = HostProductModules.Default;
        var expectedFamilies = new[]
        {
            "heat_rate_call", "iso_arr", "iso_ftr_obligation", "iso_ftr_option",
            "iso_generation", "iso_markets", "iso_virtual", "operating_right", "power_infrastructure", "ppa", "rec_forward"
        };
        if (HeatRateCallValuationPolicy.HeldLogReturnSource != OpenEtrm.MarketData.Power.Structured.HeatRateCallMarks.HeldLogReturn ||
            HeatRateCallValuationPolicy.CurveMarksLogReturnSource != OpenEtrm.MarketData.Power.Structured.HeatRateCallMarks.CurveMarksLogReturn)
            throw new Exception("Core heat-rate policy sources drifted from the Power mark-source wire values.");
        if (!expectedFamilies.SequenceEqual(host.Families.Select(f => f.Code)))
            throw new Exception($"HostProductModules.Default Power families drifted: {string.Join(", ", host.Families.Select(f => f.Code))}");
        var expectedValuationOrder = new[]
        {
            ("operating_right", false),
            ("rec_forward", false),
            ("heat_rate_call", false),
            ("iso_ftr_obligation", false),
            ("iso_ftr_option", false),
            ("iso_arr", false),
            ("iso_virtual", false),
            ("iso_generation", false),
            ("ppa", true)
        };
        if (!host.ValuationContributions.Select(v => (v.Key, v.AfterSwaps)).SequenceEqual(expectedValuationOrder))
            throw new Exception("HostProductModules.Default valuation contribution ordering or AfterSwaps split drifted.");
        if (!host.TryGetBlotter("iso_generation", out _) ||
            !host.TryGetMeasureLabel("iso_generation_present_value", out var generationLabel) ||
            generationLabel != "Unpaid generation revenue" ||
            !host.PositionContributions.Any(p => p.HeadCheckInstrumentTypes.Contains("iso_generation")))
            throw new Exception("Generation needs a valued holding, position facts and risk selection.");
        if (host.SingleCollectionJob() is null || host.SingleActualPriceSource() is null || host.SingleSchedulePreview() is null)
            throw new Exception("HostProductModules.Default is missing expected Power single-provider contributions.");
        if (!host.CliCommands.ContainsKey("--collect-power") || !host.CliCommands.ContainsKey("--render-power-days"))
            throw new Exception("HostProductModules.Default is missing expected Power CLI commands.");
        if (!host.TryGetCustomCurveOperator("power_intervals", out _))
            throw new Exception("HostProductModules.Default is missing the power_intervals custom curve operator.");
        if (!host.CurveMarkConventions.Contains(TradingBlotter.Convention) ||
            !host.TryGetMeasureLabel(OperatingPositions.Measure, out var planLabel) || planLabel != OperatingPositions.MeasureLabel ||
            !host.TryGetMeasureLabel(OperatingPositions.ExtrinsicMeasure, out var thermalLabel) || thermalLabel != OperatingPositions.ExtrinsicMeasureLabel ||
            !host.TryGetMeasureLabel(OperatingPositions.BatteryExtrinsicMeasure, out var batteryLabel) || batteryLabel != OperatingPositions.BatteryExtrinsicMeasureLabel)
            throw new Exception("Expected the operating-right curve mark convention and all three operating-right measures.");
        if (!host.TryGetBlotter("ppa", out _) || !host.TryGetBlotter(OperatingPositions.Type, out _) ||
            !host.TryGetBlotter(RecPositions.Type, out _) || !host.TryGetBlotter(HeatRateCallPositions.Type, out _) ||
            !host.TryGetBlotter(IsoFtrPositions.Type, out _) || !host.TryGetBlotter(IsoFtrOptionPositions.Type, out _) ||
            !host.TryGetBlotter(IsoArrPositions.Type, out _))
            throw new Exception("HostProductModules.Default is missing one or more Power blotter contributions.");
        if (!host.TryGetTradeRead("ppa", out _) || !host.TryGetBookReadByView("ppa_book", out _))
            throw new Exception("HostProductModules.Default is missing PPA trade/book read contributions.");
        if (!host.TryGetDashboardWidget("power_tools", out var powerWidget) || !powerWidget.AllowedItems.Contains("ppa"))
            throw new Exception("HostProductModules.Default is missing the power_tools dashboard widget contribution.");
        if (!host.TryGetMarginMethodology("IsoPjmFtrCredit", out _) || !host.TryGetMarginMethodology("IsoErcotCrrCredit", out _))
            throw new Exception("HostProductModules.Default is missing ISO FTR credit margin methodology contributions.");

        // Verify Power assistant operations (including power_tous and delivery_prices) and NeedsFinancialContext
        var catalogByKey = AssistantOperations.Catalog.ToLookup(o => (o.Page, o.Path));
        foreach (var expected in new[]
        {
            ("power_tous", "tou-products", false),
            ("power_tous", "power/catalog", true),
            ("power_tous", "power/preview", true),
            ("power_tous", "power/settlement", true),
            ("power_tous", "tou-products/save", false),
            ("power_tous", "tou-products/publish", false),
            ("delivery_prices", "power-imports", false),
            ("delivery_prices", "power-imports/period", false),
            ("delivery_prices", "power-imports/history", false),
            ("ppa", "ppa/frames", false),
            ("ppa", "ppa/status", false),
            ("ppa", "ppa/preview", true)
        })
        {
            var matches = catalogByKey[(expected.Item1, expected.Item2)].ToArray();
            if (matches.Length != 1)
                throw new Exception($"Expected 1 Power assistant operation for {expected.Item1}:{expected.Item2}, found {matches.Length}.");
            if (matches[0].NeedsFinancialContext != expected.Item3)
                throw new Exception($"Power assistant operation {expected.Item1}:{expected.Item2} NeedsFinancialContext expected {expected.Item3}, got {matches[0].NeedsFinancialContext}.");
        }

        Console.WriteLine("PASS D570 ProductModuleRegistry order-independence, duplicate/ambiguity refusal, PPA JSON/UTC parsing, and Power module registration");
    }
}
