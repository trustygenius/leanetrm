using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeInventoryRequest([property: JsonRequired] FuturesReadRequest Context, [property: JsonRequired] ImmutableArray<Guid> BookIds,
    [property: JsonRequired] ImmutableArray<Guid> PortfolioIds);

// Names the published price for the barrels one book has in store at one custody point.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeStockPriceRequest([property: JsonRequired] FuturesReadRequest Context, [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId, [property: JsonRequired] Guid DeliveryCatalogId, [property: JsonRequired] string GradeCode,
    [property: JsonRequired] string FacilityCode, [property: JsonRequired] string CustodyPointCode, [property: JsonRequired] Guid DefinitionRevisionId,
    [property: JsonRequired] string AssignmentCode, [property: JsonRequired] Guid ContractId, [property: JsonRequired] string EffectiveAt,
    [property: JsonRequired] Guid? ExpectedPreviousId, [property: JsonRequired] string ExpectedQuantity, [property: JsonRequired] string Evidence)
{
    internal CrudeStockPlace Place => new(BookId, DeliveryCatalogId, GradeCode, FacilityCode, CustodyPointCode);
}

// The barrels in store, lot by lot, with the price that values them and the prices a person can name next.
public sealed class CrudeInventoryStore(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private Guid Catalog => database.Manifest.CatalogId;

    private sealed record Holdings(ImmutableArray<CrudePosition> Purchases, ImmutableDictionary<Guid, CrudeHeldTrade> Held)
    {
        internal ImmutableArray<(CrudePosition Position, Quantity Barrels)> Owned(CrudeStockPlace? place = null) =>
            [..Purchases.Where(p => (place is null || p.Place == place) && Held.TryGetValue(p.Trade, out var now) && now.Owned.Amount != default)
                .Select(p => (p, Held[p.Trade].Owned))];
    }

    // What one place's barrels are worth, in total, at the price given for it.
    internal sealed record StoreValue(Quantity? Barrels, ExactMoney? Value, string? Reason);

    public async Task<object> Read(NpgsqlConnection connection, InputFrame frame, CrudeInventoryRequest body, bool working, CancellationToken ct)
    {
        var holdings = await Read(connection, frame, body.BookIds, body.PortfolioIds, ct);
        var known = await CrudeStockPriceStore.Read(connection, Catalog, holdings.Purchases.Select(p => p.Book.Id("id")), ct);
        var current = CrudeStockPriceStore.Current(known);
        var inputs = await CrudePortfolio.At(connection, database, frame, holdings.Owned(), current, [], false, ct);
        var values = await PhysicalPortfolioInput.Blotter(connection, database, inputs.Groups, ct);
        foreach (var missing in inputs.Unpriced) values.Add((missing.TradeId, missing.BindingId), (null, missing.Reason));
        var options = await Options(connection, frame, holdings.Purchases, ct);
        var history = known.ToLookup(p => p.Place);
        return new
        {
            asOf = frame.At, warningDays = CrudeStockPriceStore.WarningDays,
            canChoosePrice = working && await PreviewDatabase.HasPermission(connection, "RunValuation", ct),
            places = holdings.Purchases.GroupBy(p => p.Place).Select(group =>
            {
                var first = group.First();
                var stored = Value(holdings.Owned(group.Key), values);
                return new
                {
                    book = first.Book.Text("name"), portfolio = first.Book.Text("portfolio"), place = group.Key, grade = first.Physical.Text("grade_name"),
                    facility = first.Physical.Text("facility_name"), custodyPoint = first.Physical.Text("custody_point_name"),
                    unit = first.Physical.Text("unit"), currency = first.Physical.Text("currency"), quantity = stored.Barrels?.Amount.ToString() ?? "0",
                    value = stored.Value?.ToExactString(), unavailableReason = stored.Reason, price = current.GetValueOrDefault(group.Key) is {} price ? Shown(price, frame.At) : null,
                    history = history[group.Key].OrderByDescending(p => p.Revision).Select(p => Shown(p, frame.At)),
                    options = options[group.Key].Select(o => new { definitionRevisionId = o.Id("definition_revision_id"), assignmentCode = o.Text("assignment_code"),
                        curveName = o.Text("curve_name"), contractId = o.Id("contract_id"), deliveryFrom = o.Text("delivery_from"), deliveryTo = o.Text("delivery_to"),
                        expiryAt = CrudeLifecycleStore.Time(o, "expiry_at") })
                };
            }).OrderBy(p => p.book, StringComparer.Ordinal).ThenBy(p => p.grade, StringComparer.Ordinal).ThenBy(p => p.custodyPoint, StringComparer.Ordinal).ToArray(),
            lots = holdings.Owned().SelectMany(p => holdings.Held[p.Position.Trade].Lots.Select(lot =>
            {
                var (value, reason) = values[(p.Position.Trade, p.Position.StoreBinding)];
                var each = value is null ? null : ExactMoney.Parse(value, p.Position.Currency).DivideBy(p.Barrels.Amount);
                var price = current.GetValueOrDefault(p.Position.Place);
                return new
                {
                    receiptId = lot.Receipt, tradeId = p.Position.Trade, tradeReference = TradingReference.Trade(p.Position.Head), place = p.Position.Place,
                    book = p.Position.Book.Text("name"), portfolio = p.Position.Book.Text("portfolio"), grade = p.Position.Physical.Text("grade_name"),
                    facility = p.Position.Physical.Text("facility_name"), custodyPoint = p.Position.Physical.Text("custody_point_name"),
                    receivedAt = lot.AcceptedAt, quantity = lot.Owned.Amount.ToString(), reserved = lot.Reserved.Amount.ToString(),
                    unit = p.Position.Physical.Text("unit"), currency = p.Position.Physical.Text("currency"),
                    unitValue = each?.ToExactString(), value = each?.Scale(lot.Owned.Amount).ToExactString(), unavailableReason = reason,
                    priceName = price?.CurveName, priceDeliveryFrom = price?.DeliveryFrom, priceExpiresAt = price?.ExpiryAt, priceExpiresSoon = price is not null && ExpiresSoon(price, frame.At)
                };
            })).OrderBy(l => l.receivedAt).ThenBy(l => l.receiptId).ToArray()
        };
    }

    // What naming this price would change, before anybody records it.
    public async Task<object> Preview(NpgsqlConnection connection, InputFrame frame, CrudeStockPriceRequest body, CancellationToken ct)
    {
        var (stored, previous, next, change) = await Change(connection, frame, body, ct);
        return new { quantity = stored?.Amount.ToString() ?? "0", previousPriceId = previous?.Id, previousValue = previous?.Value?.ToExactString(), previousReason = previous?.Reason,
            value = next.Value?.ToExactString(), unavailableReason = next.Reason, priceBasisChange = change?.ToExactString() };
    }

    public async Task<JsonElement> Save(NpgsqlConnection connection, InputFrame frame, CrudeStockPriceRequest body, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(body, Json);
        var first = await LifecycleNative.Read(connection, "SELECT security.crude_stock_price_status($1,$2,$3::jsonb)::text", ct, Catalog, body.OperationId, payload);
        if (first.TryGetProperty("priceId", out _)) return first;
        var (context, quantity, change) = await TradingBookingRead.Run(database, connection, frame, async (_, pinned) =>
        {
            var measured = await Change(connection, pinned, body, ct);
            return (pinned.ContextId!.Value, measured.Stored?.Amount ?? default, measured.Change);
        }, ct);
        await using var command = ScheduleStore.Command(connection, "SELECT security.record_crude_stock_price($1,$2::jsonb,$3,$4,$5::text::numeric,$6::text::numeric)::text",
            Catalog, payload, frame.At, context, quantity.ToString(), (object?)change?.ToMoney().Amount.ToString() ?? DBNull.Value);
        return JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> Status(NpgsqlConnection connection, Guid operation, CancellationToken ct) =>
        await LifecycleNative.Read(connection, "SELECT security.crude_stock_price_status($1,$2,NULL)::text", ct, Catalog, operation);

    // The barrels in store are revalued once at the old price and once at the new one, at the same close. The difference is the change of
    // price basis alone: it holds no price move and no barrel twice.
    private async Task<(Quantity? Stored, (Guid Id, ExactMoney? Value, string? Reason)? Previous, StoreValue Next, ExactMoney? Change)> Change(
        NpgsqlConnection connection, InputFrame frame, CrudeStockPriceRequest body, CancellationToken ct)
    {
        if (body.OperationId == Guid.Empty || body.BookId == Guid.Empty || body.ContractId == Guid.Empty || string.IsNullOrWhiteSpace(body.Evidence))
            throw Invalid("Name the place, the published price and the reason for choosing it.");
        var start = TradingInstant.Parse(body.EffectiveAt, "crude_stock_price_input");
        var seen = ExactDecimal.Parse(body.ExpectedQuantity);
        var place = body.Place;
        var holdings = await Read(connection, frame, [body.BookId], [], ct);
        var option = (await Options(connection, frame, [..holdings.Purchases.Where(p => p.Place == place)], ct))[place].SingleOrDefault(o =>
            o.Id("definition_revision_id") == body.DefinitionRevisionId && o.Text("assignment_code") == body.AssignmentCode && o.Id("contract_id") == body.ContractId);
        if (option.ValueKind == JsonValueKind.Undefined)
            throw new MarketDataException("crude_stock_price_source", "Choose a price that is published for this grade and custody point and has not expired.");
        if (start > frame.At || DateOnly.FromDateTime(start.UtcDateTime) < DateWorkspace.Date(option.Text("effective_from"))) throw Refused("crude_stock_price_start");
        var known = CrudeStockPriceStore.Current(await CrudeStockPriceStore.Read(connection, Catalog, [body.BookId], ct)).GetValueOrDefault(place);
        if (known is not null && start < known.EffectiveAt) throw Refused("crude_stock_price_backdated");
        if (known?.Id != body.ExpectedPreviousId) throw Refused("crude_stock_price_conflict");
        var owned = holdings.Owned(place);
        if (owned.Aggregate(default(ExactDecimal), (sum, p) => sum + p.Barrels.Amount) != seen) throw Refused("crude_stock_price_moved");
        var next = await Value(connection, frame, owned, CrudeStockPriceStore.Proposed(option, place, Catalog), ct);
        if (known is null) return (next.Barrels, null, next, null);
        var previous = await Value(connection, frame, owned, known, ct);
        return (next.Barrels, (known.Id, previous.Value, previous.Reason), next,
            next.Value is {} after && previous.Value is {} before ? after.Subtract(before) : null);
    }

    private async Task<StoreValue> Value(NpgsqlConnection connection, InputFrame frame, ImmutableArray<(CrudePosition Position, Quantity Barrels)> owned,
        CrudeStockPrice price, CancellationToken ct)
    {
        if (owned.IsEmpty) return new(null, null, null);
        var inputs = await CrudePortfolio.At(connection, database, frame, owned, ImmutableDictionary<CrudeStockPlace, CrudeStockPrice>.Empty.Add(price.Place, price), [], false, ct);
        var values = await PhysicalPortfolioInput.Blotter(connection, database, inputs.Groups, ct);
        foreach (var missing in inputs.Unpriced) values.Add((missing.TradeId, missing.BindingId), (null, missing.Reason));
        return Value(owned, values);
    }

    // Trades booked under different revisions of the reference data can lie in one tank. Each of them is priced in the same currency, so
    // the total takes the first trade's definition of it.
    internal static StoreValue Value(ImmutableArray<(CrudePosition Position, Quantity Barrels)> owned, Dictionary<(Guid, Guid), (string? Value, string? Reason)> values)
    {
        if (owned.IsEmpty) return new(null, null, null);
        var barrels = new Quantity(owned.Aggregate(default(ExactDecimal), (sum, p) => sum + p.Barrels.Amount), owned[0].Barrels.Specification);
        var reason = owned.Select(p => values[(p.Position.Trade, p.Position.StoreBinding)].Reason).FirstOrDefault(r => r is not null);
        return new(barrels, reason is not null ? null : owned.Select(p => ExactMoney.Parse(values[(p.Position.Trade, p.Position.StoreBinding)].Value!, owned[0].Position.Currency))
            .Aggregate((a, b) => a.Add(b)), reason);
    }

    // Only a purchase brings barrels into store.
    private async Task<Holdings> Read(NpgsqlConnection connection, InputFrame frame, ImmutableArray<Guid> books, ImmutableArray<Guid> portfolios, CancellationToken ct)
    {
        if (books.IsDefault || portfolios.IsDefault) throw Invalid("Select the books whose barrels in store you want to see.");
        var purchases = (await CrudePositions.Read(connection, database.Manifest, books, portfolios, ct)).Where(p => p.Head.Text("direction") == "1").ToImmutableArray();
        return new(purchases, await CrudeHeldStore.Read(connection, Catalog, purchases, frame.At, ct));
    }

    // Live contracts of the prices published for each place: the current ones, and the ones its own purchases were booked with.
    private async Task<ILookup<CrudeStockPlace, JsonElement>> Options(NpgsqlConnection connection, InputFrame frame, ImmutableArray<CrudePosition> purchases, CancellationToken ct)
    {
        var setups = await CrudeSetupEditor.CurrentSetups(connection, Catalog, ct);
        var published = (await new CatalogueStore(Catalog).ReadBound(connection, ct, frame.Time.Date)).RequireRole("crude").DefinitionRevisionId;
        var places = purchases.Select(p => p.Place with { Book = Guid.Empty }).Distinct().ToArray();
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT row_to_json(x)::text FROM(
             SELECT DISTINCT ON(a.delivery_catalog_id,a.grade_code,a.facility_code,a.custody_point_code,a.code,k.delivery_from,k.delivery_to)
              a.delivery_catalog_id,a.grade_code,a.facility_code,a.custody_point_code,a.revision_id definition_revision_id,a.code assignment_code,
              a.reference_catalog_id,a.reference_revision_id,a.curve_code,v.name curve_name,q.quantity_code,q.currency_code,k.id contract_id,k.delivery_from,k.delivery_to,
              market_data.crude_price_expiry(k.catalog_id,k.revision_id,k.id) expiry_at,d.effective_from
             FROM market_data.crude_valuation_assignments a
             JOIN market_data.curves v ON(v.catalog_id,v.revision_id,v.code)=(a.catalog_id,a.revision_id,a.curve_code)
             JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(a.reference_catalog_id,a.reference_revision_id,v.quote_code)
             JOIN market_data.curve_members m ON(m.catalog_id,m.revision_id,m.curve_code)=(a.catalog_id,a.revision_id,a.curve_code)
             JOIN market_data.contracts k ON(k.catalog_id,k.revision_id,k.id)=(m.catalog_id,m.revision_id,m.contract_id)
             JOIN market_data.revision_periods d ON(d.catalog_id,d.revision_id)=(a.catalog_id,a.revision_id)
             WHERE a.catalog_id=$1 AND market_data.crude_price_expiry(k.catalog_id,k.revision_id,k.id)>$2 AND d.effective_from<=($2 AT TIME ZONE 'UTC')::date
              AND(a.revision_id=ANY($3::uuid[]) OR(a.setup_id IS NULL AND a.revision_id=$4) OR a.setup_id=ANY($5::uuid[]))
              AND(a.delivery_catalog_id,a.grade_code::text,a.facility_code::text,a.custody_point_code::text) IN(SELECT * FROM unnest($6::uuid[],$7::text[],$8::text[],$9::text[]))
             ORDER BY a.delivery_catalog_id,a.grade_code,a.facility_code,a.custody_point_code,a.code,k.delivery_from,k.delivery_to,
              (a.revision_id=$4 OR a.setup_id=ANY($5::uuid[])) DESC,a.revision_id)x ORDER BY x.curve_name,x.delivery_from,x.contract_id
            """, [Catalog, frame.At, purchases.Select(p => p.Definition).Distinct().ToArray(), published, setups,
                places.Select(p => p.DeliveryCatalog).ToArray(), places.Select(p => p.Grade).ToArray(), places.Select(p => p.Facility).ToArray(), places.Select(p => p.CustodyPoint).ToArray()], ct);
        var books = purchases.Select(p => p.Place).Distinct().ToLookup(p => p with { Book = Guid.Empty });
        return rows.SelectMany(row => books[new(Guid.Empty, row.Id("delivery_catalog_id"), row.Text("grade_code"), row.Text("facility_code"), row.Text("custody_point_code"))]
            .Select(place => (place, row))).ToLookup(p => p.place, p => p.row);
    }

    private static bool ExpiresSoon(CrudeStockPrice price, DateTimeOffset at) => price.ExpiryAt <= at.AddDays(CrudeStockPriceStore.WarningDays);
    private static object Shown(CrudeStockPrice price, DateTimeOffset at) => new
    {
        id = price.Id, revision = price.Revision, definitionRevisionId = price.Definition, assignmentCode = price.Assignment, contractId = price.Contract, curveName = price.CurveName,
        deliveryFrom = price.DeliveryFrom, deliveryTo = price.DeliveryTo, expiryAt = price.ExpiryAt, expired = price.ExpiryAt <= at, expiresSoon = ExpiresSoon(price, at),
        effectiveAt = price.EffectiveAt, measuredAt = price.MeasuredAt, chosenBy = price.ChosenBy, evidence = price.Evidence, quantity = price.StoredQuantity, priceBasisChange = price.PriceBasisChange
    };
    private static MarketDataException Invalid(string message) => new("crude_stock_price_input", message);
    private static MarketDataException Refused(string code) => new(code, CrudeStockPriceStore.Refusal(code));
}
