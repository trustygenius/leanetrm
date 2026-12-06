using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Physical;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelDirectoryRequest(
    [property: JsonRequired] FacilityQuantityContext Context,
    string? Search = null,
    string? TransportMode = null,
    string? Stage = null,
    int Page = 1,
    int PageSize = 50);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelReadRequest(
    [property: JsonRequired] FacilityQuantityContext Context,
    Guid ParcelId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelWriteRequest(
    [property: JsonRequired] FacilityQuantityContext Context,
    [property: JsonRequired] string OwnerId,
    Guid OperationId,
    [property: JsonRequired] string EffectiveAt,
    [property: JsonRequired] JsonElement Command);

internal sealed record CrudeParcelAdmission(Guid Catalog, bool Writing, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(connection, "SELECT security.require_crude_parcel_commit($1,$2,$3)", Catalog, Writing, Until);
        await q.ExecuteNonQueryAsync(ct);
    }
}

// Physical crude & liquids parcel store backed by migration 0485.
// All totals, discrepancies, API MPMS 11.1 conversions, conservation checks
// and DeliveryBehavior assessments are executed in managed backend code.
public sealed class CrudeParcelStore(PreviewDatabase database)
{
    public const string Profile = CrudeParcelLedger.Implementation;
    private Guid Catalog => database.Manifest.CatalogId;
    private readonly OperationalBusinessContext contexts = new(database);

    private Task<JsonElement> Native(NpgsqlConnection c, string sql, CancellationToken ct, params object[] args) =>
        LifecycleNative.Read(c, sql, ct, args);

    private async Task<DateTimeOffset> Capture(NpgsqlConnection c, bool writing, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_parcel_authority($1,$2)", Catalog, writing);
        var until = new DateTimeOffset((DateTime)(await q.ExecuteScalarAsync(ct))!);
        database.RegisterCommitAdmission(c, new CrudeParcelAdmission(Catalog, writing, until));
        return until;
    }

    private async Task<string> Owner(NpgsqlConnection c, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_parcel_owner($1)", Catalog);
        return (string)(await q.ExecuteScalarAsync(ct))!;
    }

