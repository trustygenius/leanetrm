using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

/// <summary>
/// Shared resolved volatility and correlation market for structured portfolios (HRCO, Gas Exercise, Gas Swing) and
/// single-trade valuations (D512 Increment 8A / D537). Resolves direct curve marks and explicit ATM (k = 0) listed-option
/// surface bindings cleanly under the exact certified context with zero silent fallback.
/// </summary>
internal sealed record ResolvedPortfolioVolatilityMarket(
    ImmutableDictionary<(string Curve, DateOnly Month), VolatilityInput> Volatilities,
    ImmutableDictionary<(string FirstCurve, string SecondCurve, DateOnly Month), (string Correlation, Guid MarkId)> Correlations,
    ImmutableArray<RetainedCurveVolSurfaceBinding> CurveVolBindings,
    ImmutableArray<RetainedVolSurfaceBinding> VolSurfaceBindings,
    ImmutableDictionary<Guid, BoundVolSurface> BoundVolSurfaces);

internal static class PortfolioVolatilityMarket
{
    private static readonly DateOnly MinMonth = new(1901, 1, 1);
    private static readonly DateOnly MaxMonth = new(2199, 12, 1);

    internal static async Task<ResolvedPortfolioVolatilityMarket> Resolve(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        MarketSnapshot snapshot,
        DateOnly businessDate,
        ImmutableArray<(string Curve, DateOnly Month)> volatilityRequests,
        bool includeCorrelations,
        FuturesOptionValuationPolicy? optionPolicy,
        ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? workerVolSurfaces,
        ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? workerCurveVolBindings,
        CancellationToken ct)
    {
        var distinctRequests = volatilityRequests.IsDefaultOrEmpty
            ? ImmutableArray<(string Curve, DateOnly Month)>.Empty
            : [.. volatilityRequests.Distinct()];
        if (distinctRequests.IsEmpty)
        {
            return new(
                ImmutableDictionary<(string, DateOnly), VolatilityInput>.Empty,
                ImmutableDictionary<(string, string, DateOnly), (string, Guid)>.Empty,
                [], [], ImmutableDictionary<Guid, BoundVolSurface>.Empty);
        }

        var defRevId = data.DefinitionRevision.RevisionId;
        var distinctCurves = distinctRequests.Select(r => r.Curve).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
        var distinctMonths = distinctRequests.Select(r => r.Month).Distinct().Order().ToImmutableArray();

        // 1. Resolve active certified curve-to-surface bindings (either worker-fenced or interactive via security RPC).
        var curveBindings = ImmutableArray.CreateBuilder<RetainedCurveVolSurfaceBinding>();
        var atmBoundByCurve = new Dictionary<string, RetainedCurveVolSurfaceBinding>(StringComparer.Ordinal);

        if (workerCurveVolBindings is not null)
        {
            var unpinned=distinctCurves.Where(curve=>!workerCurveVolBindings.ContainsKey((defRevId,curve))).ToArray();
            await CurveVolSurfaceBindingStore.RequireUnboundWorkerCurves(connection,catalog,defRevId,unpinned,ct);
            foreach (var curve in distinctCurves)
            {
                if (workerCurveVolBindings.TryGetValue((defRevId, curve), out var pinned))
                {
                    var retained = pinned.Retained;
                    curveBindings.Add(retained);
                    if (retained.SourceMode == CurveVolatilityTermStructures.ListedSurfaceAtmMode)
                        atmBoundByCurve[curve] = retained;
                }
            }
        }
        else
        {
            var contextId = snapshot.Knowledge?.ContextId
                ?? throw new MarketDataException("curve_vol_surface_binding_context", "Volatility resolution requires a certified knowledge context.");
            var owners = distinctCurves.Select(code => new CurveVolShockOwner(catalog, defRevId, code)).ToImmutableArray();
            var states = await CurveVolSurfaceBindingStore.ReadActive(connection, catalog, contextId, snapshot.ValuationAt, owners, ct);
            foreach (var state in states)
            {
                if (state.Selected is { } sel)
                {
                    var retained = new RetainedCurveVolSurfaceBinding(
                        defRevId, sel.Owner.CurveCode, sel.Id, sel.Revision,
                        sel.SourceMode, sel.Product, sel.CoordinateRule, sel.SliceMatchingRule);
                    curveBindings.Add(retained);
                    if (sel.SourceMode == CurveVolatilityTermStructures.ListedSurfaceAtmMode)
                        atmBoundByCurve[sel.Owner.CurveCode] = retained;
                }
            }
        }

        var volatilities = ImmutableDictionary.CreateBuilder<(string Curve, DateOnly Month), VolatilityInput>();
        var surfacePins = ImmutableArray.CreateBuilder<RetainedVolSurfaceBinding>();
        var boundSurfaces = ImmutableDictionary.CreateBuilder<Guid, BoundVolSurface>();

        // 2. For curves bound to listed option surfaces (listed_surface_atm_v1), resolve exact ATM (k = 0) volatilities.
        if (atmBoundByCurve.Count > 0)
        {
            var resolvedByProduct = new Dictionary<VolSurfaceProductRef, (BoundVolSurface Surface, RetainedVolSurfaceBinding Pin, Dictionary<DateOnly, ImmutableArray<SurfaceSliceKey>> SlicesByMonth)>();
            foreach (var productGroup in atmBoundByCurve.Values.GroupBy(b => b.Product!))
            {
                var product = productGroup.Key;
                var productRow = await ReadOptionProduct(connection, data, product, ct);
                var exerciseStyle = productRow.Text("exercise_style");
                var underlyingProductCode = productRow.Text("underlying_product_code");
                var solverPolicyId = exerciseStyle == FuturesOptionTerms.European
                    ? optionPolicy?.European?.NumericalPolicy
                    : optionPolicy?.NumericalPolicy;
                OptionNumericalPolicy? requiredSolver = solverPolicyId is null
                    ? null
                    : OptionNumericalPolicies.Require(solverPolicyId);

                var (surface, pin) = await VolSurfaceBindingStore.ResolveBoundSurface(
                    connection, catalog, data, frame, snapshot, businessDate, product, requiredSolver, workerVolSurfaces, ct);
                surfacePins.Add(pin);
                boundSurfaces[surface.Source.SurfaceRevisionId] = surface;

                var underlyingCodes = surface.Result.Expiries
                    .Select(e => e.UnderlyingCode)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                var deliveryMonthsByCode = await ReadUnderlyingDeliveryMonths(connection, product, underlyingProductCode, underlyingCodes, ct);

                var slicesByMonth = new Dictionary<DateOnly, ImmutableArray<SurfaceSliceKey>>();
                foreach (var expiry in surface.Result.Expiries)
                {
                    if (!deliveryMonthsByCode.TryGetValue(expiry.UnderlyingCode, out var deliveryMonth))
                        continue;
                    var sliceKey = new SurfaceSliceKey(expiry.ExpiryAt.ToUniversalTime(), expiry.UnderlyingCode);
                    slicesByMonth[deliveryMonth] = slicesByMonth.TryGetValue(deliveryMonth, out var existing)
                        ? existing.Add(sliceKey)
                        : [sliceKey];
                }
                resolvedByProduct[product] = (surface, pin, slicesByMonth);
            }

            foreach (var (curve, month) in distinctRequests)
            {
                if (!atmBoundByCurve.TryGetValue(curve, out var curvePin))
                    continue;
                var (surface, _, slicesByMonth) = resolvedByProduct[curvePin.Product!];
                if (!slicesByMonth.TryGetValue(month, out var candidates) || candidates.IsDefaultOrEmpty)
                {
                    throw new MarketDataException("vol_surface_slice_missing",
                        $"Curve '{curve}' is bound to listed option surface '{surface.ProductCode}', which has no expiry slice for delivery month {month:yyyy-MM}.");
                }
                if (candidates.Length > 1)
                {
                    throw new MarketDataException("vol_surface_slice_ambiguous",
                        $"Curve '{curve}' is bound to listed option surface '{surface.ProductCode}', which has {candidates.Length} expiry slices matching delivery month {month:yyyy-MM}.");
                }
                var slice = candidates[0];
                var (atmValue, atmTransport) = CurveVolatilityTermStructures.ResolveAtmVolatility(surface, slice);
                var curveKey = new CurveKey(data.DefinitionRevision, curve);
                var inputId = CurveVolatilityTermStructures.AtmVolatilityInputId(
                    curvePin.BindingId, surface.Source.SurfaceRevisionId, slice, curveKey, month);
                volatilities[(curve, month)] = new VolatilityInput(inputId, atmValue, VolatilityInput.Annualized)
                {
                    SurfaceId = surface.Source.SurfaceRevisionId,
                    BucketMonth = month,
                    SourceKind = VolatilityInput.SurfaceAtmForwardSource,
                    Transport = atmTransport
                };
            }
        }

        // 3. Read direct curve volatility marks (for direct/unbound curves) and correlation marks (when requested).
        var directCurves = distinctCurves.Where(c => !atmBoundByCurve.ContainsKey(c)).ToArray();
        var curvesToQuery = includeCorrelations ? distinctCurves.ToArray() : directCurves;
        var correlations = ImmutableDictionary.CreateBuilder<(string FirstCurve, string SecondCurve, DateOnly Month), (string Correlation, Guid MarkId)>();

        if (curvesToQuery.Length > 0 && !distinctMonths.IsEmpty)
        {
            foreach (var monthChunk in distinctMonths.Chunk(240))
            {
                await using var query = ScheduleStore.Command(
                    connection,
                    "SELECT security.read_curve_marks($1,$2,$3::text[],$4::date[])::text",
                    catalog, defRevId, curvesToQuery, monthChunk);
                JsonElement result;
                try
                {
                    result = JsonSerializer.Deserialize<JsonElement>((string)(await query.ExecuteScalarAsync(ct))!);
                }
                catch (PostgresException error) when (error.SqlState == "42501" && error.MessageText == "spread_mark_denied")
                {
                    throw new PreviewDeniedException();
                }

                foreach (var row in result.GetProperty("volatilities").EnumerateArray())
                {
                    var curveCode = row.Text("curve");
                    if (atmBoundByCurve.ContainsKey(curveCode))
                        continue;
                    var month = ParseMonth(row.Text("month"));
                    var targetId = CurveVolatilityTermStructures.TargetId(catalog, defRevId, curveCode);
                    volatilities[(curveCode, month)] = new VolatilityInput(row.Id("markId"), row.Text("volatility"), VolatilityInput.Annualized)
                    {
                        SurfaceId = targetId,
                        BucketMonth = month,
                        SourceKind = VolatilityInput.CurveTermStructureSource
                    };
                }

                if (includeCorrelations)
                {
                    foreach (var row in result.GetProperty("correlations").EnumerateArray())
                    {
                        var first = row.Text("firstCurve");
                        var second = row.Text("secondCurve");
                        var month = ParseMonth(row.Text("month"));
                        correlations[(first, second, month)] = (row.Text("correlation"), row.Id("markId"));
                    }
                }
            }
        }

        return new(
            volatilities.ToImmutable(),
            correlations.ToImmutable(),
            [.. curveBindings.OrderBy(b => b.DefinitionRevisionId).ThenBy(b => b.CurveCode, StringComparer.Ordinal)],
            [.. surfacePins.OrderBy(b => b.DefinitionRevisionId).ThenBy(b => b.Product.Code, StringComparer.Ordinal)],
            boundSurfaces.ToImmutable());
    }

