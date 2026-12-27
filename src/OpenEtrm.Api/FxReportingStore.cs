using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxReportingLegSelection(Guid DefinitionRevisionId,string Curve,string Session,int SessionVersion,bool Inverse);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxReportingPath(ReferenceKey Currency,ImmutableArray<FxReportingLegSelection> Legs);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTableLegSelection(string BaseCurrency,string QuoteCurrency,bool Inverse);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTablePathSelection(ReferenceKey Currency,ImmutableArray<FxTableLegSelection> Legs);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxTableSelection(Guid TableId,int Revision,ImmutableArray<FxTablePathSelection> Paths);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxReportingSelection(ReferenceKey Currency,string NumericalPolicy,string ValuePolicy,ImmutableArray<FxReportingPath> Paths,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FxTableSelection? Table=null)
{
    public const string CurrentPv="fx_declared_current_pv_v1";
    internal void Require()
    {
        if(ValuePolicy!=CurrentPv||NumericalPolicy!=FxReportingNumerics.Policy||Currency.Revision.CatalogId==Guid.Empty||
            Currency.Revision.RevisionId==Guid.Empty||string.IsNullOrWhiteSpace(Currency.Code)||Paths.IsDefault||Paths.Length>32)
            throw new MarketDataException("fx_reporting_selection","Select an exact reporting currency, distinct one- or two-leg paths, and the supported numerical and declared-current-PV policies.");
        if(Table is not null)
        {
            if(!Paths.IsEmpty||Table.TableId==Guid.Empty||Table.Revision<1||Table.Paths.IsDefault||Table.Paths.Length>32||
                Table.Paths.Any(p=>p is null||p.Currency==Currency||p.Currency.Revision!=Currency.Revision||string.IsNullOrWhiteSpace(p.Currency.Code)||
                    p.Legs.IsDefaultOrEmpty||p.Legs.Length>2||p.Legs.Any(l=>l is null||string.IsNullOrWhiteSpace(l.BaseCurrency)||
                        string.IsNullOrWhiteSpace(l.QuoteCurrency)||l.BaseCurrency==l.QuoteCurrency))||
                Table.Paths.Select(p=>p.Currency).Distinct().Count()!=Table.Paths.Length)
                throw new MarketDataException("fx_reporting_selection","Select either CIP curve paths or one exact FX table revision with distinct one- or two-leg currency paths.");
            return;
        }
        if(Paths.Any(p=>p is null||p.Currency==Currency||p.Currency.Revision!=Currency.Revision||string.IsNullOrWhiteSpace(p.Currency.Code)||
                p.Legs.IsDefaultOrEmpty||p.Legs.Length>2||p.Legs.Any(l=>l is null||l.DefinitionRevisionId==Guid.Empty||
                    string.IsNullOrWhiteSpace(l.Curve)||string.IsNullOrWhiteSpace(l.Session)||l.SessionVersion<1))||
            Paths.Select(p=>p.Currency).Distinct().Count()!=Paths.Length)
            throw new MarketDataException("fx_reporting_selection","Select an exact reporting currency, distinct one- or two-leg paths, and the supported numerical and declared-current-PV policies.");
    }
}

internal sealed record FxSourceReceipt(FxReportingLegSelection? Selection,FxPnlRateQuery Query,ReadInputCoordinates ProfileInputs,
    ReadInputCoordinates SourceInputs,Guid CloseId,JsonElement Evidence,FxTableSelection? TableSelection=null);
internal sealed record FxReportingPrepared(FxReportingMarket Market,ImmutableArray<FxSourceReceipt> Receipts,ImmutableArray<object> Diagnostics);
// The instant and knowledge cutoff of the view a report is read in: for Trading P&L its closing view.
internal readonly record struct FxReportingView(DateTimeOffset At,DateTimeOffset KnownAt);

// Every conversion reads its own source-day context. Native close history owns
// bundle revisions; native observation metadata owns the original release;
// user-supplied FX tables own explicit spot/forward table revisions.
internal sealed class FxReportingStore(PreviewDatabase database)
{
    internal sealed record CachedBundle(FxMarketBundle Bundle,FxFixingSchedule Schedule,PowerClock SourceClock,DateOnly Day,
        ReadInputCoordinates ProfileInputs,ReadInputCoordinates SourceInputs,Guid CloseId,JsonElement BaseEvidence);

