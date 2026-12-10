using System.Collections.Immutable;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

namespace OpenEtrm.Api;

/// <summary>Optional OTC option pricing request attached to an off-anchor volatility coordinate lookup (D512 Increment 7 / D575).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceCoordinateOptionRequest(
    [property: JsonRequired] string Right,
    [property: JsonRequired] string Dynamics);

/// <summary>Authorized read request to resolve an off-anchor (underlying, strike, expiry) coordinate on a fitted volatility surface.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceCoordinateRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] string Product,
    [property: JsonRequired] string Model,
    [property: JsonRequired] VolSurfaceDefinitionSelection SurfaceDefinition,
    [property: JsonRequired] string UnderlyingCode,
    [property: JsonRequired] string Strike,
    [property: JsonRequired] DateTimeOffset ExpiryAt,
    Guid? DefinitionRevisionId = null,
    VolSurfaceCoordinateOptionRequest? Option = null);

/// <summary>
/// Authorized HTTP read handler for POST /api/vol-surfaces/coordinate (D512 Increment 7 / D575).
/// Evaluates off-anchor strike/time volatility coordinates strictly under the stored surface definition's
/// explicit policies and optionally prices a synthetic OTC Call/Put option with sticky-strike or
/// sticky-moneyness Greeks and bracketing-slice vega decomposition (zero implied-vol solver calls).
/// </summary>
internal static class VolSurfaceCoordinateRead
{
    private static readonly LatticeDecimal Zero = LatticeDecimal.Parse("0");
    private static readonly LatticeDecimal One = LatticeDecimal.Parse("1");
    private static readonly LatticeDecimal Two = LatticeDecimal.Parse("2");
    private static readonly LatticeDecimal Point = LatticeDecimal.Parse("0.01");

