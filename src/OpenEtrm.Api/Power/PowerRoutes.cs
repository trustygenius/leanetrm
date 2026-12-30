using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;

namespace OpenEtrm.Api.Power;

// All Power HTTP endpoints mapped cleanly via ProductRouteHost without modifying Program.cs,
// CustomCurves.cs, or PricePublications.cs.
internal static class PowerRoutes
{
    internal static void Map(ProductRouteHost host)
    {
        var api = host.Api;
        var database = host.Database;
        var scheduleReads = host.ScheduleReads;
        var tradeReads = host.TradeReads;
        var touStore = host.TouStore;

        // Price publication Power endpoints (formerly mapped inside PricePublications.cs)
        api.MapPost("/price-publications/power/preview", (HttpContext context, PowerPublicationPreviewRequest request) =>
            host.PriceAuthoringOperation(context, "ReadMarketData", request.SnapshotId,
                async (connection, pin, ct) => Results.Ok(await new PricePublicationStore(database).InspectPower(connection, pin, request, ct))));
        api.MapGet("/price-publications/power/products", (HttpContext context, Guid? snapshotId) =>
            host.PriceAuthoringOperation(context, "ReadMarketData", snapshotId,
                async (connection, pin, ct) => Results.Ok(await new PricePublicationStore(database).PowerProducts(connection, pin, ct))));
        api.MapPost("/price-publications/power/product-preview", (HttpContext context, PowerProductPreviewRequest request) =>
            host.PriceAuthoringOperation(context, "ReadMarketData", request.Capture?.SnapshotId,
                async (connection, pin, ct) => Results.Ok(await new PricePublicationStore(database).InspectPowerProduct(connection, pin, request, ct))));

        // Power location curve bindings (formerly mapped inside CustomCurves.cs)
        var customCurveOperation = host.CurrentMarketOperation("custom_curve_historical", "Author and publish curves in the current workspace.");
        api.MapPost("/power-location-bindings", (HttpContext c, PowerLocationBindingRequest body) =>
            customCurveOperation(c, "SealMarketDefinitions", null, async (connection, pin, ct) =>
                Results.Ok(await PowerLocationGraphs.Publish(connection, database.Manifest.CatalogId, body, ct))));
        api.MapPost("/power-location-bindings/history", (HttpContext c, PowerLocationHistoryRequest body) =>
            customCurveOperation(c, "SealMarketDefinitions", null, async (connection, pin, ct) =>
                Results.Ok(await PowerLocationGraphs.PublishHistory(connection, database.Manifest.CatalogId, body, ct))));

        // Physical operating facilities & structured power trades
        var powerFacilities = new PhysicalOperatingFacilityStore(database.Manifest.CatalogId);
        Task<IResult> PhysicalPowerSessionOperation(HttpContext c, global::PreviewSession session, Guid snapshotId, string permission, bool authoring,
            Func<NpgsqlConnection, PreviewData, InputFrame, ScheduleContext?, bool, CancellationToken, Task<IResult>> work) =>
            database.WithIdentity(host.Profile(session), permission, async (connection, ct) =>
            {
                if (!await PreviewDatabase.HasPermission(connection, "ReadPhysical", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct))
                    throw new PreviewDeniedException();
                var pin = host.Pin(session, snapshotId);
                var current = pin.Context is null;
                ScheduleContext? context = null;
                await pin.Bind(connection, database.Manifest.CatalogId, ct);
                pin = await host.HydratePin(connection, session, pin, ct);
                var frame = pin.RequireFrame();
                if (authoring)
                {
                    if (pin.Context is not null) throw new MarketDataException("historical_read_only", "Return to working data before changing operating facilities.");
                }
                else
                {
                    var view = pin.Context is { } retained ? TradingView.Retained(frame, retained) :
                        await TradingView.Capture(connection, new KnowledgeResolver(database.Manifest.CatalogId), frame, ct);
                    context = view.Context;
                    if (pin.Context is null) await view.Bind(connection, database.Manifest.CatalogId, ct);
                    frame = view.CalculationFrame;
                }
                if (context is not null && await PreviewDatabase.HasPermission(connection, "ReadTrades", ct))
                    await TradingContext.Bind(connection, database.Manifest.CatalogId, frame, context, ct);
                using var visibility = new AsyncReadVisibility();
                var data = await MarketInputSelection.Root(database, connection, frame, ct,
                    referenceScope: ReferenceReadScope.AllVisible, includeCalendarDays: true);
                var result = await work(connection, data, frame, context, current, ct);
                await visibility.Seal().Require(connection, ct);
                if (!await PreviewDatabase.HasPermission(connection, "ReadPhysical", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct))
                    throw new PreviewDeniedException();
                return result;
            }, c.RequestAborted);
        Task<IResult> PhysicalPowerOperation(HttpContext c, Guid snapshotId, string permission, bool authoring,
            Func<NpgsqlConnection, PreviewData, InputFrame, ScheduleContext?, bool, CancellationToken, Task<IResult>> work) =>
            host.Locked(c, session => PhysicalPowerSessionOperation(c, session, snapshotId, permission, authoring, work));

        api.MapPost("/physical/power-facilities/catalog", (HttpContext c, PhysicalPowerCatalogRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "ReadPhysical", false, async (connection, data, frame, _, current, ct) =>
                Results.Ok(StructuredPowerPreview.Catalog(data, current && await PreviewDatabase.HasPermission(connection, "ManagePhysicalSetup", ct),
                    await PreviewDatabase.HasPermission(connection, "RunScenario", ct)) with
                { PriceContracts = StructuredPowerTradeCatalog.Prices(data, frame) })));
        api.MapPost("/physical/power-trades/catalog", (HttpContext c, PhysicalPowerCatalogRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "ReadTrades", false, async (connection, data, frame, context, current, ct) =>
                Results.Ok(await StructuredPowerTradeCatalog.Read(connection, data, frame, context!.KnownAt, current, ct))));

        var operatingTrades = new StructuredPowerBookingStore(database);
        api.MapPost("/physical/power-trades/preview", (HttpContext c, StructuredPowerBookRequest body) =>
            PhysicalPowerOperation(c, (body.Plan ?? throw new MarketDataException("operating_booking", "Supply the complete reviewed plan.")).SnapshotId,
                "BookTrade", false, async (connection, data, frame, context, current, ct) =>
                {
                    if (!current) throw new MarketDataException("historical_read_only", "Return to working data to prepare a new operating-right trade.");
                    var saved = await powerFacilities.ReadExact(connection, body.Plan.FacilityId, body.Plan.FacilityVersion,
                        context!.ContextId!.Value, frame.At, frame.Time.Date, ct);
                    return Results.Ok((await operatingTrades.Prepare(connection, data, frame, saved, SchedulePreview.ParseAt(context.KnownAt), body, ct)).Preview);
                }));
        api.MapPost("/physical/power-trades/valuation", (HttpContext c, StructuredPowerTradeReadRequest body) =>
        {
            body.RequireCurrentValuation();
            return PhysicalPowerOperation(c, body.SnapshotId, "ReadTrades", false, async (connection, _, frame, _, _, ct) =>
                Results.Ok(await operatingTrades.Value(connection, frame, body.TradeId, ct)));
        });
        api.MapPost("/physical/power-trades/directory", (HttpContext c, StructuredPowerTradeDirectoryRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "ReadTrades", false, async (connection, _, frame, _, _, ct) =>
                Results.Ok(await operatingTrades.Directory(connection, frame, body.BookIds, body.Offset, body.Limit, ct))));
        static async Task RequireOperatingTradeAuthority(NpgsqlConnection connection, CancellationToken ct)
        {
            if (!await PreviewDatabase.HasPermission(connection, "ReadPhysical", ct) ||
                !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct) ||
                !await PreviewDatabase.HasPermission(connection, "ReadTrades", ct)) throw new PreviewDeniedException();
        }
        var thermalTollExtrinsic = new ThermalTollExtrinsicStore(database);
        Task<IResult> OperatingRead(HttpContext c, FuturesReadRequest context, string inputCode, Func<NpgsqlConnection, PreviewData, InputFrame, CancellationToken, Task<object>> work) => host.TradingRead(c,
            context ?? throw new MarketDataException(inputCode, "Select the shared trading workspace context."), async (connection, view, ct) =>
            {
                using var visibility = new AsyncReadVisibility(); var frame = view.CalculationFrame;
                var result = await tradeReads.ReadBound(connection, view, async () =>
                    await work(connection, await MarketInputSelection.Root(database, connection, frame, ct, referenceScope: ReferenceReadScope.AllVisible), frame, ct), ct);
                await visibility.Seal().Require(connection, ct); return result;
            }, expectedConvention: TradingBlotter.Convention, sourceAdmission: (connection, ct) => OperatingSideReadAdmission.Capture(connection, database, ct));
        api.MapPost("/physical/power-trades/extrinsic/scenarios", (HttpContext c, ThermalScenarioPreviewRequest body) =>
            OperatingRead(c, body.Context, "thermal_scenario_input", async (connection, data, frame, ct) =>
            {
                await RequireOperatingTradeAuthority(connection, ct);
                return await thermalTollExtrinsic.PreviewScenarios(connection, data, frame, body, ct);
            }));
        api.MapPost("/physical/power-trades/dark-spread/preview", (HttpContext c, DarkSpreadPreviewRequest body) =>
            OperatingRead(c, body.Context, "dark_spread_input", async (connection, data, frame, ct) =>
            {
                await RequireOperatingTradeAuthority(connection, ct);
                return DarkSpread.Price(body.Trade);
            }));
        api.MapPost("/physical/power-trades/extrinsic", (HttpContext c, ThermalTollExtrinsicRequest body) => OperatingRead(c, body.Context, "thermal_toll_input",
            (connection, data, frame, ct) => thermalTollExtrinsic.EvaluateExtrinsic(connection, data, frame, body, ct)));
        api.MapPost("/physical/power-trades/valuation-policy", (HttpContext c, ThermalTollValuationPolicyRecordRequest body) => host.Locked(c, async session => Results.Ok(
            await host.TradingWrite(c, session, body.Context, "BookTrade",
                async (connection, data, frame, ct) =>
                {
                    await RequireOperatingTradeAuthority(connection, ct);
                    var replayed = await thermalTollExtrinsic.PreparePolicy(connection, data, frame, body, ct);
                    await RequireOperatingTradeAuthority(connection, ct);
                    return Tuple.Create(replayed);
                },
                async (connection, frame, replayed, ct) =>
                {
                    await RequireOperatingTradeAuthority(connection, ct);
                    c.Items["thermal_toll_attempted"] = true;
                    var outcome = ((Tuple<ThermalTollValuationPolicyReceipt?>)replayed).Item1 ?? await thermalTollExtrinsic.SavePolicy(connection, frame, body, ct);
                    await RequireOperatingTradeAuthority(connection, ct);
                    return outcome;
                },
                beforeBind: RequireOperatingTradeAuthority))));
        api.MapPost("/physical/power-trades/valuation-policy/history", (HttpContext c, ThermalTollValuationPolicyHistoryRequest body) => OperatingRead(c, body.Context, "thermal_toll_input",
            async (connection, _, _, ct) => await thermalTollExtrinsic.PolicyHistory(connection, body, ct)));
        api.MapPost("/physical/power-trades/valuation-policy/status", (HttpContext c, ThermalTollValuationPolicyStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover request outcomes from current working data.");
                await RequireOperatingTradeAuthority(connection, ct);
                var result = await thermalTollExtrinsic.PolicyStatus(connection, body, ct);
                await RequireOperatingTradeAuthority(connection, ct);
                return Results.Ok(result);
            }, c.RequestAborted)));

        var batteryExtrinsic = new BatteryExtrinsicStore(database);
        api.MapPost("/physical/power-trades/battery/extrinsic", (HttpContext c, BatteryExtrinsicRequest body) => OperatingRead(c, body.Context, "battery_extrinsic_input",
            (connection, data, frame, ct) => batteryExtrinsic.EvaluateExtrinsic(connection, data, frame, body, ct)));
        api.MapPost("/physical/power-trades/battery/valuation-policy", (HttpContext c, BatteryValuationPolicyRecordRequest body) => host.Locked(c, async session => Results.Ok(
            await host.TradingWrite(c, session, body.Context, "BookTrade",
                async (connection, data, frame, ct) =>
                {
                    await RequireOperatingTradeAuthority(connection, ct);
                    var replayed = await batteryExtrinsic.PreparePolicy(connection, data, frame, body, ct);
                    await RequireOperatingTradeAuthority(connection, ct);
                    return Tuple.Create(replayed);
                },
                async (connection, frame, replayed, ct) =>
                {
                    await RequireOperatingTradeAuthority(connection, ct);
                    c.Items["battery_attempted"] = true;
                    var outcome = ((Tuple<BatteryValuationPolicyReceipt?>)replayed).Item1 ?? await batteryExtrinsic.SavePolicy(connection, frame, body, ct);
                    await RequireOperatingTradeAuthority(connection, ct);
                    return outcome;
                },
                beforeBind: RequireOperatingTradeAuthority))));
        api.MapPost("/physical/power-trades/battery/valuation-policy/history", (HttpContext c, BatteryValuationPolicyHistoryRequest body) => OperatingRead(c, body.Context, "battery_extrinsic_input",
            async (connection, _, _, ct) => await batteryExtrinsic.PolicyHistory(connection, body, ct)));
        api.MapPost("/physical/power-trades/battery/valuation-policy/status", (HttpContext c, BatteryValuationPolicyStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover request outcomes from current working data.");
                await RequireOperatingTradeAuthority(connection, ct);
                var result = await batteryExtrinsic.PolicyStatus(connection, body, ct);
                await RequireOperatingTradeAuthority(connection, ct);
                return Results.Ok(result);
            }, c.RequestAborted)));

        api.MapPost("/physical/power-trades/status", (HttpContext c, StructuredPowerTradeStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "BookTrade", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover booking outcomes from current working data.");
                await RequireOperatingTradeAuthority(connection, ct);
                var result = await operatingTrades.OperationStatus(connection, body.OperationId, ct);
                await RequireOperatingTradeAuthority(connection, ct);
                return Results.Ok(result);
            }, c.RequestAborted)));
        api.MapPost("/physical/power-trades/book", (HttpContext c, StructuredPowerBookRequest body) => host.Locked(c, async session =>
        {
            c.Items["operating_trade_attempted"] = true;
            if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Return to working data to book an operating right.");
            var profile = host.Profile(session);
            var retained = new RetainedScheduleStore(database);
            var staged = await database.WithIdentity(profile, "BookTrade", async (connection, ct) =>
            {
                await RequireOperatingTradeAuthority(connection, ct);
                var prior = await operatingTrades.RequestStatus(connection, body, ct);
                if (prior is not null) return (Receipt: prior, Plan: (StructuredPowerBookingPrepared?)null, Frame: (InputFrame?)null);
                var pin = host.Pin(session, (body.Plan ?? throw new MarketDataException("operating_booking", "Supply a complete operating plan.")).SnapshotId);
                if (pin.Context is not null) throw new MarketDataException("historical_read_only", "Book from the selected working financial snapshot.");
                var frame = await host.Hydrate(connection, session, pin.RequireFrame(), ct);
                var view = await TradingView.Capture(connection, new KnowledgeResolver(database.Manifest.CatalogId), frame, ct);
                await view.Bind(connection, database.Manifest.CatalogId, ct);
                var selected = view.CalculationFrame;
                await TradingContext.Bind(connection, database.Manifest.CatalogId, selected, view.Context, ct);
                using var visibility = new AsyncReadVisibility();
                var data = await MarketInputSelection.Root(database, connection, selected, ct, referenceScope: ReferenceReadScope.AllVisible, includeCalendarDays: true);
                var facility = await powerFacilities.ReadExact(connection, body.Plan.FacilityId, body.Plan.FacilityVersion,
                    view.Context.ContextId!.Value, selected.At, selected.Time.Date, ct);
                var prepared = await operatingTrades.Prepare(connection, data, selected, facility, SchedulePreview.ParseAt(view.Context.KnownAt), body, ct);
                await visibility.Seal().Require(connection, ct);
                await RequireOperatingTradeAuthority(connection, ct);
                return (Receipt: (StructuredPowerBookingReceipt?)null, Plan: (StructuredPowerBookingPrepared?)prepared, Frame: (InputFrame?)selected);
            }, c.RequestAborted);
            if (staged.Receipt is not null) return Results.Ok(staged.Receipt);
            var plan = staged.Plan!;
            await retained.Stage(profile, body.OperationId, body, "BookTrade", null, null, plan.Retained.Generate(c.RequestAborted), c.RequestAborted);
            return await database.WithIdentity(profile, "BookTrade", async (connection, ct) =>
            {
                await RequireOperatingTradeAuthority(connection, ct);
                await retained.Lock(connection, body.OperationId, ct);
                var receipt = await operatingTrades.Save(connection, staged.Frame!, body, plan, ct);
                if (receipt.Changed)
                {
                    var instrument = await retained.Publish(connection, body.OperationId, ct);
                    if (instrument != receipt.InstrumentId) throw new MarketDataException("operating_booking", "The retained programs must publish the exact accepted instrument.");
                }
                await RequireOperatingTradeAuthority(connection, ct);
                return Results.Ok(receipt);
            }, c.RequestAborted);
        }));
        api.MapPost("/physical/power-facilities/list", (HttpContext c, PhysicalPowerListRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "ReadPhysical", false, async (connection, _, frame, context, _, ct) =>
                Results.Ok(await powerFacilities.List(connection, context!.ContextId!.Value, frame.At, frame.Time.Date, body.SelectionPolicy, ct))));
        api.MapPost("/physical/power-facilities/get", (HttpContext c, PhysicalPowerGetRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "ReadPhysical", false, async (connection, _, frame, context, _, ct) =>
                Results.Ok(await powerFacilities.ReadExact(connection, body.FacilityId, body.Version, context!.ContextId!.Value, frame.At, frame.Time.Date, ct))));
        api.MapPost("/physical/power-facilities/save", (HttpContext c, PhysicalPowerSaveRequest body) => host.Locked(c, async session =>
        {
            c.Items["power_facility_attempted"] = true;
            if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Return to working data before changing operating facilities.");
            var request = new PhysicalOperatingFacilitySaveRequest(body.RequestId, body.ExpectedVersion, body.Facility);
            var prior = await database.WithIdentity(host.Profile(session), "ManagePhysicalSetup", async (connection, ct) =>
                await powerFacilities.Replay(connection, request, ct), c.RequestAborted);
            if (prior is not null) return Results.Ok(prior);
            return await PhysicalPowerSessionOperation(c, session, body.SnapshotId, "ManagePhysicalSetup", true, async (connection, data, _, _, _, ct) =>
                Results.Ok(await powerFacilities.Save(connection, data, request, ct)));
        }));
        api.MapPost("/physical/power-facilities/status", (HttpContext c, PhysicalPowerStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "ManagePhysicalSetup", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover facility save outcomes from current working data.");
                return Results.Ok(await powerFacilities.RequestStatus(connection, body.RequestId, ct));
            }, c.RequestAborted)));
        api.MapPost("/physical/power-facilities/preview", (HttpContext c, StructuredPowerPreviewRequest body) =>
            PhysicalPowerOperation(c, body.SnapshotId, "RunScenario", false, async (connection, data, frame, context, _, ct) =>
            {
                var facility = await powerFacilities.ReadExact(connection, body.FacilityId, body.FacilityVersion, context!.ContextId!.Value, frame.At, frame.Time.Date, ct);
                return Results.Ok(StructuredPowerPreview.Calculate(data, frame, facility, SchedulePreview.ParseAt(context.KnownAt), body));
            }));
        api.MapPost("/physical/power-trades/get", (HttpContext c, StructuredPowerTradeReadRequest body) =>
        {
            if (body.Selected)
            {
                var selected = body.Selection();
                AsyncReadVisibilityProof? exactVisibility = null;
                return host.TradingRead(c, body.Context!,
                    (connection, view, ct) => OperatingSideReadProjection.Run(
                        () => tradeReads.ReadBound(connection, view, async () => await operatingTrades.ReadSelected(connection, view, selected, ct), ct),
                        proof => { exactVisibility = proof; return Task.CompletedTask; }),
                    expectedConvention: TradingBlotter.Convention,
                    sourceAdmission: (connection, ct) => OperatingSideReadAdmission.Capture(connection, database, ct),
                    publicationCheck: (connection, _, ct) => (exactVisibility ?? throw new PreviewDeniedException()).Require(connection, ct));
            }
            return PhysicalPowerOperation(c, body.SnapshotId, "ReadTrades", false, async (connection, _, frame, _, _, ct) =>
                Results.Ok(await operatingTrades.ReadExact(connection, frame, body.TradeId, ct)));
        });
        api.MapPost("/physical/power-trades/hedges", (HttpContext c, StructuredPowerHedgeRequest body) => host.PortfolioRead(c,
            body.Context ?? throw new MarketDataException("risk_context", "Select the shared financial context."),
            async (connection, data, frame, ct) =>
            {
                if (!await PreviewDatabase.HasPermission(connection, "ReadPhysical", ct)) throw new PreviewDeniedException();
                var result = await new StructuredPowerHedgeService(database).Calculate(connection, data, frame, body, ct);
                if (!await PreviewDatabase.HasPermission(connection, "ReadPhysical", ct)) throw new PreviewDeniedException();
                return result;
            }));

        // Power imports, power preview & settlement
        Task<IResult> PowerOperation(HttpContext c, string permission, Func<global::PreviewSession, NpgsqlConnection, CancellationToken, Task<IResult>> work) => host.Locked(c, session =>
        {
            ScheduleReads.RequireCurrent(host.Pin(session, null));
            return database.WithIdentity(host.Profile(session), permission, (connection, ct) => work(session, connection, ct), c.RequestAborted);
        });
        api.MapGet("/power-imports", (Func<HttpContext, Task<IResult>>)(c => PowerOperation(c, "ReadMarketData", async (_, connection, ct) => Results.Ok(await PowerHistory.Catalog(connection, ct)))));
        api.MapPost("/power-imports/period", (HttpContext c, PowerHistoryPeriodRequest body) => PowerOperation(c, "ReadMarketData", async (_, connection, ct) => Results.Ok(await PowerHistory.Period(connection, body, ct))));
        api.MapPost("/power-imports/history", (HttpContext c, PowerHistoryRequest body) => PowerOperation(c, "ReadMarketData", async (_, connection, ct) => Results.Ok(await PowerHistory.Read(connection, body, ct))));
        api.MapPost("/power/catalog", (HttpContext c, PowerCatalogRequest body) => PowerOperation(c, "ReadMarketData", async (session, connection, ct) =>
            Results.Ok(await scheduleReads.PowerCatalog(connection, await host.HydratePin(connection, session, host.Pin(session, body.SnapshotId), ct), ct))));
        api.MapPost("/power/preview", (HttpContext c, PowerPreviewRequest body) => PowerOperation(c, "ReadMarketData", async (session, connection, ct) =>
        {
            var products = (PowerPreview.ProductSet)await scheduleReads.PublishedProducts(connection, host.Pin(session, null), ct);
            var product = PowerPreview.SelectProduct(products, body.Product, body.ProductVersion);
            var frame = await host.HydrateFrame(connection, session, body.SnapshotId, ct);
            var data = await database.Read(connection, ct, observationIds: frame.ObservationIds);
            data = await SideCalendarPolicies.PrepareReferences(connection, data, [product.Calendar], ct);
            return Results.Ok(PowerPreview.Calculate(data, frame, body, products));
        }));
        api.MapPost("/power/settlement", (HttpContext c, PowerActualSettlementRequest body) => PowerOperation(c, "ReadMarketData", async (session, connection, ct) =>
            Results.Ok(await PowerActualSettlement.Calculate(connection, await PowerActualSettlement.ReadData(database, connection, ct),
                await host.HydrateFrame(connection, session, body.SnapshotId, ct), body,
                (PowerPreview.ProductSet)await scheduleReads.PublishedProducts(connection, host.Pin(session, null), ct), ct))));

        // PPA endpoints & settlement preview
        var ppaQuantities = new PpaQuantitiesStore(host.MarketReads, touStore);
        var ppaStore = new PpaStore(database, touStore);
        var settlementPreview = new PpaSettlementPreview(database, ppaStore);
        Task<IResult> SettlementOperation(HttpContext c, Guid snapshot, Func<NpgsqlConnection, InputFrame, CancellationToken, Task<(object Value, Guid Trade)>> work) => host.Locked(c, session =>
        {
            if (session.MarketContext is not null) throw new MarketDataException("settlement_context", "Use an explicit preview knowledge cutoff from current working data.");
            var raw = host.HeaderPpaFrame(session, snapshot);
            return database.WithIdentity(host.Profile(session), PpaSettlementPreview.Permission, async (connection, ct) =>
            {
                var frame = await host.Hydrate(connection, session, raw, ct);
                var result = await work(connection, frame, ct); ct.ThrowIfCancellationRequested();
                var bytes = PpaStore.Response(result.Value, PpaSettlementPreview.JsonOptions, PpaSettlementPreview.MaximumResponseBytes); ct.ThrowIfCancellationRequested();
                await settlementPreview.Recheck(connection, result.Trade, ct);
                return (IResult)new PpaJsonResult(bytes, 200);
            }, c.RequestAborted);
        });
        api.MapPost("/settlement/payment-lineages/read", (HttpContext c, PaymentLineagesReadRequest body) => SettlementOperation(c, body.SnapshotId, async (connection, frame, ct) => (await settlementPreview.ReadLineages(connection, frame, body, ct), body.TradeId)));
        api.MapPost("/settlement/payment-lineages/plan", (HttpContext c, PaymentLineageRequest body) => SettlementOperation(c, body.SnapshotId, async (connection, frame, ct) => (await settlementPreview.Plan(connection, frame, body, ct), body.TradeId)));
        api.MapPost("/settlement/ppa/preview", (HttpContext c, SettlementPreviewRequest body) => SettlementOperation(c, body.SnapshotId, (connection, frame, ct) => settlementPreview.Preview(connection, frame, body, ct)));

        Task<IResult> PpaOperation(HttpContext c, Guid? snapshot, string permission, Func<NpgsqlConnection, InputFrame?, CancellationToken, Task<object>> work, Func<NpgsqlConnection, InputFrame?, CancellationToken, Task>? recheck = null) => host.Locked(c, session =>
        {
            if (session.MarketContext is not null) throw new MarketDataException("ppa_historical", "Return to current working data; PPA history uses an explicit known-at cutoff.");
            var raw = snapshot is { } id ? host.HeaderPpaFrame(session, id) : null;
            return database.WithIdentity(host.Profile(session), permission, async (connection, ct) =>
            {
                if (!await PreviewDatabase.HasPermission(connection, "ReadTrades", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct)) throw new PreviewDeniedException();
                var frame = raw is null ? null : await host.Hydrate(connection, session, raw, ct);
                var value = await work(connection, frame, ct); ct.ThrowIfCancellationRequested();
                var bytes = PpaStore.Response(value); ct.ThrowIfCancellationRequested();
                if (!await PreviewDatabase.HasPermission(connection, "ReadTrades", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct)) throw new PreviewDeniedException();
                await ppaStore.Recheck(connection, frame, ct);
                if (value is PpaRevisionRefusal refusal) await ppaStore.RecheckRefusal(connection, refusal, ct);
                if (recheck is not null) await recheck(connection, frame, ct); ct.ThrowIfCancellationRequested();
                return (IResult)new PpaJsonResult(bytes, value is PpaRevisionRefusal ? 422 : 200);
            }, c.RequestAborted);
        });
        api.MapGet("/ppa/frames", (Func<HttpContext, Task<IResult>>)(c => host.Locked(c, session => database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
        {
            if (session.MarketContext is not null) throw new MarketDataException("ppa_historical", "PPA frames use explicit current-session bundle selection.");
            var candidates = await MarketCloses.HydrateVisible(connection, database.Manifest.CatalogId, [.. session.Frames.Values.Where(f => f.ContextId is null).OrderBy(f => f.At).ThenBy(f => f.Id)], null, ct);
            var frames = await ppaStore.FramesRead(connection, candidates, ct);
            var bytes = PpaStore.Response(PpaStore.FrameChoices(frames));
            await ppaStore.Recheck(connection, null, ct);
            foreach (var frame in frames) await ppaStore.Recheck(connection, frame, ct);
            return (IResult)new PpaJsonResult(bytes, 200);
        }, c.RequestAborted))));
        api.MapPost("/ppa/catalog", (HttpContext c, IntervalCurveCatalogRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.CatalogRead(connection, frame!, ct)));
        api.MapPost("/ppa/directory", (HttpContext c, PpaDirectoryRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Directory(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.KnownAt, "books", body.BookIds, ppaStore.ReferenceFor(frame!), ct)));
        api.MapPost("/ppa/schedules/pivot", (HttpContext c, PpaSchedulePivotRequest body) => PpaOperation(c, body.Preview?.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Pivot(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.Preview!.KnownAt, body.Preview.Scope, body.Preview.SelectedIds, body.Preview.ReferenceCatalogId, ct)));
        api.MapPost("/ppa/inspect", (HttpContext c, PpaInspectRequest body) => PpaOperation(c, body.Preview?.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Inspect(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.Preview!.KnownAt, body.Preview.Scope, body.Preview.SelectedIds, body.Preview.ReferenceCatalogId, ct)));
        api.MapPost("/ppa/break-even", (HttpContext c, PpaBreakEvenRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => new PpaBreakEvenStore(database, ppaStore).Solve(connection, frame!, body, ct)));
        api.MapPost("/ppa/validate", (HttpContext c, PpaValidateRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Validate(connection, frame!, body, ct)));
        api.MapPost("/ppa/preview", (HttpContext c, PpaPreviewRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Preview(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.KnownAt, body.Scope, body.SelectedIds, body.ReferenceCatalogId, ct)));
        api.MapPost("/ppa/pnl", (HttpContext c, PpaContractChangeRequest body) => host.Locked(c, session =>
        {
            if (session.MarketContext is not null) throw new MarketDataException("ppa_historical", "PPA close comparisons require explicit known-at cutoffs in working mode.");
            if (body.Opening is null || body.Closing is null) throw PpaCompiler.Error("ppa_pnl_scope", "Supply both exact close contexts.");
            var rawOpening = host.HeaderPpaFrame(session, body.Opening.SnapshotId);
            var rawClosing = host.HeaderPpaFrame(session, body.Closing.SnapshotId);
            return database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
            {
                if (!await PreviewDatabase.HasPermission(connection, "ReadTrades", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct)) throw new PreviewDeniedException();
                var opening = await host.Hydrate(connection, session, rawOpening, ct);
                var closing = await host.Hydrate(connection, session, rawClosing, ct);
                var value = await ppaStore.ContractChange(connection, opening, closing, body, ct);
                if (!await PreviewDatabase.HasPermission(connection, "ReadTrades", ct) || !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct)) throw new PreviewDeniedException();
                var bytes = PpaStore.Response(value); ct.ThrowIfCancellationRequested();
                await ppaStore.RecheckScope(connection, opening, body.Opening.KnownAt, body.Opening.Scope, body.Opening.SelectedIds, body.Opening.ReferenceCatalogId, ct);
                await ppaStore.RecheckScope(connection, closing, body.Closing.KnownAt, body.Closing.Scope, body.Closing.SelectedIds, body.Closing.ReferenceCatalogId, ct);
                await ppaStore.Recheck(connection, opening, ct); await ppaStore.Recheck(connection, closing, ct);
                await ppaStore.RequireContractClose(connection, opening, body.Opening.KnownAt, ct);
                await ppaStore.RequireContractClose(connection, closing, body.Closing.KnownAt, ct); ct.ThrowIfCancellationRequested();
                return (IResult)new PpaJsonResult(bytes, 200);
            }, c.RequestAborted);
        }));
        Task<IResult> SavePpa(HttpContext c, PpaWriteRequest body, string action) => host.Locked(c, async session =>
        {
            if (session.MarketContext is not null) throw new MarketDataException("ppa_historical", "Return to current working data to book or amend.");
            var frame = await host.PpaFrameAsync(session, body.SnapshotId, c.RequestAborted);
            var profile = host.Profile(session);
            var permission = action == "booked" ? "BookTrade" : "AmendTrade";
            var retained = new RetainedScheduleStore(database);
            var staged = false;
            if (action != "terminated")
            {
                var prepared = await database.WithIdentity(profile, permission, async (connection, ct) =>
                {
                    var status = JsonSerializer.SerializeToElement(await ppaStore.Status(connection, body.OperationId, ct), PpaStore.Json);
                    if (status.TryGetProperty("tradeId", out _)) return (Terms: (RetainedScheduleTerms?)null, Refusal: (IResult?)null);
                    if (action == "amended" && await ppaStore.AmendmentRefusal(connection, frame, body, ct) is { } refusal)
                    {
                        var bytes = PpaStore.Response(refusal);
                        await ppaStore.Recheck(connection, frame, ct); await ppaStore.RecheckRefusal(connection, refusal, ct);
                        return (Terms: (RetainedScheduleTerms?)null, Refusal: (IResult?)new PpaJsonResult(bytes, 422));
                    }
                    return (Terms: (RetainedScheduleTerms?)await ppaStore.PrepareScheduleTerms(connection, frame, body, action, ct), Refusal: (IResult?)null);
                }, c.RequestAborted);
                if (prepared.Refusal is not null) return prepared.Refusal;
                var terms = prepared.Terms;
                if (terms is not null)
                {
                    var preparation = terms.Generate(c.RequestAborted);
                    await retained.Stage(profile, body.OperationId, PpaStore.BookingCommand(frame, body, action), permission, body.TradeId, body.ExpectedRevision, preparation, c.RequestAborted);
                    staged = true;
                }
            }
            return await database.WithIdentity(profile, permission, async (connection, ct) =>
            {
                if (staged) await retained.Lock(connection, body.OperationId, ct);
                var value = await ppaStore.Save(connection, frame, body, action, ct);
                if (staged && value is not PpaRevisionRefusal)
                {
                    var instrument = await retained.Publish(connection, body.OperationId, ct);
                    await ppaStore.VerifyPublishedPrograms(connection, frame, body.OperationId, instrument, ct);
                }
                ct.ThrowIfCancellationRequested();
                var bytes = PpaStore.Response(value);
                await ppaStore.Recheck(connection, frame, ct);
                if (value is PpaRevisionRefusal refusal) await ppaStore.RecheckRefusal(connection, refusal, ct);
                else await ppaStore.RecheckWrite(connection, frame, body, ct);
                return (IResult)new PpaJsonResult(bytes, value is PpaRevisionRefusal ? 422 : 200);
            }, c.RequestAborted);
        });
        api.MapPost("/ppa/book", (HttpContext c, PpaWriteRequest body) => SavePpa(c, body, "booked"));
        api.MapPost("/ppa/amend", (HttpContext c, PpaWriteRequest body) => SavePpa(c, body, "amended")).WithMetadata(new SavesTradeChange());
        api.MapPost("/ppa/terminate", (HttpContext c, PpaWriteRequest body) => SavePpa(c, body, "terminated")).WithMetadata(new SavesTradeChange());
        api.MapPost("/ppa/status", (HttpContext c, PpaStatusRequest body) => PpaOperation(c, null, "ReadTrades", (connection, frame, ct) => ppaStore.Status(connection, body.OperationId, ct), async (connection, frame, ct) => { await ppaStore.Status(connection, body.OperationId, ct); }));
        api.MapPost("/ppa/editor", (HttpContext c, PpaEditorRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Editor(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.KnownAt, "trades", [body.TradeId], ppaStore.ReferenceFor(frame!), ct)));
        api.MapPost("/ppa/legs", (HttpContext c, PpaLegsRequest body) => PpaOperation(c, body.SnapshotId, "ReadTrades", (connection, frame, ct) => ppaStore.Legs(connection, frame!, body, ct), (connection, frame, ct) => ppaStore.RecheckScope(connection, frame!, body.KnownAt, "trades", [body.TradeId], ppaStore.ReferenceFor(frame!), ct)));
        api.MapPost("/ppa/quantities", (HttpContext c, PpaQuantityRequest body) => host.IntervalCurveRead(c, body.SnapshotId, (connection, pin, ct) => ppaQuantities.Quantities(connection, pin, body, ct)));
        api.MapPost("/ppa/capacity", (HttpContext c, PpaCapacityRequest body) => host.IntervalCurveRead(c, body.SnapshotId, (connection, pin, ct) => ppaQuantities.Capacity(connection, pin, body, ct)));
        api.MapPost("/ppa/profile", (HttpContext c, PpaProfileRequest body) => host.IntervalCurveRead(c, body.SnapshotId, (connection, pin, ct) => ppaQuantities.Profile(connection, pin, body, ct)));

        // REC inventory
        var recInventory = new RecInventoryStore(database);
        Task<IResult> RecInventoryOperation(HttpContext c, string permission,
            Func<NpgsqlConnection, ScheduleContext?, CancellationToken, Task<object>> work) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), permission, async (connection, ct) =>
            {
                async Task Require()
                {
                    if (!await PreviewDatabase.HasPermission(connection, "ReadTrades", ct) ||
                        !await PreviewDatabase.HasPermission(connection, "ReadMarketData", ct)) throw new PreviewDeniedException();
                }
                await Require();
                if (permission is "ConfigureRecInventory" or "RecordRecInventory") c.Items["rec_inventory_attempted"] = true;
                var result = await work(connection, session.MarketContext, ct);
                await Require();
                return Results.Ok(result);
            }, c.RequestAborted));
        api.MapPost("/rec/directory", (HttpContext c, RecInventoryDirectoryRequest body) => RecInventoryOperation(c, "ReadRecInventory",
            (connection, selected, ct) => recInventory.Directory(connection, body, selected, ct)));
        api.MapPost("/rec/read", (HttpContext c, RecInventoryReadRequest body) => RecInventoryOperation(c, "ReadRecInventory",
            (connection, selected, ct) => recInventory.Read(connection, body, selected, ct)));
        api.MapPost("/rec/account", (HttpContext c, RecInventoryAccountRequest body) => RecInventoryOperation(c, "ConfigureRecInventory",
            async (connection, selected, ct) => await recInventory.ConfigureAccount(connection, body, selected, ct)));
        api.MapPost("/rec/destination", (HttpContext c, RecInventoryDestinationRequest body) => RecInventoryOperation(c, "ConfigureRecInventory",
            async (connection, selected, ct) => await recInventory.ConfigureDestination(connection, body, selected, ct)));
        api.MapPost("/rec/record", (HttpContext c, RecInventoryWriteRequest body) => RecInventoryOperation(c, "RecordRecInventory",
            async (connection, selected, ct) => await recInventory.Record(connection, body, selected, ct)));
        api.MapPost("/rec/status", (HttpContext c, RecInventoryStatusRequest body) => RecInventoryOperation(c, "ReadRecInventory",
            async (connection, selected, ct) =>
            {
                if (selected is not null) throw new MarketDataException("historical_read_only", "Recover certificate command outcomes from current working data.");
                return await recInventory.Status(connection, body, ct);
            }));

        // ISO topology & LMP/auction routes
        api.MapIsoTopology(database, host.CurrentMarketOperation("iso_historical",
            "Return to working data to record ISO market topology, pricing nodes, remaps, multi-component LMPs, or auction clearing marks."));

        // REC forward trade routes
        var recTrades = new RecForwardStore(database);
        Task<IResult> RecTradeRead(HttpContext c, FuturesReadRequest body,
            Func<NpgsqlConnection, PreviewData, InputFrame, ScheduleContext, bool, CancellationToken, Task<object>> work) => host.TradingRead(c,
            body ?? throw new MarketDataException("rec_forward", "Select the shared financial context."), async (connection, view, ct) =>
            {
                using var visibility = new AsyncReadVisibility();
                var result = await tradeReads.Read(connection, view, data => work(connection, data, view.CalculationFrame, view.Context, view.Working, ct), ct,
                    referenceScope: ReferenceReadScope.AllVisible, observationScope: ObservationReadScope.ExactPins);
                await visibility.Seal().Require(connection, ct);
                return result;
            }, expectedConvention: RecForwardStore.Convention);
        api.MapPost("/rec/trades/catalog", (HttpContext c, RecForwardCatalogRequest body) => RecTradeRead(c, body.Context,
            (connection, data, frame, context, current, ct) => RecForwardCatalog.Read(connection, database, data, frame, context.KnownAt!, current, ct)));
        api.MapPost("/rec/trades/preview", (HttpContext c, RecForwardPreviewRequest body) => RecTradeRead(c, body.Context,
            async (connection, data, frame, context, _, ct) => await recTrades.Preview(connection, data, frame, SchedulePreview.ParseAt(context.KnownAt), body, ct)));
        api.MapPost("/rec/trades/get", (HttpContext c, RecForwardReadRequest body) => RecTradeRead(c, body.Context,
            async (connection, _, frame, context, _, ct) => (await recTrades.ReadExact(connection, frame, body.TradeId, body.Revision, ct)) with { RetainedSource = RetainedSideSource.From(frame, context) }));
        api.MapPost("/rec/trades/valuation", (HttpContext c, RecForwardReadRequest body) => RecTradeRead(c, body.Context,
            async (connection, _, frame, _, _, ct) => await recTrades.Value(connection, frame, body.TradeId, body.Revision, ct)));
        api.MapPost("/rec/trades/status", (HttpContext c, RecForwardStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover certificate trade outcomes from current working data.");
                return Results.Ok(await recTrades.Status(connection, body, ct));
            }, c.RequestAborted)));
        api.MapPost("/rec/trades/book", (HttpContext c, RecForwardBookRequest body) => host.Locked(c, async session =>
        {
            c.Items["rec_trade_attempted"] = true;
            if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Return to working data before booking a certificate trade.");
            var profile = host.Profile(session);
            var retained = new RetainedScheduleStore(database);
            var selected = await database.WithIdentity(profile, "BookTrade", async (connection, ct) =>
            {
                var receipt = await recTrades.RequestStatus(connection, body, ct);
                if (receipt is not null) return (Receipt: receipt, Prepared: (RecForwardPrepared?)null, Frame: (InputFrame?)null);
                if (body.Context is null || body.Context.KnowledgeMode != "current") throw new MarketDataException("historical_read_only", "Book from an explicitly selected working financial snapshot.");
                var pin = host.Pin(session, body.Context.SnapshotId);
                if (pin.Context is not null) throw new MarketDataException("historical_read_only", "Book from the selected working financial snapshot.");
                var hydrated = await host.Hydrate(connection, session, pin.RequireFrame(), ct);
                var view = await TradingView.Capture(connection, new KnowledgeResolver(database.Manifest.CatalogId), hydrated, ct);
                await view.Bind(connection, database.Manifest.CatalogId, ct);
                var frame = view.CalculationFrame; await TradingContext.Bind(connection, database.Manifest.CatalogId, frame, view.Context, ct);
                using var visibility = new AsyncReadVisibility();
                var data = await MarketInputSelection.Root(database, connection, frame, ct, referenceScope: ReferenceReadScope.AllVisible, includeCalendarDays: true);
                var prepared = await recTrades.PrepareBook(connection, data, frame, SchedulePreview.ParseAt(view.Context.KnownAt), body, ct);
                await visibility.Seal().Require(connection, ct);
                return (Receipt: (RecForwardBookingReceipt?)null, Prepared: (RecForwardPrepared?)prepared, Frame: (InputFrame?)frame);
            }, c.RequestAborted);
            if (selected.Receipt is not null) return Results.Ok(selected.Receipt);
            var prepared = selected.Prepared!;
            await retained.Stage(profile, body.OperationId, body, "BookTrade", null, null, prepared.Retained.Generate(c.RequestAborted), c.RequestAborted);
            return await database.WithIdentity(profile, "BookTrade", async (connection, ct) =>
            {
                await retained.Lock(connection, body.OperationId, ct);
                var receipt = await recTrades.Save(connection, selected.Frame!, body, prepared, ct);
                if (receipt.Changed && await retained.Publish(connection, body.OperationId, ct) != receipt.InstrumentId)
                    throw new MarketDataException("rec_forward_schedule", "Publish the exact independently retained certificate Side schedules.");
                return Results.Ok(receipt);
            }, c.RequestAborted);
        }));

        // Heat-rate call option & spread-mark routes
        var heatRateCalls = new HeatRateCallStore(database, touStore);
        api.MapPost("/heat-rate-calls/book", (HttpContext c, HeatRateCallBookRequest body) => host.Locked(c, async session =>
        {
            ImmutableArray<TouProductVersion> publishedBlocks = [];
            return Results.Ok(await host.TradingWrite(c, session, body.Context, "BookTrade",
                async (connection, data, frame, ct) => (object)(await heatRateCalls.Replay(connection, body, ct) is { } receipt
                    ? (Receipt: (HeatRateCallReceipt?)receipt, Prepared: (HeatRateCallPrepared?)null)
                    : (Receipt: (HeatRateCallReceipt?)null, Prepared: await heatRateCalls.Prepare(connection, data, frame, body, ct, publishedBlocks))),
                async (connection, frame, preparedObj, ct) =>
                {
                    var prepared = ((HeatRateCallReceipt? Receipt, HeatRateCallPrepared? Prepared))preparedObj;
                    return (object)(prepared.Receipt ?? await heatRateCalls.Save(connection, frame, body, prepared.Prepared!, ct));
                },
                beforeBind: async (connection, ct) => publishedBlocks = await touStore.Read(connection, ct)));
        }));
        api.MapPost("/heat-rate-calls/status", (HttpContext c, HeatRateCallStatusRequest body) => host.Locked(c, session =>
            database.WithIdentity(host.Profile(session), "ReadTrades", async (connection, ct) =>
            {
                if (host.Pin(session, null).Context is not null) throw new MarketDataException("historical_read_only", "Recover booking outcomes from current working data.");
                return Results.Ok(await heatRateCalls.Status(connection, body, ct));
            }, c.RequestAborted)));
        api.MapPost("/spread-marks/record", (HttpContext c, SpreadMarksRecordRequest body) => host.Locked(c, async session =>
        {
            if (host.Pin(session, null).Context is not null || body.Context is null) throw new MarketDataException("historical_read_only", "Return to working data before marking.");
            var frame = await host.FrameAsync(session, body.Context.SnapshotId, c.RequestAborted);
            return Results.Ok(await database.WithIdentity(host.Profile(session), null, (connection, ct) => heatRateCalls.RecordMarks(connection, frame, body, ct), c.RequestAborted));
        }));
        Task<IResult> HeatRateCallRead(HttpContext c, FuturesReadRequest context, Func<NpgsqlConnection, TradingView, CancellationToken, Task<object>> work,
            Func<NpgsqlConnection, TradingReadSelection, CancellationToken, Task>? initialAdmission = null) => host.TradingRead(c,
            context ?? throw new MarketDataException("heat_rate_call_terms", "Select the shared financial context."), async (connection, view, ct) =>
            {
                using var visibility = new AsyncReadVisibility();
                var result = await tradeReads.ReadBound(connection, view, () => work(connection, view, ct), ct);
                await visibility.Seal().Require(connection, ct);
                return result;
            }, expectedConvention: HeatRateCallStore.Convention, initialAdmission: initialAdmission);
        api.MapPost("/spread-marks/read", (HttpContext c, SpreadMarksReadRequest body) => HeatRateCallRead(c, body.Context,
            async (connection, _, ct) => await heatRateCalls.ReadMarks(connection, body, ct)));
        api.MapPost("/heat-rate-calls/catalog", (HttpContext c, FuturesReadRequest body) =>
        {
            ImmutableArray<TouProductVersion> publishedBlocks = [];
            return HeatRateCallRead(c, body, async (connection, view, ct) =>
            {
                var frame = view.CalculationFrame;
                return await heatRateCalls.Choices(connection, await MarketInputSelection.Root(database, connection, frame, ct, referenceScope: ReferenceReadScope.AllVisible), frame, ct, publishedBlocks);
            }, initialAdmission: async (connection, selection, ct) => { if (selection.Working) publishedBlocks = await touStore.Read(connection, ct); });
        });
        api.MapPost("/heat-rate-calls/get", (HttpContext c, HeatRateCallReadRequest body) => HeatRateCallRead(c, body.Context,
            async (connection, view, ct) => await heatRateCalls.Read(connection, view.CalculationFrame, body.TradeId, ct)));

        // ISO FTR/CRR obligations, options, ARRs, billing determinants, and auction bid portfolios
        var isoFtrOperation = host.CurrentMarketOperation(
            "iso_ftr_historical",
            "Return to working data to book ISO FTR/CRR obligations, stage or book awards, or record funding and payments.");
        api.MapIsoFtr(database, isoFtrOperation);
        api.MapIsoFtrSlice3(
            database,
            host.CurrentMarketOperation(
                "iso_ftr_historical",
                "Return to working data to book ISO FTR/CRR options, record billing determinants, allocate or convert ARRs, or stage auction bid portfolios."),
            host.MarginTradingOperation);
        api.MapIsoVirtuals(
            database,
            host.CurrentMarketOperation(
                "iso_virtual_historical",
                "Return to working data to book ISO virtuals, stage awards, or record determinations."));
    }
}
