namespace OpenEtrm.Api;

public delegate Task<IResult> SessionFuturesOperation(
    HttpContext context,
    Guid snapshotId,
    Func<Npgsql.NpgsqlConnection, PreviewData, InputFrame, TradingView, CancellationToken, Task<object>> run,
    bool requireScenario);

public static class ExchangeIntakeRoutes
{
    public static void MapExchangeIntake(
        this RouteGroupBuilder api,
        PreviewDatabase database,
        FuturesStore futuresStore,
        CustomCurveOperation operation,
        SessionFuturesOperation sessionFuturesOperation,
        bool syntheticImportEnabled)
    {
        api.MapGet("/exchange-intake", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadMarketData", ContextVersions.CatalogueSnapshot(context.Request.Query),
                async (connection, pin, ct) => Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).Read(connection, pin, ct)))));

        api.MapPost("/exchange-intake/mappings/save", (HttpContext context, ExchangeContractMappingSaveRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).SaveMapping(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/synthetic/settlements", (HttpContext context, SyntheticSettlementImportRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportSyntheticSettlements(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/import/settlements", (HttpContext context, ImportRetainedSettlementsRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportRetainedSettlements(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/settlements/promote", (HttpContext context, PromoteExchangeSettlementRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).PromoteSettlement(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/synthetic/clearing-statements", (HttpContext context, SyntheticClearingStatementImportRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportSyntheticClearingStatement(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/import/clearing-statements", (HttpContext context, ImportRetainedClearingStatementsRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportRetainedClearingStatements(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/clearing-statements/reconcile", (HttpContext context, ReconcileClearingStatementRequest request) =>
        {
            if (request is { Mode: "InternalBooks" })
            {
                var requireScenario = !string.IsNullOrWhiteSpace(request.ScenarioShockFraction);
                return sessionFuturesOperation(context, request.SnapshotId, async (connection, data, frame, view, ct) =>
                    await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled)
                        .ReconcileClearingStatementWithInternalBooks(connection, data, frame, PinnedContext.Exact(view.Context), request, ct),
                    requireScenario);
            }
            return operation(context, "ReadMarketData", request.SnapshotId,
                async (connection, pin, ct) => Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ReconcileClearingStatement(connection, pin, request, ct)));
        });

        api.MapPost("/exchange-intake/synthetic/executions", (HttpContext context, SyntheticExecutionImportRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportSyntheticExecutions(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/import/executions", (HttpContext context, ImportRetainedExecutionsRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ImportRetainedExecutions(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/account-mappings/save", (HttpContext context, ExchangeAccountMappingSaveRequest request) =>
            operation(context, "BookTrade", null,
                async (connection, _, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).SaveAccountMapping(connection, request, ct));
                }));

        api.MapPost("/exchange-intake/executions/book", (HttpContext context, BookExchangeExecutionRequest request) =>
            operation(context, "BookTrade", request.SnapshotId,
                async (connection, pin, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).BookExecution(connection, pin, request, ct));
                },
                replay: async (connection, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    var replayed = await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ReplayExecutionBooking(connection, request, ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                }));

        api.MapPost("/exchange-intake/executions/amend", (HttpContext context, AmendExchangeExecutionRequest request) =>
            operation(context, "AmendTrade", request.SnapshotId,
                async (connection, pin, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    return Results.Ok(await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).AmendExecution(connection, pin, request, ct));
                },
                replay: async (connection, ct) =>
                {
                    context.Items["exchange_intake_attempted"] = true;
                    var replayed = await new ExchangeIntakeStore(database, futuresStore, syntheticImportEnabled).ReplayExecutionAmendment(connection, request, ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                })).WithMetadata(new SavesTradeChange());
    }
}
