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
    string? Price = null,
    string? SourceQuantity = null,
    string? SourceMultiplier = null,
    string? TargetQuantity = null,
    string? TargetMultiplier = null,
    ImmutableArray<FxTableLegSelection> Legs = default,
    bool UseUniqueSuggestedPath = false,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null);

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
    string? NumericalPolicy = null,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTablePathsRequest(
    Guid TableId,
    int Revision,
    string ReportingCurrency,
    ImmutableArray<string> SourceCurrencies = default,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? KnowledgeMode = null);

internal sealed class FxWorkspaceStore(PreviewDatabase database)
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

        routes.MapGet("/workspace", (Func<HttpContext, Task<IResult>>)(http => locked(http, async session =>
        {
            var q = http.Request.Query;
            if (q.Keys.Any(k => k is not ("snapshotId" or "effectiveOn" or "knownAt" or "knowledgeMode")))
                throw new MarketDataException("fx_workspace_query", "Unsupported query parameter on FX workspace read.");
            var snapshotId = ContextVersions.SnapshotId(q);
            var effectiveOn = q["effectiveOn"].FirstOrDefault();
            var knownAt = q["knownAt"].FirstOrDefault();
            var knowledgeMode = q["knowledgeMode"].FirstOrDefault();
            var selectedFrame = snapshotId is {} id ? frame(session, id) : null;
            var result = await database.WithIdentity(profile(session), "ReadMarketData",
                (c, ct) => store.ReadWorkspace(c, selectedFrame, effectiveOn, knownAt, knowledgeMode, ct), http.RequestAborted);
            return Results.Ok(result);
        })));

        void Post<TRequest>(string route, string permission, Func<NpgsqlConnection, TRequest, CancellationToken, Task<object>> action, bool isWrite = false)
            where TRequest : class
        {
            Task<IResult> Handle(HttpContext http) => locked(http, async session =>
            {
                var body = await http.Request.ReadFromJsonAsync<TRequest>(Json, http.RequestAborted)
                    ?? throw new JsonException("Supply the FX request payload.");
                if (isWrite) http.Items["fx_write_attempted"] = true;
                var result = await database.WithIdentity(profile(session), permission, (c, ct) => action(c, body, ct), http.RequestAborted);
                return Results.Ok(result);
            });
            routes.MapPost(route, (Func<HttpContext, Task<IResult>>)Handle);
        }

        Post<SaveFxTableRequest>("/tables/save", "WriteMarketDefinitions", store.SaveTable, isWrite: true);
        Post<FxConvertRequest>("/tables/convert", "ReadMarketData", store.Convert);
        Post<FxTablePathsRequest>("/tables/paths", "ReadMarketData", store.SuggestTablePaths);
        Post<RecordFxFixingRequest>("/fixings/record", "ImportObservations", store.RecordFixing, isWrite: true);
        Post<SetCurrencyDiscountDefaultRequest>("/currency-discount-defaults", "SealMarketDefinitions", store.SetCurrencyDiscountDefault, isWrite: true);
        Post<FxDatedCashRequest>("/dated-cash", "ReadMarketData", store.ProjectDatedCash);
    }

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
        _ => "The FX operation was refused by the market data and authority rules."
    };

    private static string FormatRatio(SignedRatio r) => r.Format(12, MidpointRounding.ToEven);

    internal static async Task<ImmutableArray<JsonElement>> ReadRawTables(NpgsqlConnection connection, Guid catalogId, Guid contextId, CancellationToken ct)
    {
        var raw = await LifecycleNative.Read(connection, "SELECT security.read_fx_tables($1,$2)", ct, catalogId, contextId);
        return raw.ValueKind == JsonValueKind.Array ? [.. raw.EnumerateArray().Select(e => e.Clone())] : [];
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

    private async Task<ScheduleContext> ResolveContext(NpgsqlConnection connection, string? effectiveOn, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        var day = string.IsNullOrWhiteSpace(effectiveOn)
            ? DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : effectiveOn;
        var mode = string.IsNullOrWhiteSpace(knowledgeMode) ? "current" : knowledgeMode;
        return (await new KnowledgeResolver(Catalog).Source(connection, new(day, knownAt, mode), ct)).Context;
    }

    private async Task<object> ReadWorkspace(NpgsqlConnection connection, InputFrame? selectedFrame,
        string? effectiveOn, string? knownAt, string? knowledgeMode, CancellationToken ct)
    {
        var resolvedDay = string.IsNullOrWhiteSpace(effectiveOn) && selectedFrame is not null
            ? DateOnly.FromDateTime(selectedFrame.At.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : effectiveOn;
        var ctx = await ResolveContext(connection, resolvedDay, knownAt, knowledgeMode, ct);
        await PinnedContext.BindExact(connection, Catalog, ctx, ct);
        var contextId = ctx.ContextId!.Value;
        var resolvedKnownAt = SchedulePreview.ParseAt(ctx.KnownAt);
        var asOf = selectedFrame is not null && selectedFrame.At <= resolvedKnownAt ? selectedFrame.At : resolvedKnownAt;

        if (selectedFrame is not null)
        {
            selectedFrame = selectedFrame with { ContextId = contextId };
            if (selectedFrame.RequiresPartsHydration)
                selectedFrame = await MarketCloses.Hydrate(connection, Catalog, selectedFrame, ct);
        }
        var data = selectedFrame is not null
            ? await MarketInputSelection.Root(database, connection, selectedFrame, ct)
            : await database.Read(connection, ct, observationIds: [], includeCalendarDays: false);

        var tables = await ReadRawTables(connection, Catalog, contextId, ct);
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

        bool canWriteTables = await HasMarketPermission(connection, "WriteMarketDefinitions", ct);
        bool canImportFixings = await HasMarketPermission(connection, "ImportObservations", ct);
        bool canSealDefaults = await HasMarketPermission(connection, "SealMarketDefinitions", ct);

        return new
        {
            context = ctx,
            referenceRevision = data.ReferenceRevision,
            definitionRevision = data.DefinitionRevision,
            currencies,
            quantities,
            rateCurves,
            fxTables = tables,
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

    private async Task<object> Convert(NpgsqlConnection connection, FxConvertRequest body, CancellationToken ct)
    {
        var valueDate = ParseIsoDate(body.ValueDate, "fx_convert_input", "valueDate");
        if (string.IsNullOrWhiteSpace(body.SourceCurrency) || string.IsNullOrWhiteSpace(body.TargetCurrency))
            throw new MarketDataException("fx_convert_input", "Supply sourceCurrency and targetCurrency.");
        var hasAmount = !string.IsNullOrWhiteSpace(body.Amount);
        var hasPrice = !string.IsNullOrWhiteSpace(body.Price);
        if (hasAmount == hasPrice)
            throw new MarketDataException("fx_convert_input", "Supply either a money amount or a unit price to convert.");

        var ctx = await ResolveContext(connection, body.EffectiveOn, body.KnownAt, body.KnowledgeMode, ct);
        await PinnedContext.BindExact(connection, Catalog, ctx, ct);
        var rawTables = await ReadRawTables(connection, Catalog, ctx.ContextId!.Value, ct);
        var raw = rawTables.FirstOrDefault(r => r.Id("tableId") == body.TableId && r.GetProperty("revision").GetInt32() == body.Revision);
        if (raw.ValueKind == JsonValueKind.Undefined)
            throw new MarketDataException("fx_bundle_missing", "The selected FX table revision is unavailable in this context.");
        var table = ParseObservedTable(Catalog, raw);
        var refRev = table.ReferenceRevision;
        var srcCurrency = new ReferenceKey(refRev, body.SourceCurrency);
        var dstCurrency = new ReferenceKey(refRev, body.TargetCurrency);

        var suggested = table.SuggestPaths(srcCurrency, dstCurrency);
        ImmutableArray<FxTableLeg> selectedLegs;
        if (!body.Legs.IsDefaultOrEmpty)
        {
            if (body.Legs.Any(l => l is null || string.IsNullOrWhiteSpace(l.BaseCurrency) || string.IsNullOrWhiteSpace(l.QuoteCurrency)))
                throw new MarketDataException("fx_convert_input", "Every FX leg requires baseCurrency and quoteCurrency.");
            selectedLegs = [.. body.Legs.Select(l => new FxTableLeg(new(refRev, l.BaseCurrency), new(refRev, l.QuoteCurrency), l.Inverse))];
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

        if (hasAmount)
        {
            var sourceMoney = ParseMoney(body.Amount, srcCurrency, "fx_convert_input", "amount");
            var converted = table.ConvertMoney(sourceMoney, dstCurrency, selectedLegs, valueDate, FxReportingNumerics.Policy);
            return new
            {
                status = "converted",
                mode = "money",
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
        var srcMult = ParseDecimal(string.IsNullOrWhiteSpace(body.SourceMultiplier) ? "1" : body.SourceMultiplier, "fx_convert_input", "sourceMultiplier");
        var dstMult = ParseDecimal(string.IsNullOrWhiteSpace(body.TargetMultiplier) ? "1" : body.TargetMultiplier, "fx_convert_input", "targetMultiplier");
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

    private async Task<object> SuggestTablePaths(NpgsqlConnection connection, FxTablePathsRequest body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.ReportingCurrency))
            throw new MarketDataException("fx_path", "Supply reportingCurrency.");
        var ctx = await ResolveContext(connection, body.EffectiveOn, body.KnownAt, body.KnowledgeMode, ct);
        await PinnedContext.BindExact(connection, Catalog, ctx, ct);
        var rawTables = await ReadRawTables(connection, Catalog, ctx.ContextId!.Value, ct);
        var raw = rawTables.FirstOrDefault(r => r.Id("tableId") == body.TableId && r.GetProperty("revision").GetInt32() == body.Revision);
        if (raw.ValueKind == JsonValueKind.Undefined)
            throw new MarketDataException("fx_bundle_missing", "The selected FX table revision is unavailable in this context.");
        var table = ParseObservedTable(Catalog, raw);
        var refRev = table.ReferenceRevision;
        var target = new ReferenceKey(refRev, body.ReportingCurrency);
        var sources = !body.SourceCurrencies.IsDefaultOrEmpty
            ? body.SourceCurrencies.Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, body.ReportingCurrency, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray()
            : table.Pairs.SelectMany(p => new[] { p.Base.Code, p.Quote.Code }).Where(c => !string.Equals(c, body.ReportingCurrency, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        var pathsByCurrency = sources.Select(code =>
        {
            var suggested = table.SuggestPaths(new(refRev, code), target);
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

    private async Task<object> ProjectDatedCash(NpgsqlConnection connection, FxDatedCashRequest body, CancellationToken ct)
    {
        if (body.Items.IsDefaultOrEmpty || body.Items.Length > 2048 || string.IsNullOrWhiteSpace(body.ReportingCurrency))
            throw new MarketDataException("fx_dated_cash_input", "Supply a reporting currency and between 1 and 2,048 dated cash items.");
        var ctx = await ResolveContext(connection, body.EffectiveOn, body.KnownAt, body.KnowledgeMode, ct);
        await PinnedContext.BindExact(connection, Catalog, ctx, ct);
        var rawTables = await ReadRawTables(connection, Catalog, ctx.ContextId!.Value, ct);
        var raw = rawTables.FirstOrDefault(r => r.Id("tableId") == body.TableId && r.GetProperty("revision").GetInt32() == body.Revision);
        if (raw.ValueKind == JsonValueKind.Undefined)
            throw new MarketDataException("fx_bundle_missing", "The selected FX table revision is unavailable in this context.");
        var table = ParseObservedTable(Catalog, raw);
        var refRev = table.ReferenceRevision;
        var reportingCurrency = new ReferenceKey(refRev, body.ReportingCurrency);
        var knownAt = SchedulePreview.ParseAt(ctx.KnownAt);
        if (table.KnownAt > knownAt)
            throw new MarketDataException("fx_bundle_knowledge", "The selected FX table revision is not known at the reporting knowledge cutoff.");
        var policy = string.IsNullOrWhiteSpace(body.NumericalPolicy) ? FxReportingNumerics.Policy : body.NumericalPolicy;

        var pathDict = new Dictionary<ReferenceKey, ImmutableArray<FxTableLeg>>();
        if (!body.Paths.IsDefault)
        {
            foreach (var p in body.Paths)
            {
                if (p is null || p.Legs.IsDefaultOrEmpty || p.Legs.Any(l => l is null || string.IsNullOrWhiteSpace(l.BaseCurrency) || string.IsNullOrWhiteSpace(l.QuoteCurrency)))
                    throw new MarketDataException("fx_reporting_selection", "Every FX path requires a currency and explicit ordered legs.");
                if (p.Currency.Revision != refRev)
                    throw new MarketDataException("fx_reporting_selection", "Every FX path currency must match the table reference revision.");
                if (!pathDict.TryAdd(p.Currency, [.. p.Legs.Select(l => new FxTableLeg(new(refRev, l.BaseCurrency), new(refRev, l.QuoteCurrency), l.Inverse))]))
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
            var nativeAmount = ParseMoney(item.Amount, new(refRev, item.CurrencyCode), "fx_dated_cash_input", "amount");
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

        var queries = new List<FxPnlRateQuery>();
        foreach (var row in rows)
        {
            if (row["unavailableReason"] is not null) continue;
            if (row["currencyReference"]?.Deserialize<ReferenceKey>(TradingBlotter.Json) is not {} ccy) continue;
            queries.Add(new(ccy, frame.At, knownAt, FxPnlRateUse.Endpoint));
        }

        var prepared = await new FxReportingStore(database).Prepare(connection, selection, queries, ct);
        var pvValues = new List<ExactMoney>();
        var pnlValues = new List<ExactMoney>();
        string? pvError = null;
        string? pnlError = null;
        var hasUnvalued = false;

        foreach (var row in rows)
        {
            if (row["unavailableReason"] is not null) { hasUnvalued = true; continue; }
            if (row["currencyReference"]?.Deserialize<ReferenceKey>(TradingBlotter.Json) is not {} ccy) continue;
            try
            {
                if (row["presentValue"]?.GetValue<string>() is {} pvText)
                {
                    var convertedPv = prepared.Market.Convert(ExactMoney.Parse(pvText, ccy), frame.At, knownAt, FxPnlRateUse.Endpoint);
                    pvValues.Add(convertedPv);
                    row["reportingPresentValue"] = convertedPv.ToExactString();
                }
                if (row["executionPnl"]?.GetValue<string>() is {} pnlText)
                {
                    var convertedPnl = prepared.Market.Convert(ExactMoney.Parse(pnlText, ccy), frame.At, knownAt, FxPnlRateUse.Endpoint);
                    pnlValues.Add(convertedPnl);
                    row["reportingExecutionPnl"] = convertedPnl.ToExactString();
                }
                row["reportingCurrency"] = ccyLabel;
                if (ccy == selection.Currency)
                    row["reportingFxRate"] = "1";
                else if (prepared.Market.Rates.TryGetValue(new(ccy, frame.At, knownAt, FxPnlRateUse.Endpoint), out var r))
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
                factorDecimal = FormatRatio(r.Value.Factor),
                numerator = r.Value.Factor.Numerator.ToString(CultureInfo.InvariantCulture),
                denominator = r.Value.Factor.Denominator.ToString(CultureInfo.InvariantCulture)
            })
        };
    }
}