    private async Task RequireOwner(NpgsqlConnection c, string expected, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expected) || expected != await Owner(c, ct))
            throw new MarketDataException("crude_parcel_owner_changed",
                "Return to the original account before submitting or reconciling this parcel operation.");
    }

    private async Task<(ScheduleContext Context, DateTimeOffset At, bool Working)> Bind(
        NpgsqlConnection c, FacilityQuantityContext request, ScheduleContext? selected, CancellationToken ct)
    {
        var scope = await contexts.Resolve(c, request, selected, "crude_parcel_context", ct);
        await contexts.BindResolved(c, scope, ct);
        return scope;
    }

    public async Task<object> Directory(
        NpgsqlConnection c, CrudeParcelDirectoryRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.Page is < 1 or > 10000 || request.PageSize is < 1 or > 200)
            throw CrudeParcelCommands.Invalid("Choose a valid parcel directory page and filter.");
        if (request.Search is not null && (request.Search.Length > 200 || request.Search.Contains('\0')))
            throw CrudeParcelCommands.Invalid("Search text cannot exceed 200 characters.");
        if (request.TransportMode is not null) _ = CrudeParcelLedger.ParseTransportMode(request.TransportMode);
        if (request.Stage is not null) _ = CrudeParcelLedger.ParseStage(request.Stage);

        await Capture(c, false, ct);
        var scope = await Bind(c, request.Context, selected, ct);
        var directory = await Native(c, "SELECT security.crude_parcel_directory($1,$2,$3,$4,$5,$6)::text", ct,
            Catalog, (object?)request.Search ?? DBNull.Value, (object?)request.TransportMode ?? DBNull.Value,
            (object?)request.Stage ?? DBNull.Value, request.Page, request.PageSize);
        var choices = await Native(c, "SELECT security.crude_parcel_choices($1)::text", ct, Catalog);
        var canWrite = scope.Working && await PreviewDatabase.HasPermission(c, "AmendTrade", ct);

        return new
        {
            profile = Profile,
            ownerId = await Owner(c, ct),
            context = scope.Context,
            at = scope.At,
            historical = !scope.Working,
            canWrite,
            totalCount = directory.GetProperty("totalCount").GetInt32(),
            page = directory.GetProperty("page").GetInt32(),
            pageSize = directory.GetProperty("pageSize").GetInt32(),
            hasMore = directory.GetProperty("hasMore").GetBoolean(),
            parcels = directory.GetProperty("parcels"),
            choices = new
            {
                legalEntities = choices.GetProperty("legalEntities"),
                deliveryPoints = choices.GetProperty("deliveryPoints")
            }
        };
    }

    public async Task<object> Read(
        NpgsqlConnection c, CrudeParcelReadRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty)
            throw CrudeParcelCommands.Invalid("Select an exact physical crude parcel.");
        await Capture(c, false, ct);
        var scope = await Bind(c, request.Context, selected, ct);
        var facts = await Native(c, "SELECT security.read_crude_parcel($1,$2)::text", ct, Catalog, request.ParcelId);
        RequireSource(facts, scope.Context, scope.At, request.ParcelId);
        var choices = await Native(c, "SELECT security.crude_parcel_choices($1)::text", ct, Catalog);
        var canWrite = scope.Working && !facts.GetProperty("hasFutureHeads").GetBoolean() &&
                       await PreviewDatabase.HasPermission(c, "AmendTrade", ct);
        return BuildDetailView(facts, choices, await Owner(c, ct), scope.Context, scope.At, scope.Working, canWrite);
    }

    public async Task<object> Status(NpgsqlConnection c, FacilityStatusRequest request, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty)
            throw CrudeParcelCommands.Invalid("Supply a valid operation identity.");
        await Capture(c, false, ct);
        await RequireOwner(c, request.OwnerId, ct);
        var result = await Native(c, "SELECT security.crude_parcel_status($1,$2)::text", ct, Catalog, request.OperationId);
        return new
        {
            profile = Profile,
            ownerId = await Owner(c, ct),
            operationId = request.OperationId,
            found = result.GetProperty("found").GetBoolean(),
            parcelId = result.TryGetProperty("parcelId", out var pid) ? pid : (JsonElement?)null,
            kind = result.TryGetProperty("kind", out var k) ? k.GetString() : null,
            command = result.TryGetProperty("command", out var cmd) ? cmd : (JsonElement?)null,
            effectiveAt = result.TryGetProperty("effectiveAt", out var eff) ? eff.GetString() : null,
            outcome = result.TryGetProperty("outcome", out var outc) ? outc : (JsonElement?)null
        };
    }

    public Task<object> Preview(NpgsqlConnection c, CrudeParcelWriteRequest request, ScheduleContext? selected, CancellationToken ct) =>
        Write(c, request, selected, preview: true, ct);

    public Task<object> Record(NpgsqlConnection c, CrudeParcelWriteRequest request, ScheduleContext? selected, CancellationToken ct) =>
        Write(c, request, selected, preview: false, ct);

    private async Task<object> Write(
        NpgsqlConnection c, CrudeParcelWriteRequest request, ScheduleContext? selected, bool preview, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty || request.Context is null)
            throw CrudeParcelCommands.Invalid();
        if (selected is not null || request.Context.KnowledgeMode != "current" || request.Context.Retained is not null)
            throw new MarketDataException("historical_read_only", "Return to working data before recording crude parcel operations.");

        await Capture(c, true, ct);
        await RequireOwner(c, request.OwnerId, ct);
        var normalized = CrudeParcelCommands.Normalize(request.Command);
        var effectiveAt = TradingInstant.Parse(request.EffectiveAt, "crude_parcel_input");
        if (!request.EffectiveAt.EndsWith('Z'))
            throw CrudeParcelCommands.Invalid("Use an explicit UTC effective instant ending in Z.");
        if (DateOnly.FromDateTime(effectiveAt.UtcDateTime) != DateWorkspace.Date(request.Context.EffectiveOn))
            throw CrudeParcelCommands.Invalid("Effective instant must fall on the selected UTC operating date.");
        if (normalized.Kind == "measure")
        {
            var observedAt = TradingInstant.Parse(normalized.Command.Text("observedAt"), "crude_parcel_measurement");
            if (observedAt > effectiveAt)
                throw new MarketDataException("crude_parcel_measurement", "Measurement observed time cannot be after its effective time.");
        }

        var scope = await contexts.Resolve(c, request.Context, selected, "crude_parcel_context", ct);
        var contextId = scope.Context.ContextId ?? throw new MarketDataException("crude_parcel_context", "Retain the certified operating context identity.");

        JsonElement outcome;
        object? projectedDetail = null;
        if (preview)
        {
            await using var save = ScheduleStore.Command(c, "SAVEPOINT crude_parcel_preview");
            await save.ExecuteNonQueryAsync(ct);
        }
        try
        {
            var computedParam = normalized.Measurement is { } meas
                ? (object)CrudeParcelCommands.SerializeMeasurementComputation(meas).GetRawText()
                : DBNull.Value;
            object attestation = normalized.Measurement?.Method == PetroleumMeasurement.ApiMpms111Method
                ? await database.AttestCrudeMeasurement(c, Catalog, contextId, request.OperationId,
                    normalized.Command.GetRawText(), (string)computedParam, effectiveAt, ct)
                : DBNull.Value;
            var recorded = await Native(c, "SELECT security.record_crude_parcel_command($1,$2,$3,$4::jsonb,$5::jsonb,$6,$7,$8)::text",
                ct, Catalog, request.OperationId, normalized.Kind, normalized.Command.GetRawText(), computedParam, effectiveAt, contextId, attestation);
            outcome = recorded.GetProperty("outcome");

            if (outcome.GetProperty("changed").GetBoolean())
            {
                var postFacts = recorded.GetProperty("snapshot");
                var (assessed, delivery, _) = AssessManaged(postFacts, scope.At);
                if (normalized.Kind == "split" &&
                    recorded.TryGetProperty("childSnapshot", out var childFacts) &&
                    childFacts.ValueKind == JsonValueKind.Object)
                {
                    _ = AssessManaged(childFacts, scope.At);
                }
                projectedDetail = new
                {
                    balances = BalanceDto(assessed),
                    discrepancies = DiscrepancyDtos(assessed),
                    assessment = delivery,
                    stateVersion = postFacts.GetProperty("stateVersion").GetInt32()
                };
            }
        }
        finally
        {
            if (preview)
            {
                await using var restore = ScheduleStore.Command(c, "ROLLBACK TO SAVEPOINT crude_parcel_preview;RELEASE SAVEPOINT crude_parcel_preview");
                await restore.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }

        var acknowledgement = !outcome.GetProperty("changed").GetBoolean();
        return new
        {
            profile = Profile,
            ownerId = request.OwnerId,
            operationId = request.OperationId,
            kind = normalized.Kind,
            parcelId = outcome.Id("parcelId"),
            context = scope.Context,
            at = scope.At,
            effectiveAt,
            command = normalized.Command,
            computedMeasurement = normalized.Measurement is null ? null : MeasurementDto(normalized.Measurement),
            outcome,
            acknowledgement,
            preview = projectedDetail
        };
    }

    private static void RequireSource(JsonElement facts, ScheduleContext context, DateTimeOffset at, Guid parcelId)
    {
        if (facts.GetProperty("parcel").Id("id") != parcelId)
            throw new MarketDataException("crude_parcel_source", "Parcel read did not match the requested parcel identity.");
        if (facts.Id("contextId") != context.ContextId ||
            TradingInstant.Parse(facts.Text("asOf"), "crude_parcel_context") != at ||
            context.KnownAt is null ||
            TradingInstant.Parse(facts.Text("knownAt"), "crude_parcel_context") != TradingInstant.Parse(context.KnownAt, "crude_parcel_context"))
            throw new MarketDataException("crude_parcel_context", "Parcel read did not match the bound business and knowledge context.");
    }

    private static object BuildDetailView(
        JsonElement facts, JsonElement choices, string ownerId,
        ScheduleContext context, DateTimeOffset at, bool working, bool canWrite)
    {
        var (assessed, delivery, verifiedMeasurements) = AssessManaged(facts, at);
        var p = facts.GetProperty("parcel");
        var compatibleLatest = facts.GetProperty("compatibleTrades").EnumerateArray()
            .Where(t => !t.TryGetProperty("isLatest", out var latest) || latest.GetBoolean()).ToArray();
        return new
        {
            profile = Profile,
            ownerId,
            context,
            at,
            historical = !working,
            canWrite,
            stateVersion = facts.GetProperty("stateVersion").GetInt32(),
            hasFutureHeads = facts.GetProperty("hasFutureHeads").GetBoolean(),
            structuralConstraints = facts.TryGetProperty("structuralConstraints", out var sc) ? sc : (JsonElement?)null,
            parcel = p,
            assessment = delivery,
            assessmentQuantityLabel = p.Text("unitSymbol") + " · standard volume at 60°F",
            balances = BalanceDto(assessed),
            discrepancies = DiscrepancyDtos(assessed),
            stages = facts.GetProperty("stages"),
            splits = facts.GetProperty("splits"),
            children = facts.GetProperty("children"),
            measurements = verifiedMeasurements,
            activeMeasurementIds = assessed.ActiveMeasurements.Select(m => m.Id).ToArray(),
            governingSelections = facts.GetProperty("governingSelections"),
            currentGoverning = new
            {
                id = assessed.CurrentGoverning.Id,
                revision = assessed.CurrentGoverning.Revision,
                supplyBasisKind = CrudeParcelLedger.FormatGoverningBasis(assessed.CurrentGoverning.SupplyBasisKind),
                supplyMeasurementId = assessed.CurrentGoverning.SupplyMeasurementId,
                dispositionBasisKind = CrudeParcelLedger.FormatGoverningBasis(assessed.CurrentGoverning.DispositionBasisKind),
                dispositionMeasurementId = assessed.CurrentGoverning.DispositionMeasurementId
            },
            allocationPlans = facts.GetProperty("allocationPlans"),
            currentAllocationPlanId = assessed.CurrentAllocationPlan?.Id,
            currentAllocationPlanIsRelease = assessed.CurrentAllocationPlan?.IsRelease ?? false,
            choices = new
            {
                supplyTrades = compatibleLatest.Where(t => t.GetProperty("direction").GetInt32() == 1).ToArray(),
                saleTrades = compatibleLatest.Where(t => t.GetProperty("direction").GetInt32() == -1).ToArray(),
                deliveryPoints = choices.GetProperty("deliveryPoints").EnumerateArray()
                    .Where(dp => dp.Id("deliveryReferenceCatalogId") == p.Id("deliveryReferenceCatalogId") &&
                                 dp.Id("deliveryReferenceRevisionId") == p.Id("deliveryReferenceRevisionId") &&
                                 dp.Text("commodityCode") == p.Text("commodityCode") &&
                                 dp.Text("gradeCode") == p.Text("gradeCode")).ToArray(),
                activeMeasurements = assessed.ActiveMeasurements.Select(m => new
                {
                    id = m.Id,
                    role = CrudeParcelLedger.FormatMeasurementRole(m.Role),
                    ticketKey = m.TicketKey,
                    revision = m.Revision,
                    method = m.Result.Method,
                    observedAt = m.ObservedAt,
                    netStandardVolume = m.Result.NetStandardVolume.ToString()
                }).ToArray()
            }
        };
    }

    internal static (CrudeParcelAssessment Assessed, DeliveryAssessment Delivery, object[] VerifiedMeasurements) AssessManaged(JsonElement facts, DateTimeOffset asOf)
    {
        var p = facts.GetProperty("parcel");
        var refRev = new ReferenceRevision(p.Id("deliveryReferenceCatalogId"), p.Id("deliveryReferenceRevisionId"));
        ReferenceKey R(string code) => new(refRev, code);
        var qtySpec = new QuantitySpecification(R(p.Text("quantityCode")), R(p.Text("commodityCode")),
            R(p.Text("quantityBasis")), R(p.Text("quantityUnit")), R(p.Text("quantityDimension")));
        var origin = new CrudeDeliveryLocation(R(p.Text("originFacilityCode")), R(p.Text("originCustodyPointCode")));
        var destination = new CrudeDeliveryLocation(R(p.Text("destinationFacilityCode")), R(p.Text("destinationCustodyPointCode")));
        var identity = new CrudeParcelIdentity(
            p.Id("id"), p.Text("parcelKey"), p.OptionalId("parentParcelId"), p.OptionalId("parentSplitId"),
            CrudeParcelLedger.ParseTransportMode(p.Text("transportMode")),
            p.Id("legalEntityId"), p.GetProperty("legalEntityRevision").GetInt32(),
            R(p.Text("commodityCode")), R(p.Text("gradeCode")), qtySpec, origin, destination);

        Quantity Q(string text) => new(ExactDecimal.Parse(text), qtySpec.Key);
        DateTimeOffset T(JsonElement row, string key) => TradingInstant.Parse(row.Text(key), "crude_parcel_source");

        var stages = facts.GetProperty("stages").EnumerateArray().Select(s => new CrudeParcelStageRevision(
            s.Id("id"), s.GetProperty("revision").GetInt32(), s.OptionalId("previousId"),
            CrudeParcelLedger.ParseStage(s.Text("stage")),
            T(s, "liftingFrom"), T(s, "liftingTo"), Q(s.Text("quantity")),
            s.Text("carrierReference"),
            s.OptionalText("discrepancyTolerancePercent") is { } tol ? ExactDecimal.Parse(tol) : null,
            T(s, "effectiveAt"), s.Text("evidence"))).ToImmutableArray();

        var splits = facts.GetProperty("splits").EnumerateArray().Select(sp => new CrudeParcelSplitOut(
            sp.Id("id"), sp.Id("parentStageId"), sp.Id("childParcelId"),
            Q(sp.Text("quantity")), T(sp, "effectiveAt"), sp.Text("evidence"))).ToImmutableArray();

        var measurementsBuilder = ImmutableArray.CreateBuilder<CrudeParcelMeasurement>();
        var verifiedList = new List<object>();
        foreach (var m in facts.GetProperty("measurements").EnumerateArray())
        {
            var method = m.Text("method");
            var obq = m.OptionalText("obqRobVolume") is { } o ? ExactDecimal.Parse(o) : (ExactDecimal?)null;
            PetroleumMeasurementResult computed;
            if (method == PetroleumMeasurement.DirectMethod)
            {
                var directGsv = m.OptionalText("grossStandardVolume") is { } g ? ExactDecimal.Parse(g) : (ExactDecimal?)null;
                computed = PetroleumMeasurement.EvaluateDirect(new(
                    ExactDecimal.Parse(m.Text("netStandardVolume")),
                    directGsv,
                    m.OptionalText("bswPercent") is { } b ? ExactDecimal.Parse(b) : null,
                    obq));
            }
            else
            {
                computed = PetroleumMeasurement.EvaluateApiMpms111(new(
                    PetroleumMeasurement.ParseCommodityGroup(m.Text("commodityGroup")),
                    ExactDecimal.Parse(m.Text("grossObservedVolume")),
                    ExactDecimal.Parse(m.Text("observedTemperature")),
                    PetroleumMeasurement.ParseTemperatureScale(m.Text("temperatureScale")),
                    ExactDecimal.Parse(m.Text("gaugePressurePsi")),
                    PetroleumMeasurement.ParseDensityBasis(m.Text("densityBasis")),
                    ExactDecimal.Parse(m.Text("densityInput")),
                    m.GetProperty("glassHydrometerCorrection").GetBoolean(),
                    ExactDecimal.Parse(m.Text("bswPercent")),
                    ExactDecimal.Parse(m.Text("meterFactor")),
                    m.GetProperty("vcfDecimalPlaces").GetInt32(),
                    m.GetProperty("volumeDecimalPlaces").GetInt32(),
                    obq));
                if (computed.Density60KgM3 != ExactDecimal.Parse(m.Text("density60")) ||
                    computed.Api60 != ExactDecimal.Parse(m.Text("api60")) ||
                    computed.Ctl != ExactDecimal.Parse(m.Text("ctl")) ||
                    computed.Cpl != ExactDecimal.Parse(m.Text("cpl")) ||
                    computed.Vcf != ExactDecimal.Parse(m.Text("vcf")) ||
                    computed.GrossStandardVolume != ExactDecimal.Parse(m.Text("grossStandardVolume")) ||
                    computed.NetStandardVolume != ExactDecimal.Parse(m.Text("netStandardVolume")))
                    throw new MarketDataException("crude_parcel_integrity", "Stored petroleum measurement differs from deterministic API MPMS 11.1 evaluation.");
            }
            var meas = new CrudeParcelMeasurement(
                m.Id("id"), CrudeParcelLedger.ParseMeasurementRole(m.Text("role")), m.Text("ticketKey"),
                m.GetProperty("revision").GetInt32(), m.OptionalId("previousId"),
                T(m, "observedAt"), computed, T(m, "effectiveAt"), m.Text("evidence"));
            measurementsBuilder.Add(meas);
            verifiedList.Add(new
            {
                id = meas.Id,
                role = CrudeParcelLedger.FormatMeasurementRole(meas.Role),
                ticketKey = meas.TicketKey,
                revision = meas.Revision,
                previousId = meas.PreviousId,
                method = computed.Method,
                observedAt = meas.ObservedAt,
                commodityGroup = m.OptionalText("commodityGroup"),
                grossObservedVolume = m.OptionalText("grossObservedVolume"),
                observedTemperature = m.OptionalText("observedTemperature"),
                temperatureScale = m.OptionalText("temperatureScale"),
                gaugePressurePsi = m.OptionalText("gaugePressurePsi"),
                densityBasis = m.OptionalText("densityBasis"),
                densityInput = m.OptionalText("densityInput"),
                glassHydrometerCorrection = m.TryGetProperty("glassHydrometerCorrection", out var gh) && gh.ValueKind is JsonValueKind.True or JsonValueKind.False ? gh.GetBoolean() : (bool?)null,
                bswPercent = computed.BswPercent?.ToString(),
                meterFactor = m.OptionalText("meterFactor"),
                vcfDecimalPlaces = m.TryGetProperty("vcfDecimalPlaces", out var vd) && vd.ValueKind == JsonValueKind.Number ? vd.GetInt32() : (int?)null,
                volumeDecimalPlaces = m.TryGetProperty("volumeDecimalPlaces", out var vol) && vol.ValueKind == JsonValueKind.Number ? vol.GetInt32() : (int?)null,
                obqRobVolume = computed.ObqRobVolume?.ToString(),
                density60 = computed.Density60KgM3?.ToString(),
                api60 = computed.Api60?.ToString(),
                ctl = computed.Ctl?.ToString(),
                cpl = computed.Cpl?.ToString(),
                vcf = computed.Vcf?.ToString(),
                grossStandardVolume = computed.GrossStandardVolume?.ToString(),
                netStandardVolume = computed.NetStandardVolume.ToString(),
                effectiveAt = meas.EffectiveAt,
                evidence = meas.Evidence
            });
        }
        var measurements = measurementsBuilder.ToImmutable();

        var governing = facts.GetProperty("governingSelections").EnumerateArray().Select(g => new CrudeParcelGoverningSelection(
            g.Id("id"), g.GetProperty("revision").GetInt32(), g.OptionalId("previousId"),
            CrudeParcelLedger.ParseGoverningBasis(g.Text("supplyBasisKind")), g.OptionalId("supplyMeasurementId"),
            CrudeParcelLedger.ParseGoverningBasis(g.Text("dispositionBasisKind")), g.OptionalId("dispositionMeasurementId"),
            T(g, "effectiveAt"), g.Text("evidence"))).ToImmutableArray();

        var plans = facts.GetProperty("allocationPlans").EnumerateArray().Select(ap => new CrudeParcelAllocationPlan(
            ap.Id("id"), ap.GetProperty("revision").GetInt32(), ap.OptionalId("previousId"),
            ap.Text("kind") == "release",
            ap.GetProperty("lines").EnumerateArray().Select(l => new CrudeParcelAllocationLine(
                CrudeParcelLedger.ParseAllocationRole(l.Text("role")),
                CrudeParcelLedger.ParseCustodySide(l.Text("custodySide")),
                l.OptionalId("tradeId"),
                l.TryGetProperty("tradeRevision", out var tr) && tr.ValueKind == JsonValueKind.Number ? tr.GetInt32() : null,
                Q(l.Text("quantity")))).ToImmutableArray(),
            T(ap, "effectiveAt"), ap.Text("evidence"))).ToImmutableArray();

        var trades = facts.GetProperty("compatibleTrades").EnumerateArray().Select(t => new CrudeParcelTradeSource(
            t.Id("tradeId"), t.GetProperty("tradeRevision").GetInt32(), t.GetProperty("direction").GetInt32(),
            t.Id("ownerLegalEntityId"), t.GetProperty("ownerLegalEntityRevision").GetInt32(),
            R(t.Text("commodityCode")), R(t.Text("gradeCode")), R(t.Text("quantityCode")),
            new(R(t.Text("facilityCode")), R(t.Text("custodyPointCode"))),
            Q(t.Text("contractQuantity")), Q(t.Text("otherAllocatedQuantity")), T(t, "effectiveAt"))).ToImmutableArray();

        var assessed = CrudeParcelLedger.Assess(identity, stages, splits, measurements, governing, plans, trades, asOf);
        var delivery = new CrudeParcelDeliveryBehavior().Assess(new(identity, stages, splits, measurements, governing, plans, trades, asOf));
        return (assessed, delivery, verifiedList.ToArray());
    }

    private static object MeasurementDto(PetroleumMeasurementResult r) => new
    {
        method = r.Method,
        density60KgM3 = r.Density60KgM3?.ToString(),
        api60 = r.Api60?.ToString(),
        ctl = r.Ctl?.ToString(),
        cpl = r.Cpl?.ToString(),
        vcf = r.Vcf?.ToString(),
        grossStandardVolume = r.GrossStandardVolume?.ToString(),
        netStandardVolume = r.NetStandardVolume.ToString(),
        bswPercent = r.BswPercent?.ToString(),
        obqRobVolume = r.ObqRobVolume?.ToString()
    };

    private static object BalanceDto(CrudeParcelAssessment a) => new
    {
        stage = CrudeParcelLedger.FormatStage(a.CurrentStage.Stage),
        stageRevision = a.CurrentStage.Revision,
        plannedQuantity = a.CurrentStage.PlannedQuantity.Amount.ToString(),
        supplyGoverningQuantity = a.SupplyGoverningQuantity.Amount.ToString(),
        dispositionGoverningQuantity = a.DispositionGoverningQuantity.Amount.ToString(),
        supplyGoverningStale = a.SupplyGoverningStale,
        dispositionGoverningStale = a.DispositionGoverningStale,
        totalSplitOut = a.TotalSplitOut.Amount.ToString(),
        netSupplyCapacity = a.NetSupplyCapacity.Amount.ToString(),
        netDispositionCapacity = a.NetDispositionCapacity.Amount.ToString(),
        supplyAllocated = a.SupplyAllocated.Amount.ToString(),
        supplyUnallocated = a.SupplyUnallocated.Amount.ToString(),
        saleAllocated = a.SaleAllocated.Amount.ToString(),
        ownedInventoryAllocated = a.OwnedInventoryAllocated.Amount.ToString(),
        dispositionUnallocated = a.DispositionUnallocated.Amount.ToString(),
        commercialBasisVariance = a.CommercialBasisVariance.ToString(),
        activeRoleTotals = a.ActiveRoleTotals.ToDictionary(
            kv => CrudeParcelLedger.FormatMeasurementRole(kv.Key),
            kv => kv.Value.Amount.ToString())
    };

    private static object[] DiscrepancyDtos(CrudeParcelAssessment a) => a.Discrepancies.Select(d => (object)new
    {
        code = d.Code,
        label = d.Label,
        baselineRole = CrudeParcelLedger.FormatMeasurementRole(d.BaselineRole),
        comparisonRole = CrudeParcelLedger.FormatMeasurementRole(d.ComparisonRole),
        baselineQuantity = d.BaselineQuantity?.Amount.ToString(),
        comparisonQuantity = d.ComparisonQuantity?.Amount.ToString(),
        deltaVolume = d.DeltaVolume?.ToString(),
        deltaPercent = d.DeltaPercent?.ToString(),
        state = d.State,
        basis = d.Basis
    }).ToArray();

    public static string Refusal(string code) => code switch
    {
        "crude_parcel_denied" => "Current trading and market data authority is required for this crude parcel operation.",
        "crude_parcel_owner_changed" => "Return to the original account before submitting or reconciling this parcel operation.",
        "crude_parcel_stale" => "The parcel, measurement, governing basis, or linked trade changed. Refresh and review its exact current state.",
        "crude_parcel_conflict" => "This parcel key or request identity already exists with different terms.",
        "crude_parcel_backdated_unsupported" => "An operational parcel event cannot take effect earlier than the latest recorded event on this parcel.",
        "crude_parcel_stage" => "Stage transitions must advance monotonically; release active allocations and splits before cancelling.",
        "crude_parcel_conservation" => "Allocations or splits exceed the parcel's net governing standard volume.",
        "crude_parcel_trade_capacity" => "Combined parcel allocations and legacy crude receipts exceed the booked trade contract quantity.",
        "crude_parcel_trade_compatibility" => "Select compatible booked crude trades matching owner, grade, standard volume, direction and custody point.",
        "crude_parcel_governing" => "Select planned_schedule or an exact recorded measurement ticket on this parcel.",
        "crude_parcel_source" => "The requested parcel or reference delivery point is not visible in the selected context.",
        "crude_parcel_context" => "Bind the explicit operating business date and certified knowledge context.",
        _ => "Supply complete explicit crude parcel terms, UTC timestamps, petroleum measurement parameters and evidence."
    };
}
