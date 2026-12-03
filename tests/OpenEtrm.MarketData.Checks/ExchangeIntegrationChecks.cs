using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Integrations;
using OpenEtrm.MarketData.Integrations.Synthetic;

internal static class ExchangeIntegrationChecks
{
    private static readonly ReferenceRevision References = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly DefinitionRevision Definitions = new(References.CatalogId, Guid.NewGuid());
    private static readonly ReferenceKey Currency = new(References, "XTS");
    private static readonly PriceUnit Unit = new(Currency, new(References, "synthetic-quantity"), ExactDecimal.Parse("1"));
    private static readonly DateOnly Day = new(2026, 1, 20);
    private static readonly DateTimeOffset Cut = new(2026, 1, 20, 20, 0, 0, TimeSpan.Zero);
    private static readonly MarketKnowledge Knowledge = new(Guid.NewGuid(), Cut.AddHours(2));

    public static async Task Run()
    {
        await SettlementChecks();
        await MarginChecks();
        await SyntheticFlowChecks();
        Console.WriteLine("Exchange integration checks passed.");
    }

    private static async Task SyntheticFlowChecks()
    {
        foreach (var (venue, originalMark, correctedMark, originalMargin, correctedMargin, downPnl, upPnl) in new[]
        {
            (SyntheticExchange.Cme, "80", "84", "160", "168", "-168", "168"),
            (SyntheticExchange.Ice, "50", "55", "75", "82.5", "82.5", "-82.5")
        })
        {
            var day = new DateTimeOffset(2026, 1, 20, 20, 0, 0, TimeSpan.Zero);
            var original = await SyntheticExchangeDemo.Run(venue, day.AddMinutes(20), default);
            var corrected = await SyntheticExchangeDemo.Run(venue, day.AddDays(1).AddMinutes(20), default);
            var replay = await SyntheticExchangeDemo.Run(venue, day.AddMinutes(20), default);
            Require(original.Settlement.Value.ToString() == originalMark && corrected.Settlement.Value.ToString() == correctedMark &&
                original.Settlement.SourceRevision != corrected.Settlement.SourceRevision,
                "The settlement connector must select the revision visible at each cutoff.");
            var beforeCorrection = await SyntheticExchangeDemo.Run(venue, corrected.Settlement.KnownAt.AddTicks(-10), default);
            Require(beforeCorrection.Settlement == original.Settlement && beforeCorrection.Margin.Total == original.Margin.Total,
                "Publication of the correction alone must not move the mark or proxy margin before it is known.");
            Require(original.Margin.Total.Amount.ToString() == originalMargin && corrected.Margin.Total.Amount.ToString() == correctedMargin,
                "The proxy must calculate worst loss from the selected mark and held lots.");
            var scenarioPv = corrected.Margin.Components.ToDictionary(component => component.Code, component => component.Amount.Amount.ToString());
            Require(scenarioPv["base-pv"] == "0" && scenarioPv["down-pv"] == downPnl && scenarioPv["up-pv"] == upPnl,
                "Native PV must preserve the direction of the signed portfolio under both shocks.");
            Require(original.Margin.ResultId == replay.Margin.ResultId && original.Margin.ResultId != corrected.Margin.ResultId &&
                original.Settlement == replay.Settlement && original.Margin.Total == replay.Margin.Total,
                "An earlier pinned view must replay after the correction with its original result identity.");
            Require(corrected.Margin.Run.Method.Code == "synthetic-two-scenario-loss-v1" && corrected.Margin.Total.Currency.Code == "XTS",
                "The synthetic estimate must carry a distinct method and test currency.");
            await Reject("synthetic_settlement_unavailable", async () =>
                await SyntheticExchangeDemo.Run(venue, day.AddMinutes(19), default));
        }
    }