    internal static (string First, string Second) CanonicalPair(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    private static DateOnly ParseMonth(string text)
    {
        if (!DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ||
            month < MinMonth || month > MaxMonth)
            throw new MarketDataException("curve_mark_input", "Curve volatility marks require valid yyyy-MM delivery months.");
        return month;
    }

    private static async Task<JsonElement> ReadOptionProduct(NpgsqlConnection connection, PreviewData data, VolSurfaceProductRef product, CancellationToken ct)
    {
        if (data.ReferenceRevision.CatalogId == product.ReferenceCatalogId &&
            data.ReferenceRevision.RevisionId == product.ReferenceRevisionId &&
            data.References.TryGetValue("futures_option_products", out var rows) &&
            rows.FirstOrDefault(r => r.Text("code") == product.Code) is { ValueKind: JsonValueKind.Object } cached)
            return cached;

        var fetched = await PreviewDatabase.Rows(connection,
            """
            SELECT row_to_json(t)::text FROM (
              SELECT code, underlying_product_code, exercise_style, name
              FROM ref_data.futures_option_products
              WHERE catalog_id = $1 AND revision_id = $2 AND code = $3
            ) t
            """,
            [product.ReferenceCatalogId, product.ReferenceRevisionId, product.Code], ct);
        if (fetched.Length != 1)
            throw new MarketDataException("vol_surface_binding_product", $"Option product '{product.Code}' is unavailable in this reference revision.");
        return fetched[0];
    }

    private static async Task<Dictionary<string, DateOnly>> ReadUnderlyingDeliveryMonths(
        NpgsqlConnection connection, VolSurfaceProductRef product, string underlyingProductCode, string[] underlyingCodes, CancellationToken ct)
    {
        var map = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        if (underlyingCodes.Length == 0) return map;

        var rows = await PreviewDatabase.Rows(connection,
            """
            SELECT row_to_json(t)::text FROM (
              SELECT code, delivery_from, delivery_to
              FROM ref_data.futures_series
              WHERE catalog_id = $1 AND revision_id = $2 AND product_code = $3 AND code = ANY($4::text[])
            ) t
            """,
            [product.ReferenceCatalogId, product.ReferenceRevisionId, underlyingProductCode, underlyingCodes], ct);
        foreach (var row in rows)
        {
            var code = row.Text("code");
            var from = DateOnly.ParseExact(row.Text("delivery_from"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var to = DateOnly.ParseExact(row.Text("delivery_to"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (from.Day == 1 && to == from.AddMonths(1))
                map[code] = from;
        }
        return map;
    }
}
