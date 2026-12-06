using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

/// <summary>The option sensitivities a volatility-surface fit computes, every member stated: the policy, the price bump and
/// the agreement of its estimates, the volatility bump, and for a working snapshot the calendar clock one day is counted on.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OptionSensitivityRequest([property:JsonRequired]string Policy,[property:JsonRequired]PnlBumpSelection? Bump,
    [property:JsonRequired]string VolatilityBump,[property:JsonRequired]ClockRule? Clock,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? VolatilityBumpBasis=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]CurveRiskSettingsSelection? PriceSettings=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]PnlRiskAgreement? Agreement=null);

// What one fit computes its analytics under, as admission pinned it: the selection, the instant one calendar day runs to
// (none where no clock could be read) and what the surface states of both.
internal sealed record OptionSensitivityPlan(OptionSensitivitySelection Selection,ClockChange? Day,SurfaceSensitivities Stated)
{internal ImmutableArray<CurveRiskSettingsReceipt> PriceSettings{get;init;}=[];internal CurveRiskSettingsSelection? RequestedPrices{get;init;}}

// The value and sensitivities of a fitted surface's series. Admission pins the selection and the clock; the fit values
// each expiry's solved series as one-contract holdings through the shared valuation layers.
internal static class OptionSurfaceAnalytics
{
    internal const string VolatilityBump="0.01",RequestClock="request",ConventionClock="close_convention";
    internal const string ConfiguredPolicy="option_sensitivities_configured_v1";
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    // The selection a page may send back. It is offered, never filled in: a fit names its selection in full.
    internal static object Offered=>OfferedFor(VolatilityBump);
    internal static object OfferedFor(string volatilityBump,string volatilityBumpBasis=VolSurfaceShockDefault.Absolute)
    {
        var normalized=new VolSurfaceShockDefault(volatilityBumpBasis,volatilityBump).Normalize();
        return new{policy=FuturesOptionSensitivities.Policy,bump=TradingPnlReport.Offered,
            volatilityBump=normalized.Amount!,volatilityBumpBasis=normalized.Basis!};
    }

    internal static object ConfiguredOffer(string volatilityBump,string volatilityBumpBasis=VolSurfaceShockDefault.Absolute)
    {
        var normalized=new VolSurfaceShockDefault(volatilityBumpBasis,volatilityBump).Normalize();
        var previous=TradingPnlReport.Offered;
        return new{policy=ConfiguredPolicy,bump=(PnlBumpSelection?)null,priceSettings=new CurveRiskSettingsSelection(CurveRiskSettingsSelection.Version1,[]),
            agreement=new PnlRiskAgreement(previous.AbsoluteTolerance,previous.DeltaRelativeTolerance,previous.GammaRelativeTolerance),
            volatilityBump=normalized.Amount!,volatilityBumpBasis=normalized.Basis!};
    }

