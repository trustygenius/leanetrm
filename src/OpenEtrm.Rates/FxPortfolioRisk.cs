using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Rates;

public sealed record FxBumpSpecification(
    ReferenceKey BaseCurrency,
    ReferenceKey QuoteCurrency,
    ExactDecimal Size,
    string Convention,
    DateOnly? ValueDate = null,
    string? SourceCode = null)
{
    public const string AbsoluteConvention = "symmetric_absolute_fx_rate_bump_v1";
    public const string RelativeConvention = "symmetric_relative_fx_rate_bump_v1";
}

public sealed record FxPortfolioPositionInput(
    Guid TradeId,
    Guid BindingId,
    Guid BookId,
    ExactMoney BaseNativeValue,
    Func<ConnectedScenario, ExactMoney>? RepriceInScenario = null);

public sealed record FxReportingPositionResult(
    Guid TradeId,
    Guid BindingId,
    Guid BookId,
    ExactMoney NativeValue,
    ExactMoney? ReportingValue,
    SignedRatio? FxFactor,
    string? UnavailableReason);

public sealed record FxReportingBookTotal(
    Guid BookId,
    ExactMoney? ReportingValue,
    string? UnavailableReason);

public sealed record FxSensitivityValues(
    ExactMoney Base,
    ExactMoney Up,
    ExactMoney Down,
    ExactMoney UpPnl,
    ExactMoney DownPnl,
    ExactDecimal Delta,
    ExactDecimal Gamma);

public sealed record FxPairSensitivityResult(
    FxBumpSpecification Bump,
    ReferenceKey ReportingCurrency,
    FxSensitivityValues? Portfolio,
    ImmutableArray<(Guid BookId, FxSensitivityValues? Values, string? UnavailableReason)> Books,
    string? UnavailableReason);

public sealed record FxPortfolioProjectionResult(
    ReferenceKey ReportingCurrency,
    string NumericalPolicy,
    ExactMoney? PortfolioTotal,
    string? PortfolioUnavailableReason,
    ImmutableArray<FxReportingBookTotal> BookTotals,
    ImmutableArray<FxReportingPositionResult> Positions,
    ImmutableArray<FxPairSensitivityResult> FxSensitivities);