    internal static async Task<object> Read(
        NpgsqlConnection connection,
        PreviewDatabase database,
        TradingView view,
        VolSurfaceCoordinateRequest body,
        CancellationToken ct)
    {
        var (underlyingCode, strike, optionSpec) = ValidateRequest(body);
        var (manifest, key, selected) = await VolSurfaceStore.LocateWithSelected(
            connection, database, view, body.Product, body.Model, body.DefinitionRevisionId, body.SurfaceDefinition, ct);
        var stored = await VolSurfaceStore.Value(connection, VolSurfaceStore.StoredSurface, key, ct);
        if (stored is null)
            throw new MarketDataException("vol_surface_missing",
                "No fitted volatility surface exists for this product and surface definition at this close.");

        var surfaceDef = stored["surfaceDefinition"] as JsonObject;
        var revisionId = stored["revision"]!.GetValue<Guid>();
        var solverPolicy = stored["solverPolicy"]!.GetValue<string>();
        var valuationAt = view.CalculationFrame.At;
        var decoded = VolSurfaceStore.DecodeContent(stored["content"]!);

        var defId = surfaceDef?["id"]?.GetValue<Guid>() ?? body.SurfaceDefinition.Id;
        var defVersion = surfaceDef?["version"]?.GetValue<int>() ?? body.SurfaceDefinition.Version;
        var transportWingRule = surfaceDef?["transportWingRule"]?.GetValue<string>();
        var arbitragePolicy = surfaceDef?["arbitragePolicy"]?.GetValue<string>();
        var strikeInterp = surfaceDef?["strikeInterpolationPolicy"]?.GetValue<string>();
        var strikeExtrap = surfaceDef?["strikeExtrapolationPolicy"]?.GetValue<string>();
        var timeInterp = surfaceDef?["timeInterpolationPolicy"]?.GetValue<string>();

        var anchor = new VolSurfaceAnchorRef(defId, defId, defVersion, revisionId);
        var bound = new BoundVolSurface(anchor, body.Product, body.Model, solverPolicy, valuationAt, decoded,
            ImmutableHashSet<Guid>.Empty, false)
        {
            TransportWingRule = transportWingRule,
            ArbitragePolicy = arbitragePolicy,
            StrikeInterpolationPolicy = strikeInterp,
            StrikeExtrapolationPolicy = strikeExtrap,
            TimeInterpolationPolicy = timeInterp,
        };

        // Resolve coordinate and validate policies/arbitrage receipt BEFORE loading full market data.
        var query = new SurfaceCoordinateQuery(underlyingCode, strike, body.ExpiryAt);
        var resolved = VolSurfaceCoordinates.Resolve(bound, query);

        object? optionPayload = null;
        if (optionSpec is { } opt)
        {
            var data = await database.Read(connection, ct, ppaBundle: selected.Source, observationIds: selected.Frame.ObservationIds);
            optionPayload = await PriceOtcOption(
                connection, manifest, data, selected.Frame, view, stored,
                bound, resolved, opt.Right, opt.Dynamics, ct);
        }

        return new
        {
            snapshotId = view.Frame.Id,
            definitionRevisionId = manifest.RevisionId,
            product = body.Product,
            model = body.Model,
            solverPolicy,
            surfaceRevisionId = revisionId,
            surfaceDefinition = surfaceDef?.DeepClone(),
            valuationAt = valuationAt.ToUniversalTime(),
            coordinate = new
            {
                underlyingCode = resolved.UnderlyingCode,
                strike = resolved.Strike.ToString(),
                expiryAt = resolved.ExpiryAt.ToUniversalTime(),
                futures = resolved.Futures.ToString(),
                yearFraction = resolved.YearFraction.ToString(),
                logMoneyness = resolved.LogMoneyness.ToString(),
                volatility = resolved.Volatility.ToString(),
                totalVariance = resolved.TotalVariance.ToString(),
                strikeMode = resolved.StrikeMode,
                extrapolated = resolved.Extrapolated,
                bracketingStrikes = resolved.BracketingStrikes.Select(s => s.ToString()).ToArray(),
                timeMode = resolved.TimeMode,
                bracketingSlices = resolved.BracketingExpiries.Select(s => new
                {
                    expiryAt = s.ExpiryAt.ToUniversalTime(),
                    underlyingCode = s.UnderlyingCode,
                    yearFraction = s.YearFraction.ToString(),
                    volatility = s.Volatility.ToString(),
                    totalVariance = s.TotalVariance.ToString(),
                    strikeMode = s.StrikeMode,
                    extrapolated = s.Extrapolated,
                    bracketingStrikes = s.BracketingStrikes.Select(k => k.ToString()).ToArray(),
                }).ToArray(),
            },
            policies = new
            {
                transportWingRule,
                arbitragePolicy,
                strikeInterpolationPolicy = strikeInterp,
                strikeExtrapolationPolicy = strikeExtrap,
                timeInterpolationPolicy = timeInterp,
            },
            option = optionPayload,
        };
    }

    internal static (string UnderlyingCode, ExactDecimal Strike, (OptionRight Right, string Dynamics)? Option) ValidateRequest(
        VolSurfaceCoordinateRequest? body)
    {
        if (body is null)
            throw new MarketDataException("vol_surface_coord_input", "Supply the volatility surface coordinate request.");
        if (body.SurfaceDefinition is null || body.SurfaceDefinition.Id == Guid.Empty ||
            body.SurfaceDefinition.Version is < 1 or > VolSurfaceDefinitions.MaxVersion)
            throw new MarketDataException("vol_surface_definition_required",
                VolSurfaceDefinitionStore.Refusal("vol_surface_definition_required"));
        if (string.IsNullOrWhiteSpace(body.Product))
            throw new MarketDataException("vol_surface_product", "Name the option product.");
        VolModels.Require(body.Model);
        var underlyingCode = body.UnderlyingCode?.Trim() ?? "";
        if (underlyingCode.Length == 0)
            throw new MarketDataException("vol_surface_coord_input", "State an exact underlying futures series code.");
        ExactDecimal strike;
        try
        {
            strike = ExactDecimal.Parse(body.Strike?.Trim() ?? "");
        }
        catch (MarketDataException error)
        {
            throw new MarketDataException("vol_surface_coord_input", "Supply a valid strictly positive strike decimal.", error);
        }
        if (strike.CompareTo(default) <= 0)
            throw new MarketDataException("vol_surface_coord_input", "Strike must be strictly positive.");

        (OptionRight Right, string Dynamics)? optionSpec = null;
        if (body.Option is { } opt)
        {
            var right = opt.Right?.Trim() switch
            {
                "call" => OptionRight.Call,
                "put" => OptionRight.Put,
                _ => throw new MarketDataException("vol_surface_coord_input", "Choose an option right of call or put."),
            };
            var dynamics = VolSurfaceDynamics.Require(opt.Dynamics);
            optionSpec = (right, dynamics);
        }
        return (underlyingCode, strike, optionSpec);
    }

