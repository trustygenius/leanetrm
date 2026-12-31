using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

// The parts of the approval of trade changes (D654) that need no database.
internal static class TradeChangeChecks
{
    internal static async Task Run()
    {
        // The assistant prepares changes; it neither reads, sends nor decides an approval.
        if (AssistantOperations.Catalog.Any(o => o.Path.StartsWith("trade-changes", StringComparison.Ordinal)))
            throw new Exception("The assistant reaches the approval of trade changes.");
        Console.WriteLine("PASS trade changes: the assistant has no approval operation");

        var body = new FuturesAmendRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "future", Guid.NewGuid(),
            "2", "3.05", null, "2020-12-18T16:00:00Z", "Synthetic correction", null, null, null);
        await Passes(null, body, "a request without the header is handled as before");
        await Refused("yes", body, "a header with another value");
        await Refused(TradeChanges.Send, body, "a route that saves no change", marked: false);
        await Refused(TradeChanges.Send, "another body", "a body that is not a change");
        await Refused(TradeChanges.Send, new TicketAmendRequest(new(Guid.NewGuid(), null, null), null!, Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "", ""),
            "a change without an operation");
        await Passes(TradeChanges.Send, body, "a change that needs no approval is saved");

        foreach (var (code, status) in new[] { ("trade_change_needs_approval", true), ("trade_change_second_person", false), ("trade_change_input", false) })
            if (TradeChanges.Conflict(code) != status || TradeChanges.Refusal(code).Contains('_', StringComparison.Ordinal))
                throw new Exception($"{code} is reported wrongly.");
        Console.WriteLine("PASS trade changes: refusals are in words");
        Closes();
    }

    // An approved request goes back on the close it was entered on, as this session names it, or on none.
    private static void Closes()
    {
        var at = new DateTimeOffset(2020, 12, 18, 16, 0, 0, TimeSpan.Zero);
        var source = new CatalogueSource(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        InputFrame Frame(CatalogueSource? of, DateTimeOffset when) => new(Guid.NewGuid(), "Synthetic close", when, new DateOnly(2020, 12, 18), [],
            ImmutableDictionary<string, ImmutableArray<Guid>>.Empty) { Source = of };
        var entered = Frame(source, at);
        var twin = Frame(source, at);
        var otherMarket = Frame(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), at);
        var otherTime = Frame(source, at.AddHours(1));
        var historical = Frame(source, at) with { ContextId = Guid.NewGuid() };
        void Expect(string shows, InputFrame? expected, InputFrame kept, params InputFrame[] open)
        {
            foreach (var nested in new[] { false, true })
            {
                object request = nested ? new { operationId = "x", context = new { snapshotId = kept.Id } } : new { operationId = "x", snapshotId = kept.Id };
                var command = JsonSerializer.SerializeToNode(new { path = "a/change", body = request, close = TradeChanges.Close(kept) })!.AsObject();
                TradeChanges.Reopen(command, open);
                var body = command["body"]!;
                if (((nested ? body["context"]! : body)["snapshotId"])?.GetValue<Guid>() != expected?.Id || command.ContainsKey("close") || body["operationId"]!.GetValue<string>() != "x")
                    throw new Exception("Expected: " + shows + " · " + command.ToJsonString());
            }
            Console.WriteLine("PASS trade changes: " + shows);
        }
        Expect("the very close is used where it is open, beside another of the same instant", entered, entered, twin, otherMarket, entered);
        Expect("in another session the close of the same instant and market is used", twin, entered, otherMarket, otherTime, historical, twin);
        Expect("two such closes leave the choice open", null, entered, twin, Frame(source, at));
        Expect("a close of another market, time or historical view does not stand in", null, entered, otherMarket, otherTime, historical);
        Expect("a close without a market of its own is found by its identity only", null, Frame(null, at), Frame(null, at));
    }

    private static async Task<object?> Send(string? header, object body, bool marked)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        http.Request.Path = "/api/futures/amend";
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(marked ? [new SavesTradeChange()] : []), "a change"));
        if (header is not null) http.Request.Headers[TradeChanges.Header] = header;
        return await TradeChanges.Ask(EndpointFilterInvocationContext.Create(http, http, body), _ => ValueTask.FromResult<object?>("saved"), "/api",
            (_, _) => throw new Exception("Nothing was drafted, so nothing may be proposed."));
    }

    private static async Task Passes(string? header, object body, string shows)
    {
        if (await Send(header, body, true) is not "saved") throw new Exception("Expected: " + shows);
        Console.WriteLine("PASS trade changes: " + shows);
    }

    private static async Task Refused(string header, object body, string what, bool marked = true)
    {
        try { await Send(header, body, marked); }
        catch (MarketDataException e) when (e.Code == "trade_change_input")
        {
            Console.WriteLine("PASS trade changes: refused, " + what);
            return;
        }
        throw new Exception("Expected a refusal: " + what);
    }
}