/// <summary>
/// Converts native portfolio PVs into an explicitly selected reporting currency
/// and evaluates FX Delta and FX Gamma through deterministic base/up/down
/// scenario repricing (never by multiplying native risk by spot FX).
/// </summary>
public static class FxPortfolioRisk
{
    public static FxPortfolioProjectionResult Evaluate(
        ReferenceKey reportingCurrency,
        FxObservedTable table,
        IReadOnlyDictionary<ReferenceKey, ImmutableArray<FxTableLeg>> paths,
        DateOnly valuationDate,
        DateTimeOffset knownAt,
        ImmutableArray<FxPortfolioPositionInput> positions,
        ImmutableArray<FxBumpSpecification> fxBumps,
        ConnectedScenario? baseScenario = null,
        string numericalPolicy = FxReportingNumerics.Policy)
    {
        _ = ExactMoney.Parse("0", reportingCurrency);
        FxReportingNumerics.Select(numericalPolicy);
        if (table is null || paths is null || positions.IsDefault || fxBumps.IsDefault)
            throw new MarketDataException("fx_risk_input", "Supply an explicit FX table, currency paths, positions and FX bump list.");
        if (reportingCurrency.Revision != table.ReferenceRevision ||
            string.IsNullOrWhiteSpace(reportingCurrency.Code) || reportingCurrency.Code.Trim() != reportingCurrency.Code)
            throw new MarketDataException("fx_risk_input", "The reporting currency must belong to the FX table's exact reference revision.");
        if (table.KnownAt > knownAt)
            throw new MarketDataException("fx_bundle_knowledge", "The selected FX table revision is not known at the reporting knowledge cutoff.");
        if (positions.Any(p => p is null || p.BaseNativeValue is null))
            throw new MarketDataException("fx_risk_input", "Every portfolio position input must supply a native monetary value.");

        var one = ExactDecimal.Parse("1");
        var seenBumps = new Dictionary<(ReferenceKey First, ReferenceKey Second), List<FxBumpSpecification>>();
        foreach (var bump in fxBumps)
        {
            if (bump is null || bump.Size.CompareTo(default) <= 0 ||
                bump.Convention is not (FxBumpSpecification.AbsoluteConvention or FxBumpSpecification.RelativeConvention) ||
                bump.Convention == FxBumpSpecification.RelativeConvention && bump.Size.CompareTo(one) >= 0 ||
                bump.BaseCurrency.Revision != table.ReferenceRevision || bump.QuoteCurrency.Revision != table.ReferenceRevision ||
                string.IsNullOrWhiteSpace(bump.BaseCurrency.Code) || bump.BaseCurrency.Code.Trim() != bump.BaseCurrency.Code ||
                string.IsNullOrWhiteSpace(bump.QuoteCurrency.Code) || bump.QuoteCurrency.Code.Trim() != bump.QuoteCurrency.Code ||
                string.Equals(bump.BaseCurrency.Code, bump.QuoteCurrency.Code, StringComparison.OrdinalIgnoreCase) ||
                bump.SourceCode is not null && (string.IsNullOrWhiteSpace(bump.SourceCode) || bump.SourceCode.Trim() != bump.SourceCode))
                throw new MarketDataException("fx_bump", "Supply distinct exact currency pairs in the table's reference revision with a positive FX bump size (< 1 for relative bumps) and explicit symmetric convention.");
            var pair = string.CompareOrdinal(bump.BaseCurrency.Code, bump.QuoteCurrency.Code) < 0
                ? (bump.BaseCurrency, bump.QuoteCurrency)
                : (bump.QuoteCurrency, bump.BaseCurrency);
            if (!seenBumps.TryGetValue(pair, out var existing)) seenBumps.Add(pair, existing = []);
            if (existing.Any(other =>
                (other.ValueDate is null || bump.ValueDate is null || other.ValueDate == bump.ValueDate) &&
                (other.SourceCode is null || bump.SourceCode is null || string.Equals(other.SourceCode, bump.SourceCode, StringComparison.Ordinal))))
                throw new MarketDataException("fx_bump", "Duplicate or overlapping FX bumps for the same currency pair are not allowed in one report.");
            existing.Add(bump);
        }

        (SignedRatio? Factor, string? Error) ResolveFactor(ReferenceKey nativeCurrency, ConnectedScenario? scenario)
        {
            if (nativeCurrency == reportingCurrency) return (new(1, 1), null);
            if (!paths.TryGetValue(nativeCurrency, out var legs))
                return (null, $"No explicit FX path selected from '{nativeCurrency.Code}' to '{reportingCurrency.Code}'.");
            try
            {
                Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shift =
                    scenario is { FxShifts.Length: > 0 }
                        ? (b, q, r, d, src) => scenario.ApplyFxRate(b, q, r, d, src)
                        : null;
                var (factor, _) = table.Rate(nativeCurrency, reportingCurrency, legs, valuationDate, shift);
                return (factor, null);
            }
            catch (MarketDataException error) when (error.Code is "fx_rate_missing" or "fx_table_coverage" or "fx_path")
            {
                return (null, error.Message);
            }
        }

        // Base reporting values
        var posResults = ImmutableArray.CreateBuilder<FxReportingPositionResult>(positions.Length);
        var byBook = new Dictionary<Guid, List<(FxPortfolioPositionInput Input, FxReportingPositionResult Base)>>();
        foreach (var pos in positions)
        {
            var (factor, err) = ResolveFactor(pos.BaseNativeValue.Currency, baseScenario);
            ExactMoney? converted = null;
            if (err is null)
            {
                try { converted = FxReportingNumerics.Translate(pos.BaseNativeValue, reportingCurrency, factor!.Value, numericalPolicy); }
                catch (MarketDataException e) when (e.Code == "fx_numeric_range") { err = e.Message; }
            }
            var item = new FxReportingPositionResult(pos.TradeId, pos.BindingId, pos.BookId, pos.BaseNativeValue, converted, factor, err);
            posResults.Add(item);
            if (!byBook.TryGetValue(pos.BookId, out var list)) byBook.Add(pos.BookId, list = []);
            list.Add((pos, item));
        }

        var bookTotals = ImmutableArray.CreateBuilder<FxReportingBookTotal>(byBook.Count);
        foreach (var (bookId, list) in byBook.OrderBy(kv => kv.Key))
        {
            var firstErr = list.FirstOrDefault(x => x.Base.ReportingValue is null).Base?.UnavailableReason;
            if (firstErr is not null)
                bookTotals.Add(new(bookId, null, firstErr));
            else
                bookTotals.Add(new(bookId, FxReportingNumerics.Sum(list.Select(x => x.Base.ReportingValue!), reportingCurrency, numericalPolicy), null));
        }

        var portfolioError = posResults.FirstOrDefault(x => x.ReportingValue is null)?.UnavailableReason;
        var portfolioTotal = portfolioError is null
            ? FxReportingNumerics.Sum(posResults.Select(x => x.ReportingValue!), reportingCurrency, numericalPolicy)
            : null;

        // FX Delta & Gamma via base/up/down scenario repricing
        var sensitivities = ImmutableArray.CreateBuilder<FxPairSensitivityResult>(fxBumps.Length);
        foreach (var bump in fxBumps)
        {
            var shiftConv = bump.Convention == FxBumpSpecification.AbsoluteConvention
                ? FxShift.ParentAdditive
                : FxShift.ParentMultiplicative;
            var negSize = -bump.Size;
            var upShift = new FxShift(bump.BaseCurrency, bump.QuoteCurrency, bump.Size, shiftConv) { ValueDate = bump.ValueDate, SourceCode = bump.SourceCode };
            var downShift = new FxShift(bump.BaseCurrency, bump.QuoteCurrency, negSize, shiftConv) { ValueDate = bump.ValueDate, SourceCode = bump.SourceCode };

            ConnectedScenario? upScenario = baseScenario?.WithFxShifts([upShift]);
            ConnectedScenario? downScenario = baseScenario?.WithFxShifts([downShift]);

            // When no ConnectedScenario is provided (direct table-only reporting conversion),
            // evaluate shifts directly through ApplyFxRate logic via pure rational arithmetic.
            Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio> DirectShift(FxShift s) =>
                (b, q, r, d, src) => ApplySingleShift(s, b, q, r, d, src);

            (SignedRatio? Factor, string? Error) ResolveShiftedFactor(ReferenceKey nativeCurrency, ConnectedScenario? scenario, FxShift directShift)
            {
                if (nativeCurrency == reportingCurrency) return (new(1, 1), null);
                if (!paths.TryGetValue(nativeCurrency, out var legs))
                    return (null, $"No explicit FX path selected from '{nativeCurrency.Code}' to '{reportingCurrency.Code}'.");
                try
                {
                    Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio> shift =
                        scenario is not null
                            ? (b, q, r, d, src) => scenario.ApplyFxRate(b, q, r, d, src)
                            : DirectShift(directShift);
                    var (factor, _) = table.Rate(nativeCurrency, reportingCurrency, legs, valuationDate, shift);
                    return (factor, null);
                }
                catch (MarketDataException error) when (error.Code is "fx_rate_missing" or "fx_table_coverage" or "fx_path" or "scenario_fx" or "fx_factor")
                {
                    return (null, error.Message);
                }
            }

            // Compute step h for derivative scaling:
            //   - Absolute bump h (in quote/base rate units): Delta = (V_up - V_down) / (2h), Gamma = (V_up - 2*V_base + V_down) / h^2
            //   - Relative bump h (dimensionless fraction, e.g. 0.01 = 1%): Delta = (V_up - V_down) / (2h), Gamma = (V_up - 2*V_base + V_down) / h^2
            var h = DecimalToRatio(bump.Size);
            var twoH = h * new SignedRatio(2, 1);
            var hSquared = h * h;

            FxSensitivityValues BuildValues(ExactMoney baseSum, ExactMoney upSum, ExactMoney downSum)
            {
                var upPnl = upSum.Subtract(baseSum);
                var downPnl = downSum.Subtract(baseSum);
                var bRatio = MoneyToRatio(baseSum);
                var uRatio = MoneyToRatio(upSum);
                var dRatio = MoneyToRatio(downSum);
                var deltaRatio = FxReportingNumerics.Divide(uRatio - dRatio, twoH);
                var gammaRatio = FxReportingNumerics.Divide(uRatio - (bRatio * new SignedRatio(2, 1)) + dRatio, hSquared);
                return new(baseSum, upSum, downSum, upPnl, downPnl, RoundExactDecimal(deltaRatio), RoundExactDecimal(gammaRatio));
            }

            var bookSens = ImmutableArray.CreateBuilder<(Guid BookId, FxSensitivityValues? Values, string? UnavailableReason)>(byBook.Count);
            var allUp = new List<ExactMoney>();
            var allDown = new List<ExactMoney>();
            string? portSensErr = portfolioError;

            foreach (var (bookId, bookEntries) in byBook.OrderBy(kv => kv.Key))
            {
                var baseList = new List<ExactMoney>(bookEntries.Count);
                var upList = new List<ExactMoney>(bookEntries.Count);
                var downList = new List<ExactMoney>(bookEntries.Count);
                string? bookErr = null;
                foreach (var (pos, baseRes) in bookEntries)
                {
                    if (baseRes.ReportingValue is null) { bookErr = baseRes.UnavailableReason; break; }
                    try
                    {
                        var nativeUp = pos.RepriceInScenario is not null && upScenario is not null ? pos.RepriceInScenario(upScenario) : pos.BaseNativeValue;
                        var nativeDown = pos.RepriceInScenario is not null && downScenario is not null ? pos.RepriceInScenario(downScenario) : pos.BaseNativeValue;
                        var (fUp, eUp) = ResolveShiftedFactor(nativeUp.Currency, upScenario, upShift);
                        var (fDown, eDown) = ResolveShiftedFactor(nativeDown.Currency, downScenario, downShift);
                        if (eUp is not null || eDown is not null) { bookErr = eUp ?? eDown; break; }
                        var uVal = FxReportingNumerics.Translate(nativeUp, reportingCurrency, fUp!.Value, numericalPolicy);
                        var dVal = FxReportingNumerics.Translate(nativeDown, reportingCurrency, fDown!.Value, numericalPolicy);
                        baseList.Add(baseRes.ReportingValue);
                        upList.Add(uVal);
                        downList.Add(dVal);
                        allUp.Add(uVal);
                        allDown.Add(dVal);
                    }
                    catch (MarketDataException error)
                    {
                        bookErr = error.Message;
                        break;
                    }
                }
                if (bookErr is not null)
                {
                    bookSens.Add((bookId, null, bookErr));
                    portSensErr ??= bookErr;
                }
                else
                {
                    var bSum = FxReportingNumerics.Sum(baseList, reportingCurrency, numericalPolicy);
                    var uSum = FxReportingNumerics.Sum(upList, reportingCurrency, numericalPolicy);
                    var dSum = FxReportingNumerics.Sum(downList, reportingCurrency, numericalPolicy);
                    bookSens.Add((bookId, BuildValues(bSum, uSum, dSum), null));
                }
            }

            FxSensitivityValues? portValues = null;
            if (portSensErr is null && portfolioTotal is not null)
            {
                var uTotal = FxReportingNumerics.Sum(allUp, reportingCurrency, numericalPolicy);
                var dTotal = FxReportingNumerics.Sum(allDown, reportingCurrency, numericalPolicy);
                portValues = BuildValues(portfolioTotal, uTotal, dTotal);
            }
            sensitivities.Add(new(bump, reportingCurrency, portValues, bookSens.ToImmutable(), portSensErr));
        }

        return new(reportingCurrency, numericalPolicy, portfolioTotal, portfolioError, bookTotals.ToImmutable(), posResults.ToImmutable(), sensitivities.ToImmutable());
    }