    internal async Task<FxReportingPrepared> Prepare(NpgsqlConnection connection,FxReportingSelection selection,
        IEnumerable<FxPnlRateQuery> requested,FxReportingView view,CancellationToken ct)
    {
        selection.Require();
        var queries=requested.Where(q=>q.Currency!=selection.Currency).Distinct().ToArray();
        if(queries.Length>4096)throw new MarketDataException("fx_reporting_capacity","Select at most 4,096 distinct FX currency/instant/knowledge/purpose queries.");
        if(selection.Table is {} tableSelection)
            return await PrepareFromTable(connection,selection,tableSelection,queries,view,ct);
        var rates=new List<KeyValuePair<FxPnlRateQuery,FxReportingRate>>();var missing=new List<KeyValuePair<FxPnlRateQuery,FxMissingRate>>();
        var receipts=ImmutableArray.CreateBuilder<FxSourceReceipt>();var diagnostics=ImmutableArray.CreateBuilder<object>();
        var cache=new Dictionary<(FxReportingLegSelection,FxPnlRateQuery),(FxReportingRate Rate,FxSourceReceipt Receipt)>();
        var bundleCache=new Dictionary<(FxReportingLegSelection,DateOnly,DateTimeOffset,DateTimeOffset,ReadInputCoordinates),CachedBundle>();
        foreach(var query in queries)
        {
            ct.ThrowIfCancellationRequested();
            var closes=new List<string>();var legs=0;
            try
            {
                var path=selection.Paths.SingleOrDefault(p=>p.Currency==query.Currency)??
                    throw new MarketDataException("fx_rate_missing","No exact currency path was selected for this amount.");
                legs=path.Legs.Length;
                FxReportingRate? rate=null;
                foreach(var leg in path.Legs)
                {
                    if(!cache.TryGetValue((leg,query),out var source))
                    {
                        source=await Read(connection,leg,query,ct,bundleCache:bundleCache);cache.Add((leg,query),source);receipts.Add(source.Receipt);
                    }
                    closes.Add(source.Receipt.CloseId.ToString());
                    rate=rate is null?source.Rate:rate.Then(source.Rate);
                }
                if(rate!.Source!=query.Currency||rate.Target!=selection.Currency)
                    throw new MarketDataException("fx_path","The selected ordered legs do not connect these exact source and reporting currencies.");
                rates.Add(KeyValuePair.Create(query,rate));
            }
            catch(MarketDataException error)when(Missing(error))
            {
                var state=SourceState(closes,legs,(error as CloseSettled)?.State);
                missing.Add(KeyValuePair.Create(query,new FxMissingRate(error.Code,error.Message,state)));
                diagnostics.Add(new{query,code=error.Code,detail=error.Message,sourceState=state});
            }
        }
        return new(new(selection.Currency,selection.NumericalPolicy,rates,missing),receipts.ToImmutable(),diagnostics.ToImmutable());
    }

    // A table selection names the revision in force in the report's own view (D647). Each rate reads the revision in
    // force at its own instant under its own cutoff, which for an earlier instant or cutoff may be an earlier revision.
    private async Task<FxReportingPrepared> PrepareFromTable(NpgsqlConnection connection,FxReportingSelection selection,
        FxTableSelection tableSelection,FxPnlRateQuery[] queries,FxReportingView view,CancellationToken ct)
    {
        var rates=new List<KeyValuePair<FxPnlRateQuery,FxReportingRate>>();var missing=new List<KeyValuePair<FxPnlRateQuery,FxMissingRate>>();
        var receipts=ImmutableArray.CreateBuilder<FxSourceReceipt>();
        var diagnostics=ImmutableArray.CreateBuilder<object>();
        var views=new Dictionary<(DateTimeOffset KnownAt,DateTimeOffset At),(ImmutableArray<JsonElement> Tables,ReadInputCoordinates Inputs)>();
        async Task<(ImmutableArray<JsonElement> Tables,ReadInputCoordinates Inputs)> Tables(DateTimeOffset at,DateTimeOffset knownAt)
        {
            if(!views.TryGetValue((knownAt,at),out var read))views.Add((knownAt,at),read=await ReadTables(connection,at,knownAt,ct));
            return read;
        }
        var named=FxWorkspaceStore.RequireInForce((await Tables(view.At,view.KnownAt)).Tables,tableSelection.TableId,tableSelection.Revision);
        if(FxWorkspaceStore.ParseObservedTable(database.Manifest.CatalogId,named).ReferenceRevision!=selection.Currency.Revision)
            throw new MarketDataException("fx_bundle","The selected FX table uses a different currency reference revision.");
        foreach(var query in queries)
        {
            ct.ThrowIfCancellationRequested();
            // The revision in force at this query's instant and cutoff, or none, is the whole source of its rate.
            string? state=null;
            try
            {
                var path=tableSelection.Paths.SingleOrDefault(p=>p.Currency==query.Currency)??
                    throw new MarketDataException("fx_rate_missing","No exact currency path was selected for this amount.");
                var (tables,inputs)=await Tables(query.At,query.KnownAt);
                var raw=tables.Where(t=>t.Id("tableId")==tableSelection.TableId&&FxWorkspaceStore.InForce(t)).Select(t=>(JsonElement?)t).SingleOrDefault();
                state=$"{tableSelection.TableId}:{raw?.GetProperty("revision").GetInt32().ToString(CultureInfo.InvariantCulture)??"none"}";
                if(raw is not {} read)
                    throw new MarketDataException("fx_bundle_missing","No revision of the selected FX table is in force at this instant under this knowledge cutoff.");
                var table=FxWorkspaceStore.ParseObservedTable(database.Manifest.CatalogId,read);
                var (rate,factor)=TableRate(table,selection.Currency,path,query);
                rates.Add(KeyValuePair.Create(query,rate));
                var evidence=TableReceiptEvidence(FxWorkspaceStore.WithoutStanding(read),selection.Currency.Code,DateOnly.FromDateTime(query.At.UtcDateTime),factor);
                receipts.Add(new(null,query,inputs,inputs,table.TableId,evidence,tableSelection with{Revision=table.Revision}));
            }
            catch(MarketDataException error)when(Missing(error))
            {
                missing.Add(KeyValuePair.Create(query,new FxMissingRate(error.Code,error.Message,state)));
                diagnostics.Add(new{query,code=error.Code,detail=error.Message,sourceState=state});
            }
        }
        return new(new(selection.Currency,selection.NumericalPolicy,rates,missing),receipts.ToImmutable(),diagnostics.ToImmutable());
    }