    private static async Task SettlementChecks()
    {
        foreach (var name in new[] { "synthetic-feed-a", "synthetic-feed-b", "synthetic-other-feed" })
        {
            var source = new ReferenceKey(References, name);
            var mapping = new ExchangeSettlementMapping("SYNTH-FUT-01", new(Definitions, Guid.NewGuid()),
                new(Definitions, Guid.NewGuid()), ObservationRole.DailySettlement, Unit);
            var query = new ExchangeSettlementRequest(source, Day, Knowledge, [mapping]);
            var original = new ExchangeSettlement(source, Day, mapping, PublicationState.Final, Cut, Cut.AddMinutes(10),
                Cut.AddMinutes(20), "synthetic-revision-1", ExactDecimal.Parse("-3.125"));
            var correction = original with
            {
                KnownAt = Cut.AddDays(1), PublishedAt = Cut.AddDays(1),
                SourceRevision = "synthetic-revision-2", Value = ExactDecimal.Parse("4.250")
            };
            IExchangeSettlementConnector connector = new FixtureFeed(source, query, original, correction);
            var early = await ExchangeSettlements.Read(connector, query, default);
            Require(early[0] == original, "Earlier knowledge must retain the original exact signed quote.");
            var later = await ExchangeSettlements.Read(connector, query with
            {
                Knowledge = new(Guid.NewGuid(), correction.KnownAt)
            }, default);
            Require(later[0] == correction, "The exact correction cutoff must include the correction.");

            await Reject("exchange_settlement_evidence", async () =>
                await ExchangeSettlements.Read(new FixedFeed(source, [correction]), query, default));
            await Reject("exchange_settlement_evidence", async () =>
                await ExchangeSettlements.Read(new FixedFeed(source, [original with { BusinessDate = Day.AddDays(1) }]), query, default));
            await Reject("exchange_settlement_evidence", async () =>
                await ExchangeSettlements.Read(new FixedFeed(source, [original with
                {
                    Mapping = mapping with { Unit = new PriceUnit(Currency, Unit.Quantity, ExactDecimal.Parse("2")) }
                }]), query, default));
            var otherMapping = mapping with { Listing = "SYNTH-FUT-02", Series = new(Definitions, Guid.NewGuid()),
                Contract = new(Definitions, Guid.NewGuid()) };
            var batch = query with { Mappings = [mapping, otherMapping] };
            var other = original with { Mapping = otherMapping };
            Require((await ExchangeSettlements.Read(new FixedFeed(source, [other, original]), batch, default)).Length == 2,
                "A complete batch is independent of the provider's row order.");
            await Reject("exchange_settlement_coverage", async () =>
                await ExchangeSettlements.Read(new FixedFeed(source, [original, original]), batch, default));
            await Reject("exchange_settlement_coverage", async () =>
                await ExchangeSettlements.Read(new FixedFeed(source, []), query, default));
            await Reject("exchange_settlement_request", async () =>
                await ExchangeSettlements.Read(connector, query with { Source = new(References, "unselected-feed") }, default));
        }
    }

