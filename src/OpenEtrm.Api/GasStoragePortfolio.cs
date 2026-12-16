using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

internal sealed record GasStoragePortfolioInput(PreviewData Data,InputFrame Frame,MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio,ImmutableArray<PortfolioPositionEvidence> Evidence,string Measure=GasStoragePositions.Measure)
{
    internal ImmutableArray<RetainedCurveVolSurfaceBinding> CurveVolBindings{get;init;}=[];
    internal ImmutableArray<RetainedVolSurfaceBinding> VolSurfaceBindings{get;init;}=[];
    internal ImmutableDictionary<Guid,BoundVolSurface> BoundVolSurfaces{get;init;}=ImmutableDictionary<Guid,BoundVolSurface>.Empty;
}
// The retained contract as its managed terms: everything a plan is checked against and valued with.
internal sealed record GasStorageContract(GasStorageEntitlement Entitlement,GasStorageState Opening,GasStorageTerminal Terminal,QuoteSpecification Quote,
    PaymentRule Payment,GasStorageCharges Charges,ImmutableArray<GasStorageContractDay> Days);

// Volumetric D600 operator actuals head visible under the certified D375 knowledge context (D602).
internal sealed record RetainedGasStorageActualsHead(
    Guid InstrumentId,
    Guid ActualsId,
    int Revision,
    int PlanRevision,
    string Convention,
    string Opening,
    DateTimeOffset EffectiveAt,
    int PublicationOrder,
    ImmutableArray<(int Ordinal,string GasDay,string Injection,string Withdrawal,string Closing)> Days)
{
    internal GasStorageActualsRecord ToDomainRecord(GasStorageContract contract)
    {
        var unit=contract.Entitlement.Quantity;
        var opening=ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse(Opening),unit));
        var builder=ImmutableArray.CreateBuilder<GasStorageActualDay>(Days.Length);
        for(var i=0;i<Days.Length;i++)
        {
            var row=Days[i];
            if(row.Ordinal!=i||row.Ordinal>=contract.Days.Length)
                throw new MarketDataException("gas_storage_actuals_breach","Recorded operator actuals gas days do not match the booked contract schedule.");
            var gasDay=contract.Days[row.Ordinal].GasDay;
            if(row.GasDay!=gasDay.OperatingDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))
                throw new MarketDataException("gas_storage_actuals_breach","Recorded operator actuals gas days do not match the booked contract schedule.");
            builder.Add(new GasStorageActualDay(
                gasDay,
                new Quantity(ExactDecimal.Parse(row.Injection),unit),
                new Quantity(ExactDecimal.Parse(row.Withdrawal),unit),
                ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse(row.Closing),unit))));
        }
        return new GasStorageActualsRecord(ActualsId,Revision,opening,builder.MoveToImmutable());
    }
}

// A booked contract becomes a GasStorageInstrument (plan mode) or GasStorageExtrinsicInstrument (when an active
// stochastic valuation policy is recorded) from its retained rows under the selected context.
internal static class GasStoragePortfolio
{
    internal static bool Excludable(string code)=>code is "gas_storage_matured" or "gas_storage_actuals_missing"
        or "gas_storage_actuals_breach" or "gas_storage_in_term_plan_breach";
    // A contract with no plan, missing extrinsic marks, invalid/infeasible terms, missing/breached actuals, or maturity is listed with that reason and no value.
    internal static bool Unpriced(MarketDataException error)=>error.Code is "gas_storage_plan" or "gas_storage_started" or "gas_storage_ratchet"
        or "gas_storage_inventory" or "gas_storage_terminal" or "gas_storage_direction"
        or "gas_storage_actuals_missing" or "gas_storage_actuals_breach" or "gas_storage_in_term_plan_breach" or "gas_storage_matured"
        or "gas_storage_extrinsic_marks" or "gas_storage_extrinsic_price" or "gas_storage_extrinsic_policy"
        or "gas_storage_extrinsic_correlation" or "gas_storage_extrinsic_numeric" or "gas_storage_infeasible" or "gas_storage_step" or "gas_storage_work"
        or "vol_surface_binding_missing" or "vol_surface_missing" or "vol_surface_slice_missing" or "vol_surface_slice_ambiguous"
        or "vol_surface_atm_unfitted" or "vol_surface_atm_nonpositive" or "vol_surface_stale" or "vol_surface_arbitrage_refused";

