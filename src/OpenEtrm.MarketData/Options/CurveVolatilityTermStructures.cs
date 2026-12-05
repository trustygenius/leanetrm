using System.Globalization;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Options;

/// <summary>Exact curve identity that owns dated curve-volatility shock defaults and curve-to-surface bindings (D512 Increment 8A / D536).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockOwner(Guid CatalogId, Guid DefinitionRevisionId, string CurveCode)
{
    public void RequireValid()
    {
        if (CatalogId == Guid.Empty || DefinitionRevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(CurveCode) || CurveCode.Trim() != CurveCode || CurveCode.Length > 64)
            throw new MarketDataException("curve_vol_shock_owner", "Name an exact market definition revision and curve code.");
    }
}

/// <summary>
/// Curve volatility term-structure identity and explicit ATM (k = 0) listed-option surface resolution (D512 Increment 8A / D536).
/// Pricers read only VolatilityInput via PricingInputs.Volatility (Principle 1); this helper binds curve-level term structures and
/// ATM (k = 0) listed-surface coordinates cleanly with zero silent fallback.
/// </summary>
public static class CurveVolatilityTermStructures
{
    public const string DirectCurveMarksMode = "direct_curve_marks_v1";
    public const string ListedSurfaceAtmMode = "listed_surface_atm_v1";
    public const string AtmForwardCoordinateRule = "atm_forward_k0_v1";
    public const string ExactDeliveryMonthSliceRule = "exact_delivery_month_v1";

    private static readonly LatticeDecimal Zero = LatticeDecimal.Parse("0");

    /// <summary>Deterministic parallel-target identity for one curve's direct monthly volatility term structure.</summary>
    public static Guid TargetId(CurveKey curve) =>
        TargetId(curve.Revision.CatalogId, curve.Revision.RevisionId, curve.Code);

    /// <summary>Deterministic parallel-target identity for one curve's direct monthly volatility term structure.</summary>
    public static Guid TargetId(Guid catalogId, Guid definitionRevisionId, string curveCode)
    {
        if (catalogId == Guid.Empty || definitionRevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(curveCode) || curveCode.Trim() != curveCode || curveCode.Length > 64)
            throw new MarketDataException("curve_vol_shock_owner", "Name an exact market definition revision and curve code.");
        return ContractIdentity.FromCanonical($"curve_vol_term_structure_v1:{catalogId:D}:{definitionRevisionId:D}:{curveCode}");
    }

