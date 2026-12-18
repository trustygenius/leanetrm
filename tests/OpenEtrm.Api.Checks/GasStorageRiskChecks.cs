using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

internal static class GasStorageRiskChecks
{
    internal static async Task Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var f = document.RootElement;
        var manifest = f.GetProperty("manifest").Deserialize<PreviewManifest>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var host = Path.GetFullPath(f.Text("host"));
        if (!Path.GetFileName(host).StartsWith("oetrm-ref-", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(host) || !File.Exists(Path.Combine(host,".s.PGSQL.55439")))
            throw new Exception("Use the disposable storage test cluster.");
        var login = new NpgsqlConnectionStringBuilder
        {
            Host = host, Port = 55439, Database = "postgres", Username = "preview_runtime", Timezone = "UTC", Pooling = false
        };
        await using var database = new PreviewDatabase(manifest,
            new NpgsqlConnectionStringBuilder(login.ConnectionString) { Username = "preview_authenticator" }, login);
        if (f.TryGetProperty("title", out var title))
        {
            var frame = new InputFrame(Guid.NewGuid(), "Synthetic overnight title", title.Instant("effectiveAt"),
                new DateOnly(2021, 2, 3), [], ImmutableDictionary<string, ImmutableArray<Guid>>.Empty, f.Id("contextId"));
            var bridge = new GasStorageOwnedBridgeStore(database);
            var receipt = await database.WithIdentity("trader", "RecordGasOwnedHoldings",
                (connection, ct) => bridge.SaveApply(connection, frame, title.GetRawText(), ct), CancellationToken.None);
            if (!receipt.GetProperty("changed").GetBoolean() || receipt.Text("netQuantity") != "1485")
                throw new Exception("Expected a new net injection on the selected operating day.");
            Console.WriteLine("PASS working-gas transfer admits the preceding business date on its write connection.");
            return;
        }
        await database.WithIdentity("risk", "RunScenario", async (connection, ct) =>
        {
            var context = (await new KnowledgeResolver(manifest.CatalogId).Read(connection, f.Id("contextId"), ct)).Context;
            var at = f.Instant("at");
            await PinnedContext.BindExact(connection, manifest.CatalogId, context, ct);
            await TradingContext.Bind(connection, manifest.CatalogId, context, at, ct);
            ImmutableArray<Guid> pins = [f.Id("markId")];
            var data = await database.Read(connection, ct, selectedRevision: manifest.RevisionId, observationIds: pins,
                includeCalendarDays: false, observationScope: ObservationReadScope.ExactPins);
            var frame = new InputFrame(Guid.NewGuid(), "Synthetic native future and storage", at,
                PublishedSchedules.ContextDate(context), pins,
                ImmutableDictionary<string, ImmutableArray<Guid>>.Empty.Add("future", [f.Id("contractId")]), context.ContextId);
            var snapshot = MarketSnapshotBinding.Bind(data.Snapshot(frame), context.ContextId!.Value, SchedulePreview.ParseAt(context.KnownAt));
            var policy = new PortfolioValuationPolicy(CurveModel.NumericalPolicy, RiskEngine.ExactNumericalPolicy,
                FuturesMarginValuationPolicy.Convention, SwapStore.Convention, RateCurveMath.Policy,
                DiscountInterpolation.Policy, QuoteBump.Convention, "trading_tick", 1,
                FuturesOptions: FuturesOptionValuationPolicy.Release1,
                NativeFutures: new(FuturesMarginValuationPolicy.CurrencyDefault, RateDiscountTiming.Version));
            var valuation = new PortfolioValuation(database);
            var future = f.Id("futureTrade");
            var book = f.Id("bookId");
            ImmutableArray<Guid> books = [book];
            var failures = new List<string>();
            void CheckSurvivor(PortfolioValuation.Prepared prepared, ImmutableArray<ExcludedPosition> expected)
            {
                if (!prepared.Excluded.SequenceEqual(expected))
                    throw new Exception("The storage exclusions changed at the pinned close.");
                var value = PortfolioValuation.Calculate(prepared, [], [], RiskDetail.Holdings, ct);
                var position = value.Positions.Single();
                // Two 40-unit lots, settled basis 3, marked at 3.50, no intervening margin determinations.
                if (position.TradeId != future || position.BindingId != f.Id("futureBinding") ||
                    value.Totals.Single().Measure != FuturesMarginPortfolio.Measure ||
                    value.Totals.Single().Value.ToExactString() != "40")
                    throw new Exception("Expected the surviving future alone with 2 × 40 × (3.50 – 3) = 40.");
            }
            var alone = await RiskTradeScope.Resolve(connection, manifest.CatalogId, books, [future], ct);
            CheckSurvivor(await valuation.PrepareValued(connection, data, frame, snapshot, context, books, policy, [], ct, alone), []);
            foreach (var item in f.GetProperty("storage").EnumerateArray())
            {
                var storage = new ExcludedPosition(item.Id("tradeId"), item.Id("instrumentId"), book,
                    item.Text("tradeReference"), "gas_storage", item.Text("reason"));
                var scope = await RiskTradeScope.Resolve(connection, manifest.CatalogId, books, [future, storage.TradeId], ct);
                Task<PortfolioValuation.Prepared> Replay(ImmutableArray<ExcludedPosition> exclusions) =>
                    valuation.Prepare(connection, data, frame, snapshot, context, books, policy, [], exclusions, ct, selection: scope);
                // The retained list must accept the exact exclusion and reject altered identities.
                CheckSurvivor(await Replay([storage]), [storage]);
                async Task Reject(string name, ImmutableArray<ExcludedPosition> exclusions)
                {
                    try { await Replay(exclusions); }
                    catch (MarketDataException error) when (error.Code == "risk_contract") { return; }
                    failures.Add($"{storage.Reason} accepted {name}");
                }
                await Reject("a duplicate", [storage, storage]);
                await Reject("a different book", [storage with { BookId = Guid.NewGuid() }]);
                await Reject("a different trade reference", [storage with { TradeReference = "TR-999999" }]);
                await Reject("a different binding", [storage with { BindingId = Guid.NewGuid() }]);
                await Reject("the wrong lifecycle reason", [storage with { Reason = "gas_storage_actuals_breach" }]);
                try
                {
                    var mixed = await valuation.PrepareValued(connection, data, frame, snapshot, context, books, policy, [], ct, scope);
                    CheckSurvivor(mixed, [storage]);
                }
                catch (MarketDataException error) when (error.Code == storage.Reason)
                {
                    failures.Add($"{storage.Reason} blocked the native future");
                }
            }
            if (failures.Count != 0) throw new Exception(string.Join(Environment.NewLine, failures));
            return true;
        }, CancellationToken.None);
        Console.WriteLine("PASS mixed native margin and storage holdings preserve the exact future PV and reject malformed storage exclusions.");
    }
}
