using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TradingPositionsRequest([property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] ImmutableArray<Guid> BookIds,[property:JsonRequired] ImmutableArray<Guid> PortfolioIds,
    [property:JsonRequired] int Offset,[property:JsonRequired] int Limit,TradeFilters? TradeFilters=null);
// The physical directory alone accepts a Scheduling desk. No desk lists every physical trade.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PhysicalDirectoryRequest([property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] ImmutableArray<Guid> BookIds,[property:JsonRequired] ImmutableArray<Guid> PortfolioIds,
    [property:JsonRequired] int Offset,[property:JsonRequired] int Limit,string? Desk=null);
public sealed record TradePositionFact(Guid TradeId,Guid BindingId,int Revision,string TradeReference,Guid BookId,string Book,
    string InstrumentType,string? MarketLabel,string? DeliveryFrom,string? DeliveryTo,string? BookedQuantity,string? BookedUnit)
{
    internal DateTimeOffset? ExpiresAt{get;init;}
    internal string? OptionState{get;init;}
    internal TradeTerms Terms{get;init;}=new([],[]);
}
public sealed record TradePositionsPage(ImmutableArray<TradePositionFact> Positions,int Total,int? NextOffset);

// Retained booking facts only. The caller binds the TradingView through TradeReads;
// this path reads no market observations, schedules, valuation graph or PV.
internal sealed class TradePositionFacts(PreviewDatabase database)
{
    PreviewManifest manifest=>database.Manifest;
    internal static MarketDataException Missing()=>new("position_facts","A retained position is missing its required visible booking metadata.");
    private static void RequirePage(int offset,int limit)
    {if(offset<0||limit is <1 or >64)throw new MarketDataException("position_page","Choose a nonnegative offset and a page size from 1 to 64.");}
    internal static TradePositionsPage Page(ImmutableArray<(int Reference,TradePositionFact Position)> positions,int offset,int limit)
    {
        RequirePage(offset,limit);
        var selected=positions.OrderBy(p=>p.Reference).ThenBy(p=>p.Position.BindingId.ToString("D"),StringComparer.Ordinal)
            .Skip(offset).Take(limit).Select(p=>p.Position).ToImmutableArray();
        return new(selected,positions.Length,offset<positions.Length&&selected.Length<positions.Length-offset?offset+selected.Length:null);
    }
    internal async Task<TradePositionsPage> Read(NpgsqlConnection connection,TradingView view,ImmutableArray<Guid> bookIds,
        ImmutableArray<Guid> portfolioIds,int offset,int limit,CancellationToken ct,TradeFilters? filters=null)
    {
        RequirePage(offset,limit);
        var facts=await All(connection,view,bookIds,portfolioIds,ct);
        return Page(filters?.Select(facts,DateWorkspace.Date(view.Context.EffectiveOn),view.Frame.At)??facts,offset,limit);
    }
    internal async Task<ImmutableArray<(int Reference,TradePositionFact Position)>> All(NpgsqlConnection connection,TradingView view,
        ImmutableArray<Guid> bookIds,ImmutableArray<Guid> portfolioIds,CancellationToken ct)
    {
        var books=await BookScope.Read(connection,manifest.CatalogId,ct);
        var selected=BookScope.Select(books,bookIds,portfolioIds).ToImmutableDictionary(b=>b.Id("id"),b=>b.Text("name"));
        if(selected.IsEmpty)return [];
        var scopeBooks=selected.Keys.ToArray();var references=new HashSet<Guid>();
        var facts=ImmutableArray.CreateBuilder<(int Reference,TradePositionFact Position)>();
        void Add(JsonElement row,string type,string? market,string from,string to,string? quantity,string? unit,TradeTerms metadata)
        {
            var ordinal=Integer(row,"trade_reference");var revision=Integer(row,"revision");
            if(ordinal<=0||revision is <1 or >256||!selected.TryGetValue(RequiredId(row,"book_id"),out var book)||string.IsNullOrWhiteSpace(book)||
                string.IsNullOrWhiteSpace(from)||string.IsNullOrWhiteSpace(to)||(quantity is null)!=(unit is null))throw Missing();
            facts.Add((ordinal,new(RequiredId(row,"trade_id"),RequiredId(row,"binding_id"),revision,TradingReference.Trade(row),
                row.Id("book_id"),book,type,market,from,to,quantity,unit){Terms=metadata,ExpiresAt=type=="future"?row.Instant("expiry_at"):null}));
        }
        var futures=await Futures(connection,scopeBooks,ct);
        foreach(var row in futures)references.Add(RequiredId(row,"reference_catalog_id"));
        await RequireReferences(connection,references,ct);
        foreach(var row in futures)
        {
            Add(row,"future",RequiredText(row,"market_label"),RequiredText(row,"delivery_from"),RequiredText(row,"delivery_to"),RequiredText(row,"lots"),"lots",TradeTerms.From([row]));
        }
        var swaps=await Swaps(connection,scopeBooks,ct);
        var swapTerms=new List<(JsonElement Row,JsonElement[] Periods)>();
        foreach(var row in swaps)
        {
            RequiredId(row,"retained_instrument_id");
            var periods=row.GetProperty("periods");if(periods.ValueKind!=JsonValueKind.Array)throw Missing();
            var terms=periods.EnumerateArray().ToArray();
            if(!terms.Any(p=>Integer(p,"slot")==0)||!terms.Any(p=>Integer(p,"slot")==1))throw Missing();
            foreach(var period in terms)references.Add(RequiredId(period,"reference_catalog_id"));
            swapTerms.Add((row,terms));
        }
        await RequireReferences(connection,references,ct);
        foreach(var(row,terms)in swapTerms)
        {
            foreach(var period in terms)
            {
                RequiredText(period,"delivery_from");RequiredText(period,"delivery_to");RequiredText(period,"unit");
            }
            var markets=terms.Where(p=>OptionalText(p,"curve_code") is not null).Select(p=>RequiredText(p,"market_label"))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if(markets.Length==0)throw Missing();
            var type=RequiredText(row,"implementation") switch
            {"independent_side_financial_swap_v2" or "whole_term_scheduled_financial_swap_v1"=>"financial_swap","factor_scheduled_financial_swap_v1"=>"heat_rate",_=>throw Missing()};
            var scheduled=row.GetProperty("scheduled_first_id").ValueKind!=JsonValueKind.Null;
            if(!scheduled&&terms.Count(p=>Integer(p,"slot")==0)!=1)throw Missing();
            Add(row,type,string.Join(" / ",markets),terms.Select(p=>p.Text("delivery_from")).Order(StringComparer.Ordinal).First(),
                terms.Select(p=>p.Text("delivery_to")).Order(StringComparer.Ordinal).Last(),
                scheduled?null:RequiredText(row,"quantity"),scheduled?null:RequiredText(terms.Single(p=>Integer(p,"slot")==0),"unit"),TradeTerms.From(terms));
        }
        var moduleFacts=new List<(int Reference,TradePositionFact Position)>();
        var positionContext=new OpenEtrm.Api.Modules.PositionFactsContext(database,manifest,connection,view,bookIds,portfolioIds,selected,scopeBooks,Add);
        var accountedTrades=new HashSet<Guid>();
        foreach(var contribution in OpenEtrm.Api.Modules.HostProductModules.Default.PositionContributions)
        {
            await contribution.ReadFactsAsync(positionContext,moduleFacts,references,ct);
            foreach(var tradeId in await contribution.ReadAccountedTradeIdsAsync(connection,manifest.CatalogId,scopeBooks,ct))
                accountedTrades.Add(tradeId);
        }
        await RequireReferences(connection,references,ct);
        facts.AddRange(moduleFacts);
        facts.AddRange(await PhysicalFacts(connection,bookIds,portfolioIds,null,ct));
        foreach(var storage in await GasStoragePositions.Read(connection,manifest,bookIds,portfolioIds,ct))
            facts.Add((Integer(storage.Head,"trade_reference"),storage.Fact() with{Terms=TradeTerms.Commodity(storage.Terms,"commodity")}));
        foreach(var agreement in await GasParkLoanPositions.Read(connection,database,view.CalculationFrame,bookIds,portfolioIds,ct))
            facts.Add((agreement.Agreement.GetProperty("tradeReference").GetInt32(),agreement.Fact() with{Terms=TradeTerms.Commodity(agreement.Metadata)}));
        foreach(var custody in await GasParkCustodyPositions.Read(connection,database,view.CalculationFrame,bookIds,portfolioIds,ct))
            facts.Add((custody.Agreement.GetProperty("tradeReference").GetInt32(),custody.Fact() with{Terms=TradeTerms.Commodity(custody.Metadata)}));
        foreach(var transport in await GasTransportFinancialPositions.Read(connection,database,view.CalculationFrame,bookIds,portfolioIds,ct))
            facts.Add((transport.Agreement.GetProperty("tradeReference").GetInt32(),transport.Fact() with{Terms=TradeTerms.Commodity(transport.Metadata)}));
        foreach(var option in await FuturesOptionPositions.Read(connection,manifest,bookIds,portfolioIds,ct))
            facts.AddRange(option.Facts().Select(fact=>(Integer(option.Head,"trade_reference"),fact with{
                Terms=TradeTerms.From([option.Series]),ExpiresAt=option.Series.Instant("expiry_at"),OptionState=option.LifecycleState})));
        foreach(var fx in await FxTradePositions.Read(connection,manifest,bookIds,portfolioIds,ct))
            facts.Add((Integer(fx.Head,"trade_reference"),fx.Fact() with{Terms=new([new("fx","Foreign exchange")],[])}));
        var headChecked=OpenEtrm.Api.Modules.HostProductModules.Default.HeadCheckInstrumentTypes;
        foreach(var fact in facts)
            if(fact.Position.InstrumentType is GasStoragePositions.Type or FxTradePositions.ForwardType or FxTradePositions.SwapType||headChecked.Contains(fact.Position.InstrumentType))
                accountedTrades.Add(fact.Position.TradeId);
        await RequireHeads(connection,scopeBooks,[..accountedTrades],ct);
        if(facts.GroupBy(p=>(p.Position.TradeId,p.Position.BindingId)).Any(g=>g.Count()!=1)||
            facts.GroupBy(p=>p.Position.TradeId).Any(g=>g.Select(p=>p.Position.InstrumentType).Distinct().Count()!=1))throw Missing();
        foreach(var key in facts.SelectMany(f=>f.Position.Terms.Indexes))references.Add(key.Revision.CatalogId);
        await RequireReferences(connection,references,ct);
        return facts.ToImmutable();
    }
    internal async Task<TradePositionsPage> Physical(NpgsqlConnection connection,ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,string? desk,int offset,int limit,CancellationToken ct)
    {
        RequirePage(offset,limit);
        if(desk is not(null or "gas" or "crude" or "lng"))
            throw new MarketDataException("position_desk","Choose the gas, crude or lng desk, or omit the desk to list every physical trade.");
        return Page(await PhysicalFacts(connection,books,portfolios,desk,ct),offset,limit);
    }
    // Only products with a native consumer on the Physical Operations page belong in this directory.
    private async Task<ImmutableArray<(int Reference,TradePositionFact Position)>> PhysicalFacts(NpgsqlConnection connection,ImmutableArray<Guid> bookIds,ImmutableArray<Guid> portfolioIds,string? desk,CancellationToken ct)
    {
        var facts=ImmutableArray.CreateBuilder<(int Reference,TradePositionFact Position)>();
        if(desk is null or "gas")
        {
            var positions=await GasPositions.Read(connection,manifest,bookIds,portfolioIds,ct);
            var cash=positions.IsEmpty?[]:await PreviewDatabase.Rows(connection,"""
                SELECT row_to_json(t)::text FROM(
                 SELECT DISTINCT instrument_id,reference_catalog_id,reference_revision_id,index_code
                 FROM trading.gas_index_cash_terms WHERE catalog_id=$1 AND instrument_id=ANY($2::uuid[]) AND index_code IS NOT NULL)t
                """,[manifest.CatalogId,positions.Select(p=>p.Binding).Distinct().ToArray()],ct);
            var indexes=cash.ToLookup(r=>r.Id("instrument_id"),r=>new ReferenceKey(new(r.Id("reference_catalog_id"),r.Id("reference_revision_id")),r.Text("index_code")));
            foreach(var gas in positions)
            {
                var terms=TradeTerms.Commodity(gas.Physical[0]) with{Indexes=[..indexes[gas.Binding]]};
                facts.Add((Integer(gas.Head,"trade_reference"),gas.Fact() with{Terms=terms}));
            }
        }
        if(desk is null or "lng")foreach(var lng in await LngPositions.Read(connection,manifest,bookIds,portfolioIds,ct))
            facts.Add((Integer(lng.Head,"trade_reference"),lng.Fact() with{Terms=TradeTerms.Commodity(lng.Physical)}));
        if(desk is null or "crude")foreach(var crude in await CrudePositions.Read(connection,manifest,bookIds,portfolioIds,ct))
            facts.Add((Integer(crude.Head,"trade_reference"),crude.Fact() with{Terms=TradeTerms.Commodity(crude.Physical)}));
        return facts.ToImmutable();
    }
    private async Task RequireHeads(NpgsqlConnection connection,Guid[] books,Guid[] nativeTrades,CancellationToken ct)
    {
        await using var query=ScheduleStore.Command(connection,"""
            SELECT EXISTS(SELECT 1 FROM trading.trades t WHERE t.catalog_id=$1 AND t.book_id=ANY($2::uuid[]) AND NOT(t.id=ANY($3::uuid[]))
             AND NOT EXISTS(SELECT 1 FROM trading.trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT EXISTS(SELECT 1 FROM trading.swap_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT EXISTS(SELECT 1 FROM trading.gas_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT EXISTS(SELECT 1 FROM trading.lng_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT EXISTS(SELECT 1 FROM trading.crude_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT EXISTS(SELECT 1 FROM trading.futures_option_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
             AND NOT security.gas_park_loan_trade_head(t.catalog_id,t.id)
             AND NOT security.gas_park_custody_trade_head(t.catalog_id,t.id)
             AND NOT security.gas_transport_financial_trade_head(t.catalog_id,t.id))
            """,manifest.CatalogId,books,nativeTrades);
        if(Equals(await query.ExecuteScalarAsync(ct),true))throw Missing();
    }
    private static async Task RequireReferences(NpgsqlConnection connection,HashSet<Guid> catalogs,CancellationToken ct)
    {
        if(catalogs.Count==0)return;
        await using var query=ScheduleStore.Command(connection,"SELECT bool_and(security.reference_access(catalog,'ReadMarketData')) FROM unnest($1::uuid[]) catalog",catalogs.ToArray());
        if(!Equals(await query.ExecuteScalarAsync(ct),true))throw new PreviewDeniedException();
        foreach(var catalog in catalogs)AsyncReadVisibility.ReferenceCatalog(catalog);
    }
    private async Task<ImmutableArray<JsonElement>> Futures(NpgsqlConnection connection,Guid[] books,CancellationToken ct)=>await PreviewDatabase.Rows(connection,"""
        WITH heads AS(SELECT DISTINCT ON(trade_id) * FROM trading.trade_revisions WHERE catalog_id=$1 ORDER BY trade_id,revision DESC)
        SELECT row_to_json(f)::text FROM(
         SELECT r.trade_id,r.binding_id,r.revision,r.book_id,trim_scale(r.lots)::text AS lots,tr.reference_number AS trade_reference,
          m.reference_catalog_id,m.reference_revision_id,c.name AS market_label,s.delivery_from,s.delivery_to,contract.expiry_at,
          co.code AS commodity_code,co.name AS commodity_name,COALESCE(b.index_code,t.index_code) AS index_code
         FROM heads r LEFT JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(r.catalog_id,r.trade_id)
         LEFT JOIN trading.futures_revision_markets m ON(m.catalog_id,m.trade_id,m.revision,m.instrument_id)=(r.catalog_id,r.trade_id,r.revision,r.instrument_id)
         LEFT JOIN market_data.curves c ON(c.catalog_id,c.revision_id,c.code)=(m.catalog_id,m.definition_revision_id,m.curve_code)
         LEFT JOIN market_data.contracts contract ON(contract.catalog_id,contract.revision_id,contract.id)=(m.catalog_id,m.definition_revision_id,m.contract_id)
         LEFT JOIN ref_data.futures_series s ON(s.catalog_id,s.revision_id,s.code)=(m.reference_catalog_id,m.reference_revision_id,m.series_code)
         LEFT JOIN ref_data.futures_products p ON(p.catalog_id,p.revision_id,p.code)=(s.catalog_id,s.revision_id,s.product_code)
         LEFT JOIN ref_data.commodities co ON(co.catalog_id,co.revision_id,co.code)=(p.catalog_id,p.revision_id,p.commodity_code)
         LEFT JOIN ref_data.futures_product_terms t ON(t.catalog_id,t.revision_id,t.product_code)=(p.catalog_id,p.revision_id,p.code)
         LEFT JOIN ref_data.futures_basis_settlements b ON(b.catalog_id,b.revision_id,b.series_code)=(s.catalog_id,s.revision_id,s.code)
         WHERE r.book_id=ANY($2::uuid[]))f
        """,[manifest.CatalogId,books],ct);
    private async Task<ImmutableArray<JsonElement>> Swaps(NpgsqlConnection connection,Guid[] books,CancellationToken ct)=>await PreviewDatabase.Rows(connection,"""
        WITH heads AS(SELECT DISTINCT ON(trade_id) * FROM trading.swap_trade_revisions WHERE catalog_id=$1 ORDER BY trade_id,revision DESC)
        SELECT row_to_json(f)::text FROM(
         SELECT r.trade_id,r.binding_id,r.revision,r.book_id,trim_scale(r.quantity)::text AS quantity,tr.reference_number AS trade_reference,
          i.instrument_id AS retained_instrument_id,i.implementation,i.scheduled_first_id,periods.value AS periods
         FROM heads r LEFT JOIN trading.trade_references tr ON(tr.catalog_id,tr.trade_id)=(r.catalog_id,r.trade_id)
         LEFT JOIN trading.swap_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
         LEFT JOIN LATERAL(
          SELECT jsonb_agg(to_jsonb(metadata) ORDER BY metadata.slot,metadata.ordinal) AS value FROM(
           SELECT p.*,u.symbol AS unit,c.name AS market_label,n.commodity_code,co.name AS commodity_name FROM(
            SELECT 0 AS slot,0 AS ordinal,s.reference_catalog_id,s.reference_revision_id,s.quote_code,NULL::uuid AS definition_revision_id,NULL::text AS curve_code,s.delivery_from,s.delivery_to,NULL::text AS index_code,NULL::text AS settlement_index_code
             FROM trading.swap_fixed_sides s WHERE(s.catalog_id,s.id)=(i.catalog_id,i.fixed_side_id)
            UNION ALL SELECT 0,0,s.reference_catalog_id,s.reference_revision_id,s.quote_code,s.definition_revision_id,s.curve_code,s.delivery_from,s.delivery_to,s.index_code,s.settlement_index_code
             FROM trading.swap_floating_sides s WHERE(s.catalog_id,s.id)=(i.catalog_id,i.first_floating_side_id)
            UNION ALL SELECT 1,0,s.reference_catalog_id,s.reference_revision_id,s.quote_code,s.definition_revision_id,s.curve_code,s.delivery_from,s.delivery_to,s.index_code,s.settlement_index_code
             FROM trading.swap_floating_sides s WHERE(s.catalog_id,s.id)=(i.catalog_id,i.floating_side_id)
            UNION ALL SELECT member.slot,s.ordinal,s.reference_catalog_id,s.reference_revision_id,s.quote_code,s.definition_revision_id,s.curve_code,s.delivery_from,s.delivery_to,s.index_code,s.settlement_index_code
             FROM(VALUES(0,i.scheduled_first_id),(1,i.scheduled_second_id))member(slot,side_id)
             JOIN trading.swap_whole_term_sides h ON(h.catalog_id,h.id)=(i.catalog_id,member.side_id)
             JOIN trading.swap_side_periods s ON(s.catalog_id,s.side_id)=(h.catalog_id,h.id)
           )p LEFT JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(p.reference_catalog_id,p.reference_revision_id,p.quote_code)
           LEFT JOIN ref_data.quantity_specifications n ON(n.catalog_id,n.revision_id,n.code)=(q.catalog_id,q.revision_id,q.quantity_code)
           LEFT JOIN ref_data.commodities co ON(co.catalog_id,co.revision_id,co.code)=(n.catalog_id,n.revision_id,n.commodity_code)
           LEFT JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(n.catalog_id,n.revision_id,n.unit_code)
           LEFT JOIN LATERAL(SELECT c.name FROM market_data.curves c
            WHERE(c.catalog_id,c.revision_id,c.code)=(i.catalog_id,p.definition_revision_id,p.curve_code) OFFSET 0)c ON true
          )metadata
         )periods ON true WHERE r.book_id=ANY($2::uuid[]))f
        """,[manifest.CatalogId,books],ct);
    internal static string? OptionalText(JsonElement row,string field)=>row.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null?row.Text(field):null;
    internal static string RequiredText(JsonElement row,string field)=>OptionalText(row,field) is {} value&&!string.IsNullOrWhiteSpace(value)?value:throw Missing();
    internal static Guid RequiredId(JsonElement row,string field)=>Guid.TryParse(RequiredText(row,field),out var id)&&id!=Guid.Empty?id:throw Missing();
    internal static int Integer(JsonElement row,string field)=>int.TryParse(RequiredText(row,field),NumberStyles.None,CultureInfo.InvariantCulture,out var value)?value:throw Missing();
    internal static string Utc(JsonElement row,string field)=>row.Instant(field).ToString("O",CultureInfo.InvariantCulture);
}
