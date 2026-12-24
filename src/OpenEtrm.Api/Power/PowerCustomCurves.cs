using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Publications;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Power;

internal sealed class PowerActualPriceSource : IIntervalActualPriceSource
{
    public string Key => "power";

    public async Task<IntervalActualSourceInfo> ReadSourceAsync(NpgsqlConnection connection, Guid sourceId, CancellationToken ct)
    {
        var source = await PowerHistory.Source(connection, sourceId, ct);
        return new(source.Display.Id("id"), source.Display.Text("name"), source.Display.Text("market"), source.Clock.Code, source.Minutes, source.Display);
    }

    public async Task<(ImmutableArray<IntervalActual> Rows, Guid ContextId)> ReadPricesAsync(
        NpgsqlConnection connection, Guid sourceId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset knownAt, CancellationToken ct)
    {
        var history = await PowerHistory.ReadPrices(connection, sourceId, from, to, knownAt, ct);
        return ([.. history.Rows], history.ContextId);
    }
}

internal sealed class PowerSchedulePreviewContribution : IProductSchedulePreviewContribution
{
    public string Key => "power";

    public async Task<object> ReadPublishedProductsAsync(NpgsqlConnection connection, TouProductStore products, PinnedContext pin, CancellationToken ct)
    {
        ScheduleReads.RequireCurrent(pin);
        return PowerPreview.Products(TouProductStore.Published(await products.Read(connection, ct)), await products.Clocks(connection, ct));
    }

    public async Task<object> ReadCatalogAsync(NpgsqlConnection connection, PreviewDatabase database, TouProductStore products, PinnedContext pin, CancellationToken ct)
    {
        var frame = ScheduleReads.RequireCurrent(pin).RequireFrame();
        var published = (PowerPreview.ProductSet)await ReadPublishedProductsAsync(connection, products, pin, ct);
        return PowerPreview.Catalog(await database.Read(connection, ct, observationIds: []), frame, published);
    }

    public ImmutableArray<string> EligibleCurveCodes(PreviewData data) => PowerPreview.CurveCodes(data);
}

internal sealed class PowerRetainedScheduleContribution : IProductRetainedScheduleContribution
{
    public string Key => "power";

    public void RequireGeometry(SidedInstrument instrument, CancellationToken ct)
    {
        if (instrument is not PpaInstrument ppa) return;
        var clock = ppa.Memberships[0].Side.Terms.Schedule.Clock;
        var coverage = new DeliveryCoverage(clock.StartOfDay(ppa.Delivery.From).ToUniversalTime(), clock.StartOfDay(ppa.Delivery.To).ToUniversalTime());
        PpaCompiler.Work([(ppa, coverage)], [], _ => clock);
        ct.ThrowIfCancellationRequested();
    }

    public bool TryCollectPorts(
        SidedInstrument instrument,
        IReadOnlyList<ScheduleDefinition> definitions,
        List<RetainedScheduleOutput> outputs,
        List<RetainedScheduleInput> inputs)
    {
        if (instrument is not PpaInstrument ppa) return false;
        static ScheduleDefinitionGrid Grid(ScheduleDefinition definition, int row) =>
            definition.Rows[row].Grid is { } grid
                ? definition.Grids[grid]
                : throw new MarketDataException("side_schedule_port", "A quantity input and output must retain explicit vector geometry.");

        for (var slot = 0; slot < ppa.Memberships.Length; slot++)
        {
            var terms = ppa.Memberships[slot].Side.Terms;
            outputs.Add(new(slot, "quantity", terms.ScheduleQuantity, DefinitionIdentity.For(terms.Schedule).Canonical));
            foreach (var port in definitions[slot].Ports)
            {
                var source = ppa.Memberships.Select((m, n) => (m, n)).Single(p => p.m.Slot == port.Slot).n;
                var exported = ppa.Memberships[source].Side.Terms;
                if (port.Unit != exported.ScheduleQuantity || port.ShapeIdentity != DefinitionIdentity.For(exported.Schedule).Canonical)
                    throw new MarketDataException("side_schedule_port", "A quantity port must bind an exact output unit and structural schedule.");
                var required = definitions[slot].Bindings.Where(b => b.Kind == "sibling_quantity" && b.Coordinate == port.Name)
                    .Select(b => Grid(definitions[slot], b.Row));
                var supplied = definitions[source].Roots.Where(r => r.Measure == "schedule_quantity").Select(r => Grid(definitions[source], r.Row));
                ScheduleDefinitionGrid.RequireCoverage(required, supplied);
                inputs.Add(new(slot, port.Name, source, "quantity"));
            }
        }
        return true;
    }
}