    private static SignedRatio ApplySingleShift(FxShift shift, ReferenceKey baseCurrency, ReferenceKey quoteCurrency, SignedRatio baseRate, DateOnly valueDate, string sourceCode)
    {
        if (shift.SourceCode is not null && !string.Equals(shift.SourceCode, sourceCode, StringComparison.Ordinal)) return baseRate;
        if (shift.ValueDate is {} vd && vd != valueDate) return baseRate;
        var direct = shift.BaseCurrency == baseCurrency && shift.QuoteCurrency == quoteCurrency;
        var inverse = shift.BaseCurrency == quoteCurrency && shift.QuoteCurrency == baseCurrency;
        if (!direct && !inverse) return baseRate;
        var working = inverse ? FxReportingNumerics.Divide(new(1, 1), baseRate) : baseRate;
        var size = DecimalToRatio(shift.Size);
        working = shift.Convention == FxShift.ParentAdditive
            ? FxReportingNumerics.Require(working + size)
            : FxReportingNumerics.Multiply(working, new SignedRatio(1, 1) + size);
        if (working.Numerator <= 0)
            throw new MarketDataException("scenario_fx", "A shifted FX rate must remain strictly positive.");
        return inverse ? FxReportingNumerics.Divide(new(1, 1), working) : working;
    }