    private static async Task<object> PriceOtcOption(
        NpgsqlConnection connection,
        PreviewManifest manifest,
        PreviewData data,
        InputFrame frame,
        TradingView view,
        JsonNode stored,
        BoundVolSurface bound,
        SurfaceCoordinateResult resolved,
        OptionRight right,
        string dynamics,
        CancellationToken ct)
    {
        var reference = new ReferenceRevision(manifest.ReferenceCatalogId, manifest.ReferenceRevisionId);
        var productRows = data.ReferenceRows("futures_option_products", "code", bound.ProductCode).ToArray();
        if (productRows.Length != 1)
            throw new MarketDataException("vol_surface_product", "The selected option product is not in this market.");
        var productRow = productRows[0];
        var underlyingProductCode = productRow.Text("underlying_product_code");
        var underlyingSeriesRows = data.ReferenceRows("futures_series", "code", resolved.UnderlyingCode).ToArray();
        if (underlyingSeriesRows.Length != 1 || underlyingSeriesRows[0].Text("product_code") != underlyingProductCode)
            throw new MarketDataException("option_underlying_missing",
                "The selected underlying futures series does not belong to this option product.");

        var underlyingRequest = FuturesOptionPricing.UnderlyingRequest(
            data.Model, new ReferenceKey(reference, resolved.UnderlyingCode), FuturesOptionPricing.DailySettlement);

        var exerciseStyle = productRow.Text("exercise_style");
        if (VolSurfaceStore.SolverPolicy(exerciseStyle) != bound.SolverPolicy)
            throw new MarketDataException("vol_surface_solver_policy",
                "The stored surface solver policy does not match the option product's exercise style.");

        var quoteRow = data.ReferenceRows("quote_specifications", "code", productRow.Text("quote_code")).Single();
        var underlyingProductRow = data.ReferenceRows("futures_products", "code", underlyingProductCode).Single();

        var currency = new ReferenceKey(reference, quoteRow.Text("currency_code"));
        var quantity = new ReferenceKey(reference, quoteRow.Text("quantity_code"));
        var priceUnit = new PriceUnit(currency, quantity, quoteRow.Number("multiplier"));
        var labels = await ReferenceDisplay.Read(connection, [priceUnit], ct);

        var snapshot = MarketSnapshotBinding.Bind(data.Snapshot(frame), view.Context.ContextId!.Value,
            SchedulePreview.ParseAt(view.Context.KnownAt));
        var mapping = await SwapStore.CurrencyDefault(connection, manifest.CatalogId, data, frame, currency, ct);
        var paymentKey = new SidePaymentKey(Guid.NewGuid(), 0, resolved.ExpiryAt, currency) { Timing = ValueTimingKind.Instant };
        var discounting = CurrencyDefaultDiscounting.Covering([paymentKey], snapshot, true, mapping, out var uncovered);
        if (!uncovered.IsEmpty)
            throw new MarketDataException("discount_coverage",
                "The currency default discount curve does not cover the requested option expiry.");
        var discountFactor = LatticeDecimal.From(discounting.Resolve([paymentKey], snapshot).Single().DiscountFactor);

        var numerical = OptionNumericalPolicies.Require(bound.SolverPolicy);
        var terms = new FuturesOptionTerms(right, resolved.Strike, resolved.ExpiryAt, exerciseStyle, "exercise_into_future");
        var valuationAt = bound.ValuationAt;

        var basePrice = FuturesOptionModels.UnitPrice(terms, resolved.Futures, resolved.Volatility, discountFactor, valuationAt, numerical, ct);

        // Underlying price bump = one explicit futures outright tick from ref_data.futures_products.
        var futuresTick = underlyingProductRow.Number("outright_tick_size");
        if (futuresTick.CompareTo(default) <= 0)
            throw new MarketDataException("vol_surface_coord_input",
                "The underlying futures product lacks a positive outright tick size.");
        var dF = LatticeDecimal.From(futuresTick);
        var fUp = resolved.Futures + dF;
        var fDown = resolved.Futures - dF;
        if (fDown.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_input",
                "Underlying futures price minus one tick is not positive.");

        LatticeDecimal volUpF;
        LatticeDecimal volDownF;
        if (dynamics == VolSurfaceDynamics.StickyMoneynessModel)
        {
            var volInput = new VolatilityInput(Guid.NewGuid(), resolved.Volatility.ToString(), VolatilityInput.Annualized)
            {
                SurfaceId = bound.Source.SurfaceRevisionId,
                SourceKind = VolatilityInput.SurfaceOffAnchorSource,
                Transport = resolved.Transport with { Underlying = underlyingRequest },
            };
            volUpF = LatticeDecimal.Parse(VolSurfaceTransport.TransportVolatility(volInput, fUp).Format(30, MidpointRounding.ToEven));
            volDownF = LatticeDecimal.Parse(VolSurfaceTransport.TransportVolatility(volInput, fDown).Format(30, MidpointRounding.ToEven));
        }
        else
        {
            volUpF = resolved.Volatility;
            volDownF = resolved.Volatility;
        }

        var priceUpF = FuturesOptionModels.UnitPrice(terms, fUp, volUpF, discountFactor, valuationAt, numerical, ct);
        var priceDownF = FuturesOptionModels.UnitPrice(terms, fDown, volDownF, discountFactor, valuationAt, numerical, ct);
        var delta = (priceUpF - priceDownF) / (Two * dF);
        var gamma = (priceUpF - Two * basePrice + priceDownF) / (dF * dF);

        // Volatility shock: strictly from the stored surface's retained shockDefault (never a silent default).
        var shockNode = stored["shockDefault"] as JsonObject
            ?? throw new MarketDataException("vol_surface_shock_default_required",
                "The stored volatility surface does not record a default volatility shock for OTC sensitivity evaluation.");
        var shockBasis = shockNode["basis"]?.GetValue<string>()
            ?? throw new MarketDataException("vol_surface_shock_default_required", "Stored surface shock default lacks its basis.");
        var shockAmountText = shockNode["amount"]?.GetValue<string>()
            ?? throw new MarketDataException("vol_surface_shock_default_required", "Stored surface shock default lacks its amount.");
        var h = LatticeDecimal.From(ExactDecimal.Parse(shockAmountText));
        if (h.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_shock_default_required",
                "Stored surface shock default amount must be strictly positive.");
        var isRelative = shockBasis == VolSurfaceShockDefault.Relative;
        if (!isRelative && shockBasis != VolSurfaceShockDefault.Absolute)
            throw new MarketDataException("vol_surface_shock_default_required",
                "Stored surface shock default carries an unsupported shock basis.");

        LatticeDecimal vega;
        LatticeDecimal relativeVega;
        var sliceVegas = new List<object>();
        if (resolved.Transport.TimeBracket is { } bracket)
        {
            var s1Vega = ComputeBracketSliceVega(
                terms, resolved.Futures, bracket, bumpFirst: true,
                discountFactor, valuationAt, numerical, h, isRelative, ct);
            var s2Vega = ComputeBracketSliceVega(
                terms, resolved.Futures, bracket, bumpFirst: false,
                discountFactor, valuationAt, numerical, h, isRelative, ct);
            sliceVegas.Add(new
            {
                expiryAt = bracket.First.Slice.ExpiryAt.ToUniversalTime(),
                underlyingCode = bracket.First.Slice.UnderlyingCode,
                vega = s1Vega.Vega.ToString(),
                relativeVega = s1Vega.RelativeVega.ToString(),
            });
            sliceVegas.Add(new
            {
                expiryAt = bracket.Second.Slice.ExpiryAt.ToUniversalTime(),
                underlyingCode = bracket.Second.Slice.UnderlyingCode,
                vega = s2Vega.Vega.ToString(),
                relativeVega = s2Vega.RelativeVega.ToString(),
            });
            // Match ConnectedScenario parallel surface shifts (bumping both bracketing endpoints together)
            // so whole-surface Vega and RelativeVega agree with sliceVegas[0] + sliceVegas[1] by Euler's theorem.
            var wholeParallel = ComputeBracketWholeVega(
                terms, resolved.Futures, bracket, discountFactor, valuationAt, numerical, h, isRelative, ct);
            vega = isRelative ? s1Vega.Vega + s2Vega.Vega : wholeParallel;
            relativeVega = isRelative ? wholeParallel : s1Vega.RelativeVega + s2Vega.RelativeVega;
        }
        else
        {
            (vega, relativeVega) = ComputeVegas(
                terms, resolved.Futures, resolved.Volatility, discountFactor, valuationAt, numerical, h, isRelative, ct);
        }

        return new
        {
            right = right == OptionRight.Call ? "call" : "put",
            exerciseStyle,
            solverPolicy = numerical.Id,
            dynamics,
            discountFactor = discountFactor.ToString(),
            priceUnit = labels.Price(priceUnit),
            value = basePrice.ToString(),
            priceBump = futuresTick.ToString(),
            deltaMeasure = VolSurfaceDynamics.DeltaMeasure(dynamics),
            delta = delta.ToString(),
            gammaMeasure = VolSurfaceDynamics.GammaMeasure(dynamics),
            gamma = gamma.ToString(),
            vegaMeasure = VolSurfaceDynamics.VegaMeasure(dynamics),
            vega = vega.ToString(),
            relativeVega = relativeVega.ToString(),
            shockBasis,
            shockAmount = shockAmountText,
            sliceVegas,
            calibrationTreePrices = 0,
        };
    }