    internal static async Task<ImmutableDictionary<Guid,RetainedGasStorageActualsHead>> ReadActualsHeads(
        NpgsqlConnection connection,
        Guid catalog,
        IEnumerable<Guid> instrumentIds,
        CancellationToken ct)
    {
        var ids=instrumentIds.Distinct().Order().ToArray();
        if(ids.Length==0)return ImmutableDictionary<Guid,RetainedGasStorageActualsHead>.Empty;
        var map=ImmutableDictionary.CreateBuilder<Guid,RetainedGasStorageActualsHead>();
        foreach(var chunk in ids.Chunk(512))
        {
            await using var cmd=ScheduleStore.Command(connection,"SELECT security.read_gas_storage_actuals_heads($1,$2::uuid[])::text",catalog,chunk);
            var json=(string)(await cmd.ExecuteScalarAsync(ct))!;
            var arr=JsonSerializer.Deserialize<JsonElement>(json);
            foreach(var row in arr.EnumerateArray())
            {
                var instId=row.Id("instrumentId");
                var days=row.GetProperty("days").EnumerateArray().Select(d=>(
                    d.GetProperty("ordinal").GetInt32(),
                    d.Text("gasDay"),
                    d.Text("injection"),
                    d.Text("withdrawal"),
                    d.Text("closing"))).ToImmutableArray();
                map[instId]=new RetainedGasStorageActualsHead(
                    instId,
                    row.Id("actualsId"),
                    row.GetProperty("revision").GetInt32(),
                    row.GetProperty("planRevision").GetInt32(),
                    row.Text("convention"),
                    row.Text("opening"),
                    row.Instant("effectiveAt"),
                    row.GetProperty("publicationOrder").GetInt32(),
                    days);
            }
        }
        return map.ToImmutable();
    }

    internal static GasStorageRemainingTermResult SliceForValuation(
        GasStorageContract contract,
        GasStoragePosition position,
        DateTimeOffset valuationAt,
        RetainedGasStorageActualsHead? actualsHead)
    {
        ImmutableArray<GasStorageDay>? activePlan=position.Planned
            ? Plan(contract,position.Plan.GetProperty("flows").EnumerateArray().Select(f=>(f[0].GetString()!,f[1].GetString()!)))
            : null;
        var actuals=actualsHead?.ToDomainRecord(contract);
        return GasStorageInTerm.Slice(contract.Entitlement,contract.Opening,contract.Terminal,contract.Days,valuationAt,actuals,activePlan);
    }

    internal static GasStorageContract RemainingContract(GasStorageContract contract,GasStorageRemainingTermResult slice)=>
        slice.Started ? contract with { Opening=slice.RemainingOpening, Days=slice.RemainingDays } : contract;
    internal static Task<PreviewData> Terms(PreviewDatabase database,NpgsqlConnection c,PreviewData selected,GasStoragePosition position,CancellationToken ct)=>
        MarketInputSelection.Terms(database,c,selected,new(position.Definition,position.Reference.CatalogId,position.Reference.RevisionId),ct);

