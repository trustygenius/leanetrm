using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

public sealed class FxTradeStore(PreviewDatabase database)
{
    public const string Convention = "fx_trade_v1";
    private Guid Catalog => database.Manifest.CatalogId;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly AmountFormat Display = new(12, CashTieRule.ToEven, false, true);

    internal static bool RefusalCode(string code) => code is
        "fx_trade_denied" or "fx_trade_input" or "fx_trade_source" or "fx_trade_book" or
        "fx_trade_request_conflict" or "fx_trade_revision_conflict" or "fx_trade_owner_changed" or
        "fx_trade_scope" or "fx_trade_unavailable" or "fx_trade_metadata" or "fx_delivery_due" or
        "fx_table_not_selected" or "fx_valuation_policy" or "fx_instrument_definition" or
        "fx_trade_quantity" or "fx_discount_missing";

    internal static string Refusal(string code) => code switch
    {
        "fx_trade_denied" => "This FX hedge operation requires current trading and market data authorization.",
        "fx_trade_input" => "Supply valid FX forward or FX swap currencies, positive rates, positive notionals, value dates and explicit valuation policy.",
        "fx_trade_source" => "Select visible sealed currencies from the active reference revision.",
        "fx_trade_book" => "Select an active book effective on or before the booking instant.",
        "fx_trade_request_conflict" => "This operation identity was already used for different FX trade terms.",
        "fx_trade_revision_conflict" => "This trade identity already exists with different immutable FX trade terms.",
        "fx_trade_owner_changed" => "Return to the original trading account before recovering this FX booking.",
        "fx_trade_scope" => "Supply a bounded, valid book, portfolio and trade filter.",
        "fx_trade_unavailable" => "An FX trade's reference currency revision is unavailable in this view.",
        "fx_delivery_due" => "Value date is earlier than the valuation date; explicit FX settlement lifecycle is required.",
        "fx_table_not_selected" => "Select an explicit FX table and currency conversion path to value this FX hedge.",
        "fx_valuation_policy" => "Select an explicit supported FX valuation policy (two-curve spot PV or observed forward PV).",
        _ => "The FX trade operation was refused by the domain validation rules."
    };

    private static MarketDataException Invalid(string message = "Supply valid FX forward or FX swap terms, currencies, value dates, positive rates and notionals.") =>
        new("fx_trade_input", message);

    private static ExactDecimal ParsePositiveDecimal(string? text, string message)
    {
        if (string.IsNullOrWhiteSpace(text)) throw Invalid(message);
        ExactDecimal parsed;
        try { parsed = ExactDecimal.Parse(text.Trim()); }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { throw Invalid(message); }
        if (parsed.CompareTo(default) <= 0) throw Invalid(message);
        return parsed;
    }