    // The rate one FX table revision gives a query along its selected path, valued on the query's own UTC day. A
    // revision saved on other reference data than the reporting currency's defines other currencies, so it gives
    // that query no rate (D647); only the figures resting on it are withheld.
    internal static (FxReportingRate Rate,OpenEtrm.Shared.Numerics.SignedRatio Factor) TableRate(FxObservedTable table,ReferenceKey reporting,
        FxTablePathSelection path,FxPnlRateQuery query)
    {
        if(table.ReferenceRevision!=reporting.Revision)
            throw new MarketDataException("fx_table_reference","The FX table revision in force at this instant under this knowledge cutoff uses a different currency reference revision.");
        var legs=path.Legs.Select(l=>new FxTableLeg(new(reporting.Revision,l.BaseCurrency),new(reporting.Revision,l.QuoteCurrency),l.Inverse)).ToImmutableArray();
        var (factor,quotes)=table.Rate(query.Currency,reporting,legs,DateOnly.FromDateTime(query.At.UtcDateTime));
        FxReportingRate? rate=null;
        for(var i=0;i<quotes.Length;i++)
        {
            var legRate=FxReportingRate.FromTableQuote(quotes[i],legs[i].Inverse,query.At,query.KnownAt);
            rate=rate is null?legRate:rate.Then(legRate);
        }
        if(rate!.Source!=query.Currency||rate.Target!=reporting)
            throw new MarketDataException("fx_path","The selected ordered FX table legs do not connect these exact source and reporting currencies.");
        return (rate,factor);
    }

    private static JsonElement TableReceiptEvidence(JsonElement rawTable,string reportingCurrencyCode,DateOnly valueDate,OpenEtrm.Shared.Numerics.SignedRatio factor)=>
        JsonSerializer.SerializeToElement(new
        {
            table=rawTable,
            reportingCurrency=reportingCurrencyCode,
            valueDate=valueDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            numerator=factor.Numerator.ToString(CultureInfo.InvariantCulture),
            denominator=factor.Denominator.ToString(CultureInfo.InvariantCulture)
        },RiskJobs.Json);