    internal static GasStorageContract Contract(PreviewData data,GasStoragePosition position)
    {
        // The contract's curves, contracts and quote are those of the revision it was booked on: another revision's data cannot stand in for it.
        if(data.DefinitionRevision.RevisionId!=position.Definition||data.ReferenceRevision!=position.Reference)
            throw Invalid("Read the storage contract with its own market definition and reference revision.");
        var terms=position.Terms;var revision=data.DefinitionRevision;var unit=position.Quantity;
        Quantity Amount(JsonElement row,string field)=>new(ExactDecimal.Parse(row.Text(field)),unit);
        var quote=data.QuoteRows(terms.Text("quote_code")).SingleOrDefault()??throw Invalid("A held contract needs its exact quote.");
        var entitlement=new GasStorageEntitlement(revision,position.Binding.ToString("D"),unit,Amount(terms,"minimum_inventory"),Amount(terms,"maximum_inventory"),
            [..position.Ratchets.EnumerateArray().Select(b=>new GasStorageRatchet(Amount(b,"lower"),Amount(b,"upper"),Amount(b,"maximum_daily_injection"),Amount(b,"maximum_daily_withdrawal")))],
            ExactDecimal.Parse(terms.Text("injection_fuel")),ExactDecimal.Parse(terms.Text("withdrawal_fuel")),terms.Text("ratchet_basis"),terms.Text("flow_policy"),terms.Text("fuel_basis"));
        var pay=terms.GetProperty("payment_rule");
        var payment=ReferenceLookups.OperatingPayment(new(pay.Text("frequency"),pay.Text("rule"),Whole(pay,"days"),Whole(pay,"day_of_month"),pay.OptionalText("day_basis"),
            pay.OptionalText("short_month"),pay.Text("adjustment"),pay.OptionalText("calendar_code"),pay.Text("implementation")));
        var minute=int.Parse(terms.Text("day_start_minute"),CultureInfo.InvariantCulture);
        var days=position.Days.EnumerateArray().Select(row=>
        {
            var day=DateWorkspace.Date(row.Text("gas_day"));var month=new DateOnly(day.Year,day.Month,1);
            return new GasStorageContractDay(new(row.Instant("starts_at"),row.Instant("ends_at"),day,minute/60,minute%60,1),month,month.AddMonths(1),
                new(new(revision,position.InjectionCurve),new(revision,row.Id("injection_contract_id"))),new(new(revision,position.WithdrawalCurve),new(revision,row.Id("withdrawal_contract_id"))),
                ExactDecimal.Parse(terms.OptionalText("injection_adjustment")??"0"),ExactDecimal.Parse(terms.OptionalText("withdrawal_adjustment")??"0"));
        }).ToImmutableArray();
        UnitPrice Price(string field)=>new(ExactDecimal.Parse(terms.Text(field)),quote);
        return new(entitlement,new(days[0].GasDay.Start,ExactQuantity.FromQuantity(Amount(terms,"opening_inventory"))),new(Amount(terms,"terminal_minimum"),Amount(terms,"terminal_maximum")),
            quote,payment,new(Price("injection_charge"),Price("withdrawal_charge"),Price("monthly_capacity_charge")),days);
    }
    internal static ImmutableArray<GasStorageDay> Plan(GasStorageContract contract,IEnumerable<(string Injection,string Withdrawal)> flows)
    {
        var unit=contract.Entitlement.Quantity;var rows=flows.ToArray();
        if(rows.Length!=contract.Days.Length)throw new MarketDataException("gas_storage_plan","A plan states one row for each gas day of the term.");
        return [..rows.Select((flow,i)=>new GasStorageDay(contract.Days[i].GasDay,new(ExactDecimal.Parse(flow.Injection),unit),new(ExactDecimal.Parse(flow.Withdrawal),unit)))];
    }
    internal static GasStorageInstrument Instrument(PreviewData data,GasStoragePosition position)
    {
        if(!position.Planned)throw new MarketDataException("gas_storage_plan","This storage contract has no plan in force under the selected context.");
        var contract=Contract(data,position);
        var plan=Plan(contract,position.Plan.GetProperty("flows").EnumerateArray().Select(f=>(f[0].GetString()!,f[1].GetString()!)));
        return GasStorageInstrument.Compose(position.Binding,contract.Entitlement,contract.Opening,contract.Terminal,contract.Quote,contract.Payment,contract.Charges,contract.Days,plan);
    }
    internal static GasStorageInstrument InstrumentForValuation(PreviewData data,GasStoragePosition position,DateTimeOffset valuationAt,RetainedGasStorageActualsHead? actualsHead)
    {
        if(!position.Planned)throw new MarketDataException("gas_storage_plan","This storage contract has no plan in force under the selected context.");
        var contract=Contract(data,position);
        var slice=SliceForValuation(contract,position,valuationAt,actualsHead);
        if(slice.Matured)throw new MarketDataException("gas_storage_matured",GasStorageStore.Refusal("gas_storage_matured"));
        return GasStorageInstrument.Compose(position.Binding,contract.Entitlement,slice.RemainingOpening,contract.Terminal,contract.Quote,contract.Payment,contract.Charges,slice.RemainingDays,slice.RemainingPlan!.Value,slice.UncompletedDays);
    }
    internal static GasStorageExtrinsicMarks? BuildExtrinsicMarks(
        DefinitionRevision revision,
        GasStorageContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var volRequests=contract.Days
            .SelectMany(d=>
            {
                var month=new DateOnly(d.GasDay.OperatingDate.Year,d.GasDay.OperatingDate.Month,1);
                return new[]{(Curve:d.Injection.Curve.Code,Month:month),(Curve:d.Withdrawal.Curve.Code,Month:month)};
            })
            .Distinct()
            .OrderBy(r=>r.Curve,StringComparer.Ordinal)
            .ThenBy(r=>r.Month)
            .ToArray();
        var volMarks=ImmutableArray.CreateBuilder<GasStorageMonthlyVolatilityMark>(volRequests.Length);
        foreach(var (curve,month) in volRequests)
        {
            if(!resolved.Volatilities.TryGetValue((curve,month),out var input))return null;
            volMarks.Add(new GasStorageMonthlyVolatilityMark(new CurveKey(revision,curve),month,input));
        }
        var crossReqs=contract.Days
            .Where(d=>d.Injection.Curve!=d.Withdrawal.Curve)
            .Select(d=>
            {
                var (first,second)=PortfolioVolatilityMarket.CanonicalPair(d.Injection.Curve.Code,d.Withdrawal.Curve.Code);
                return (First:first,Second:second,Month:new DateOnly(d.GasDay.OperatingDate.Year,d.GasDay.OperatingDate.Month,1));
            })
            .Distinct()
            .OrderBy(p=>p.First,StringComparer.Ordinal).ThenBy(p=>p.Second,StringComparer.Ordinal).ThenBy(p=>p.Month)
            .ToArray();
        var corrMarks=ImmutableArray.CreateBuilder<GasStorageCrossCurveCorrelationMark>(crossReqs.Length);
        foreach(var req in crossReqs)
        {
            if(!resolved.Correlations.TryGetValue(req,out var corr))return null;
            corrMarks.Add(new GasStorageCrossCurveCorrelationMark(new CurveKey(revision,req.First),new CurveKey(revision,req.Second),req.Month,corr.Correlation,corr.MarkId));
        }
        return new GasStorageExtrinsicMarks(volMarks.MoveToImmutable(),corrMarks.MoveToImmutable(),ExerciseMarks.HeldLogReturn);
    }
    internal static async Task<ImmutableArray<GasStoragePortfolioInput>> Prepare(NpgsqlConnection connection,
        PreviewDatabase database,InputFrame frame,ImmutableArray<GasStoragePosition> positions,
        ImmutableArray<(PreviewData Data,InputFrame Frame)> supplied,bool requirePinnedSources,CancellationToken ct,
        FuturesOptionValuationPolicy? optionPolicy=null,
        ImmutableDictionary<(Guid DefinitionRevisionId,VolSurfaceProductRef Product),WorkerBoundVolSurface>? workerVolSurfaces=null,
        ImmutableDictionary<(Guid DefinitionRevisionId,string CurveCode),WorkerCurveVolBinding>? workerCurveVolBindings=null,
        ImmutableDictionary<Guid,RetainedGasStorageValuationPolicy>? activePolicies=null,
        ImmutableDictionary<Guid,RetainedGasStorageActualsHead>? activeActuals=null)
    {
        if(positions.IsDefault||supplied.IsDefault||frame.ContextId is not {} contextId)
            throw Invalid("Select exact storage holdings and admitted sources under a certified context.");
        if(positions.IsEmpty)return [];
        var context=PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,contextId,ct)).Context);
        var businessDate=PublishedSchedules.ContextDate(context);
        var policies=activePolicies??await GasStorageExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,positions.Select(p=>p.Binding),ct);
        var actualsHeads=activeActuals??await ReadActualsHeads(connection,database.Manifest.CatalogId,positions.Select(p=>p.Binding),ct);
        var result=ImmutableArray.CreateBuilder<GasStoragePortfolioInput>();
        foreach(var group in positions.GroupBy(p=>p.Definition).OrderBy(g=>g.Key))
        {
            var references=group.Select(p=>p.Reference).Distinct().ToArray();if(references.Length!=1)throw Invalid("One held definition requires one exact reference revision.");
            // A missing or expired forward source must not hide a lifecycle refusal.
            // Resolve completed days against the retained terms at this cutoff first.
            foreach(var position in group)
            {
                var days=position.Days;
                if(frame.At<days[0].Instant("starts_at"))continue;
                actualsHeads.TryGetValue(position.Binding,out var head);
                if(head is null&&frame.At>=days[0].Instant("ends_at"))
                    throw new MarketDataException("gas_storage_actuals_missing",GasStorageStore.Refusal("gas_storage_actuals_missing"));
                if(frame.At>=days[days.GetArrayLength()-1].Instant("ends_at"))
                {
                    var terms=supplied.IsEmpty?await MarketInputSelection.ReadTerms(database,connection,position.Definition,ct):
                        await Terms(database,connection,supplied[0].Data,position,ct);
                    _=SliceForValuation(Contract(terms,position),position,frame.At,head);
                    throw new MarketDataException("gas_storage_matured",GasStorageStore.Refusal("gas_storage_matured"));
                }
            }
            var source=await MarketInputSelection.Resolve(database,connection,frame,new(group.Key,references[0].CatalogId,references[0].RevisionId),supplied,requirePinnedSources,ct);
            MarketInputSelection.Require(source,frame,new(group.Key,references[0].CatalogId,references[0].RevisionId));
            var snapshot=MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame),contextId,SchedulePreview.ParseAt(context.KnownAt));
            var fixedPositions=new List<(GasStoragePosition Position,string Measure)>();
            var extrinsicPositions=new List<(GasStoragePosition Position,RetainedGasStorageValuationPolicy Policy)>();
            foreach(var position in group)
            {
                // A locked final day retains one capacity payment under either measure.
                // There is no remaining option to price and no volatility input to resolve.
                var last=position.Days[position.Days.GetArrayLength()-1];
                if(policies.TryGetValue(position.Binding,out var pol)&&pol.IsExtrinsic)
                {
                    if(frame.At<last.Instant("starts_at"))extrinsicPositions.Add((position,pol));
                    else fixedPositions.Add((position,GasStoragePositions.ExtrinsicMeasure));
                }
                else fixedPositions.Add((position,GasStoragePositions.Measure));
            }
            foreach(var batch in fixedPositions.GroupBy(item=>item.Measure))
            {
                var trades=ImmutableArray.CreateBuilder<Trade>();var evidence=ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                foreach(var (position,measure) in batch)
                {
                    actualsHeads.TryGetValue(position.Binding,out var actualsHead);
                    var instrument=InstrumentForValuation(source.Data,position,source.Frame.At,actualsHead);var quantity=instrument.UnitQuantity;var book=position.Book.Id("id");
                    trades.Add(new(position.Trade,book,[new(position.Binding,instrument,quantity)]));
                    evidence.Add(new(position.Trade,int.Parse(position.Head.Text("revision"),CultureInfo.InvariantCulture),position.Binding,position.Binding,position.Binding,book,
                        measure,group.Key,int.Parse(position.Head.Text("publication_order"),CultureInfo.InvariantCulture),quantity)
                        {TradeReference=TradingReference.Trade(position.Head),InstrumentReference=TradingReference.Instrument(position.Head),InstrumentType=GasStoragePositions.Type});
                }
                // No discount binding is retained with the contract yet: cash is valued undiscounted, stated here rather than assumed downstream.
                var portfolio=ValuationPortfolio.FromTrades(trades.ToImmutable(),new(ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted)));
                result.Add(new(source.Data,source.Frame,snapshot,portfolio,evidence.ToImmutable(),batch.Key));
            }
            if(extrinsicPositions.Count>0)
            {
                var compiled=extrinsicPositions.Select(item=>
                {
                    var full=Contract(source.Data,item.Position);
                    actualsHeads.TryGetValue(item.Position.Binding,out var actualsHead);
                    var slice=SliceForValuation(full,item.Position,source.Frame.At,actualsHead);
                    if(slice.Matured)throw new MarketDataException("gas_storage_matured",GasStorageStore.Refusal("gas_storage_matured"));
                    return (item.Position,item.Policy,Full:full,Slice:slice,Contract:RemainingContract(full,slice));
                }).ToArray();
                var anyCrossCurve=compiled.Any(x=>x.Contract.Days.Any(d=>d.Injection.Curve!=d.Withdrawal.Curve));
                var volRequests=compiled
                    .SelectMany(x=>x.Contract.Days.SelectMany(d=>
                    {
                        var month=new DateOnly(d.GasDay.OperatingDate.Year,d.GasDay.OperatingDate.Month,1);
                        return new[]{(d.Injection.Curve.Code,month),(d.Withdrawal.Curve.Code,month)};
                    }))
                    .Distinct()
                    .ToImmutableArray();
                var resolved=await PortfolioVolatilityMarket.Resolve(connection,database.Manifest.CatalogId,source.Data,source.Frame,snapshot,businessDate,
                    volRequests,includeCorrelations:anyCrossCurve,optionPolicy,workerVolSurfaces,workerCurveVolBindings,ct);
                var trades=ImmutableArray.CreateBuilder<Trade>();var evidence=ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                foreach(var (position,activePolicy,full,slice,contract) in compiled)
                {
                    var parsedPolicy=GasStorageInTerm.ProjectPolicyForRemainingTerm(full.Days,slice.RemainingDays,
                        GasStorageExtrinsicStore.ParseExtrinsicPolicy(activePolicy.Model,activePolicy.Parameters));
                    var marks=BuildExtrinsicMarks(source.Data.DefinitionRevision,contract,resolved);
                    var instrument=GasStorageExtrinsicInstrument.Compose(position.Binding,contract.Entitlement,contract.Opening,contract.Terminal,
                        contract.Quote,contract.Payment,contract.Charges,contract.Days,parsedPolicy,marks,slice.UncompletedDays);
                    var quantity=instrument.UnitQuantity;var book=position.Book.Id("id");
                    trades.Add(new(position.Trade,book,[new(position.Binding,instrument,quantity)]));
                    evidence.Add(new(position.Trade,int.Parse(position.Head.Text("revision"),CultureInfo.InvariantCulture),position.Binding,position.Binding,position.Binding,book,
                        GasStoragePositions.ExtrinsicMeasure,group.Key,int.Parse(position.Head.Text("publication_order"),CultureInfo.InvariantCulture),quantity)
                        {TradeReference=TradingReference.Trade(position.Head),InstrumentReference=TradingReference.Instrument(position.Head),InstrumentType=GasStoragePositions.Type});
                }
                var portfolio=ValuationPortfolio.FromTrades(trades.ToImmutable(),new(ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted)));
                result.Add(new(source.Data,source.Frame,snapshot,portfolio,evidence.ToImmutable(),GasStoragePositions.ExtrinsicMeasure)
                {
                    CurveVolBindings=resolved.CurveVolBindings,
                    VolSurfaceBindings=resolved.VolSurfaceBindings,
                    BoundVolSurfaces=resolved.BoundVolSurfaces
                });
            }
        }
        return result.ToImmutable();
    }
    internal static Task<CustomCurves.PreparedMarket> PrepareMarket(NpgsqlConnection connection,PreviewDatabase database,
        GasStoragePortfolioInput group,ScheduleContext context,CancellationToken ct)
    {
        var dependencies=group.Portfolio.Declare(group.Snapshot).SelectMany(c=>c.Dependencies).Distinct().ToImmutableArray();
        return CustomCurves.PrepareMarket(connection,database,group.Data,group.Frame,group.Snapshot,context,
            group.Portfolio.Instruments,dependencies,CustomCurves.MarketPreparation.ValuationDependencies,ct,activePrices:[]);
    }
    internal static async Task<ExactMoney> Value(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,GasStoragePosition position,CancellationToken ct,
        RetainedGasStorageValuationPolicy? activePolicy=null,
        ImmutableDictionary<Guid,RetainedGasStorageActualsHead>? activeActuals=null)
    {
        var overridePolicies=activePolicy is null
            ? (ImmutableDictionary<Guid,RetainedGasStorageValuationPolicy>?)null
            : ImmutableDictionary<Guid,RetainedGasStorageValuationPolicy>.Empty.Add(position.Binding,activePolicy);
        var group=(await Prepare(connection,database,frame,[position],[],false,ct,activePolicies:overridePolicies,activeActuals:activeActuals)).Single();
        var context=PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,frame.ContextId!.Value,ct)).Context);
        var market=await PrepareMarket(connection,database,group,context,ct);
        var prepared=RiskEngine.PrepareConnected(market.Valuation,market.Bindings,[group.Portfolio],market.Authority,ct);
        return RiskEngine.CalculateExact(prepared,[],RiskEngine.ExactNumericalPolicy,ct,RiskDetail.Holdings).Groups.Single().BasePositions.Single().Value;
    }
    private static int? Whole(JsonElement row,string field)=>row.OptionalText(field) is {} text?int.Parse(text,CultureInfo.InvariantCulture):null;
    private static MarketDataException Invalid(string message)=>new("gas_storage_market_context",message);
}
