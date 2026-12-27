using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTableEntryRequest(string BaseCurrency, string QuoteCurrency, string ValueDate, string Rate, bool IsSpot);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveFxTableRequest(
    Guid RequestId,
    string Code,
    string Name,
    int ExpectedRevision,
    Guid ReferenceCatalogId,
    Guid ReferenceRevisionId,
    string SpotDate,
    string InterpolationPolicy,
    string ExtrapolationPolicy,
    string EffectiveAt,
    string Reason,
    ImmutableArray<FxTableEntryRequest> Entries = default,
    string? Csv = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxConvertRequest(
    Guid TableId,
    int Revision,
    string ValueDate,
    string SourceCurrency,
    string TargetCurrency,
    string? Amount = null,
    string? NumericalPolicy = null,
    string? Price = null,
    string? SourceQuantity = null,
    string? SourceMultiplier = null,
    string? TargetQuantity = null,
    string? TargetMultiplier = null,
    ImmutableArray<FxTableLegSelection> Legs = default,
    bool UseUniqueSuggestedPath = false,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null,
    Guid? SnapshotId = null) : IFxViewRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecordFxFixingRequest(
    Guid RequestId,
    Guid DefinitionRevisionId,
    string CurveCode,
    string AnchorAt,
    string PublishedAt,
    string Value,
    string SourceEventId,
    string SourceRevisionId,
    Guid? CorrectsObservationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetCurrencyDiscountDefaultRequest(
    Guid RequestId,
    Guid DefinitionRevisionId,
    string CurrencyCode,
    string CurveCode,
    string EffectiveAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxDatedCashItemRequest(string Id, string Amount, string CurrencyCode, string PaymentDate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxDatedCashRequest(
    Guid TableId,
    int Revision,
    string ReportingCurrency,
    ImmutableArray<FxTablePathSelection> Paths,
    ImmutableArray<FxDatedCashItemRequest> Items,
    string NumericalPolicy,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null,
    Guid? SnapshotId = null) : IFxViewRequest;

// A calculator request: the FX table revision it names and the view it reads in, valued at the named snapshot's
// instant, or at the knowledge cutoff without one (D647).
public interface IFxViewRequest
{
    Guid TableId { get; }
    int Revision { get; }
    string? EffectiveOn { get; }
    string? KnownAt { get; }
    string? KnowledgeMode { get; }
    Guid? SnapshotId { get; }
}

// A person's default reporting currency and FX table (D644): both stated, or both null to clear it. A retried request
// carries its request identity and receives its first outcome (D238).
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportingFxDefaultRequest(
    [property: JsonRequired] Guid RequestId, [property: JsonRequired] string? Currency, [property: JsonRequired] Guid? TableId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTablePathsRequest(
    Guid TableId,
    int Revision,
    string ReportingCurrency,
    ImmutableArray<string> SourceCurrencies = default,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null,
    Guid? SnapshotId = null) : IFxViewRequest;

public sealed class FxWorkspaceStore(PreviewDatabase database)
{
    internal static readonly JsonSerializerOptions Json = CurveMarkEditorEndpoints.Json;
    private Guid Catalog => database.Manifest.CatalogId;
    private static string Body<T>(T value) => JsonSerializer.Serialize(value, Json);

    internal static void Map(RouteGroupBuilder api, PreviewDatabase database,
        Func<HttpContext, Func<PreviewSession, Task<IResult>>, Task<IResult>> locked, Func<PreviewSession, string> profile,
        Func<PreviewSession, Guid, InputFrame> frame)
    {
        var routes = api.MapGroup("/fx");
        var store = new FxWorkspaceStore(database);

        static string? OptionalQuery(IQueryCollection q, string key)
        {
            if (!q.TryGetValue(key, out var values)) return null;
            if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
                throw new MarketDataException("fx_workspace_query", $"Supply at most one non-empty '{key}' query parameter.");
            return values[0];
        }

        // The view a read is made in (D647): a live pin's frame and context, or the named snapshot's frame in the
        // session's context, or the session's context alone.
        (InputFrame? Frame, ScheduleContext? Context) View(PreviewSession session, Guid? snapshotId)
        {
            var livePin = snapshotId is {} liveId ? session.LivePin(liveId) : null;
            return (livePin is not null ? livePin.RequireFrame() : snapshotId is {} id ? frame(session, id) : null,
                livePin?.Context ?? session.MarketContext);
        }

        routes.MapGet("/workspace", (Func<HttpContext, Task<IResult>>)(http => locked(http, async session =>
        {
            var q = http.Request.Query;
            if (q.Keys.Any(k => k is not ("snapshotId" or "effectiveOn" or "knownAt" or "knowledgeMode")))
                throw new MarketDataException("fx_workspace_query", "Unsupported query parameter on FX workspace read.");
            var snapshotId = ContextVersions.SnapshotId(q);
            var effectiveOn = OptionalQuery(q, "effectiveOn");
            var knownAt = OptionalQuery(q, "knownAt");
            var knowledgeMode = OptionalQuery(q, "knowledgeMode");
            var (selectedFrame, sessionContext) = View(session, snapshotId);
            var isWorkingSession = session.MarketContext is null && session.Live is null;
            var result = await database.WithIdentity(profile(session), "ReadMarketData",
                (c, ct) => store.ReadWorkspace(c, selectedFrame, sessionContext, isWorkingSession, effectiveOn, knownAt, knowledgeMode, ct), http.RequestAborted);
            return Results.Ok(result);
        })));

        void PostInView<TRequest>(string route, Func<NpgsqlConnection, ScheduleContext?, InputFrame?, TRequest, CancellationToken, Task<object>> action)
            where TRequest : class, IFxViewRequest
        {
            Task<IResult> Handle(HttpContext http) => locked(http, async session =>
            {
                var body = await http.Request.ReadFromJsonAsync<TRequest>(Json, http.RequestAborted)
                    ?? throw new JsonException("Supply the FX request payload.");
                var (selectedFrame, sessionContext) = View(session, body.SnapshotId);
                var result = await database.WithIdentity(profile(session), "ReadMarketData", (c, ct) => action(c, sessionContext, selectedFrame, body, ct), http.RequestAborted);
                return Results.Ok(result);
            });
            routes.MapPost(route, (Func<HttpContext, Task<IResult>>)Handle);
        }

        void PostWrite<TRequest>(string route, string permission, Func<NpgsqlConnection, TRequest, CancellationToken, Task<object>> action, bool marketData = true)
            where TRequest : class
        {
            Task<IResult> Handle(HttpContext http) => locked(http, async session =>
            {
                var body = await http.Request.ReadFromJsonAsync<TRequest>(Json, http.RequestAborted)
                    ?? throw new JsonException("Supply the FX request payload.");
                var result = await database.WithIdentity(profile(session), permission, async (c, ct) =>
                {
                    if (marketData && (session.MarketContext is not null || session.Live is not null))
                        throw new MarketDataException("historical_read_only", "Return to working data before recording FX data.");
                    http.Items["fx_write_attempted"] = true;
                    return await action(c, body, ct);
                }, http.RequestAborted);
                return Results.Ok(result);
            });
            routes.MapPost(route, (Func<HttpContext, Task<IResult>>)Handle);
        }

        PostWrite<SaveFxTableRequest>("/tables/save", "WriteMarketDefinitions", store.SaveTable);
        PostInView<FxConvertRequest>("/tables/convert", store.Convert);
        PostInView<FxTablePathsRequest>("/tables/paths", store.SuggestTablePaths);
        PostWrite<RecordFxFixingRequest>("/fixings/record", "ImportObservations", store.RecordFixing);
        PostWrite<SetCurrencyDiscountDefaultRequest>("/currency-discount-defaults", "SealMarketDefinitions", store.SetCurrencyDiscountDefault);
        PostInView<FxDatedCashRequest>("/dated-cash", store.ProjectDatedCash);
        // A person's default reporting currency and FX table is their own preference, not FX market data, so it can be
        // saved from any view; the table is checked against what is known now (D644).
        PostWrite<ReportingFxDefaultRequest>("/reporting-default", "ReadMarketData", store.ChooseReportingDefault, marketData: false);
    }

    internal const string ReportingFxPinPurpose = "reporting_fx_v1";
    internal const string CustomCurveFxPinPurpose = "custom_curve_fx_v1";
    internal const string InstrumentFxPinPurpose = "instrument_fx_v1";

    public sealed record RetainedFxTablePin(
        string Purpose,
        Guid TableId,
        Guid TableRevisionId,
        int Revision,
        string Code,
        Guid ReferenceCatalogId,
        Guid ReferenceRevisionId);

    public sealed record WorkerPinnedFxTable(
        string Purpose,
        Guid TableRevisionId,
        JsonElement RawTable,
        FxObservedTable Table)
    {
        public RetainedFxTablePin Pin => new(
            Purpose, Table.TableId, TableRevisionId, Table.Revision, Table.Code,
            Table.ReferenceRevision.CatalogId, Table.ReferenceRevision.RevisionId);
    }

    internal sealed record WorkerFxTableSet(
        WorkerPinnedFxTable? ReportingTable,
        ImmutableArray<WorkerPinnedFxTable> CustomCurveTables,
        WorkerPinnedFxTable? InstrumentTable = null);

    internal static bool RefusalCode(string code) => code is
        "fx_denied" or "fx_table_request_conflict" or "fx_table_stale" or "fx_table_input" or
        "fx_table_currency" or "fx_table_duplicate" or "fx_table_duplicate_pair" or "fx_table_context" or
        "fx_table_immutable" or "fx_fixing_source" or "fx_fixing_request_conflict" or "fx_fixing_conflict" or
        "fx_fixing_input" or "fx_fixing_lineage" or "currency_discount_source" or
        "currency_discount_request_conflict" or "currency_discount_input" or "currency_discount_context" or
        "fx_risk_mode_unsupported" or "fx_risk_input" or "fx_reporting_selection" or "fx_bump" or
        "fx_bundle_missing" or "fx_bundle" or "fx_path" or "fx_table_coverage" or "scenario_fx" or
        "fx_reporting_default_input" or "fx_reporting_default_table" or "fx_reporting_default_currency" or
        "fx_reporting_default_request_conflict" or "fx_table_revision";

    internal static string Refusal(string code) => code switch
    {
        "fx_denied" => "This FX operation requires current authorization and an editable working context.",
        "fx_table_request_conflict" => "This request identity was already used for different FX table inputs. Retry the unchanged original request or use a new request identity.",
        "fx_table_stale" => "This FX table changed since it was loaded. Reload the current revision before saving.",
        "fx_table_input" => "Supply valid FX table details, spot date, interpolation and extrapolation policies, effective instant and positive rate rows.",
        "fx_table_currency" => "Every FX table currency must exist in the selected reference revision.",
        "fx_table_duplicate" => "An FX table revision cannot contain duplicate currency pair and value date rows.",
        "fx_table_duplicate_pair" => "An FX table revision cannot quote both a currency pair and its inverse.",
        "fx_table_context" => "The selected FX read context is unavailable or expired. Reload the workspace.",
        "fx_table_immutable" => "Saved FX table revisions are immutable. Save a new revision instead.",
        "fx_fixing_source" => "Select a visible FX curve and reference revision in the current market catalog.",
        "fx_fixing_request_conflict" => "This request identity was already used for different FX fixing inputs. Retry the unchanged original request or use a new request identity.",
        "fx_fixing_conflict" => "A different FX fixing already exists for this source event and revision.",
        "fx_fixing_input" => "Supply valid FX fixing values, non-future publication time and source event identifiers.",
        "fx_fixing_lineage" => "An FX fixing correction must reference an existing fixing for the same curve, anchor and original publication instant.",
        "currency_discount_source" => "Select a visible rate curve matching the currency in the current market catalog.",
        "currency_discount_request_conflict" => "This request identity was already used for different currency discount default inputs. Retry the unchanged original request or use a new request identity.",
        "currency_discount_input" => "Supply valid currency, discount curve, definition revision and effective instant values.",
        "currency_discount_context" => "The selected currency discount default context is unavailable or later than the knowledge cutoff.",
        "fx_risk_mode_unsupported" => "Reporting-currency FX translation and FX sensitivity bumps are supported on standard sensitivity risk reports only.",
        "fx_risk_input" => "Select an explicit reporting currency or FX valuation table before requesting FX bumps.",
        "fx_reporting_selection" => "Select an exact reporting currency, observed FX table revision, distinct currency paths, and supported numerical and declared-current-PV policies.",
        "fx_bump" => "Supply valid FX bump pairs, positive bump sizes and explicit symmetric bump conventions within the job limits.",
        "fx_bundle_missing" => "A pinned FX table revision is unavailable at this job's knowledge cutoff.",
        "fx_bundle" => "The selected FX table revision does not match the job's currency reference revision.",
        "fx_path" => "The selected FX conversion legs do not connect the exact source and target currencies.",
        "fx_table_coverage" => "The selected FX table does not cover the required currency pair or value date under its extrapolation policy.",
        "scenario_fx" => "A bumped FX rate left the strictly positive domain. Review the explicit FX bump sizes.",
        "fx_reporting_default_input" => "Send a request identity, and choose both a default reporting currency and a default FX table, or clear both.",
        "fx_reporting_default_request_conflict" => "This request identity was already used for a different default reporting currency or FX table. Retry the unchanged original request or use a new request identity.",
        "fx_reporting_default_table" => "The chosen default FX table is not available to you. Choose a listed FX table.",
        "fx_reporting_default_currency" => "The reference data of that FX table does not define the chosen currency. Choose another currency or another FX table.",
        "fx_table_revision" => "The selected FX table revision is not the one in force in this view. Reload and select the revision in force.",
        _ => "The FX operation was refused by the market data and authority rules."
    };

    private static string FormatRatio(SignedRatio r) => r.Format(12, MidpointRounding.ToEven);

    // The acting person's default reporting currency and FX table (D644) as this view can offer it: the revision of the
    // table in force here (D647), or what keeps it from being offered. Null when none is saved. No report reads it: a
    // form starts on it and each report request still states its own selection.
    private async Task<object?> ReportingDefault(NpgsqlConnection connection, ImmutableArray<JsonElement> tables,
        IEnumerable<string> currencyCodes, CancellationToken ct)
    {
        var saved = (await LifecycleNative.Read(connection, "SELECT security.reporting_fx_choice($1)", ct, Catalog)).GetProperty("default");
        if (saved.ValueKind == JsonValueKind.Null) return null;
        var (currency, tableId) = (saved.Text("currency"), saved.Id("tableId"));
        var revision = tables.Where(t => t.Id("tableId") == tableId && InForce(t)).Select(t => (int?)t.GetProperty("revision").GetInt32()).SingleOrDefault();
        return new { currency, tableId, revision, unavailable = revision is null ? "table" : currencyCodes.Contains(currency) ? null : "currency" };
    }

    private async Task<object> ChooseReportingDefault(NpgsqlConnection connection, ReportingFxDefaultRequest body, CancellationToken ct) =>
        await LifecycleNative.Read(connection, "SELECT security.choose_reporting_fx($1,$2,$3,$4)", ct, Catalog, body.RequestId,
            (object?)body.Currency ?? DBNull.Value, (object?)body.TableId ?? DBNull.Value);

    // Every FX table revision a view's cutoff knows, each with its standing at the view's valuation instant (D647).
    internal static async Task<ImmutableArray<JsonElement>> ReadTables(NpgsqlConnection connection, Guid catalogId, Guid contextId,
        DateTimeOffset asOf, CancellationToken ct)
    {
        var raw = await LifecycleNative.Read(connection, "SELECT security.read_fx_tables($1,$2,$3)", ct, catalogId, contextId, asOf);
        return raw.ValueKind == JsonValueKind.Array ? [.. raw.EnumerateArray().Select(e => e.Clone())] : [];
    }

    internal static bool InForce(JsonElement table) => table.Text("standing") == "in_force";

    // The revision of a table in force in a view. A table the view does not know is missing.
    internal static JsonElement TableInForce(ImmutableArray<JsonElement> tables, Guid tableId)
    {
        var known = tables.Where(t => t.Id("tableId") == tableId).ToArray();
        if (known.Length == 0)
            throw new MarketDataException("fx_bundle_missing", "The selected FX table is unavailable in this view.");
        return known.Where(InForce).Select(t => (JsonElement?)t).SingleOrDefault()
            ?? throw new MarketDataException("fx_table_revision", $"No revision of FX table {known[0].Text("name")} is in force at this view's valuation time.");
    }

    // The revision a request names, which is the one in force in its view. Another revision is refused naming it.
    internal static JsonElement RequireInForce(ImmutableArray<JsonElement> tables, Guid tableId, int revision)
    {
        var inForce = TableInForce(tables, tableId);
        var current = inForce.GetProperty("revision").GetInt32();
        return current == revision ? inForce : throw new MarketDataException("fx_table_revision",
            $"Revision {revision} of FX table {inForce.Text("name")} is not in force in this view; revision {current} is.");
    }

    // The FX table read as a retained receipt states it: its content, without the standing that belongs to one view.
    internal static JsonElement WithoutStanding(JsonElement table)
    {
        var node = JsonNode.Parse(table.GetRawText())!.AsObject();
        node.Remove("standing");
        return JsonSerializer.SerializeToElement(node);
    }

    internal static async Task<WorkerFxTableSet> ReadWorkerFxTables(
        NpgsqlConnection connection, Guid catalogId, Guid jobId, Guid lease, JsonNode? expectedPinned, CancellationToken ct)
    {
        JsonElement raw;
        try
        {
            raw = await LifecycleNative.Read(connection, "SELECT risk.read_job_fx_tables($1,$2)::text", ct, jobId, lease);
        }
        catch (PostgresException p) when (p.SqlState == "P0001" && RefusalCode(p.MessageText))
        {
            throw new MarketDataException(p.MessageText, Refusal(p.MessageText), p);
        }
        var items = raw.ValueKind == JsonValueKind.Array
            ? raw.EnumerateArray().Select(e => e.Clone()).ToImmutableArray()
            : ImmutableArray<JsonElement>.Empty;
        var parsed = items.Select(item => new WorkerPinnedFxTable(
            item.Text("purpose"),
            item.Id("tableRevisionId"),
            item,
            ParseObservedTable(catalogId, item))).ToImmutableArray();
        var pins = parsed.Select(p => p.Pin).ToImmutableArray();
        if (pins.IsEmpty)
        {
            if (expectedPinned is not null)
                throw new MarketDataException("risk_job_input", "The retained job FX table pins differ from the admitted FX tables.");
            return new(null, [], null);
        }
        if (expectedPinned is not JsonArray || !JsonNode.DeepEquals(expectedPinned, JsonSerializer.SerializeToNode(pins, RiskJobs.Json)))
            throw new MarketDataException("risk_job_input", "The retained job FX table pins differ from the admitted FX tables.");
        var reporting = parsed.Where(p => p.Purpose == ReportingFxPinPurpose).ToArray();
        if (reporting.Length > 1)
            throw new MarketDataException("risk_job_input", "A risk job may retain at most one reporting FX table pin.");
        var instrument = parsed.Where(p => p.Purpose == InstrumentFxPinPurpose).ToArray();
        if (instrument.Length > 1)
            throw new MarketDataException("risk_job_input", "A risk job may retain at most one FX valuation table pin.");
        var custom = parsed.Where(p => p.Purpose == CustomCurveFxPinPurpose).ToImmutableArray();
        return new(reporting.Length == 1 ? reporting[0] : null, custom, instrument.Length == 1 ? instrument[0] : null);
    }

    internal static FxObservedTable ParseObservedTable(Guid catalogId, JsonElement item)
    {
        var refRev = new ReferenceRevision(item.Id("referenceCatalogId"), item.Id("referenceRevisionId"));
        var spotDate = DateOnly.ParseExact(item.Text("spotDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var entries = item.GetProperty("entries").EnumerateArray().Select(e => new FxTableEntry(
            new(refRev, e.Text("baseCurrency")),
            new(refRev, e.Text("quoteCurrency")),
            DateOnly.ParseExact(e.Text("valueDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            ExactDecimal.Parse(e.Text("rate")),
            e.GetProperty("isSpot").GetBoolean())).ToImmutableArray();
        return new FxObservedTable(
            catalogId,
            item.Id("tableId"),
            item.GetProperty("revision").GetInt32(),
            item.Text("code"),
            item.Text("name"),
            refRev,
            spotDate,
            item.Text("interpolationPolicy"),
            item.Text("extrapolationPolicy"),
            item.Instant("effectiveAt"),
            item.Instant("knownAt"),
            entries);
    }

    private static (string? Mode, string? KnownAt) ValidateKnowledgeInputs(string? effectiveOn, string? knownAt, string? knowledgeMode)
    {
        if (effectiveOn is not null && string.IsNullOrWhiteSpace(effectiveOn))
            throw new TemporalException("temporal_context", "Supply a valid YYYY-MM-DD effective date or omit effectiveOn.");
        if (knownAt is not null && string.IsNullOrWhiteSpace(knownAt))
            throw new TemporalException("temporal_context", "Supply an explicit knownAt timestamp or omit knownAt.");
        if (knowledgeMode is not null && string.IsNullOrWhiteSpace(knowledgeMode))
            throw new TemporalException("temporal_context", "Select an explicit knowledge mode ('current' or 'at' with knownAt).");

        return (knowledgeMode, knownAt) switch
        {
            (null, null) => (null, null),
            ("current", null) => ("current", null),
            ("at", { } at) => ("at", at),
            _ => throw new TemporalException("temporal_context", "Select an explicit knowledge mode ('current' or 'at' with knownAt).")
        };
    }

    // A view's context and the instant it values at (D647): the snapshot's instant, never later than the knowledge
    // cutoff, or the cutoff where the view has no snapshot. The context follows the session's view; without an
    // effective date the snapshot's business day is used. A snapshot from a recorded close binds that close's session.
    private async Task<(ScheduleContext Context, DateTimeOffset AsOf)> ResolveView(NpgsqlConnection connection, InputFrame? selectedFrame,
        ScheduleContext? sessionContext, string? effectiveOn, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        var (mode, validatedKnownAt) = ValidateKnowledgeInputs(effectiveOn, knownAt, knowledgeMode);
        if (selectedFrame is not null && effectiveOn is not null)
            selectedFrame.Time.RequireDate(DateWorkspace.Date(effectiveOn));
        var resolvedDay = effectiveOn is null && selectedFrame is not null
            ? PreviewSession.BusinessDay(selectedFrame).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : effectiveOn;
        var ctx = await ResolveReadContext(connection, sessionContext, resolvedDay, validatedKnownAt, mode, ct);
        if (selectedFrame is not null)
            selectedFrame.Time.RequireDate(DateWorkspace.Date(ctx.EffectiveOn));
        await PinnedContext.BindExact(connection, Catalog, ctx, ct);
        if (selectedFrame is { OriginCloseId: { } close, Close: { } closeSession })
        {
            await SelectedClose.RequireInForce(connection, Catalog, close, ct);
            await SelectedClose.BindSession(connection, Catalog, closeSession.Session, ct);
        }
        var cutoff = SchedulePreview.ParseAt(ctx.KnownAt);
        return (ctx, selectedFrame is not null && selectedFrame.At <= cutoff ? selectedFrame.At : cutoff);
    }

    // A calculator's table: the revision its request names, read in the page's view, which must be the one in force there.
    private async Task<(ScheduleContext Context, FxObservedTable Table)> CalculatorTable(NpgsqlConnection connection,
        ScheduleContext? sessionContext, InputFrame? selectedFrame, IFxViewRequest body, CancellationToken ct)
    {
        var (ctx, asOf) = await ResolveView(connection, selectedFrame, sessionContext, body.EffectiveOn, body.KnownAt, body.KnowledgeMode, ct);
        var raw = RequireInForce(await ReadTables(connection, Catalog, ctx.ContextId!.Value, asOf, ct), body.TableId, body.Revision);
        return (ctx, ParseObservedTable(Catalog, raw));
    }

    // A read names its market date (D646): the server's clock does not supply one.
    private async Task<ScheduleContext> ResolveContext(NpgsqlConnection connection, string? effectiveOn, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        if (effectiveOn is null)
            throw new MarketDataException("fx_market_date", "Choose the market date to read: select a market close or state the effective date.");
        var mode = knowledgeMode ?? "current";
        return (await new KnowledgeResolver(Catalog).Source(connection, new(effectiveOn, knownAt, mode), ct)).Context;
    }

    private async Task<ScheduleContext> ResolveReadContext(NpgsqlConnection connection, ScheduleContext? sessionContext,
        string? resolvedDay, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        var (mode, validatedKnownAt) = ValidateKnowledgeInputs(resolvedDay, knownAt, knowledgeMode);
        if (sessionContext is not { } retained)
            return await ResolveContext(connection, resolvedDay, validatedKnownAt, mode, ct);

        var exactRetained = await new KnowledgeResolver(Catalog).Retained(connection, retained, ct);
        if (string.Equals(mode, "current", StringComparison.Ordinal))
            throw new MarketDataException("historical_read_only", "Return to working data before reading current FX markets.");
        var targetDay = resolvedDay ?? exactRetained.EffectiveOn;
        var targetDate = DateWorkspace.Date(targetDay);
        var retainedDate = DateWorkspace.Date(exactRetained.EffectiveOn);
        if (targetDate > retainedDate)
            throw new TemporalException("temporal_context", "The requested FX effective date is later than the selected historical context.");
        var retainedCutoff = SchedulePreview.ParseAt(exactRetained.KnownAt);

        async Task<ScheduleContext> RetainedOnTargetDay()
        {
            if (targetDate == retainedDate)
                return exactRetained;
            var dayCtx = exactRetained.ReadCut!.On(targetDate);
            await exactRetained.ReadCut.Verify(connection, Catalog, dayCtx, ct);
            await exactRetained.ReadCut.Register(connection, dayCtx, ct);
            return dayCtx;
        }

        if (mode is null)
            return await RetainedOnTargetDay();

        var requestedAt = SchedulePreview.ParseAt(validatedKnownAt!);
        if (requestedAt > retainedCutoff)
            throw new TemporalException("temporal_context", "The requested FX knowledge cutoff is later than the selected historical context.");
        if (requestedAt == retainedCutoff)
            return await RetainedOnTargetDay();

        // Derive strictly earlier sub-cutoffs under a parent-bound savepoint so SQL enforces
        // selected <= parent.known_at without calling security.certify_knowledge(catalog).
        return await database.TemporaryView(connection, "fx_sub_cutoff", async () =>
        {
            await PinnedContext.BindExact(connection, Catalog, exactRetained, ct);
            return await ResolveContext(connection, targetDay, validatedKnownAt, "at", ct);
        }, ct);
    }

    private async Task<object> ReadWorkspace(NpgsqlConnection connection, InputFrame? selectedFrame,
        ScheduleContext? sessionContext, bool isWorkingSession,
        string? effectiveOn, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        var (validatedMode, validatedKnownAt) = ValidateKnowledgeInputs(effectiveOn, knownAt, knowledgeMode);
        var isWorkingRead = isWorkingSession && validatedKnownAt is null && validatedMode is null or "current";
        // Evaluate write permissions before binding market_context_id: security.market_access requires
        // security.current_write_context() (market_context_id IS NULL) for non-ReadMarketData permissions.
        bool canWriteTables = isWorkingRead && await HasMarketPermission(connection, "WriteMarketDefinitions", ct);
        bool canImportFixings = isWorkingRead && await HasMarketPermission(connection, "ImportObservations", ct);
        bool canSealDefaults = isWorkingRead && await HasMarketPermission(connection, "SealMarketDefinitions", ct);

        var (ctx, asOf) = await ResolveView(connection, selectedFrame, sessionContext, effectiveOn, validatedKnownAt, validatedMode, ct);
        var contextId = ctx.ContextId!.Value;

        if (selectedFrame is not null)
        {
            selectedFrame = selectedFrame with { ContextId = contextId };
            if (selectedFrame.RequiresPartsHydration)
                selectedFrame = await MarketCloses.Hydrate(connection, Catalog, selectedFrame, ct);
        }
        var data = selectedFrame is not null
            ? await MarketInputSelection.Root(database, connection, selectedFrame, ct)
            : await database.Read(connection, ct, observationIds: [], includeCalendarDays: false);

        var tables = await ReadTables(connection, Catalog, contextId, asOf, ct);
        var fxCurves = await LifecycleNative.Read(connection, "SELECT security.read_fx_curves($1,$2)", ct, Catalog, contextId);
        var discountDefaults = await LifecycleNative.Read(connection, "SELECT security.read_currency_discount_defaults($1,$2,$3)", ct, Catalog, contextId, asOf);

        var units = data.References.GetValueOrDefault("units", [])
            .ToDictionary(u => u.Text("code"), u => u.Text("symbol"), StringComparer.Ordinal);
        var currencyRows = data.References.GetValueOrDefault("currencies", []);
        var currencyDisplayByCode = currencyRows.ToDictionary(c => c.Text("code"), c => c.Text("display_code"), StringComparer.Ordinal);
        var currencies = currencyRows
            .OrderBy(c => c.Text("display_code"), StringComparer.Ordinal)
            .Select(c =>
            {
                var code = c.Text("code");
                return new
                {
                    code,
                    displayCode = c.Text("display_code"),
                    name = c.OptionalText("name") ?? c.Text("display_code"),
                    minorUnits = int.Parse(c.Text("display_minor_units"), CultureInfo.InvariantCulture),
                    reference = new ReferenceKey(data.ReferenceRevision, code)
                };
            }).ToArray();

        var quantities = data.References.GetValueOrDefault("quantity_specifications", [])
            .OrderBy(q => q.Text("code"), StringComparer.Ordinal)
            .Select(q =>
            {
                var code = q.Text("code");
                var unitCode = q.Text("unit_code");
                return new
                {
                    code,
                    commodity = q.Text("commodity_code"),
                    unitCode,
                    unitSymbol = units.GetValueOrDefault(unitCode, unitCode),
                    dimension = q.Text("dimension_code"),
                    name = units.GetValueOrDefault(unitCode, code)
                };
            }).ToArray();

        var rateCurves = data.Definitions.GetValueOrDefault("rate_curves", [])
            .OrderBy(r => r.Text("code"), StringComparer.Ordinal)
            .Select(r =>
            {
                var ccyCode = r.Text("currency_code");
                return new
                {
                    definitionRevisionId = data.DefinitionRevision.RevisionId,
                    code = r.Text("code"),
                    currencyCode = ccyCode,
                    currencyLabel = currencyDisplayByCode.GetValueOrDefault(ccyCode, ccyCode),
                    interpolationPolicy = r.Text("interpolation")
                };
            }).ToArray();

        return new
        {
            context = ctx,
            referenceRevision = data.ReferenceRevision,
            definitionRevision = data.DefinitionRevision,
            currencies,
            quantities,
            rateCurves,
            fxTables = tables,
            reportingDefault = await ReportingDefault(connection, tables, currencyDisplayByCode.Keys, ct),
            fxCurves,
            currencyDiscountDefaults = discountDefaults,
            policies = new
            {
                numerical = FxReportingNumerics.Policy,
                currentPv = FxReportingSelection.CurrentPv,
                interpolation = new[]
                {
                    new { id = FxObservedTable.LinearDaysInterpolation, label = "Linear calendar-day interpolation" },
                    new { id = FxObservedTable.ExactPillarOnly, label = "Exact pillar dates only" },
                    new { id = FxObservedTable.SpotOnly, label = "Spot rate only" },
                },
                extrapolation = new[]
                {
                    new { id = FxObservedTable.NoExtrapolation, label = "Refuse dates outside pillars (no extrapolation)" },
                    new { id = FxObservedTable.FlatNearestPillar, label = "Flat nearest pillar" },
                },
                bumpConventions = new[]
                {
                    new { id = FxBumpSpecification.AbsoluteConvention, label = "Absolute rate bump (symmetric central)" },
                    new { id = FxBumpSpecification.RelativeConvention, label = "Relative rate bump (symmetric central)" },
                }
            },
            // Whether this read is working data; a historical or live view, or a stated cutoff, offers no write.
            working = isWorkingRead,
            permissions = new { canWriteTables, canImportFixings, canSealDefaults }
        };
    }

    private async Task<bool> HasMarketPermission(NpgsqlConnection connection, string permission, CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(connection, "SELECT security.market_access($1,$2)", Catalog, permission);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private async Task<bool> HasReferenceAccess(NpgsqlConnection connection, Guid referenceCatalogId, CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(connection, "SELECT security.reference_access($1,'ReadMarketData')", referenceCatalogId);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The currencies the FX table's exact reference revision defines (D648). A calculation names only these, so a code
    // the revision does not define is refused before any same-currency or path shortcut could answer for it.
    private static async Task<Func<string, ReferenceKey>> TableCurrencies(NpgsqlConnection connection, FxObservedTable table, CancellationToken ct)
    {
        var revision = table.ReferenceRevision;
        var rows = await PreviewDatabase.Rows(connection,
            "SELECT json_build_object('code',code)::text FROM ref_data.currencies WHERE(catalog_id,revision_id)=($1,$2)",
            [revision.CatalogId, revision.RevisionId], ct);
        var defined = rows.Select(r => r.Text("code")).ToHashSet(StringComparer.Ordinal);
        return code => defined.Contains(code) ? new ReferenceKey(revision, code) : throw new MarketDataException("fx_currency",
            $"Currency '{code}' is not defined in the reference data of the selected FX table.");
    }

    private static DateOnly ParseIsoDate(string? text, string code, string field)
    {
        if (string.IsNullOrWhiteSpace(text) || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new MarketDataException(code, $"Supply {field} as YYYY-MM-DD.");
        return date;
    }

    private static ExactDecimal ParseDecimal(string? text, string code, string field)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException(code, $"Supply {field} as a valid decimal number.");
        try { return ExactDecimal.Parse(text); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        { throw new MarketDataException(code, $"Supply {field} as a valid decimal number."); }
    }

    private static ExactMoney ParseMoney(string? text, ReferenceKey currency, string code, string field)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException(code, $"Supply {field} as a valid monetary amount.");
        try { return ExactMoney.Parse(text, currency); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        { throw new MarketDataException(code, $"Supply {field} as a valid monetary amount."); }
    }

    private static ExactUnitPrice ParseUnitPrice(string? text, PriceUnit unit, string code, string field)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException(code, $"Supply {field} as a valid unit price.");
        try { return ExactUnitPrice.Parse(text, unit); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        { throw new MarketDataException(code, $"Supply {field} as a valid unit price."); }
    }

    private async Task<object> SaveTable(NpgsqlConnection connection, SaveFxTableRequest body, CancellationToken ct)
    {
        if (!await HasMarketPermission(connection, "WriteMarketDefinitions", ct) ||
            !await HasMarketPermission(connection, "ReadMarketData", ct) ||
            !await HasReferenceAccess(connection, body.ReferenceCatalogId, ct))
            throw new PreviewDeniedException();

        var hasEntries = !body.Entries.IsDefaultOrEmpty;
        var hasCsv = !string.IsNullOrWhiteSpace(body.Csv);
        if (hasEntries == hasCsv)
            throw new MarketDataException("fx_table_input", "Supply either structured FX rate entries or a CSV payload, never both or neither.");
        var spotDate = ParseIsoDate(body.SpotDate, "fx_table_input", "spotDate");
        var effectiveAt = SchedulePreview.ParseAt(body.EffectiveAt);
        var refRev = new ReferenceRevision(body.ReferenceCatalogId, body.ReferenceRevisionId);

        ImmutableArray<FxTableEntryRequest> normalizedEntries;
        if (hasCsv)
        {
            var currencyRows = await PreviewDatabase.Rows(connection,
                "SELECT row_to_json(c)::text FROM ref_data.currencies c WHERE(catalog_id,revision_id)=($1,$2)",
                [refRev.CatalogId, refRev.RevisionId], ct);
            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in currencyRows)
            {
                var code = row.Text("code");
                lookup[code] = code;
                lookup[row.Text("display_code")] = code;
            }
            var parsed = FxObservedTable.ParseCsv(body.Csv!, refRev, lookup, spotDate);
            normalizedEntries = [.. parsed.Select(e => new FxTableEntryRequest(
                e.BaseCurrency.Code, e.QuoteCurrency.Code,
                e.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                e.Rate.ToString(), e.IsSpot))];
        }
        else
        {
            normalizedEntries = body.Entries;
        }

        // Validate domain invariants eagerly via FxObservedTable before hitting SQL.
        var domainEntries = ImmutableArray.CreateBuilder<FxTableEntry>(normalizedEntries.Length);
        foreach (var e in normalizedEntries)
        {
            if (e is null || string.IsNullOrWhiteSpace(e.BaseCurrency) || string.IsNullOrWhiteSpace(e.QuoteCurrency))
                throw new MarketDataException("fx_table_input", "Every FX table entry requires explicit base currency, quote currency, value date and positive rate.");
            domainEntries.Add(new FxTableEntry(
                new(refRev, e.BaseCurrency),
                new(refRev, e.QuoteCurrency),
                ParseIsoDate(e.ValueDate, "fx_table_input", "entry valueDate"),
                ParseDecimal(e.Rate, "fx_table_input", "entry rate"),
                e.IsSpot));
        }
        _ = new FxObservedTable(Catalog, Guid.NewGuid(), Math.Max(1, body.ExpectedRevision + 1), body.Code, body.Name, refRev,
            spotDate, body.InterpolationPolicy, body.ExtrapolationPolicy, effectiveAt, effectiveAt, domainEntries.ToImmutable());

        var payload = new
        {
            requestId = body.RequestId,
            code = body.Code,
            name = body.Name,
            expectedRevision = body.ExpectedRevision,
            referenceCatalogId = body.ReferenceCatalogId,
            referenceRevisionId = body.ReferenceRevisionId,
            spotDate = body.SpotDate,
            interpolationPolicy = body.InterpolationPolicy,
            extrapolationPolicy = body.ExtrapolationPolicy,
            effectiveAt = body.EffectiveAt,
            reason = body.Reason,
            entries = normalizedEntries
        };
        return await LifecycleNative.Read(connection, "SELECT security.save_fx_table($1,$2::jsonb)", ct, Catalog, Body(payload));
    }

    private async Task<object> Convert(NpgsqlConnection connection, ScheduleContext? sessionContext, InputFrame? selectedFrame, FxConvertRequest body, CancellationToken ct)
    {
        var valueDate = ParseIsoDate(body.ValueDate, "fx_convert_input", "valueDate");
        if (string.IsNullOrWhiteSpace(body.SourceCurrency) || string.IsNullOrWhiteSpace(body.TargetCurrency))
            throw new MarketDataException("fx_convert_input", "Supply sourceCurrency and targetCurrency.");
        var hasAmount = !string.IsNullOrWhiteSpace(body.Amount);
        var hasPrice = !string.IsNullOrWhiteSpace(body.Price);
        if (hasAmount == hasPrice)
            throw new MarketDataException("fx_convert_input", "Supply either a money amount or a unit price to convert.");
        if (hasAmount && new[] { body.SourceQuantity, body.SourceMultiplier, body.TargetQuantity, body.TargetMultiplier }.Any(v => v is not null))
            throw new MarketDataException("fx_convert_input", "A money amount has no unit: omit the quantities and multipliers, or convert a unit price.");
        // Translating money rounds under the caller's numerical policy; converting a unit price is exact.
        var policy = hasAmount ? FxReportingNumerics.Select(body.NumericalPolicy) : null;
        if (hasPrice && body.NumericalPolicy is not null)
            throw new MarketDataException("fx_convert_input", "A unit price converts exactly and takes no numerical policy.");

        var (_, table) = await CalculatorTable(connection, sessionContext, selectedFrame, body, ct);
        var refRev = table.ReferenceRevision;
        var currency = await TableCurrencies(connection, table, ct);
        var srcCurrency = currency(body.SourceCurrency);
        var dstCurrency = currency(body.TargetCurrency);

        var suggested = table.SuggestPaths(srcCurrency, dstCurrency);
        ImmutableArray<FxTableLeg> selectedLegs;
        if (!body.Legs.IsDefaultOrEmpty)
        {
            if (body.Legs.Any(l => l is null || string.IsNullOrWhiteSpace(l.BaseCurrency) || string.IsNullOrWhiteSpace(l.QuoteCurrency)))
                throw new MarketDataException("fx_convert_input", "Every FX leg requires baseCurrency and quoteCurrency.");
            selectedLegs = [.. body.Legs.Select(l => new FxTableLeg(currency(l.BaseCurrency), currency(l.QuoteCurrency), l.Inverse))];
        }
        else if (srcCurrency == dstCurrency)
        {
            selectedLegs = [];
        }
        else if (suggested.Length == 1 && body.UseUniqueSuggestedPath)
        {
            selectedLegs = suggested[0].Legs;
        }
        else
        {
            return new
            {
                status = suggested.Length == 0 ? "no_path" : "path_selection_required",
                tableId = table.TableId,
                revision = table.Revision,
                sourceCurrency = body.SourceCurrency,
                targetCurrency = body.TargetCurrency,
                valueDate = body.ValueDate,
                suggestedPaths = suggested.Select(p => new
                {
                    legs = p.Legs.Select(l => new { baseCurrency = l.BaseCurrency.Code, quoteCurrency = l.QuoteCurrency.Code, inverse = l.Inverse })
                })
            };
        }

        var (factor, quotes) = table.Rate(srcCurrency, dstCurrency, selectedLegs, valueDate);
        var legReceipt = quotes.Select((q, i) => new
        {
            baseCurrency = q.BaseCurrency.Code,
            quoteCurrency = q.QuoteCurrency.Code,
            inverse = selectedLegs[i].Inverse,
            valueDate = q.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            rateNumerator = q.Rate.Numerator.ToString(CultureInfo.InvariantCulture),
            rateDenominator = q.Rate.Denominator.ToString(CultureInfo.InvariantCulture),
            rateDecimal = FormatRatio(q.Rate),
            interpolationPolicy = q.InterpolationPolicy,
            extrapolationPolicy = q.ExtrapolationPolicy
        }).ToArray();

        if (policy is not null)
        {
            var sourceMoney = ParseMoney(body.Amount, srcCurrency, "fx_convert_input", "amount");
            var converted = table.ConvertMoney(sourceMoney, dstCurrency, selectedLegs, valueDate, policy);
            return new
            {
                status = "converted",
                mode = "money",
                numericalPolicy = policy,
                tableId = table.TableId,
                revision = table.Revision,
                code = table.Code,
                valueDate = body.ValueDate,
                sourceAmount = sourceMoney.ToExactString(),
                sourceCurrency = body.SourceCurrency,
                targetAmount = converted.ToExactString(),
                targetNumerator = converted.Numerator,
                targetDenominator = converted.Denominator,
                targetCurrency = body.TargetCurrency,
                factorNumerator = factor.Numerator.ToString(CultureInfo.InvariantCulture),
                factorDenominator = factor.Denominator.ToString(CultureInfo.InvariantCulture),
                factorDecimal = FormatRatio(factor),
                legs = legReceipt
            };
        }

        if (string.IsNullOrWhiteSpace(body.SourceQuantity) || string.IsNullOrWhiteSpace(body.TargetQuantity))
            throw new MarketDataException("fx_convert_input", "Supply sourceQuantity and targetQuantity for unit price conversion.");
        var srcMult = ParseDecimal(body.SourceMultiplier, "fx_convert_input", "sourceMultiplier");
        var dstMult = ParseDecimal(body.TargetMultiplier, "fx_convert_input", "targetMultiplier");
        var srcUnit = new PriceUnit(srcCurrency, new(refRev, body.SourceQuantity), srcMult);
        var dstUnit = new PriceUnit(dstCurrency, new(refRev, body.TargetQuantity), dstMult);
        var sourcePrice = ParseUnitPrice(body.Price, srcUnit, "fx_convert_input", "price");
        var converter = await UnitOperations.ReadConverter(connection, refRev, ct);
        var convertedPrice = table.ConvertPrice(sourcePrice, dstUnit, selectedLegs, valueDate, converter);
        return new
        {
            status = "converted",
            mode = "price",
            tableId = table.TableId,
            revision = table.Revision,
            code = table.Code,
            valueDate = body.ValueDate,
            sourcePrice = sourcePrice.ToExactString(),
            sourceCurrency = body.SourceCurrency,
            sourceQuantity = body.SourceQuantity,
            sourceMultiplier = srcMult.ToString(),
            targetPrice = convertedPrice.ToExactString(),
            targetNumerator = convertedPrice.Numerator,
            targetDenominator = convertedPrice.Denominator,
            targetCurrency = body.TargetCurrency,
            targetQuantity = body.TargetQuantity,
            targetMultiplier = dstMult.ToString(),
            factorNumerator = factor.Numerator.ToString(CultureInfo.InvariantCulture),
            factorDenominator = factor.Denominator.ToString(CultureInfo.InvariantCulture),
            factorDecimal = FormatRatio(factor),
            legs = legReceipt
        };
    }

    private async Task<object> SuggestTablePaths(NpgsqlConnection connection, ScheduleContext? sessionContext, InputFrame? selectedFrame, FxTablePathsRequest body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.ReportingCurrency))
            throw new MarketDataException("fx_path", "Supply reportingCurrency.");
        var (_, table) = await CalculatorTable(connection, sessionContext, selectedFrame, body, ct);
        var refRev = table.ReferenceRevision;
        var currency = await TableCurrencies(connection, table, ct);
        var target = currency(body.ReportingCurrency);
        var sources = !body.SourceCurrencies.IsDefaultOrEmpty
            ? body.SourceCurrencies.Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, body.ReportingCurrency, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray()
            : table.Pairs.SelectMany(p => new[] { p.Base.Code, p.Quote.Code }).Where(c => !string.Equals(c, body.ReportingCurrency, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        var pathsByCurrency = sources.Select(code =>
        {
            var suggested = table.SuggestPaths(currency(code), target);
            return new
            {
                currencyCode = code,
                suggestedPaths = suggested.Select(p => new
                {
                    legs = p.Legs.Select(l => new { baseCurrency = l.BaseCurrency.Code, quoteCurrency = l.QuoteCurrency.Code, inverse = l.Inverse })
                })
            };
        }).ToArray();
        return new
        {
            tableId = table.TableId,
            revision = table.Revision,
            referenceRevision = refRev,
            reportingCurrency = body.ReportingCurrency,
            pathsByCurrency
        };
    }

    private async Task<object> RecordFixing(NpgsqlConnection connection, RecordFxFixingRequest body, CancellationToken ct) =>
        await LifecycleNative.Read(connection, "SELECT security.record_fx_fixing($1,$2::jsonb)", ct, Catalog, Body(body));

    private async Task<object> SetCurrencyDiscountDefault(NpgsqlConnection connection, SetCurrencyDiscountDefaultRequest body, CancellationToken ct) =>
        await LifecycleNative.Read(connection, "SELECT security.set_currency_discount_default($1,$2::jsonb)", ct, Catalog, Body(body));

    private async Task<object> ProjectDatedCash(NpgsqlConnection connection, ScheduleContext? sessionContext, InputFrame? selectedFrame, FxDatedCashRequest body, CancellationToken ct)
    {
        if (body.Items.IsDefaultOrEmpty || body.Items.Length > 2048 || string.IsNullOrWhiteSpace(body.ReportingCurrency))
            throw new MarketDataException("fx_dated_cash_input", "Supply a reporting currency and between 1 and 2,048 dated cash items.");
        var policy = FxReportingNumerics.Select(body.NumericalPolicy);
        var (ctx, table) = await CalculatorTable(connection, sessionContext, selectedFrame, body, ct);
        var refRev = table.ReferenceRevision;
        var knownAt = SchedulePreview.ParseAt(ctx.KnownAt);
        if (table.KnownAt > knownAt)
            throw new MarketDataException("fx_bundle_knowledge", "The selected FX table revision is not known at the reporting knowledge cutoff.");
        var currency = await TableCurrencies(connection, table, ct);
        var reportingCurrency = currency(body.ReportingCurrency);

        var pathDict = new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>>();
        if (!body.Paths.IsDefault)
        {
            foreach (var p in body.Paths)
            {
                if (p is null || p.Legs.IsDefaultOrEmpty || p.Legs.Any(l => l is null || string.IsNullOrWhiteSpace(l.BaseCurrency) || string.IsNullOrWhiteSpace(l.QuoteCurrency)))
                    throw new MarketDataException("fx_reporting_selection", "Every FX path requires a currency and explicit ordered legs.");
                if (p.Currency.Revision != refRev)
                    throw new MarketDataException("fx_reporting_selection", "Every FX path currency must match the table reference revision.");
                if (!pathDict.TryAdd(currency(p.Currency.Code), [.. p.Legs.Select(l => new FxTableLeg(currency(l.BaseCurrency), currency(l.QuoteCurrency), l.Inverse))]))
                    throw new MarketDataException("fx_reporting_selection", $"Duplicate FX path supplied for currency '{p.Currency.Code}'.");
            }
        }

        var results = new List<object>(body.Items.Length);
        var forwardTotals = new List<ExactMoney>();
        var spotTotals = new List<ExactMoney>();
        string? totalError = null;
        foreach (var item in body.Items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.CurrencyCode))
                throw new MarketDataException("fx_dated_cash_input", "Every dated cash item requires an id, currencyCode, amount and paymentDate.");
            var paymentDate = ParseIsoDate(item.PaymentDate, "fx_dated_cash_input", "paymentDate");
            var nativeAmount = ParseMoney(item.Amount, currency(item.CurrencyCode), "fx_dated_cash_input", "amount");
            if (nativeAmount.Currency == reportingCurrency)
            {
                var translated = FxReportingNumerics.Translate(nativeAmount, reportingCurrency, new(1, 1), policy);
                forwardTotals.Add(translated);
                spotTotals.Add(translated);
                results.Add(new
                {
                    id = item.Id,
                    paymentDate = item.PaymentDate,
                    nativeAmount = nativeAmount.ToExactString(),
                    nativeCurrency = item.CurrencyCode,
                    forwardNominalAmount = translated.ToExactString(),
                    spotCurrentAmount = translated.ToExactString(),
                    reportingCurrency = body.ReportingCurrency,
                    forwardRate = "1",
                    spotRate = "1",
                    unavailableReason = (string?)null
                });
                continue;
            }
            if (!pathDict.TryGetValue(nativeAmount.Currency, out var legs))
            {
                var reason = $"No explicit FX path selected from '{item.CurrencyCode}' to '{body.ReportingCurrency}'.";
                totalError ??= reason;
                results.Add(new
                {
                    id = item.Id, paymentDate = item.PaymentDate,
                    nativeAmount = nativeAmount.ToExactString(), nativeCurrency = item.CurrencyCode,
                    forwardNominalAmount = (string?)null, spotCurrentAmount = (string?)null,
                    reportingCurrency = body.ReportingCurrency, forwardRate = (string?)null, spotRate = (string?)null,
                    unavailableReason = reason
                });
                continue;
            }
            try
            {
                var (spotFactor, _) = table.SpotRate(nativeAmount.Currency, reportingCurrency, legs);
                var (forwardFactor, _) = table.Rate(nativeAmount.Currency, reportingCurrency, legs, paymentDate);
                var forwardNominal = FxReportingNumerics.Translate(nativeAmount, reportingCurrency, forwardFactor, policy);
                var spotCurrent = FxReportingNumerics.Translate(nativeAmount, reportingCurrency, spotFactor, policy);
                forwardTotals.Add(forwardNominal);
                spotTotals.Add(spotCurrent);
                results.Add(new
                {
                    id = item.Id,
                    paymentDate = item.PaymentDate,
                    nativeAmount = nativeAmount.ToExactString(),
                    nativeCurrency = item.CurrencyCode,
                    forwardNominalAmount = forwardNominal.ToExactString(),
                    spotCurrentAmount = spotCurrent.ToExactString(),
                    reportingCurrency = body.ReportingCurrency,
                    forwardRate = FormatRatio(forwardFactor),
                    spotRate = FormatRatio(spotFactor),
                    unavailableReason = (string?)null
                });
            }
            catch (MarketDataException error)
            {
                totalError ??= error.Message;
                results.Add(new
                {
                    id = item.Id, paymentDate = item.PaymentDate,
                    nativeAmount = nativeAmount.ToExactString(), nativeCurrency = item.CurrencyCode,
                    forwardNominalAmount = (string?)null, spotCurrentAmount = (string?)null,
                    reportingCurrency = body.ReportingCurrency, forwardRate = (string?)null, spotRate = (string?)null,
                    unavailableReason = error.Message
                });
            }
        }

        return new
        {
            tableId = table.TableId,
            revision = table.Revision,
            code = table.Code,
            spotDate = table.SpotDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            reportingCurrency = body.ReportingCurrency,
            numericalPolicy = policy,
            totalError,
            totalForwardNominal = totalError is null ? FxReportingNumerics.Sum(forwardTotals, reportingCurrency, policy).ToExactString() : null,
            totalSpotCurrent = totalError is null ? FxReportingNumerics.Sum(spotTotals, reportingCurrency, policy).ToExactString() : null,
            items = results
        };
    }

    internal async Task<object> ConvertBlotterRows(NpgsqlConnection connection, PreviewData data, InputFrame frame,
        ScheduleContext context, List<JsonObject> rows, FxReportingSelection selection, CancellationToken ct)
    {
        selection.Require();
        var knownAt = SchedulePreview.ParseAt(context.KnownAt);
        var ccyLabel = data.References.GetValueOrDefault("currencies", [])
            .FirstOrDefault(c => c.Text("code") == selection.Currency.Code) is { ValueKind: JsonValueKind.Object } ccyRow
            ? ccyRow.Text("display_code")
            : selection.Currency.Code;

        // A present value converts with the endpoint rate of the discount timing its own valuation states, or states why
        // it cannot. Execution P&L is no present value and converts with the rate at the instant.
        var pvUses = new Dictionary<JsonObject, FxPnlRateUse>(ReferenceEqualityComparer.Instance);
        var refused = new Dictionary<JsonObject, MarketDataException>(ReferenceEqualityComparer.Instance);
        var queries = new List<FxPnlRateQuery>();
        foreach (var row in rows)
        {
            if (row["unavailableReason"] is not null) continue;
            if (row["currencyReference"]?.Deserialize<ReferenceKey>(TradingBlotter.Json) is not {} ccy) continue;
            if (row["presentValue"] is not null)
            {
                try
                {
                    pvUses[row] = FxReportingStore.EndpointUse(selection, TradingBlotter.StatedDiscountTiming(row), ccy);
                    queries.Add(new(ccy, frame.At, knownAt, pvUses[row]));
                }
                catch (MarketDataException error) when (error.Code == "fx_value_timing") { refused[row] = error; }
            }
            if (row["executionPnl"] is not null) queries.Add(new(ccy, frame.At, knownAt, FxPnlRateUse.Endpoint));
        }

        var prepared = await new FxReportingStore(database).Prepare(connection, selection, [..queries.Distinct()], new(frame.At, knownAt), ct);
        var pvValues = new List<ExactMoney>();
        var pnlValues = new List<ExactMoney>();
        string? pvError = null;
        string? pnlError = null;
        var hasUnvalued = false;

        foreach (var row in rows)
        {
            if (row["unavailableReason"] is not null) { hasUnvalued = true; continue; }
            if (row["currencyReference"]?.Deserialize<ReferenceKey>(TradingBlotter.Json) is not {} ccy) continue;
            var rateUse = FxPnlRateUse.Endpoint;
            try
            {
                if (row["presentValue"]?.GetValue<string>() is {} pvText)
                {
                    try
                    {
                        if (refused.TryGetValue(row, out var refusal)) throw refusal;
                        rateUse = pvUses[row];
                        var convertedPv = prepared.Market.Convert(ExactMoney.Parse(pvText, ccy), frame.At, knownAt, rateUse);
                        pvValues.Add(convertedPv);
                        row["reportingPresentValue"] = convertedPv.ToExactString();
                    }
                    catch (MarketDataException error)
                    {
                        row["reportingUnavailableReason"] = error.Message;
                        pvError ??= error.Message;
                    }
                }
                if (row["executionPnl"]?.GetValue<string>() is {} pnlText)
                {
                    var convertedPnl = prepared.Market.Convert(ExactMoney.Parse(pnlText, ccy), frame.At, knownAt, FxPnlRateUse.Endpoint);
                    pnlValues.Add(convertedPnl);
                    row["reportingExecutionPnl"] = convertedPnl.ToExactString();
                }
                row["reportingCurrency"] = ccyLabel;
                if (row["reportingUnavailableReason"] is not null) continue;
                if (ccy == selection.Currency)
                    row["reportingFxRate"] = "1";
                else if (prepared.Market.Rates.TryGetValue(new(ccy, frame.At, knownAt, rateUse), out var r))
                    row["reportingFxRate"] = FormatRatio(r.Factor);
            }
            catch (MarketDataException error)
            {
                row["reportingUnavailableReason"] = error.Message;
                pvError ??= error.Message;
                pnlError ??= error.Message;
            }
        }

        return new
        {
            currency = selection.Currency,
            currencyLabel = ccyLabel,
            numericalPolicy = selection.NumericalPolicy,
            hasUnvaluedPositions = hasUnvalued,
            presentValue = pvError is null && !hasUnvalued ? FxReportingNumerics.Sum(pvValues, selection.Currency, selection.NumericalPolicy).ToExactString() : null,
            presentValueError = pvError ?? (hasUnvalued ? "Contains unvalued positions." : null),
            executionPnl = pnlError is null && !hasUnvalued ? FxReportingNumerics.Sum(pnlValues, selection.Currency, selection.NumericalPolicy).ToExactString() : null,
            executionPnlError = pnlError ?? (hasUnvalued ? "Contains unvalued positions." : null),
            diagnostics = prepared.Diagnostics,
            rates = prepared.Market.Rates.Select(r => new
            {
                sourceCurrency = r.Key.Currency.Code,
                targetCurrency = selection.Currency.Code,
                use = r.Key.Use == FxPnlRateUse.DatedEndpoint ? "dated_endpoint" : "endpoint",
                factorDecimal = FormatRatio(r.Value.Factor),
                numerator = r.Value.Factor.Numerator.ToString(CultureInfo.InvariantCulture),
                denominator = r.Value.Factor.Denominator.ToString(CultureInfo.InvariantCulture)
            })
        };
    }
}