    private static async Task MarginChecks()
    {
        foreach (var name in new[] { "synthetic-span-port", "synthetic-span2-port", "synthetic-irm1-port", "synthetic-irm2-port" })
        {
            var connection = new ReferenceKey(References, "synthetic-margin-connection");
            var method = new ReferenceKey(References, name);
            var contract = new ContractKey(Definitions, Guid.NewGuid());
            var run = new ClearingMarginRun(method, Day, Cut, "synthetic-engine-1", "synthetic-parameter-release",
                Cut.AddMinutes(20), Cut.AddMinutes(30));
            var request = new ClearingMarginRequest(Guid.NewGuid(), connection, new(References, "synthetic-account"),
                new(References, "synthetic-position-mapping"), run, Knowledge, ClearingMarginRequirement.Initial,
                Currency, [new(Guid.NewGuid(), contract, 5), new(Guid.NewGuid(), contract, -2)]);
            var receipt = new ClearingMarginReceipt(request.RequestId, connection, run, "synthetic-run", ClearingMarginRequirement.Initial,
                new(ExactDecimal.Parse("1042.75"), Currency), [new("synthetic-component", new(ExactDecimal.Parse("12.50"), Currency))]);
            IClearingMarginCalculator calculator = new FixtureCalculator(connection, method, request, receipt);
            Require((await ClearingMargin.Calculate(calculator, request, default)) == receipt,
                "A calculation must preserve the external total and component evidence.");
            await Reject("clearing_margin_request", async () =>
                await ClearingMargin.Calculate(calculator, request with { Run = run with
                {
                    Method = new(References, "unselected-method")
                } }, default));
            await Reject("clearing_margin_request", async () =>
                await ClearingMargin.Calculate(calculator, request with { Run = run with
                {
                    KnownAt = Knowledge.KnownAt.AddTicks(10)
                } }, default));
            await Reject("clearing_margin_request", async () =>
                await ClearingMargin.Calculate(calculator, request with { Positions = [request.Positions[0], request.Positions[0]] }, default));
            await Reject("clearing_margin_evidence", async () =>
                await ClearingMargin.Calculate(new FixedCalculator(connection, method, receipt with
                {
                    Run = run with { ParametersRevision = "unselected-parameters" }
                }), request, default));
            await Reject("clearing_margin_evidence", async () =>
                await ClearingMargin.Calculate(new FixedCalculator(connection, method, receipt with
                {
                    Total = new(receipt.Total.Amount, new(References, "other-currency"))
                }), request, default));
            await Reject("clearing_margin_evidence", async () =>
                await ClearingMargin.Calculate(new FixedCalculator(connection, method, receipt), request with
                {
                    Requirement = ClearingMarginRequirement.Maintenance
                }, default));

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try
            {
                await ClearingMargin.Calculate(calculator, request, canceled.Token);
                throw new InvalidOperationException("A canceled request returned a margin receipt.");
            }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task Reject(string code, Func<Task> operation)
    {
        try { await operation(); }
        catch (MarketDataException error) when (error.Code == code) { return; }
        throw new InvalidOperationException($"Expected {code}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record FixtureFeed(ReferenceKey Source, ExchangeSettlementRequest Expected,
        ExchangeSettlement Original, ExchangeSettlement Correction) : IExchangeSettlementConnector
    {
        public Task<ImmutableArray<ExchangeSettlement>> Read(
            ExchangeSettlementRequest request, CancellationToken cancellationToken)
        {
            Require(request.Source == Expected.Source && request.BusinessDate == Expected.BusinessDate &&
                request.Mappings.SequenceEqual(Expected.Mappings), "Settlement request changed before reaching the adapter.");
            return Task.FromResult<ImmutableArray<ExchangeSettlement>>(
                [request.Knowledge.KnownAt >= Correction.KnownAt ? Correction : Original]);
        }
    }

    private sealed record FixedFeed(ReferenceKey Source, ImmutableArray<ExchangeSettlement> Rows) : IExchangeSettlementConnector
    {
        public Task<ImmutableArray<ExchangeSettlement>> Read(
            ExchangeSettlementRequest request, CancellationToken cancellationToken) => Task.FromResult(Rows);
    }

    private sealed record FixtureCalculator(ReferenceKey Connection, ReferenceKey Method, ClearingMarginRequest Expected,
        ClearingMarginReceipt Receipt) : IClearingMarginCalculator
    {
        public Task<ClearingMarginReceipt> Calculate(ClearingMarginRequest request, CancellationToken cancellationToken)
        {
            Require(request == Expected, "The pinned margin request, including both gross position rows, must reach the adapter.");
            return Task.FromResult(Receipt);
        }
    }

    private sealed record FixedCalculator(ReferenceKey Connection, ReferenceKey Method, ClearingMarginReceipt Receipt)
        : IClearingMarginCalculator
    {
        public Task<ClearingMarginReceipt> Calculate(ClearingMarginRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Receipt);
    }
}
