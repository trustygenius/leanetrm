using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.Api.Power;

internal sealed record GenerationActualRule(string Version, string Anchor, int OffsetMinutes);

internal sealed record GenerationBooking(
    Guid RequestId, Guid SnapshotId, Guid DefinitionRevisionId, Guid IsoReferenceCatalogId,
    Guid IsoReferenceRevisionId, string IsoMarketCode, Guid IsoAccountId, Guid NodeId,
    Guid BookId, Guid LegalEntityId, int LegalEntityRevision, Guid CounterpartyId, int CounterpartyRevision,
    DateOnly TradeDate, string Resource, string OperatorResource, DateOnly DeliveryFrom, DateOnly DeliveryTo,
    string Quantity, string SettlementPolicy, string Measure, PpaPaymentInput Payment, GenerationActualRule ActualRule,
    string AwardProfile, string MeterGrid, MeterDeadline Deadline, string MeterRange, string ExpectedOutput,
    string PendingRule, string ContractRule, string? Mark,
    Guid AwardSeries, Guid InstructionSeries, Guid AvailableSeries, Guid MeterSeries);

internal sealed record GenerationInterval(string Start, string? Value);
internal sealed record GenerationRecord(
    Guid RequestId, Guid TradeId, DateOnly OperatingDate, string Kind, string Reason,
    GenerationInterval[]? Intervals = null, bool? NotCleared = null, string? Document = null, string? OperatorReference = null);

internal sealed record GenerationRead(Guid TradeId, DateOnly OperatingDate, string KnownAt);