internal sealed class PowerIntervalCurveOperator : ICustomCurveOperatorContribution
{
    public string Kind => RecipeEngine.PowerIntervals;

    public ImmutableArray<string> NonScalarParameters { get; } =
        ["product", "productVersion", "profile", "settlementPublication", "settlementVersion", "settlementIndex", "settlementSource", "shapeSeries"];

    public ImmutableArray<string> NodeChildTables { get; } =
        ["power_price_shapes", "power_settlements", "node_power_intervals"];

    public ImmutableArray<string> AllowedParameters(RecipeNode node) => RecipeEngine.PowerIntervalParameters;

    static readonly string[] SettlementPolicies =
        [PowerIntervalSettlement.Captured, PowerIntervalSettlement.PjmDayAheadReplay, PowerIntervalSettlement.HeldMarkUntilDue];

    public object OperatorDescriptor()
    {
        static object Option(string value, string label) => new { value, label };
        static object Field(string key, string label, string type, object[]? options = null, object? when = null, bool required = true) =>
            new { key, label, type, required, options = options ?? [], when };
        static object Port(string name, string type) => new { name, label = name, type, required = true };
        return new
        {
            kind = RecipeEngine.PowerIntervals,
            label = "Compose power intervals",
            outputType = "power_intervals",
            fields = new[]
            {
                Field("implementation", "Forward policy", "select", [
                    Option("flat_forward_only_v1", "Flat forwards · whole undelivered contracts"),
                    Option(RecipeEngine.DailyThenMonthlyForward, "Daily futures then monthly futures · flat products"),
                    Option(RecipeEngine.SavedProductForwards, "Lookup from saved peak/off-peak product curves")
                ]),
                Field("product", "Published TOU product", "power_product"),
                Field("productVersion", "Exact TOU version", "integer"),
                Field("profile", "Output delivery profile", "power_profile"),
                Field("profileMapping", "Source grid alignment", "select", [Option("exact_native_grid_terms_v1", "Match every native grid term")]),
                Field("market", "Output market", "select", [Option("DA", "Day ahead"), Option("RT", "Real time")]),
                Field("from", "Delivery from (YYYY-MM-DD)", "text"),
                Field("cutover", "Monthly section starts (YYYY-MM-DD)", "text", when: new { key = "implementation", values = new[] { RecipeEngine.DailyThenMonthlyForward } }),
                Field("to", "Delivery to exclusive (YYYY-MM-DD)", "text"),
                Field("shapePolicy", "Hourly price construction", "select", [Option(RecipeEngine.DailyAdditiveShape, "Additive shape on daily 16/8 blocks; monthly remains flat")], required: false),
                Field("shapeSeries", "Hourly price shape", "power_shape", when: new { key = "shapePolicy", values = new[] { RecipeEngine.DailyAdditiveShape } }),
                Field("settlementPolicy", "Physical settlement", "select", [
                    Option(PowerIntervalSettlement.Captured, "Captured LMPs · corrections as known · required for ended hours"),
                    Option(PowerIntervalSettlement.PjmDayAheadReplay, "PJM DA replay · normal D−1 13:30 EPT availability · corrections as known"),
                    Option(PowerIntervalSettlement.HeldMarkUntilDue, "Captured LMPs · ended hours keep the forecast until their price is due · corrections as known")
                ], required: false),
                Field("settlementDueMinutes", "Minutes after an hour ends before its captured price is required", "integer", when: new { key = "settlementPolicy", values = new[] { PowerIntervalSettlement.HeldMarkUntilDue } }),
                Field("settlementPublication", "Settlement publication", "power_publication", when: new { key = "settlementPolicy", values = SettlementPolicies }),
                Field("settlementVersion", "Exact publication version", "integer", when: new { key = "settlementPolicy", values = SettlementPolicies }),
                Field("settlementIndex", "Settlement index", "power_settlement_index", when: new { key = "settlementPolicy", values = SettlementPolicies }),
                Field("settlementSource", "Captured hourly source", "power_source", when: new { key = "settlementPolicy", values = SettlementPolicies }),
                Field("projectionPolicy", "Quote convention for unfixed hours", "select", [
                    Option(FlatIntervalCurve.ReplaceActuals, "Balance of month · keep the native forecast on unfixed hours"),
                    Option(FlatIntervalCurve.WholeMonth, "Whole month · preserve the monthly average on flat products")
                ], when: new { key = "settlementPolicy", values = SettlementPolicies })
            },
            inputPorts = new object[]
            {
                Port("peak", "curve|panel"),
                Port("offPeak", "curve|panel"),
                new { name = "dailyPeak", label = "Daily HE08–23", type = "curve", required = false },
                new { name = "dailyOffPeak", label = "Daily HE01–07,24", type = "curve", required = false }
            }
        };
    }