    private static DateOnly ParseDate(string? text, string message)
    {
        if (string.IsNullOrWhiteSpace(text) || !DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw Invalid(message);
        return date;
    }

    private static void RequireContext(FuturesReadRequest context)
    {
        if (context is null || context.SnapshotId == Guid.Empty || context.Convention != Convention ||
            context.KnowledgeMode is not ("current" or "retained") || context.KnowledgeMode == "current" && context.ContextId is not null)
            throw Invalid("Select the shared FX financial context.");
    }

    private static ExactRatio ExactRatioOf(ExactDecimal num, ExactDecimal den)
    {
        static (BigInteger Unscaled, BigInteger Scale) Parts(ExactDecimal d)
        {
            var text = d.ToString();
            var dot = text.IndexOf('.');
            if (dot < 0) return (BigInteger.Parse(text, CultureInfo.InvariantCulture), BigInteger.One);
            var fracLen = text.Length - dot - 1;
            return (BigInteger.Parse(text.Remove(dot, 1), CultureInfo.InvariantCulture), BigInteger.Pow(10, fracLen));
        }
        var (n, ns) = Parts(num);
        var (d, ds) = Parts(den);
        return new(n * ds, d * ns);
    }

    public async Task<object> CatalogRead(NpgsqlConnection connection, PreviewData data, InputFrame frame, string knownAt, bool current, CancellationToken ct)
    {
        var pins = data.ReferenceRevision;
        var currencies = (data.References.TryGetValue("currencies", out var ccyRows) ? ccyRows : [])
            .OrderBy(r => r.Text("code"), StringComparer.Ordinal)
            .Select(r => new { code = r.Text("code"), displayCode = r.OptionalText("display_code") ?? r.Text("code").ToUpperInvariant(), name = r.OptionalText("name") ?? r.Text("code").ToUpperInvariant() })
            .ToArray();
        await using var ownerCmd = ScheduleStore.Command(connection, "SELECT security.fx_trade_owner($1)", Catalog);
        var ownerId = (string)(await ownerCmd.ExecuteScalarAsync(ct))!;
        var trades = await PreviewDatabase.HasPermission(connection, "ReadTrades", ct);
        var parties = await PreviewDatabase.HasPermission(connection, "ReadTradeParties", ct);
        var fxTables = frame.ContextId is { } ctxId
            ? (await FxWorkspaceStore.ReadTables(connection, Catalog, ctxId, frame.At, ct))
                .Where(t => FxWorkspaceStore.InForce(t) && t.Id("referenceCatalogId") == pins.CatalogId && t.Id("referenceRevisionId") == pins.RevisionId)
                .Select(t => new
                {
                    id = t.Id("id"),
                    tableId = t.Id("tableId"),
                    code = t.Text("code"),
                    name = t.Text("name"),
                    revision = t.GetProperty("revision").GetInt32(),
                    spotDate = t.Text("spotDate"),
                    interpolationPolicy = t.Text("interpolationPolicy"),
                    extrapolationPolicy = t.Text("extrapolationPolicy"),
                    pairs = t.GetProperty("entries").EnumerateArray()
                        .Select(e => (Base: e.Text("baseCurrency"), Quote: e.Text("quoteCurrency")))
                        .Distinct()
                        .OrderBy(p => p.Base, StringComparer.Ordinal).ThenBy(p => p.Quote, StringComparer.Ordinal)
                        .Select(p => new { baseCurrency = p.Base, quoteCurrency = p.Quote })
                        .ToArray()
                }).ToArray()
            : [];
        return new
        {
            ownerId,
            snapshotId = frame.Id,
            contextId = frame.ContextId,
            knownAt,
            convention = Convention,
            referenceCatalogId = pins.CatalogId,
            referenceRevisionId = pins.RevisionId,
            currencies,
            fxTables,
            valuationPolicies = new object[]
            {
                new { id = FxValuationPolicy.TwoCurveSpotPv, label = "Two-curve spot PV (discount both legs in native curves, translate at spot FX)" },
                new { id = FxValuationPolicy.ObservedForwardPv, label = "Observed forward PV (translate at observed forward FX, discount in valuation currency)" }
            },
            books = trades ? await BookScope.Read(connection, Catalog, ct) : [],
            legalEntities = parties ? await TradeParties.Catalog(connection, Catalog, true, ct) : [],
            counterparties = parties ? await TradeParties.Catalog(connection, Catalog, false, ct) : [],
            canBook = current && trades && parties && await PreviewDatabase.HasPermission(connection, "BookTrade", ct)
        };
    }

    internal (SidedInstrument Instrument, FxTradeTermsInput NormalizedTerms, ExactDecimal SignedNotional, string BaseLabel, string QuoteLabel, string ValLabel)
        BuildInstrument(PreviewData data, InputFrame frame, FxTradeTermsInput t)
    {
        if (t is null || t.ReferenceCatalogId != data.ReferenceRevision.CatalogId || t.ReferenceRevisionId != data.ReferenceRevision.RevisionId)
            throw Invalid("Select currencies belonging to the active reference revision.");
        if (t.InstrumentKind is not (FxTradePositions.ForwardType or FxTradePositions.SwapType))
            throw Invalid("Choose 'fx_forward' or 'fx_swap'.");
        FxValuationPolicy.Validate(t.ValuationPolicy);

        string LookupLabel(string code)
        {
            var row = data.ReferenceRows("currencies", "code", code).SingleOrDefault();
            if (row.ValueKind == JsonValueKind.Undefined)
                throw new MarketDataException("fx_trade_source", $"Currency '{code}' does not exist in the active reference revision.");
            return row.OptionalText("display_code") ?? code.ToUpperInvariant();
        }

        var baseLabel = LookupLabel(t.BaseCurrency);
        var quoteLabel = LookupLabel(t.QuoteCurrency);
        var valLabel = LookupLabel(t.ValuationCurrency);
        var baseKey = new ReferenceKey(data.ReferenceRevision, t.BaseCurrency);
        var quoteKey = new ReferenceKey(data.ReferenceRevision, t.QuoteCurrency);
        var valKey = new ReferenceKey(data.ReferenceRevision, t.ValuationCurrency);

        var dirSign = t.Direction switch { "buy_base" => 1, "sell_base" => -1, _ => throw Invalid("Choose 'buy_base' or 'sell_base'.") };
        var baseNotional = ParsePositiveDecimal(t.BaseNotional, "Supply a positive base notional.");
        var signedNotional = dirSign == 1 ? baseNotional : -baseNotional;
        var nearDate = ParseDate(t.NearValueDate, "Supply nearValueDate as YYYY-MM-DD.");
        var nearRate = ParsePositiveDecimal(t.NearRate, "Supply a positive contractual rate.");

        var valuationDate = DateOnly.FromDateTime(frame.At.UtcDateTime);
        if (nearDate < valuationDate)
            throw new MarketDataException("fx_delivery_due", $"Value date {nearDate:yyyy-MM-dd} is earlier than the valuation date ({valuationDate:yyyy-MM-dd}).");

        if (t.InstrumentKind == FxTradePositions.ForwardType)
        {
            if (t.FarValueDate is not null || t.FarRate is not null || t.FarBaseNotional is not null || t.FarBaseRatioNum is not null || t.FarBaseRatioDen is not null)
                throw Invalid("An FX forward does not accept far-leg fields.");
            var id = FxForwardInstrument.CanonicalId(Catalog, baseKey, quoteKey, valKey, t.ValuationPolicy, nearDate, nearRate, t.Discounting);
            var fwd = new FxForwardInstrument(id, baseKey, quoteKey, valKey, t.ValuationPolicy, nearDate, nearRate, t.Discounting);
            var normalized = t with
            {
                BaseNotional = baseNotional.ToString(),
                NearValueDate = nearDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                NearRate = nearRate.ToString(),
                FarValueDate = null, FarRate = null, FarBaseNotional = null, FarBaseRatioNum = null, FarBaseRatioDen = null
            };
            return (fwd, normalized, signedNotional, baseLabel, quoteLabel, valLabel);
        }
        else
        {
            var farDate = ParseDate(t.FarValueDate, "An FX swap requires farValueDate as YYYY-MM-DD.");
            if (farDate <= nearDate)
                throw Invalid("An FX swap requires farValueDate strictly after nearValueDate.");
            var farRate = ParsePositiveDecimal(t.FarRate, "An FX swap requires a positive far rate.");
            var farNotional = ParsePositiveDecimal(t.FarBaseNotional, "An FX swap requires a positive far base notional.");
            var farRatio = ExactRatioOf(farNotional, baseNotional);
            ValidateExplicitFarBaseRatio(t, farRatio);
            var id = FxSwapInstrument.CanonicalId(Catalog, baseKey, quoteKey, valKey, t.ValuationPolicy, nearDate, nearRate, farDate, farRate, farRatio, t.Discounting);
            var swap = new FxSwapInstrument(id, baseKey, quoteKey, valKey, t.ValuationPolicy, nearDate, nearRate, farDate, farRate, farRatio, t.Discounting);
            var normalized = t with
            {
                BaseNotional = baseNotional.ToString(),
                NearValueDate = nearDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                NearRate = nearRate.ToString(),
                FarValueDate = farDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                FarRate = farRate.ToString(),
                FarBaseNotional = farNotional.ToString(),
                FarBaseRatioNum = farRatio.Numerator.ToString(CultureInfo.InvariantCulture),
                FarBaseRatioDen = farRatio.Denominator.ToString(CultureInfo.InvariantCulture)
            };
            return (swap, normalized, signedNotional, baseLabel, quoteLabel, valLabel);
        }
    }

    private static void ValidateExplicitFarBaseRatio(FxTradeTermsInput t, ExactRatio farRatio)
    {
        if (t.FarBaseRatioNum is null && t.FarBaseRatioDen is null) return;
        if (string.IsNullOrWhiteSpace(t.FarBaseRatioNum) || string.IsNullOrWhiteSpace(t.FarBaseRatioDen)
            || !BigInteger.TryParse(t.FarBaseRatioNum.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var num)
            || !BigInteger.TryParse(t.FarBaseRatioDen.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var den)
            || num <= 0 || den <= 0
            || BigInteger.GreatestCommonDivisor(num, den) != BigInteger.One
            || num != farRatio.Numerator || den != farRatio.Denominator)
            throw Invalid("Explicit farBaseRatioNum and farBaseRatioDen must be coprime positive integers matching farBaseNotional / baseNotional.");
    }

    private async Task<FxTradeValuationResult> ValueInstrument(
        NpgsqlConnection connection,
        PreviewData data,
        InputFrame frame,
        DateTimeOffset knownAt,
        SidedInstrument instrument,
        ExactDecimal signedBaseNotional,
        string valuationPolicy,
        bool discounting,
        FxValuationSelection? fxValuation,
        CancellationToken ct)
    {
        if (frame.ContextId is not { } contextId)
            throw new MarketDataException("fx_trade_context", "Valuation requires a certified context.");
        if (fxValuation is null)
            throw new MarketDataException("fx_table_not_selected", "Select an explicit FX table and conversion path to value this FX trade.");
        var (fxBinding, _) = await FxTradePortfolio.ResolveFxBinding(connection, Catalog, contextId, frame.At, fxValuation, null, ct);
        var snapshot = MarketSnapshotBinding.Bind(data.Snapshot(frame), contextId, knownAt);

        ISideDiscounting provider;
        if (!discounting)
        {
            provider = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);
        }
        else
        {
            var paymentKeys = instrument.Sides
                .Select(m => (CurrencyCashSide)m.Side)
                .Where(s => s.NativeDiscounted)
                .Select(s => s.Payment)
                .Distinct()
                .ToImmutableArray();
            var curves = new Dictionary<ReferenceKey, CurrencyDiscountCurve?>();
            foreach (var ccy in paymentKeys.Select(k => k.Currency).Distinct())
                curves[ccy] = await SwapStore.CurrencyDefault(connection, Catalog, data, frame, ccy, ct);
            provider = new MultiCurrencyDefaultDiscounting(paymentKeys, snapshot, true, curves);
        }

        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(connection, contextId, ct)).Context);
        var preparedMarket = await CustomCurves.PrepareMarket(
            connection, database, data, frame, snapshot, context, [instrument], [],
            CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
        var valuation = preparedMarket.Valuation.WithFxTables([fxBinding.Table]);
        var unitVal = valuation.PV(instrument, preparedMarket.Bindings, preparedMarket.Authority, provider, fxBinding, ct);
        var totalPv = unitVal.PresentValue.Scale(signedBaseNotional);

        string CurrencyLabel(ReferenceKey ccy) =>
            data.ReferenceRows("currencies", "code", ccy.Code).SingleOrDefault().OptionalText("display_code") ?? ccy.Code.ToUpperInvariant();
        var valLabel = CurrencyLabel(instrument.Currency);

        var legRoles = instrument is FxSwapInstrument
            ? new[] { "Near base leg", "Near quote leg", "Far base leg", "Far quote leg" }
            : new[] { "Base leg", "Quote leg" };
        var legs = unitVal.Sides.Select((s, idx) =>
        {
            var cashSide = (CurrencyCashSide)instrument.Sides[idx].Side;
            var row = ((ValueSideValuation)s.Value).Rows[0];
            var nativeAmount = row.Amount.Scale(s.QuantityRatio).Scale(s.Coefficient).Scale(signedBaseNotional);
            var nativePv = s.Contribution.Scale(signedBaseNotional);
            var valContrib = s.ValuationContribution.Scale(signedBaseNotional);
            return new FxTradeLegResult(
                idx, s.SideId, legRoles[idx],
                cashSide.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                cashSide.Currency.Code, CurrencyLabel(cashSide.Currency),
                s.Coefficient.ToString(),
                nativeAmount.ToExactString(),
                nativePv.ToExactString(),
                row.Discount?.DiscountFactor.ToString(),
                s.FxFactor?.Format(12, MidpointRounding.ToEven),
                instrument.Currency.Code, valLabel,
                valContrib.ToExactString());
        }).ToImmutableArray();

        var isSwap = instrument is FxSwapInstrument;
        return new(
            isSwap ? FxTradePositions.SwapMeasure : FxTradePositions.ForwardMeasure,
            isSwap ? "FX swap PV" : "FX forward PV",
            valuationPolicy,
            instrument.Currency,
            valLabel,
            totalPv.ToExactString(),
            totalPv.Format(Display),
            unitVal.NumericalPolicy,
            fxBinding.Table.TableId,
            fxBinding.Table.Revision,
            fxBinding.Table.Code,
            fxBinding.Table.Name,
            legs);
    }

    public async Task<FxTradePreviewResult> Preview(
        NpgsqlConnection connection, PreviewData data, InputFrame frame, DateTimeOffset knownAt, FxTradePreviewRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        var (instrument, norm, signedNotional, baseLabel, quoteLabel, valLabel) = BuildInstrument(data, frame, request.Terms);
        var valuation = await ValueInstrument(connection, data, frame, knownAt, instrument, signedNotional, norm.ValuationPolicy, norm.Discounting, request.FxValuation, ct);
        return new(
            frame.Id, frame.ContextId, knownAt, Convention,
            norm.InstrumentKind, norm.BaseCurrency, baseLabel, norm.QuoteCurrency, quoteLabel,
            norm.ValuationCurrency, valLabel, norm.ValuationPolicy, norm.Direction,
            norm.BaseNotional, norm.NearValueDate, norm.NearRate,
            norm.FarValueDate, norm.FarRate, norm.FarBaseNotional, norm.Discounting,
            valuation,
            [
                "Valued under the explicitly selected FX table and valuation policy; no FX table or path is inferred.",
                "Settlement dates earlier than the valuation date require explicit FX settlement lifecycle."
            ]);
    }

    public async Task RequireOwner(NpgsqlConnection connection, string owner, CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(connection, "SELECT security.fx_trade_owner($1)", Catalog);
        if (string.IsNullOrEmpty(owner) || owner != (string)(await cmd.ExecuteScalarAsync(ct))!)
            throw new MarketDataException("fx_trade_owner_changed", Refusal("fx_trade_owner_changed"));
    }

    public async Task<FxTradeBookingReceipt?> Status(NpgsqlConnection connection, FxTradeStatusRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        await RequireOwner(connection, request.OwnerId, ct);
        return await Receipt(connection, "SELECT security.fx_trade_booking_status($1,$2)::text", ct, Catalog, request.OperationId);
    }

    public sealed record PreparedBooking(FxTradeBookRequest NormalizedRequest, Guid InstrumentId);

    internal static FxTradeTermsInput NormalizeTerms(FxTradeTermsInput t)
    {
        if (t is null || t.InstrumentKind is not (FxTradePositions.ForwardType or FxTradePositions.SwapType))
            throw Invalid("Choose 'fx_forward' or 'fx_swap'.");
        FxValuationPolicy.Validate(t.ValuationPolicy);
        if (t.Direction is not ("buy_base" or "sell_base"))
            throw Invalid("Choose 'buy_base' or 'sell_base'.");
        var baseNotional = ParsePositiveDecimal(t.BaseNotional, "Supply a positive base notional.");
        var nearDate = ParseDate(t.NearValueDate, "Supply nearValueDate as YYYY-MM-DD.");
        var nearRate = ParsePositiveDecimal(t.NearRate, "Supply a positive contractual rate.");
        if (t.InstrumentKind == FxTradePositions.ForwardType)
        {
            if (t.FarValueDate is not null || t.FarRate is not null || t.FarBaseNotional is not null || t.FarBaseRatioNum is not null || t.FarBaseRatioDen is not null)
                throw Invalid("An FX forward does not accept far-leg fields.");
            return t with
            {
                BaseNotional = baseNotional.ToString(),
                NearValueDate = nearDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                NearRate = nearRate.ToString(),
                FarValueDate = null, FarRate = null, FarBaseNotional = null, FarBaseRatioNum = null, FarBaseRatioDen = null
            };
        }
        var farDate = ParseDate(t.FarValueDate, "An FX swap requires farValueDate as YYYY-MM-DD.");
        if (farDate <= nearDate)
            throw Invalid("An FX swap requires farValueDate strictly after nearValueDate.");
        var farRate = ParsePositiveDecimal(t.FarRate, "An FX swap requires a positive far rate.");
        var farNotional = ParsePositiveDecimal(t.FarBaseNotional, "An FX swap requires a positive far base notional.");
        var farRatio = ExactRatioOf(farNotional, baseNotional);
        ValidateExplicitFarBaseRatio(t, farRatio);
        return t with
        {
            BaseNotional = baseNotional.ToString(),
            NearValueDate = nearDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            NearRate = nearRate.ToString(),
            FarValueDate = farDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FarRate = farRate.ToString(),
            FarBaseNotional = farNotional.ToString(),
            FarBaseRatioNum = farRatio.Numerator.ToString(CultureInfo.InvariantCulture),
            FarBaseRatioDen = farRatio.Denominator.ToString(CultureInfo.InvariantCulture)
        };
    }

    public async Task<FxTradeBookingReceipt?> RequestStatus(NpgsqlConnection connection, FxTradeBookRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        var normalized = request with { Terms = NormalizeTerms(request.Terms) };
        return await Receipt(connection, "SELECT security.fx_trade_booking_replay($1,$2::jsonb)::text", ct, Catalog, JsonSerializer.Serialize(normalized, Json));
    }

    public async Task<PreparedBooking> PrepareBook(
        NpgsqlConnection connection, PreviewData data, InputFrame frame, FxTradeBookRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        if (request.Context.KnowledgeMode != "current" || request.OperationId == Guid.Empty || request.TradeId == Guid.Empty || request.BookId == Guid.Empty)
            throw Invalid("Booking requires a current working context and non-empty operation, trade and book identities.");
        await RequireOwner(connection, request.OwnerId, ct);
        _ = DateWorkspace.Date(request.TradeDate);
        await TradeParties.Validate(connection, Catalog, TradeParties.Payload(
            request.TradeDate, request.LegalEntityId, request.LegalEntityRevision, request.CounterpartyId, request.CounterpartyRevision), frame.At, ct);
        var (instrument, norm, _, _, _, _) = BuildInstrument(data, frame, request.Terms);
        return new(request with { Terms = norm }, instrument.Id);
    }

    public async Task<FxTradeBookingReceipt> Save(
        NpgsqlConnection connection, InputFrame frame, PreparedBooking booking, CancellationToken ct)
    {
        var prepared = new { instrumentId = booking.InstrumentId };
        return await Receipt(
            connection,
            "SELECT security.book_fx_trade($1,$2::jsonb,$3::jsonb,$4)::text",
            ct, Catalog, JsonSerializer.Serialize(booking.NormalizedRequest, Json), JsonSerializer.Serialize(prepared, Json), frame.At)
            ?? throw Invalid();
    }

    public async Task<object> Read(NpgsqlConnection connection, FxTradeReadRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        var positions = await FxTradePositions.Read(connection, database.Manifest, [], [], ct, trade: request.TradeId);
        if (positions.Length != 1) throw new MarketDataException("fx_trade_unavailable", "The requested FX trade is unavailable in this view.");
        var p = positions[0];
        var instrument = FxTradePortfolio.MaterializeInstrument(p);
        return new
        {
            tradeId = p.Trade,
            bindingId = p.Binding,
            instrumentId = p.InstrumentId,
            revision = int.Parse(p.Head.Text("revision"), CultureInfo.InvariantCulture),
            tradeReference = TradingReference.Trade(p.Head),
            instrumentReference = TradingReference.Instrument(p.Head),
            bookId = p.Book.Id("id"),
            book = p.Book.Text("name"),
            portfolio = p.Book.Text("portfolio"),
            instrumentKind = p.Kind,
            referenceCatalogId = p.Reference.CatalogId,
            referenceRevisionId = p.Reference.RevisionId,
            baseCurrency = p.BaseCurrencyCode,
            baseCurrencyLabel = p.BaseCurrencyLabel,
            quoteCurrency = p.QuoteCurrencyCode,
            quoteCurrencyLabel = p.QuoteCurrencyLabel,
            valuationCurrency = p.ValuationCurrencyCode,
            valuationCurrencyLabel = p.ValuationCurrencyLabel,
            valuationPolicy = p.ValuationPolicy,
            direction = p.SignedBaseNotional.CompareTo(default) >= 0 ? "buy_base" : "sell_base",
            signedBaseNotional = p.SignedBaseNotional.ToString(),
            farBaseNotional = p.FarBaseNotional?.ToString(),
            nearValueDate = p.NearValueDate,
            nearRate = p.NearRate.ToString(),
            farValueDate = p.FarValueDate,
            farRate = p.FarRate?.ToString(),
            discounting = p.Discounting,
            tradeDate = p.Head.Text("trade_date"),
            legalEntity = p.Head.Text("legal_entity"),
            counterparty = p.Head.Text("counterparty"),
            trader = p.Head.Text("booker_name"),
            executedAt = p.Head.Text("executed_at"),
            sides = instrument.Sides.Select((m, idx) =>
            {
                var side = (CurrencyCashSide)m.Side;
                return new
                {
                    slot = idx,
                    sideId = side.Id,
                    currency = side.Currency.Code,
                    currencyLabel = side.Currency == p.BaseCurrency ? p.BaseCurrencyLabel : p.QuoteCurrencyLabel,
                    valueDate = side.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    coefficient = m.Coefficient.ToString(),
                    nativeDiscounted = side.NativeDiscounted
                };
            }).ToArray()
        };
    }

    public async Task<FxTradeValuationResult> Valuation(
        NpgsqlConnection connection, PreviewData data, InputFrame frame, DateTimeOffset knownAt, FxTradeValuationRequest request, CancellationToken ct)
    {
        RequireContext(request.Context);
        var positions = await FxTradePositions.Read(connection, database.Manifest, [], [], ct, trade: request.TradeId);
        if (positions.Length != 1) throw new MarketDataException("fx_trade_unavailable", "The requested FX trade is unavailable in this view.");
        var p = positions[0];
        if (p.Reference != data.ReferenceRevision)
            throw new MarketDataException("fx_bundle", "The booked FX trade uses a different currency reference revision than the active close.");
        var instrument = FxTradePortfolio.MaterializeInstrument(p);
        return await ValueInstrument(connection, data, frame, knownAt, instrument, p.SignedBaseNotional, p.ValuationPolicy, p.Discounting, request.FxValuation, ct);
    }

    private static async Task<FxTradeBookingReceipt?> Receipt(NpgsqlConnection connection, string sql, CancellationToken ct, params object[] values)
    {
        await using var cmd = ScheduleStore.Command(connection, sql, values);
        try
        {
            return await cmd.ExecuteScalarAsync(ct) is string text ? JsonSerializer.Deserialize<FxTradeBookingReceipt>(text, Json) : null;
        }
        catch (PostgresException p) when (p.SqlState == "P0001" && RefusalCode(p.MessageText))
        {
            throw new MarketDataException(p.MessageText, Refusal(p.MessageText), p);
        }
    }
}