    // The FX table revisions known in the view at this instant and cutoff, or at a receipt's retained coordinates.
    private async Task<(ImmutableArray<JsonElement> Tables,ReadInputCoordinates Inputs)> ReadTables(NpgsqlConnection connection,
        DateTimeOffset at,DateTimeOffset knownAt,CancellationToken ct,ReadInputCoordinates? retainedInputs=null)
    {
        var catalog=database.Manifest.CatalogId;
        return await database.TemporaryView(connection,"fx_table_source",async()=>
        {
            var ctx=retainedInputs is null
                ?(await new KnowledgeResolver(catalog).Source(connection,new(DateOnly.FromDateTime(at.UtcDateTime).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),knownAt.ToString("O"),"at"),ct)).Context
                :await retainedInputs.Resolve(connection,catalog,ct);
            await PinnedContext.BindExact(connection,catalog,ctx,ct);
            // The database values the view no later than its knowledge cutoff.
            var rows=await FxWorkspaceStore.ReadTables(connection,catalog,ctx.ContextId!.Value,at,ct);
            return (rows,ReadInputCoordinates.From(ctx));
        },ct);
    }

    // A conversion unread for a reason the close in force on its fixing day settles alone: there is none, or what that
    // close retains is not the selected fixing. Nothing else read under the cutoff decides it, so two cutoffs that
    // resolve the same state cannot differ in this rate.
    private sealed class CloseSettled(string code,string message,DateOnly day,Guid? close):MarketDataException(code,message)
    {
        internal string State=>day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+":"+(close?.ToString()??"none");
    }
    // What an unread rate's whole path resolved to: the closes that supplied every other leg, then what the last
    // leg's own close settles. A leg that fails before the last leaves the later legs unread, and those may differ
    // between two cutoffs, so no state is stated and the rate is simply unavailable.
    internal static string? SourceState(IReadOnlyList<string> closes,int legs,string? unread)=>
        unread is not null&&closes.Count==legs-1?string.Join(";",closes.Append(unread)):null;
    internal static bool Missing(MarketDataException e)=>e.Code is "fx_rate_missing" or "fx_fixing_missing" or "fx_bundle_missing" or
        "fx_carry_age" or "fx_endpoint_anchor" or "rate_coverage" or "discount_coverage" or "fx_table_coverage" or "fx_table_reference";

    private async Task<(FxReportingRate Rate,FxSourceReceipt Receipt)> Read(NpgsqlConnection connection,FxReportingLegSelection selected,
        FxPnlRateQuery query,CancellationToken ct,FxSourceReceipt? retained=null,
        Dictionary<(FxReportingLegSelection,DateOnly,DateTimeOffset,DateTimeOffset,ReadInputCoordinates),CachedBundle>? bundleCache=null)
    {
        var catalog=database.Manifest.CatalogId;
        var profile=await database.TemporaryView(connection,"fx_reporting_source",async()=>
        {
        var profileContext=retained is null?(await new KnowledgeResolver(catalog).Source(connection,
            new(DateOnly.FromDateTime(query.At.UtcDateTime).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),query.KnownAt.ToString("O"),"at"),ct)).Context:
            await retained.ProfileInputs.Resolve(connection,catalog,ct);
        await PinnedContext.BindExact(connection,catalog,profileContext,ct);
        var terms=await MarketInputSelection.ReadTerms(database,connection,selected.DefinitionRevisionId,ct);
        var definitions=terms.Definitions.GetValueOrDefault("fx_curves",[]).Where(r=>r.Text("code")==selected.Curve).ToArray();
        if(definitions.Length!=1)throw new MarketDataException("fx_bundle_missing","The exact selected FX definition is unavailable in this view.");
        var definition=definitions[0];
        ReferenceKey R(string field)=>new(terms.ReferenceRevision,definition.Text(field));
        var calendarKeys=new[]{R("publication_calendar_code"),R("counting_calendar_code"),R("value_calendar_code")};
        terms=await SideCalendarPolicies.PrepareReferences(connection,terms,calendarKeys,ct);
        var sourceClock=await PublishedClocks.Read(connection,R("source_clock_code"),ct);
        var settlementClock=await PublishedClocks.Read(connection,R("settlement_clock_code"),ct);
        var schedule=new FxFixingSchedule(R("publication_calendar_code"),CalendarDefinitions.From(terms,calendarKeys[0]),sourceClock,
            TimeOnly.Parse(definition.Text("anchor_time"),CultureInfo.InvariantCulture),TimeOnly.Parse(definition.Text("release_time"),CultureInfo.InvariantCulture),
            definition.Text("fixing_policy"),definition.Text("carry_policy"));
        // Endpoint PV is at its own bundle anchor on either timing basis, even when publication follows
        // the anchor. Cash selects the bundle the definition's fixing policy expects.
        var anchor=Endpoint(query)?query.At:schedule.Expected(query.At).Anchor;
        var day=sourceClock.OperatingDate(anchor);
        if(Endpoint(query)&&(!schedule.Calendar.BusinessDays.Contains(day)||
            sourceClock.AtLocal(day,schedule.AnchorTime).ToUniversalTime()!=anchor))
            throw new MarketDataException("fx_endpoint_anchor","An endpoint conversion requires its exact scheduled same-anchor bundle.");
        return (terms,definition,calendarKeys,sourceClock,settlementClock,schedule,anchor,day,profileContext);
        },ct);
        var (terms,definition,calendarKeys,sourceClock,settlementClock,schedule,anchor,day,profileContext)=profile;
        // A bundle is shared only by queries that resolved the same profile: each receipt states its own payment's
        // business day, and its replay rereads that day's definitions.
        var bundleKey=(selected,day,anchor,query.KnownAt,ReadInputCoordinates.From(profileContext));
        if(retained is null&&bundleCache is not null&&bundleCache.TryGetValue(bundleKey,out var cached))
            return Finish(selected,query,cached,retained);
        ReferenceKey R(string field)=>new(terms.ReferenceRevision,definition.Text(field));
        // Each phase has restored the request's original bindings before the next.
        var loaded=await database.TemporaryView(connection,"fx_bundle_source",async()=>
        {
            var sourceContext=retained is null?(await new KnowledgeResolver(catalog).Source(connection,
                new(day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),query.KnownAt.ToString("O"),"at"),ct)).Context:
                await retained.SourceInputs.Resolve(connection,catalog,ct);
            await PinnedContext.BindExact(connection,catalog,sourceContext,ct);
            await SelectedClose.BindSession(connection,catalog,selected.Session,ct);
            Guid id;
            await using(var command=ScheduleStore.Command(connection,"SELECT security.close_in_force($1,$2,$3)",catalog,selected.Session,day))
                id=await command.ExecuteScalarAsync(ct) is Guid found?found:throw new CloseSettled("fx_bundle_missing","The scheduled FX close is missing at this knowledge cutoff.",day,null);
            if(retained is not null&&retained.CloseId!=id)throw new MarketDataException("fx_receipt","The retained FX close is unavailable at its original input coordinates.");
            var root=await MarketCloses.Frame(connection,catalog,id,sourceContext.ContextId,ct);
            if(root.At!=anchor||root.Close?.SessionVersion!=selected.SessionVersion)
                throw new CloseSettled("fx_bundle_missing","The close in force does not match the selected FX session version and exact anchor.",day,id);
            if(root.SourceInputs?.GetValueOrDefault(selected.DefinitionRevisionId) is not {} part)
                throw new CloseSettled("fx_bundle_missing","The selected FX definition is not a retained source of this close.",day,id);
            var frame=part.Project(root);
            await TradingContext.Bind(connection,catalog,frame,sourceContext,ct);
            var data=await MarketInputSelection.Root(database,connection,frame,ct);
            if(data.ReferenceRevision!=terms.ReferenceRevision)throw new MarketDataException("fx_bundle","FX source and policy references differ.");
            var pair=new FxPairDefinition(new(data.DefinitionRevision,selected.Curve),R("base_currency_code"),R("quote_currency_code"),
                new(data.DefinitionRevision,definition.Id("spot_series_id")),R("source_code"),definition.Text("basis_policy"));
            var snapshot=data.Snapshot(frame).WithKnowledge(sourceContext.ContextId!.Value,query.KnownAt);
            var spot=snapshot.Selections.SingleOrDefault(s=>s.Input==new InputKey(pair.SpotSeries,InputUse.FrozenFact))?.Observation??
                throw new CloseSettled("fx_fixing_missing","The close does not pin the selected final FX fixing as a frozen fact.",day,id);
            var releases=await PreviewDatabase.Rows(connection,"SELECT row_to_json(r)::text FROM market_data.fx_fixing_releases r WHERE(catalog_id,observation_id)=($1,$2)",[catalog,spot.Key.Id],ct);
            if(releases.Length!=1)throw new MarketDataException("fx_fixing_missing","The fixing lacks its immutable original release evidence.");
            var release=releases[0];
            var closeReceipts=await PreviewDatabase.Rows(connection,"SELECT row_to_json(r)::text FROM market_data.market_closes c JOIN market_data.market_close_receipts r USING(catalog_id,publication_order) WHERE(c.catalog_id,c.id)=($1,$2)",[catalog,id],ct);
            if(closeReceipts.Length!=1)throw new MarketDataException("fx_bundle_missing","The selected close lacks its certified knowledge receipt.");
            var settlement=new FxSpotSettlement(int.Parse(definition.Text("spot_lag"),CultureInfo.InvariantCulture),
                CalendarDefinitions.From(terms,calendarKeys[1]),CalendarDefinitions.From(terms,calendarKeys[2]),definition.Text("settlement_policy"));
            var dates=new FxSpotDateRule(sourceClock,settlementClock,TimeOnly.Parse(definition.Text("settlement_time"),CultureInfo.InvariantCulture),definition.Text("date_policy"));
            var spotAt=settlementClock.AtLocal(settlement.ValueDate(day),dates.SettlementTime).ToUniversalTime();
            async Task<CurrencyDiscountCurve> Mapping(ReferenceKey currency,string field)
            {
                var mapping=await SwapStore.CurrencyDefault(connection,catalog,data,frame,currency,ct);
                if(mapping is null||mapping.Definition.Key!=new CurveKey(data.DefinitionRevision,definition.Text(field)))
                    throw new MarketDataException("fx_bundle_missing","The exact selected currency discount mapping is unavailable or differs from the FX profile.");
                return mapping;
            }
            var first=await Mapping(pair.BaseCurrency,"base_rate_curve_code");var last=await Mapping(pair.QuoteCurrency,"quote_rate_curve_code");
            var fixing=new FxSpotFixing(release.Id("first_observation_id"),int.Parse(closeReceipts[0].Text("publication_order"),CultureInfo.InvariantCulture),pair,snapshot,
                spot.Key,day,spotAt,release.Instant("published_at"),closeReceipts[0].Instant("known_from"),settlement,dates);
            var bundle=new FxMarketBundle(fixing,first,snapshot,last,snapshot,definition.Text("bundle_policy"),RateDiscountTiming.Version);
            var baseEvidence=JsonSerializer.SerializeToElement(new{definition,frame=RetainedFrames.Record(frame),release,
                closeReceipt=closeReceipts[0],calendars=calendarKeys.Select(k=>new{key=k,CalendarDefinitions.From(terms,k).Digest,CalendarDefinitions.From(terms,k).Publication}),
                sourceClock=sourceClock.Rules,settlementClock=settlementClock.Rules,baseMapping=first,quoteMapping=last},RiskJobs.Json);
            return new CachedBundle(bundle,schedule,sourceClock,day,ReadInputCoordinates.From(profileContext),ReadInputCoordinates.From(sourceContext),id,baseEvidence);
        },ct);
        bundleCache?.TryAdd(bundleKey,loaded);
        return Finish(selected,query,loaded,retained);
    }
    private static bool Endpoint(FxPnlRateQuery query)=>query.Use is FxPnlRateUse.Endpoint or FxPnlRateUse.DatedEndpoint;
    internal static (FxReportingRate Rate,FxSourceReceipt Receipt) Finish(FxReportingLegSelection selected,FxPnlRateQuery query,
        CachedBundle loaded,FxSourceReceipt? retained)
    {
        if(!Endpoint(query))_=FxFixingSelection.Select(loaded.Bundle.Fixing.Pair,loaded.Schedule,[loaded.Bundle],query.At,query.KnownAt);
        else if(loaded.Bundle.Fixing.PublishedAt<loaded.SourceClock.AtLocal(loaded.Day,loaded.Schedule.ReleaseTime).ToUniversalTime())
            throw new MarketDataException("fx_fixing_revision","Original release predates the scheduled publication.");
        var curve=new FxForwardCurve(loaded.Bundle);
        var rate=FxReportingRate.FromQuote(query.Use==FxPnlRateUse.DatedEndpoint?curve.OnAnchorDate():curve.At(query.At),selected.Inverse,query.KnownAt);
        var evidence=JsonSerializer.SerializeToElement(new{loaded.BaseEvidence,
            numerator=rate.Factor.Numerator.ToString(CultureInfo.InvariantCulture),denominator=rate.Factor.Denominator.ToString(CultureInfo.InvariantCulture)},RiskJobs.Json);
        var receipt=new FxSourceReceipt(selected,query,loaded.ProfileInputs,loaded.SourceInputs,loaded.CloseId,evidence);
        if(retained is not null&&!JsonElement.DeepEquals(retained.Evidence,evidence))
            throw new MarketDataException("fx_receipt","Retained FX source evidence differs at its original coordinates.");
        return(rate,receipt);
    }
    internal async Task Reauthorize(NpgsqlConnection connection,ImmutableArray<FxSourceReceipt> receipts,CancellationToken ct)
    {
        foreach(var receipt in receipts)
        {
            if(receipt.TableSelection is {} tableSelection)
            {
                if(receipt.Selection is not null)
                    throw new MarketDataException("fx_receipt","FX source receipt cannot combine curve and table selections.");
                // The receipt names the revision it read, which is reread exactly at the receipt's own coordinates.
                var (tables,_)=await ReadTables(connection,receipt.Query.At,receipt.Query.KnownAt,ct,receipt.ProfileInputs);
                var raw=tables.Where(t=>t.Id("tableId")==tableSelection.TableId&&t.GetProperty("revision").GetInt32()==tableSelection.Revision)
                    .Select(t=>(JsonElement?)FxWorkspaceStore.WithoutStanding(t)).SingleOrDefault()??
                    throw new MarketDataException("fx_bundle_missing","The exact selected FX table revision is unavailable at this knowledge cutoff.");
                var loaded=(Table:FxWorkspaceStore.ParseObservedTable(database.Manifest.CatalogId,raw),Raw:raw);
                if(loaded.Table.TableId!=receipt.CloseId||receipt.Evidence.ValueKind!=JsonValueKind.Object||
                    !receipt.Evidence.TryGetProperty("reportingCurrency",out var ccyProp)||ccyProp.ValueKind!=JsonValueKind.String||
                    string.IsNullOrWhiteSpace(ccyProp.GetString()))
                    throw new MarketDataException("fx_receipt","Retained FX table evidence differs at its original coordinates.");
                var targetCurrency=new ReferenceKey(loaded.Table.ReferenceRevision,ccyProp.GetString()!);
                var path=tableSelection.Paths.SingleOrDefault(p=>p.Currency==receipt.Query.Currency)??
                    throw new MarketDataException("fx_receipt","Retained FX table path is missing.");
                var valueDate=DateOnly.FromDateTime(receipt.Query.At.UtcDateTime);
                var legs=path.Legs.Select(l=>new FxTableLeg(new(loaded.Table.ReferenceRevision,l.BaseCurrency),new(loaded.Table.ReferenceRevision,l.QuoteCurrency),l.Inverse)).ToImmutableArray();
                var (factor,_)=loaded.Table.Rate(receipt.Query.Currency,targetCurrency,legs,valueDate);
                var expected=TableReceiptEvidence(loaded.Raw,targetCurrency.Code,valueDate,factor);
                if(!JsonElement.DeepEquals(receipt.Evidence,expected))
                    throw new MarketDataException("fx_receipt","Retained FX table evidence differs at its original coordinates.");
            }
            else if(receipt.Selection is {} curveSelection)
            {
                await Read(connection,curveSelection,receipt.Query,ct,receipt);
            }
            else
            {
                throw new MarketDataException("fx_receipt","FX source receipt is missing its source selection.");
            }
        }
    }
    // A scheduled bundle states a rate on each discount timing, so each current present value takes the timing its own
    // factors carry, and one with none left to discount is a value at the instant. An observed table states one rate
    // for a date and is read without a timing.
    internal static FxPnlPoint Point(PnlAccountingPoint point,FxReportingSelection selection,CancellationToken ct=default)
    {
        var timing=selection.Table is null?RiskEngine.AccountingDiscountTiming(point,ct):null;
        return new(point,point.Positions.ToImmutableDictionary(p=>p.Position,p=>
            p.ValueBasis!=ValuationValueBasis.CurrentPresentValue?FxPnlValueBasis.Unsupported:
            CurrentValueBasis(selection,timing?.GetValueOrDefault(p.Position)??ValuationDiscountTiming.Unstated)));
    }
    private static FxPnlValueBasis CurrentValueBasis(FxReportingSelection selection,ValuationDiscountTiming timing)=>
        selection.Table is not null?FxPnlValueBasis.CurrentPresentValue:timing switch
        {
            ValuationDiscountTiming.None or ValuationDiscountTiming.Instant=>FxPnlValueBasis.CurrentPresentValue,
            ValuationDiscountTiming.UtcDate=>FxPnlValueBasis.DatedPresentValue,
            _=>FxPnlValueBasis.UnstatedTiming
        };
    // The endpoint rate a blotter row in the given currency converts with. A row whose valuation declares a current
    // present value states that valuation's discount timing and converts as the translated P&L converts the same value.
    // A row that states none converts with the instant endpoint rate.
    internal static FxPnlRateUse EndpointUse(FxReportingSelection selection,ValuationDiscountTiming? timing,ReferenceKey currency)=>
        timing is {} stated?FxReportingPnl.EndpointRate(CurrentValueBasis(selection,stated),currency,selection.Currency):FxPnlRateUse.Endpoint;
    internal static object Wire(FxPnlReport result,ImmutableArray<object> diagnostics,FxCommissionReport? commissionBridge=null,ReferenceDisplay? labels=null)
    {
        string Label(ReferenceKey key)=>labels is not null?labels.Currency(key):key.Code.ToUpperInvariant();
        object Line(FxPnlLine line)=>new{amount=line.Amount is {} amount?Money(amount):null,line.ErrorCode,line.Detail};
        return new
        {
            result.Currency,currencyLabel=Label(result.Currency),result.NumericalPolicy,result.Policy,result.TotalError,total=result.Total is {} total?Amounts(total):null,
            commissions=Line(result.Commissions),openingFxCorrection=Line(result.OpeningFxCorrection),
            unconvertedPriorFlows=result.UnconvertedPriorFlows.Select(f=>new{f.Flow.Position,f.Flow.AllocationId,kind=Kind(f.Flow.Kind),f.Flow.EffectiveAt,
                amount=Money(f.Flow.Amount),nativeCurrencyLabel=Label(f.Flow.Amount.Currency),f.Code,f.Detail}),
            commissionBridge=commissionBridge is null?null:new
            {
                commissionBridge.Policy,commissionBridge.Currency,currencyLabel=Label(commissionBridge.Currency),commissionBridge.OpeningComplete,commissionBridge.ClosingComplete,
                rows=commissionBridge.Rows.Select(r=>new{r.Native.BookId,nativeCurrency=r.Native.Currency,nativeCurrencyLabel=Label(r.Native.Currency),r.ErrorCode,r.Detail,
                    values=r.Values is not {} v?null:new{openingUnpaid=Money(v.OpeningUnpaid),openingFxCorrection=Money(v.OpeningFxCorrection),
                        priorCorrections=Money(v.PriorCorrections),priorFxRemeasurement=Money(v.PriorFxRemeasurement),
                        priorKnowledgeAdjustment=Money(v.PriorKnowledgeAdjustment),restatedOpeningUnpaid=Money(v.RestatedOpeningUnpaid),
                        periodDeterminations=Money(v.PeriodDeterminations),periodReversals=Money(v.PeriodReversals),periodPayments=Money(v.PeriodPayments),
                        fxRemeasurement=Money(v.FxRemeasurement),quantizationAdjustment=Money(v.QuantizationAdjustment),closingUnpaid=Money(v.ClosingUnpaid)},
                    r.PaidErrorCode,r.PaidDetail,
                    paid=r.Paid is not {} paid?null:new{opening=Money(paid.Opening),fxCorrection=Money(paid.FxCorrection),corrections=Money(paid.Corrections),
                        restatedOpening=Money(paid.RestatedOpening),closing=Money(paid.Closing)}})
            },
            positions=result.Positions.Select(p=>new{p.Native.Position,values=p.Values is {} values?Amounts(values):null,p.ErrorCode,p.Detail,
                commissions=Line(p.Commissions),openingFxCorrection=Line(p.OpeningFxCorrection)}),diagnostics,
            rates=result.Market.Rates.Select(r=>new{query=r.Key,queryCurrencyLabel=Label(r.Key.Currency),numerator=r.Value.Factor.Numerator.ToString(CultureInfo.InvariantCulture),
                denominator=r.Value.Factor.Denominator.ToString(CultureInfo.InvariantCulture),legs=r.Value.Legs.Select(l=>l.Quote is {} q
                    ?(object)new{kind="fx_curve",l.Inverse,q.Fixing.Pair,q.Fixing.BundleId,q.Fixing.Revision,q.Fixing.PublishedAt,q.Fixing.KnownAt,q.Fixing.SpotAt,
                        q.BaseSpot,q.QuoteSpot,q.BaseMaturity,q.QuoteMaturity}
                    :(object)new{kind="fx_table",l.Inverse,tableId=l.TableQuote!.TableId,revision=l.TableQuote.Revision,
                        baseCurrency=l.TableQuote.BaseCurrency,baseCurrencyLabel=Label(l.TableQuote.BaseCurrency),
                        quoteCurrency=l.TableQuote.QuoteCurrency,quoteCurrencyLabel=Label(l.TableQuote.QuoteCurrency),
                        valueDate=l.TableQuote.ValueDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                        rateNumerator=l.TableQuote.Rate.Numerator.ToString(CultureInfo.InvariantCulture),
                        rateDenominator=l.TableQuote.Rate.Denominator.ToString(CultureInfo.InvariantCulture),
                        l.TableQuote.InterpolationPolicy,l.TableQuote.ExtrapolationPolicy,l.TableQuote.KnownAt})})
        };
    }
    private static string Kind(AccountingFlowKind kind)=>kind switch
    {
        AccountingFlowKind.EconomicCash=>"economic_cash",AccountingFlowKind.NonEarningTransfer=>"non_earning_transfer",
        AccountingFlowKind.Commission=>"commission",_=>throw new MarketDataException("fx_pnl_context","A listed flow has no stated kind.")
    };
    private static object Amounts(FxPnlAmounts a)=>new{openingValue=Money(a.OpeningValue),closingValue=Money(a.ClosingValue),valueMovement=Money(a.ValueMovement),
        cash=Money(a.PeriodCash),priorCash=Money(a.PriorCashKnowledgeAdjustment),transfers=Money(a.NonEarningTransfers),economicPnl=Money(a.EconomicPnl)};
    private static object Money(ExactMoney m)=>new{amount=m.ToExactString(),m.Currency};
}