    public bool IsDedicatedProductSplice(RecipeDefinition definition, RecipeNode splice)
    {
        try
        {
            _ = RecipeEngine.PowerProductSplice(definition, DateWorkspace.Date(splice.Parameters["from"]), DateWorkspace.Date(splice.Parameters["to"]));
            return true;
        }
        catch (MarketDataException error) when (error.Code == "recipe_definition")
        {
            return false;
        }
    }

    public async Task AppendCatalogExtrasAsync(NpgsqlConnection connection, PreviewData data, PinnedContext pin, Dictionary<string, object?> catalog, CancellationToken ct)
    {
        var powerProducts = await PowerIntervalCurves.Products(connection, data, ct);
        var powerPublications = (await PricePublicationStore.Read(connection, data.DefinitionRevision.CatalogId, ct))
            .Where(p => p.Implementation == HourlyPowerPublication.Implementation && p.References == data.ReferenceRevision).ToArray();
        var powerSources = await PowerHistory.Sources(connection, null, ct);
        var priceShapes = pin.Context is not null
            ? ImmutableArray<System.Text.Json.JsonElement>.Empty
            : await PreviewDatabase.Rows(connection,
                "SELECT jsonb_build_object('id',id,'name',name)::text FROM market_data.interval_series WHERE catalog_id=$1 AND reference_catalog_id=$2 AND reference_revision_id=$3 AND kind='additive_price_shape' AND interval_minutes=60 ORDER BY name,id",
                [data.DefinitionRevision.CatalogId, data.ReferenceRevision.CatalogId, data.ReferenceRevision.RevisionId], ct);

        catalog["powerProducts"] = powerProducts.Where(p => p.State == "published" && p.Calendar is not null && p.HolidayTreatment == PublishedTouBinding.HolidayConvention)
            .Select(p => new { p.Id, p.Code, p.Name, p.Version, p.Clock, p.Calendar, p.HolidayTreatment }).ToArray();
        catalog["powerProfiles"] = data.References["delivery_profiles"].Where(p => p.Text("interval_minutes") == "60")
            .Select(p => new { code = p.Text("code") }).ToArray();
        catalog["powerPublications"] = powerPublications.Select(p => new { id = p.Key.Id, p.Name, p.Key.Version }).ToArray();
        catalog["powerSettlementIndices"] = powerPublications.SelectMany(p => p.Indices).DistinctBy(i => i.Key)
            .Select(i => new { code = i.Key.Code }).ToArray();
        catalog["powerPriceShapes"] = priceShapes;
        catalog["powerSources"] = powerSources.Where(s => s.Minutes == 60 && s.Display.Text("provider") == "PJM" &&
            s.Display.Id("reference_catalog_id") == data.ReferenceRevision.CatalogId && s.Display.Id("reference_revision_id") == data.ReferenceRevision.RevisionId)
            .Select(s => new { id = s.Display.Id("id"), name = s.Display.Text("name"), market = s.Display.Text("market") }).ToArray();
    }

