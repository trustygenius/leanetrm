using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolatilityMarkInput(string Month,[property:JsonRequired]int ExpectedRevision,string Volatility);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CorrelationMarkInput(string Month,[property:JsonRequired]int ExpectedRevision,string Correlation);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolatilityMarksRecordRequest(FuturesReadRequest Context,Guid OperationId,Guid DefinitionRevisionId,
    string Curve,string Reason,[property:JsonRequired]ImmutableArray<VolatilityMarkInput> Marks);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CorrelationMarksRecordRequest(FuturesReadRequest Context,Guid OperationId,Guid DefinitionRevisionId,
    string FirstCurve,string SecondCurve,string Reason,[property:JsonRequired]ImmutableArray<CorrelationMarkInput> Marks);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveMarksReadRequest(FuturesReadRequest Context,Guid DefinitionRevisionId,
    ImmutableArray<string> Curves,ImmutableArray<string> Months);

internal sealed class CurveMarkStore(Guid catalog)
{
    internal Task<JsonElement> RecordVolatility(NpgsqlConnection connection,InputFrame frame,VolatilityMarksRecordRequest request,CancellationToken ct) =>
        Record(connection,frame,"SELECT security.record_volatility_marks($1,$2::jsonb,$3)::text",
            new {request.OperationId,request.DefinitionRevisionId,request.Curve,request.Reason,request.Marks,convention=ExerciseMarks.HeldLogReturn},ct);

    internal Task<JsonElement> RecordCorrelation(NpgsqlConnection connection,InputFrame frame,CorrelationMarksRecordRequest request,CancellationToken ct) =>
        Record(connection,frame,"SELECT security.record_correlation_marks($1,$2::jsonb,$3)::text",
            new {request.OperationId,request.DefinitionRevisionId,request.FirstCurve,request.SecondCurve,request.Reason,request.Marks,convention=ExerciseMarks.HeldLogReturn},ct);

    private Task<JsonElement> Record(NpgsqlConnection connection,InputFrame frame,string sql,object command,CancellationToken ct) =>
        Result(connection,sql,ct,catalog,JsonSerializer.Serialize(command,RiskJobs.Json),frame.At);

    internal Task<JsonElement> Read(NpgsqlConnection connection,CurveMarksReadRequest request,CancellationToken ct)
    {
        if(request.Curves.IsDefaultOrEmpty||request.Months.IsDefaultOrEmpty)throw Invalid();
        return Read(connection,request.DefinitionRevisionId,[..request.Curves],[..request.Months.Select(Month)],ct);
    }

    private Task<JsonElement> Read(NpgsqlConnection connection,Guid definition,string[] curves,DateOnly[] months,CancellationToken ct) =>
        Result(connection,"SELECT security.read_curve_marks($1,$2,$3::text[],$4::date[])::text",ct,catalog,definition,curves,months);

    private static async Task<JsonElement> Result(NpgsqlConnection connection,string sql,CancellationToken ct,params object[] values)
    {
        await using var query=ScheduleStore.Command(connection,sql,values);
        try{return JsonSerializer.Deserialize<JsonElement>((string)(await query.ExecuteScalarAsync(ct))!);}
        catch(PostgresException error) when(error.SqlState=="42501"&&error.MessageText=="spread_mark_denied")
        {throw new PreviewDeniedException();}
    }

    private static DateOnly Month(string text) =>
        DateOnly.TryParseExact(text+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)?date:throw Invalid();
    private static MarketDataException Invalid()=>new("curve_mark_input","Select exact curves and delivery months in yyyy-MM format.");

    // Batch months with the same required curve set via the shared PortfolioVolatilityMarket (direct marks + certified ATM bindings).
    internal async Task<(RetainedGasInstrument Instrument, ImmutableArray<RetainedCurveVolSurfaceBinding> CurveVolBindings,
        ImmutableArray<RetainedVolSurfaceBinding> VolSurfaceBindings, ImmutableDictionary<Guid, BoundVolSurface> BoundVolSurfaces)> BindResolved(
        NpgsqlConnection connection, PreviewData data, InputFrame frame, DateOnly businessDate, RetainedGasInstrument instrument,
        MarketSnapshot snapshot, PhysicalCashState? state, FuturesOptionValuationPolicy? optionPolicy,
        ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? workerVolSurfaces,
        ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? workerCurveVolBindings,
        CancellationToken ct)
    {
        if (instrument.Rights.IsEmpty && !instrument.HasSwing)
            return (instrument, [], [], ImmutableDictionary<Guid, BoundVolSurface>.Empty);
        if (state is null) throw new MarketDataException("gas_composition_input", "Exercise valuation requires held quantities.");
        var scope = instrument.RequiredMarkSets(snapshot, state);
        var requests = ImmutableArray.CreateBuilder<(string Curve, DateOnly Month)>();
        var needsCorrelation = false;
        foreach (var set in scope)
        {
            if (set.Curves.Length > 1) needsCorrelation = true;
            foreach (var curve in set.Curves)
            {
                if (curve.Revision != data.DefinitionRevision) throw Invalid();
                requests.Add((curve.Code, set.Month));
            }
        }
        var resolved = await PortfolioVolatilityMarket.Resolve(
            connection, catalog, data, frame, snapshot, businessDate,
            requests.ToImmutable(), needsCorrelation, optionPolicy,
            workerVolSurfaces, workerCurveVolBindings, ct);
        var revision = data.DefinitionRevision;
        var volatilities = resolved.Volatilities
            .Select(kv => new CurveVolatilityMark(new(revision, kv.Key.Curve), kv.Key.Month, kv.Value))
            .ToImmutableArray();
        var correlations = resolved.Correlations
            .Select(kv => new CurveCorrelationMark(new(revision, kv.Key.FirstCurve), new(revision, kv.Key.SecondCurve),
                kv.Key.Month, kv.Value.Correlation, kv.Value.MarkId))
            .ToImmutableArray();
        if (volatilities.IsEmpty && correlations.IsEmpty)
            return (instrument, resolved.CurveVolBindings, resolved.VolSurfaceBindings, resolved.BoundVolSurfaces);
        var marks = new ExerciseMarks(volatilities, correlations, ExerciseMarks.HeldLogReturn);
        var bound = instrument.QuantityRight is { } swing
            ? new RetainedGasInstrument(instrument.Id, instrument.Members, instrument.Assignments, swing,
                instrument.SwingPricingBindings.Single(), instrument.PriceLookups, instrument.Rights, marks, instrument.PhysicalSources)
            : new RetainedGasInstrument(instrument.Id, instrument.Members, instrument.Assignments,
                instrument.PriceLookups, rights: instrument.Rights, marks: marks, physicalSources: instrument.PhysicalSources);
        return (bound, resolved.CurveVolBindings, resolved.VolSurfaceBindings, resolved.BoundVolSurfaces);
    }

    internal async Task<RetainedGasInstrument> Bind(NpgsqlConnection connection, PreviewData data, InputFrame frame,
        DateOnly businessDate, RetainedGasInstrument instrument, MarketSnapshot snapshot, PhysicalCashState? state, CancellationToken ct) =>
        (await BindResolved(connection, data, frame, businessDate, instrument, snapshot, state, null, null, null, ct)).Instrument;
}
