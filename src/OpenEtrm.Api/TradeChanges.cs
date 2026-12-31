using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DecideTradeChangeRequest([property: JsonRequired] Guid OperationId, [property: JsonRequired] string Decision,
    [property: JsonRequired] string Note);

// A request that can save a later version of a trade: the operation that names it and the market close it was entered on.
public interface ITradeChangeRequest
{
    Guid? ChangeOperation { get; }
    Guid ChangeSnapshot { get; }
}

// Marks a route that saves such a request. A preview or a first booking may take the same body, and is not marked.
public sealed record SavesTradeChange;

// A change to a booked trade that a second person approves (D654). The database refuses one at commit until it is approved.
// A trader asks by sending the very request that would save it, with the header below: it runs, the database says what it
// would change, and its version is taken back. What a delivery schedule needs is prepared before that, as for a change that
// is saved, and stays; no version of a trade uses it until the change is applied.
public static class TradeChanges
{
    public const string Header = "X-OpenETRM-Trade-Change";
    public const string Send = "send-for-approval";

    // What a trader asks approval of: the change as the database describes it, and the request that would save it.
    public sealed record Proposal(Guid Operation, string Change, string Path, JsonElement Body, Guid Snapshot);

    private static readonly AsyncLocal<Guid?> Drafting = new();

    private sealed class Drafted(string change) : Exception
    {
        public string Change { get; } = change;
    }

    // Runs a request sent for approval, and keeps what `propose` returns for it. A change that needs nobody is simply saved.
    public static async ValueTask<object?> Ask(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, string root,
        Func<HttpContext, Proposal, Task<IResult>> propose)
    {
        var http = invocation.HttpContext;
        if (!http.Request.Headers.TryGetValue(Header, out var asked)) return await next(invocation);
        if (asked != Send || http.GetEndpoint()?.Metadata.GetMetadata<SavesTradeChange>() is null || !http.Request.Path.StartsWithSegments(root, out var path)
            || invocation.Arguments.OfType<ITradeChangeRequest>().SingleOrDefault() is not { ChangeOperation: { } operation } body)
            throw new MarketDataException("trade_change_input", Refusal("trade_change_input"));
        Drafted drafted;
        try
        {
            Drafting.Value = operation;
            return await next(invocation);
        }
        catch (Drafted change)
        {
            drafted = change;
        }
        finally
        {
            Drafting.Value = null;
        }
        var options = http.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        return await propose(http, new(operation, drafted.Change, path.Value!.TrimStart('/'), JsonSerializer.SerializeToElement(body, body.GetType(), options), body.ChangeSnapshot));
    }

    // Reads what the change this transaction saved needs approved, and leaves the transaction without committing it.
    internal static async Task TakeBack(NpgsqlConnection connection, Guid catalog, CancellationToken ct)
    {
        if (Drafting.Value is not { } operation) return;
        await using var command = ScheduleStore.Command(connection, "SELECT security.draft_trade_change($1,$2)::text", catalog, operation);
        if (await command.ExecuteScalarAsync(ct) is string change) throw new Drafted(change);
    }

    public static Task<JsonElement> Propose(NpgsqlConnection connection, Guid catalog, Proposal proposal, InputFrame close, CancellationToken ct) =>
        LifecycleNative.Read(connection, "SELECT security.propose_trade_change($1,$2,$3::jsonb,$4::jsonb)::text", ct, catalog, proposal.Operation, proposal.Change,
            JsonSerializer.Serialize(new { path = proposal.Path, body = proposal.Body, close = Close(close) }));

    // The changes and, for whoever applies an approved one, its request on a close that is open in this session.
    public static async Task<JsonNode> Directory(NpgsqlConnection connection, Guid catalog, IReadOnlyCollection<InputFrame> open, CancellationToken ct)
    {
        var directory = JsonNode.Parse((await LifecycleNative.Read(connection, "SELECT security.trade_change_directory($1)::text", ct, catalog)).GetRawText())!;
        foreach (var proposal in directory["proposals"]!.AsArray())
            if (proposal!["command"] is JsonObject command) Reopen(command, open);
        return directory;
    }

    // A recorded close keeps its identity. One of the example data gets another in each session, so its instant and market are
    // kept beside the request.
    internal static KeptClose Close(InputFrame frame) => new(frame.At, frame.Source);

    internal sealed record KeptClose(DateTimeOffset At, CatalogueSource? Source);

    // Puts the close of this session into the request, and nothing where it is not open or two could be meant.
    internal static void Reopen(JsonObject command, IReadOnlyCollection<InputFrame> open)
    {
        var body = command["body"]!.AsObject();
        var holder = body["context"] as JsonObject ?? body;
        var kept = command["close"].Deserialize<KeptClose>()!;
        var named = holder["snapshotId"]!.GetValue<Guid>();
        var same = open.Any(frame => frame.Id == named) ? [named] : open
            .Where(frame => kept.Source is not null && frame.Source == kept.Source && frame.At == kept.At && frame.ContextId is null && frame.Close?.ReplacedBy is null)
            .Select(frame => frame.Id).ToArray();
        holder["snapshotId"] = same is [var only] ? only : null;
        command.Remove("close");
    }

    public static Task<JsonElement> Decide(NpgsqlConnection connection, Guid catalog, DecideTradeChangeRequest request, CancellationToken ct) =>
        LifecycleNative.Read(connection, "SELECT security.decide_trade_change($1,$2,$3,$4)::text", ct, catalog, request.OperationId, request.Decision, request.Note);

    public static bool Owns(string code) => code.StartsWith("trade_change_", StringComparison.Ordinal);

    public static bool Conflict(string code) => code is "trade_change_needs_approval" or "trade_change_conflict" or "trade_change_decided"
        or "trade_change_out_of_date" or "trade_change_expired" or "trade_change_request_used";

    public static string Refusal(string code) => code switch
    {
        "trade_change_needs_approval" => "Another person has to approve this change first. The trade has not changed.",
        "trade_change_second_person" => "Another person decides a change. Whoever sent it may only withdraw it.",
        "trade_change_conflict" => "This request was already sent for approval with other terms. Enter the change again.",
        "trade_change_decided" => "This change was already decided. Refresh the list, or enter the change again.",
        "trade_change_request_used" => "Another trade was saved with this request's number. Enter the change again.",
        "trade_change_out_of_date" => "The trade changed after this was sent. Enter the change again on its latest version.",
        "trade_change_expired" => "This change waited too long. Its sender can enter it again.",
        "trade_change_missing" => "This change is not in the list any more. Refresh the list.",
        "trade_change_decision_input" => "Approve or reject the change. A rejection needs a reason of up to 500 characters.",
        "trade_change_terms" => "The change could not be compared with the trade's current version, so it cannot be approved.",
        _ => "This request cannot be sent for approval.",
    };
}