    public Task<CustomCurves.CurveRead> PreviewOutputAsync(NpgsqlConnection connection, PreviewDatabase database, PinnedContext pin, CustomCurvePreviewRequest body, PreviewData data, CancellationToken ct) =>
        CustomCurves.PowerIntervalPreview(connection, database, pin, body, data, ct);

    public async Task PersistNodeAsync(NpgsqlConnection connection, Guid catalogId, Guid curveId, int version, PreviewData data, RecipeNode node, CancellationToken ct)
    {
        var terms = RecipeEngine.PowerIntervalSettings(node);
        await using var power = ScheduleStore.Command(connection,
            "INSERT INTO market_data.custom_curve_node_power_intervals VALUES($1,$2,$3,$4,$1,$5,$6,$7,$8,$9)",
            catalogId, curveId, version, node.Id, terms.ProductId, terms.ProductVersion, data.ReferenceRevision.CatalogId, data.ReferenceRevision.RevisionId, terms.Profile);
        await power.ExecuteNonQueryAsync(ct);
        if (RecipeEngine.PowerShapeSettings(node) is { } shape)
        {
            await using var binding = ScheduleStore.Command(connection,
                "INSERT INTO market_data.custom_curve_power_price_shapes VALUES($1,$2,$3,$4,$5,$6)",
                catalogId, curveId, version, node.Id, shape.Series, shape.Policy);
            await binding.ExecuteNonQueryAsync(ct);
        }
        if (RecipeEngine.PowerSettlementSettings(node) is { } settlement)
        {
            await using var binding = ScheduleStore.Command(connection,
                "INSERT INTO market_data.custom_curve_power_settlements VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)",
                catalogId, curveId, version, node.Id, data.ReferenceRevision.CatalogId, data.ReferenceRevision.RevisionId,
                settlement.PublicationId, settlement.PublicationVersion, settlement.Index, settlement.SourceId);
            await binding.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task ValidateBeforeSaveAsync(NpgsqlConnection connection, Guid catalogId, PreviewData data, RecipeDefinition definition, Func<Task<ImmutableArray<CustomCurveVersion>>> readVersions, CancellationToken ct)
    {
        var power = PowerIntervalCurves.Read(data, definition, await PowerIntervalCurves.Products(connection, data, ct), versions: await readVersions());
        await PowerIntervalCurves.ValidateSettlement(connection, data, power, ct);
        await PowerIntervalCurves.ValidateShape(connection, data, power, ct);
    }

    public async Task<ImmutableDictionary<(Guid CurveId, int Version, string NodeId), ImmutableDictionary<string, string>>> ReadNodeParametersAsync(
        NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT n.curve_id,n.version,n.node_id,market_data.read_power_interval_terms(n.catalog_id,n.curve_id,n.version,n.node_id)::text FROM market_data.custom_curve_nodes n WHERE n.catalog_id=$1 AND n.kind=$2",
            catalogId, Kind);
        var builder = ImmutableDictionary.CreateBuilder<(Guid CurveId, int Version, string NodeId), ImmutableDictionary<string, string>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var terms = System.Text.Json.JsonSerializer.Deserialize<ImmutableDictionary<string, string>>(reader.GetString(3));
            if (terms is { IsEmpty: false })
                builder[(reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2))] = terms;
        }
        return builder.ToImmutable();
    }

    public MarketDataException? TranslatePublishError(PostgresException error) =>
        error.SqlState == "P0001" && error.MessageText.StartsWith("power_interval_", StringComparison.Ordinal)
            ? new MarketDataException(error.MessageText, "The exact power interval graph has incompatible policies, source units, grid terms or port bindings.")
            : null;
}