internal static class IsoGenerationRoutes
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    private static T Parse<T>(JsonElement body) where T : class
    {
        try { return body.Deserialize<T>(Json) ?? throw new JsonException(); }
        catch (JsonException)
        {
            throw new MarketDataException("iso_generation_input", "Supply the complete generation command with explicit terms and interval values.");
        }
    }

    internal static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static void Map(ProductRouteHost host, ReadDeliverySupply? supply)
    {
        var op = host.CurrentMarketOperation("iso_generation_historical", "Return to working data to record generation.");
        var store = new IsoGenerationStore(host.Database);
        host.Api.MapPost("/iso/generation/book", (HttpContext context, JsonElement body) =>
        {
            var request = Parse<GenerationBooking>(body);
            var digest = Digest(body.GetRawText());
            return op(context, "BookTrade", request.SnapshotId, async (connection, pin, ct) =>
            {
                context.Items["iso_write_attempted"] = true;
                return Results.Ok(await store.Book(connection, request, digest,
                    pin.Frame?.At ?? throw new MarketDataException("iso_generation_input", "Choose the booking snapshot."), ct));
            }, (connection, ct) => store.Replay(connection, request.RequestId, "book", digest, ct));
        });
        host.Api.MapPost("/iso/generation/bind-burn", (HttpContext context, JsonElement body) =>
        {
            var request = Parse<GenerationBurnBinding>(body);
            var digest = Digest(body.GetRawText());
            return op(context, "AmendTrade", null, async (connection, _, ct) =>
            {
                context.Items["iso_write_attempted"] = true;
                return Results.Ok(await store.BindBurn(connection, request, digest, supply, ct));
            }, (connection, ct) => store.Replay(connection, request.RequestId, "bind_burn", digest, ct));
        });
        host.Api.MapPost("/iso/generation/fuel-coverage", (HttpContext context, JsonElement body) =>
            op(context, "ReadTrades", null, async (connection, pin, ct) =>
                Results.Ok(await store.FuelCoverage(connection, pin, Parse<GenerationFuelRead>(body), supply, ct))));

        host.Api.MapPost("/iso/generation/record", (HttpContext context, JsonElement body) => Record(context, body, false));
        host.Api.MapPost("/iso/generation/record-burn", (HttpContext context, JsonElement body) => Record(context, body, true));
        Task<IResult> Record(HttpContext context, JsonElement body, bool burn)
        {
            var request = Parse<GenerationRecord>(body);
            if (burn ? request.Kind != "burn" : request.Kind is not ("award" or "instruction" or "available" or "meter"))
                throw new MarketDataException("iso_generation_fact", "Choose one generation fact kind.");
            var digest = Digest(body.GetRawText());
            return op(context, "AmendTrade", null, async (connection, _, ct) =>
            {
                context.Items["iso_write_attempted"] = true;
                return Results.Ok(await store.Record(connection, request, digest, ct));
            }, (connection, ct) => store.Replay(connection, request.RequestId, request.Kind, digest, ct));
        }

        host.Api.MapGet("/iso/generation/positions", (Func<HttpContext, Task<IResult>>)(context =>
            op(context, "ReadTrades", null, async (connection, pin, ct) =>
                Results.Ok(await store.Directory(connection, pin, ct)))));
        host.Api.MapPost("/iso/generation/settlement", (HttpContext context, JsonElement body) =>
            op(context, "ReadTrades", null, async (connection, pin, ct) =>
                Results.Ok(await store.Settlement(connection, pin, Parse<GenerationSettlement>(body), ct))));
        host.Api.MapPost("/iso/generation/receipt", (HttpContext context, JsonElement body) =>
            op(context, "ReadTrades", null, async (connection, pin, ct) =>
                Results.Ok(await store.Receipt(connection, pin, Parse<GenerationReceipt>(body), ct))));
        host.Api.MapPost("/iso/generation/operator-amount", (HttpContext context, JsonElement body) =>
        {
            var request = Parse<GenerationOperatorAmount>(body);
            var digest = Digest(body.GetRawText());
            return op(context, "AmendTrade", null, async (connection, _, ct) =>
            {
                context.Items["iso_write_attempted"] = true;
                return Results.Ok(await store.RecordOperatorAmount(connection, request, digest, ct));
            }, (connection, ct) => store.ReplayOperatorAmount(connection, request.RequestId, digest, ct));
        });
        host.Api.MapPost("/iso/generation/determine", (HttpContext context, JsonElement body) =>
        {
            var request = Parse<GenerationDetermine>(body);
            var digest = Digest(body.GetRawText());
            return op(context, "AmendTrade", null, async (connection, _, ct) =>
            {
                context.Items["iso_write_attempted"] = true;
                return Results.Ok(await store.Determine(connection, request, digest, ct));
            }, (connection, ct) => store.ReplayDetermination(connection, request.RequestId, digest, ct));
        });
        host.Api.MapPost("/iso/generation/read", (HttpContext context, JsonElement body) =>
            op(context, "ReadTrades", null, async (connection, _, ct) =>
                Results.Ok(await store.Read(connection, Parse<GenerationRead>(body), ct))));
    }

    internal static string Refusal(string code) => code switch
    {
        "iso_generation_denied" => "Current position and market permissions are required.",
        "iso_generation_ppa" => "A generation position and an asset-backed PPA cannot share a resource location.",
        "iso_generation_account" => "Choose an effective generator account for the legal entity and an active book.",
        "iso_generation_node" => "Choose a generator pricing node in the sealed PJM market for the entire term.",
        "iso_generation_mark" => "Choose an outright curve quoted in the market currency per unit of settled energy.",
        "iso_generation_burn" => "Bind an empty hourly fuel meter on the PJM clock to this resource's thermal profile.",
        "iso_generation_series" => "Bind four distinct series matching the PJM clock, intervals, quantities and reference revision.",
        "iso_generation_position_conflict" => "This resource already has a generation position for part of the term.",
        "iso_generation_request_conflict" => "Use the original command to replay this request or a new request ID for a correction.",
        "iso_generation_order_conflict" => "A newer settlement exists. Reload the day and choose current inputs.",
        "iso_generation_reference" => "Select an effective PJM comparison node on the same reference revision.",
        "iso_generation_operator" => "Supply a signed uplift or make-whole amount for an ended operating day in the position term.",
        "iso_generation_open" => "Wait until the PJM operating day has ended before determining it.",
        "iso_generation_reason" => "Keep the revision reason including the operator reference and document digest within 500 characters.",
        _ => "Check the participation term, generation policies and native interval values."
    };
}