    private static readonly BigInteger WorkingScale = BigInteger.Pow(10, 18);

    private static SignedRatio DecimalToRatio(ExactDecimal value)
    {
        var text = value.ToString();
        var negative = text.StartsWith('-');
        var parts = text.TrimStart('-').Split('.');
        var fraction = parts.Length == 2 ? parts[1] : "";
        var scale = BigInteger.Pow(10, fraction.Length);
        var num = BigInteger.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) * scale
            + (fraction.Length > 0 ? BigInteger.Parse(fraction, System.Globalization.CultureInfo.InvariantCulture) : BigInteger.Zero);
        return new(negative ? -num : num, scale);
    }

    private static SignedRatio MoneyToRatio(ExactMoney money) =>
        new(BigInteger.Parse(money.Numerator, System.Globalization.CultureInfo.InvariantCulture),
            BigInteger.Parse(money.Denominator, System.Globalization.CultureInfo.InvariantCulture));

    private static ExactDecimal RoundExactDecimal(SignedRatio ratio)
    {
        var scaled = IntegerRounding.RoundQuotient(ratio.Numerator * WorkingScale, ratio.Denominator, MidpointRounding.ToEven);
        var abs = BigInteger.Abs(scaled);
        var whole = BigInteger.DivRem(abs, WorkingScale, out var frac);
        var suffix = frac.IsZero ? "" : "." + frac.ToString("D18", System.Globalization.CultureInfo.InvariantCulture).TrimEnd('0');
        return ExactDecimal.Parse((scaled.Sign < 0 ? "-" : "") + whole.ToString(System.Globalization.CultureInfo.InvariantCulture) + suffix);
    }
}