    /// <summary>Deterministic VolatilityInput identity for an ATM (k = 0) listed-option surface volatility bound to a curve and delivery month.</summary>
    public static Guid AtmVolatilityInputId(Guid curveBindingId, Guid surfaceRevisionId, SurfaceSliceKey slice, CurveKey curve, DateOnly bucketMonth)
    {
        if (curveBindingId == Guid.Empty || surfaceRevisionId == Guid.Empty || slice is null ||
            string.IsNullOrWhiteSpace(slice.UnderlyingCode) || bucketMonth == default || bucketMonth.Day != 1)
            throw new MarketDataException("volatility_input", "ATM surface volatility identity requires non-empty binding, surface, slice, curve and delivery month.");
        return ContractIdentity.FromCanonical(
            $"curve_vol_surface_atm_v1:{curveBindingId:D}:{surfaceRevisionId:D}:" +
            $"{slice.ExpiryAt.ToUniversalTime():O}:{slice.UnderlyingCode}:" +
            $"{curve.Revision.CatalogId:D}:{curve.Revision.RevisionId:D}:{curve.Code}:" +
            $"{bucketMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// Evaluates the exact ATM (k = 0) volatility on a specific fitted expiry slice of a bound listed-option surface.
    /// Refuses missing slices (vol_surface_slice_missing), unfitted/gap slices (vol_surface_atm_unfitted),
    /// corrupted fit-point metadata (vol_surface_stale), and non-positive ATM volatilities (vol_surface_atm_nonpositive) with zero silent fallback.
    /// </summary>
    public static (string Value, SurfaceSliceTransport Transport) ResolveAtmVolatility(BoundVolSurface surface, SurfaceSliceKey slice)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(slice);
        var expiryUtc = slice.ExpiryAt.ToUniversalTime();
        var matching = surface.Result.Expiries
            .Where(e => e.ExpiryAt.ToUniversalTime() == expiryUtc && e.UnderlyingCode == slice.UnderlyingCode)
            .ToArray();
        if (matching.Length == 0)
            throw new MarketDataException("vol_surface_slice_missing",
                $"Bound volatility surface for '{surface.ProductCode}' has no expiry slice for '{slice.UnderlyingCode}' at {expiryUtc:O}.");
        if (matching.Length > 1)
            throw new MarketDataException("vol_surface_slice_ambiguous",
                $"Bound volatility surface for '{surface.ProductCode}' has multiple expiry slices matching '{slice.UnderlyingCode}' at {expiryUtc:O}.");
        var surfaceExpiry = matching[0];
        if (surfaceExpiry.Status != "fitted" || surfaceExpiry.Parameters is null)
            throw new MarketDataException("vol_surface_atm_unfitted",
                $"Expiry slice '{slice.UnderlyingCode}' on bound volatility surface '{surface.ProductCode}' is not fitted ('{surfaceExpiry.Status}'); ATM binding refuses gap expiries without fallback.");

        var fitRows = surface.Result.Series
            .Where(s => s.FitPoint && s.Series.ExpiryAt.ToUniversalTime() == expiryUtc && s.Series.UnderlyingCode == slice.UnderlyingCode)
            .ToArray();
        if (fitRows.Length == 0 || fitRows.Any(s => s.LogMoneyness is null))
            throw new MarketDataException("vol_surface_stale",
                $"Bound volatility surface '{surface.ProductCode}' marks expiry '{slice.UnderlyingCode}' fitted without valid fit-point log-moneyness coordinates.");
        var fitKs = fitRows.Select(s => s.LogMoneyness!.Value).ToArray();
        var minK = fitKs.Min();
        var maxK = fitKs.Max();
        if (!surfaceExpiry.Grid.IsDefaultOrEmpty)
        {
            for (var i = 1; i < surfaceExpiry.Grid.Length; i++)
                if (surfaceExpiry.Grid[i].LogMoneyness.CompareTo(surfaceExpiry.Grid[i - 1].LogMoneyness) < 0)
                    throw new MarketDataException("vol_surface_stale",
                        $"Bound volatility surface '{surface.ProductCode}' grid for '{slice.UnderlyingCode}' is not monotonically ordered by log-moneyness.");
            if (surfaceExpiry.Grid[0].LogMoneyness != minK || surfaceExpiry.Grid[^1].LogMoneyness != maxK)
                throw new MarketDataException("vol_surface_stale",
                    $"Bound volatility surface '{surface.ProductCode}' grid bounds for '{slice.UnderlyingCode}' do not match its fitted strike range.");
        }

        var model = VolModels.Require(surface.ModelId);
        var atm = model.Evaluate(surfaceExpiry.Parameters, Zero);
        if (atm.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_atm_nonpositive",
                $"Fitted ATM (k = 0) volatility on '{surface.ProductCode}' slice '{slice.UnderlyingCode}' is non-positive ({atm}).");
        if (!SignedRatio.TryParse(atm.ToString(), out var ratio) || ratio.Numerator.Sign <= 0)
            throw new MarketDataException("vol_surface_atm_nonpositive",
                $"Unable to represent fitted ATM (k = 0) volatility on '{surface.ProductCode}' slice '{slice.UnderlyingCode}' as a positive exact decimal.");

        var normalizedSlice = new SurfaceSliceKey(expiryUtc, slice.UnderlyingCode);
        var transport = new SurfaceSliceTransport(
            null,
            surfaceExpiry.Futures ?? Zero,
            default,
            surface.ModelId,
            surfaceExpiry.Status,
            surfaceExpiry.Parameters,
            minK,
            maxK,
            surface.TransportWingRule)
        {
            Slice = normalizedSlice,
            CoordinateKind = SurfaceCoordinateKind.AtmForward
        };
        return (ratio.Format(30, MidpointRounding.ToEven), transport);
    }
}