    private static (LatticeDecimal Vega, LatticeDecimal RelativeVega) ComputeVegas(
        FuturesOptionTerms terms,
        LatticeDecimal futures,
        LatticeDecimal vol,
        LatticeDecimal discountFactor,
        DateTimeOffset valuationAt,
        OptionNumericalPolicy numerical,
        LatticeDecimal h,
        bool isRelative,
        CancellationToken ct)
    {
        var vUp = isRelative ? vol * (One + h) : vol + h;
        var vDown = isRelative ? vol * (One - h) : vol - h;
        if (vUp.CompareTo(Zero) <= 0 || vDown.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Bumped off-anchor volatility must remain strictly positive.");
        var pUp = FuturesOptionModels.UnitPrice(terms, futures, vUp, discountFactor, valuationAt, numerical, ct);
        var pDown = FuturesOptionModels.UnitPrice(terms, futures, vDown, discountFactor, valuationAt, numerical, ct);
        var nominal = (pUp - pDown) / (Two * h);
        var scaled = nominal * Point;
        return isRelative ? (scaled / vol, scaled) : (scaled, scaled * vol);
    }

    private static LatticeDecimal ComputeBracketWholeVega(
        FuturesOptionTerms terms,
        LatticeDecimal futures,
        SurfaceTimeBracketTransport bracket,
        LatticeDecimal discountFactor,
        DateTimeOffset valuationAt,
        OptionNumericalPolicy numerical,
        LatticeDecimal h,
        bool isRelative,
        CancellationToken ct)
    {
        var s1 = bracket.First.BaseVolatility;
        var s2 = bracket.Second.BaseVolatility;
        var s1Up = isRelative ? s1 * (One + h) : s1 + h;
        var s1Down = isRelative ? s1 * (One - h) : s1 - h;
        var s2Up = isRelative ? s2 * (One + h) : s2 + h;
        var s2Down = isRelative ? s2 * (One - h) : s2 - h;
        if (s1Up.CompareTo(Zero) <= 0 || s1Down.CompareTo(Zero) <= 0 ||
            s2Up.CompareTo(Zero) <= 0 || s2Down.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Bumped bracketing slice volatilities must remain strictly positive.");
        var blendedUp = LatticeDecimal.Parse(VolSurfaceTransport.BlendTimeBracketRatio(bracket, s1Up, s2Up).Format(30, MidpointRounding.ToEven));
        var blendedDown = LatticeDecimal.Parse(VolSurfaceTransport.BlendTimeBracketRatio(bracket, s1Down, s2Down).Format(30, MidpointRounding.ToEven));
        var pUp = FuturesOptionModels.UnitPrice(terms, futures, blendedUp, discountFactor, valuationAt, numerical, ct);
        var pDown = FuturesOptionModels.UnitPrice(terms, futures, blendedDown, discountFactor, valuationAt, numerical, ct);
        return ((pUp - pDown) / (Two * h)) * Point;
    }

    private static (LatticeDecimal Vega, LatticeDecimal RelativeVega) ComputeBracketSliceVega(
        FuturesOptionTerms terms,
        LatticeDecimal futures,
        SurfaceTimeBracketTransport bracket,
        bool bumpFirst,
        LatticeDecimal discountFactor,
        DateTimeOffset valuationAt,
        OptionNumericalPolicy numerical,
        LatticeDecimal h,
        bool isRelative,
        CancellationToken ct)
    {
        var s1 = bracket.First.BaseVolatility;
        var s2 = bracket.Second.BaseVolatility;
        var sliceVol = bumpFirst ? s1 : s2;
        LatticeDecimal s1Up = s1, s1Down = s1, s2Up = s2, s2Down = s2;
        if (bumpFirst)
        {
            s1Up = isRelative ? s1 * (One + h) : s1 + h;
            s1Down = isRelative ? s1 * (One - h) : s1 - h;
        }
        else
        {
            s2Up = isRelative ? s2 * (One + h) : s2 + h;
            s2Down = isRelative ? s2 * (One - h) : s2 - h;
        }
        if (s1Up.CompareTo(Zero) <= 0 || s1Down.CompareTo(Zero) <= 0 ||
            s2Up.CompareTo(Zero) <= 0 || s2Down.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Bumped bracketing slice volatility must remain strictly positive.");
        var blendedUp = LatticeDecimal.Parse(VolSurfaceTransport.BlendTimeBracketRatio(bracket, s1Up, s2Up).Format(30, MidpointRounding.ToEven));
        var blendedDown = LatticeDecimal.Parse(VolSurfaceTransport.BlendTimeBracketRatio(bracket, s1Down, s2Down).Format(30, MidpointRounding.ToEven));
        var pUp = FuturesOptionModels.UnitPrice(terms, futures, blendedUp, discountFactor, valuationAt, numerical, ct);
        var pDown = FuturesOptionModels.UnitPrice(terms, futures, blendedDown, discountFactor, valuationAt, numerical, ct);
        var nominal = (pUp - pDown) / (Two * h);
        var scaled = nominal * Point;
        return isRelative ? (scaled / sliceVol, scaled) : (scaled, scaled * sliceVol);
    }
}
