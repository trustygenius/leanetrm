using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveAskViewRequest([property:JsonRequired]Guid OperationId,[property:JsonRequired]int ExpectedVersion,
    [property:JsonRequired]bool Enabled,[property:JsonRequired]JsonElement SuggestedQuestions);

// Whether an installation opens the assistant over the whole workspace, and the questions it suggests there (D641).
// The database bounds the record; the browser shows its questions as text.
static class AskView
{
    public static Task<JsonElement> Directory(NpgsqlConnection connection,CancellationToken ct)=>
        ModelProviders.Read(connection,"SELECT assistant.ask_view_directory()::text",[],ct);
    public static Task<JsonElement> Current(NpgsqlConnection connection,CancellationToken ct)=>
        ModelProviders.Read(connection,"SELECT assistant.ask_view()::text",[],ct);
    public static Task<JsonElement> Save(NpgsqlConnection connection,SaveAskViewRequest body,CancellationToken ct)=>
        ModelProviders.Read(connection,"SELECT assistant.save_ask_view($1,$2,$3,$4::jsonb)::text",[body.OperationId,body.ExpectedVersion,body.Enabled,body.SuggestedQuestions.GetRawText()],ct);
}