    private sealed record PinnedClock(string Source,ClockRule Rule,string Zone,string? Session,int? SessionVersion,string? Name,string? Calendar);
    private sealed record Pinned(string Policy,PnlBumpSelection? Bump,string VolatilityBump,PinnedClock? Clock,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? VolatilityBumpBasis=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]CurveRiskSettingsSelection? PriceSettings=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]PnlRiskAgreement? Agreement=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]ImmutableArray<CurveRiskSettingsReceipt>? ResolvedPrices=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]RelativeRiskStability? VolatilityStability=null);

    // What admission retains of a request. A recorded close states its convention, whose calendar clock one day is counted
    // on, so its request names none; where that clock cannot be read no day is selected. A working snapshot belongs to no
    // convention, so its request names one of the offered clocks.
    internal static JsonObject Pin(OptionSensitivityRequest? request,CloseConvention? convention,string? expectedVolatilityBump=null,
        string? expectedVolatilityBumpBasis=null,ImmutableArray<CurveRiskSettingsReceipt> priceSettings=default,RelativeRiskStability? volatilityStability=null)
    {
        if(request is null)throw Error("State the option sensitivity selection of the fit.");
        var selected=Select(request);
        if((request.PriceSettings is null)!=priceSettings.IsDefault)throw Error("Configured option risk requires its admitted price settings; legacy selections cannot claim them.");
        if(expectedVolatilityBump is not null)
        {
            var expectedBasis=expectedVolatilityBumpBasis??VolSurfaceShockDefault.Absolute;
            var expected=new VolSurfaceShockDefault(expectedBasis,expectedVolatilityBump).Size();
            if(selected.VolatilityBumpBasis!=expectedBasis||selected.VolatilityBump!=expected)
                throw new MarketDataException("vol_surface_shock_default_mismatch",
                    $"The volatility bump '{selected.VolatilityBumpBasis} {selected.VolatilityBump}' must match the surface definition's active default shock '{expectedBasis} {expected}'.");
        }
        if(convention is not null&&request.Clock is not null)
            throw Error("This fit is at a recorded close: one calendar day is counted on its close convention's calendar clock. Name no clock.");
        if(convention is null&&(request.Clock is null||!TradingPnlReport.Clocks().Contains(request.Clock)))
            throw Error("This fit is at a working snapshot, which has no close convention. Name one of the offered calendar clocks.");
        var clock=convention is null?new PinnedClock(RequestClock,request.Clock!,ReferenceClockJson.Zone(request.Clock!),null,null,null,null):
            convention.Clock is {} rule?new(ConventionClock,rule,ReferenceClockJson.Zone(rule),convention.Session,convention.SessionVersion,convention.Name,convention.Calendar):null;
        return JsonSerializer.SerializeToNode(new Pinned(request.Policy,request.Bump,selected.VolatilityBump.ToString(),clock,
            request.VolatilityBumpBasis is null&&selected.VolatilityBumpBasis==VolSurfaceShockDefault.Absolute?null:selected.VolatilityBumpBasis,
            request.PriceSettings,request.Agreement,priceSettings.IsDefault?null:priceSettings,volatilityStability?.Normalize()),RiskJobs.Json)!.AsObject();
    }

    // The plan a fit at this valuation instant runs, from what its admission pinned.
    internal static OptionSensitivityPlan Plan(JsonNode? pinned,DateTimeOffset at)
    {
        Pinned read;
        try{read=pinned.Deserialize<Pinned>(RiskJobs.Json)??throw new JsonException();}
        catch(JsonException e){throw new MarketDataException("option_sensitivity_policy","The fit retains no supported option sensitivity selection.",e);}
        var selection=Select(new(read.Policy,read.Bump,read.VolatilityBump,null,read.VolatilityBumpBasis,read.PriceSettings,read.Agreement))
            with{VolatilityStability=read.VolatilityStability};
        if((read.PriceSettings is null)!=(read.ResolvedPrices is null))throw Error("A configured fit must retain its resolved price settings.");
        // A pinned clock this host cannot count a day on (another time-zone release, or a next day whose local time does not
        // occur once) selects no day: the surface is still fitted and its thetas are missing.
        ClockChange? day=null;
        if(read.Clock is {} clock)
            try{day=ClockChange.NextCalendarDay(at,PowerClock.FromRule(clock.Rule,TimeZoneDatabase.Installed()));}
            catch(MarketDataException){}
        var agreement=read.Agreement??new(read.Bump!.AbsoluteTolerance,read.Bump.DeltaRelativeTolerance,read.Bump.GammaRelativeTolerance);
        return new(selection,day,new(read.Policy,read.Bump?.Ticks,read.Bump?.PriceSteps,agreement.AbsoluteTolerance,agreement.DeltaRelativeTolerance,
            agreement.GammaRelativeTolerance,selection.VolatilityBump,read.Clock?.Source,read.Clock?.Zone,day?.At){VolatilityBumpBasis=selection.VolatilityBumpBasis,
                VolatilityStability=read.VolatilityStability,PriceSettings=read.ResolvedPrices is {} receipts?
                    [..receipts.Select(r=>new NativeCurveRiskSettings(r.QuoteInput??throw Error("A fitted series requires a native price input."),
                        r.Selection,r.Size,r.Unit,r.TradingTick,r.ModelPriceStep,r.Owners,r.Sources,r.Stability))]:null})
            {PriceSettings=read.ResolvedPrices??[],RequestedPrices=read.PriceSettings};
    }

    internal static OptionSensitivitySelection Select(OptionSensitivityRequest request)
    {
        if(request.Policy!=ConfiguredPolicy)
        {
            if(request.PriceSettings is not null||request.Agreement is not null)throw Error("Select the configured option sensitivity contract with curve settings.");
            return Select(request.Policy,request.Bump,request.VolatilityBump,request.VolatilityBumpBasis);
        }
        if(request.Bump is not null||request.PriceSettings is not{Version:CurveRiskSettingsSelection.Version1,Overrides.IsDefault:false}||
            request.PriceSettings.Overrides.Any(b=>b?.Factor?.Target is null)||request.Agreement is not {} agreement)
            throw Error("Configured option sensitivities require curve settings, explicit tolerances and no legacy tick selection.");
        try
        {
            var volatility=new VolSurfaceShockDefault(request.VolatilityBumpBasis??VolSurfaceShockDefault.Absolute,request.VolatilityBump).Normalize();
            return new(null,TradingPnlReport.Agreement(agreement.AbsoluteTolerance,agreement.DeltaRelativeTolerance),
                TradingPnlReport.Agreement(agreement.AbsoluteTolerance,agreement.GammaRelativeTolerance),volatility.Size()){VolatilityBumpBasis=volatility.Basis};
        }
        catch(MarketDataException error){throw new MarketDataException("option_sensitivity_policy",error.Message,error);}
    }

    internal static OptionSensitivitySelection Select(string? policy,PnlBumpSelection? bump,string? volatilityBump,string? volatilityBumpBasis=null)
    {
        if(policy!=FuturesOptionSensitivities.Policy)
            throw Error($"Select the {FuturesOptionSensitivities.Policy} policy.");
        var basis=volatilityBumpBasis??VolSurfaceShockDefault.Absolute;
        if(!VolSurfaceShockDefault.SupportedBases.Contains(basis))throw Error("Select an absolute or relative volatility bump.");
        ExactDecimal size;
        try{size=new VolSurfaceShockDefault(basis,volatilityBump).Size();}
        catch(MarketDataException e){throw new MarketDataException("option_sensitivity_policy",e.Message,e);}
        try
        {
            var selected=TradingPnlReport.Select(bump);
            return new(selected.Bump??throw Error("Select an explicit option price bump."),selected.Delta,selected.Gamma,size){VolatilityBumpBasis=basis};
        }
        catch(MarketDataException e)when(e.Code=="pnl_factor_bump"){throw new MarketDataException("option_sensitivity_policy",e.Message,e);}
    }

    internal static async Task<(ImmutableArray<CurveRiskSettingsReceipt> Receipts,ImmutableArray<CurveRiskSettings.NativeOffer> Offers)> ResolvePrices(NpgsqlConnection connection,PreviewDatabase database,
        PreviewData data,InputFrame frame,MarketSnapshot snapshot,ScheduleContext context,string product,CurveRiskSettingsSelection selection,CancellationToken ct,string? underlying=null,bool inspect=false)
    {
        if(selection is not{Version:CurveRiskSettingsSelection.Version1,Overrides.IsDefault:false}||
            selection.Overrides.Any(b=>b?.Factor?.Target is null))throw Error("Supply a complete configured selection and exact override targets.");
        ImmutableArray<FuturesOptionInstrument> listed=[..data.FuturesOptionSeries.Where(s=>s.Product.Code==product&&(underlying is null||s.UnderlyingSeries.Code==underlying)).Select(s=>new FuturesOptionInstrument(s))];
        var calibration=await FuturesOptionPortfolio.Calibrate(connection,database.Manifest.CatalogId,data,frame,snapshot,listed,[],FuturesOptionValuationPolicy.Release2,ct);
        var prepared=await Prepare(connection,database,data,frame,snapshot,context,listed.RemoveAll(o=>!calibration.Bindings.ContainsKey(o.Id)),calibration.Bindings,ct);
        var factors=prepared is null?[]:CurveShockSizing.NativeFactors(prepared);
        var steps=prepared?.DeclaredPriceSteps??ImmutableDictionary<InputKey,ExactDecimal>.Empty;
        if(inspect)return ([],await CurveRiskSettings.NativeOffers(database,connection,context,frame.At,factors,steps,ct));
        var grouped=underlying is null?selection:selection with{Overrides=[..selection.Overrides.Where(b=>
            factors.Any(f=>b.Factor?.Coordinate=="market_quote"&&b.Factor.Target.Contract==f.Contract&&f.Curves.Contains(b.Factor.Target.Curve)))]};
        return (await CurveRiskSettings.ResolveNative(database,connection,context,frame.At,factors,steps,grouped,ct),[]);
    }

    internal static OptionSensitivitySelection SelectionFor(OptionSensitivityPlan plan,PreparedConnectedPortfolioRisk? prepared)
    {
        if(plan.Stated.PriceSettings is null)return plan.Selection;
        if(prepared is null)return plan.Selection;
        var factors=CurveShockSizing.NativeFactors(prepared);
        var receipts=plan.PriceSettings.Where(r=>factors.Any(f=>f.Input==r.QuoteInput)).ToImmutableArray();
        if(factors is not [{} factor]||receipts is not [{} receipt])throw Error("Each option sensitivity calculation must retain one exact future.");
        if(prepared.DeclaredPriceSteps.TryGetValue(factor.Input,out var step)&&(receipt.ModelPriceStep is null||step.CompareTo(ExactDecimal.Parse(receipt.ModelPriceStep))>0))
            throw Error("The option's model resolution exceeds the admitted price resolution.");
        return plan.Selection with{PriceAxis=new("price",new PriceSensitivityInput(new(CurveShockCoordinate.MarketQuote,
            new ContractCurveTarget(factor.Curves[0],factor.Contract),factor.Unit,ExactDecimal.Parse(receipt.Size),ConnectedRiskBump.Convention)),
            receipt.Stability is {} first?plan.Selection.Delta with{Relative=ExactDecimal.Parse(first.First)}:plan.Selection.Delta,
            receipt.Stability is {} second?plan.Selection.Gamma with{Relative=ExactDecimal.Parse(second.Second)}:plan.Selection.Gamma)};
    }

    internal static void ValidatePrices(OptionSensitivityPlan plan,PreparedConnectedPortfolioRisk? prepared)
    {
        if(plan.RequestedPrices is not {} requested)return;
        var factors=prepared is null?[]:CurveShockSizing.NativeFactors(prepared);
        CurveRiskSettings.ValidateNative(factors,prepared?.DeclaredPriceSteps??ImmutableDictionary<InputKey,ExactDecimal>.Empty,plan.PriceSettings);
        CurveRiskSettings.ValidateReceiptSelection(requested,plan.PriceSettings,axis=>
        {
            if(axis.Coordinate!="market_quote"||axis.Target is not{Kind:"contract",Points:null,From:null,To:null,Convention:null} target)
                throw Error("A retained option override must identify a native future.");
            var matched=factors.Where(f=>f.Contract==target.Contract&&f.Curves.Contains(target.Curve)).ToArray();
            return matched is [{} one]?plan.PriceSettings.Single(r=>r.QuoteInput==one.Input).AxisId:
                throw Error("A retained override does not select one admitted option input.");
        });
    }

    // The fitted surface with each calibrated series' analytics and the selection they were computed under, and the fit's
    // observations with those the analytics read beyond them. The series of one expiry share one underlying future and are
    // valued together; a series that did not calibrate has none.
    internal static async Task<(VolSurfaceResult Surface,ImmutableArray<Guid> ObservationIds,int TreePrices)> Attach(NpgsqlConnection connection,PreviewDatabase database,PreviewData data,InputFrame frame,
        MarketSnapshot snapshot,ScheduleContext context,VolSurfaceInputs fitted,OptionSensitivityPlan plan,CancellationToken ct)
    {
        var calibrations=fitted.Calibrations;var before=calibrations.Bindings.Values.Sum(b=>b.TreePrices);
        if(plan.RequestedPrices is not null)
            ValidatePrices(plan,await Prepare(connection,database,data,frame,snapshot,context,
                fitted.Listed.RemoveAll(o=>!calibrations.Bindings.ContainsKey(o.Id)),calibrations.Bindings,ct));
        // Each expiry's market is prepared in turn on the one connection.
        var expiries=new List<(PreparedConnectedPortfolioRisk? Prepared,ImmutableDictionary<Guid,FuturesOptionMarketBinding> Bindings)>();
        foreach(var expiry in fitted.Listed.Where(o=>calibrations.Bindings.ContainsKey(o.Id)).GroupBy(o=>(o.Series.Terms.ExpiryAt,Underlying:o.Series.UnderlyingSeries.Code))
            .OrderBy(g=>g.Key.ExpiryAt).ThenBy(g=>g.Key.Underlying,StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var bindings=expiry.ToImmutableDictionary(o=>o.Id,o=>calibrations.Bindings[o.Id]);
            expiries.Add((await Prepare(connection,database,data,frame,snapshot,context,[..expiry],bindings,ct),bindings));
        }
        // The expiries are independent and their valuation touches no connection, so they are valued in parallel, as the
        // series' calibrations are. Every outcome is kept in expiry order and the first failure in that order is the fit's,
        // exactly as a sequential pass would fail and never as a parallel AggregateException.
        var outcomes=expiries.AsParallel().AsOrdered().Select(expiry=>
        {
            try{return(Series:FuturesOptionSensitivities.Calculate(expiry.Prepared,expiry.Bindings,SelectionFor(plan,expiry.Prepared),plan.Day,ct),Error:(Exception?)null);}
            catch(Exception error){return(Series:default(ImmutableArray<OptionSeriesSensitivities>),Error:error);}
        }).ToArray();
        if(outcomes.FirstOrDefault(o=>o.Error is not null).Error is {} failure)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        var codes=fitted.Listed.ToDictionary(o=>o.Id,o=>o.Series.Key.Code);
        var analytics=outcomes.SelectMany(o=>o.Series).ToDictionary(series=>codes[series.InstrumentId]);
        var surface=fitted.Result with{Sensitivities=plan.Stated,
            Series=[..fitted.Result.Series.Select(s=>analytics.TryGetValue(s.Series.Code,out var found)?s with{Analytics=found}:s)]};
        return(surface,[..fitted.ObservationIds.Concat(RolledDiscountPoints(calibrations,fitted.Listed,analytics,codes,snapshot,plan.Day)).Distinct().Order()],
            calibrations.Bindings.Values.Sum(b=>b.TreePrices)-before);
    }

    // Those of the series of one underlying future that solved for a volatility, as one-contract holdings over their own
    // prepared market; none when no series solved. Each call prepares a market of its own, so its valuations share no
    // graph with another call's and may run beside them.
    internal static async Task<PreparedConnectedPortfolioRisk?> Prepare(NpgsqlConnection connection,PreviewDatabase database,PreviewData data,InputFrame frame,
        MarketSnapshot snapshot,ScheduleContext context,ImmutableArray<FuturesOptionInstrument> series,ImmutableDictionary<Guid,FuturesOptionMarketBinding> bindings,CancellationToken ct)
    {
        var solved=series.Where(o=>bindings[o.Id].Calibration.AnchorVolatility is not null).ToArray();
        if(solved.Length==0)return null;
        var portfolio=ValuationPortfolio.FromTrades(FuturesOptionSensitivities.UnitHoldings(solved),new(ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,null){OptionBindings=bindings});
        var dependencies=portfolio.Declare(snapshot).SelectMany(c=>c.Dependencies).Distinct().ToImmutableArray();
        var market=await CustomCurves.PrepareMarket(connection,database,data,frame,snapshot,context,portfolio.Instruments,dependencies,
            CustomCurves.MarketPreparation.ValuationDependencies,ct);
        return RiskEngine.PrepareConnected(market.Valuation,market.Bindings,[portfolio],market.Authority,ct);
    }

    // A theta discounts each series' expiry from the day's instant, which rolls the calibration's factor by the curve's
    // factor to that instant. The curve points that factor was read from are inputs of the stored thetas, as the points
    // behind each discount to expiry are inputs of the fit.
    private static IEnumerable<Guid> RolledDiscountPoints(FuturesOptionCalibrations calibrations,ImmutableArray<FuturesOptionInstrument> listed,
        Dictionary<string,OptionSeriesSensitivities> analytics,Dictionary<Guid,string> codes,MarketSnapshot snapshot,ClockChange? day)
    {
        if(day is null)return [];
        var decayed=listed.Where(o=>analytics.TryGetValue(codes[o.Id],out var series)&&series.Theta.Value is not null).ToArray();
        return calibrations.Discounting.SelectMany(currency=>
        {
            ImmutableArray<SidePaymentKey> expiries=[..decayed.Where(o=>o.Currency==currency.Key)
                .Select(o=>new SidePaymentKey(o.Id,0,o.Series.Terms.ExpiryAt,o.Currency){Timing=ValueTimingKind.Instant})];
            return expiries.IsEmpty?[]:currency.Value.ResolveForValuation(expiries,snapshot,day.At,day.Policy).SelectMany(factor=>factor.ClockRoll?.AnchorObservations??[]);
        }).Select(observation=>observation.Id);
    }

    private static MarketDataException Error(string message)=>new("option_sensitivity_policy",message);
}
