using System.Text.Json;
using System.IO.Compression;
using System.Text;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Power;

static class PowerImportChecks
{
    public static void Run()
    {
        var selection=PowerHistory.SelectableThrough([new(2026,1,1),new(2026,1,2),new(2026,1,4)]);
        Require(selection["2026-01-01"]=="2026-01-02"&&selection["2026-01-04"]=="2026-01-04","delivery ranges stop at missing operating dates");
        var longSelection=PowerHistory.SelectableThrough(Enumerable.Range(0,40).Select(i=>new DateOnly(2026,1,1).AddDays(i)).ToArray());
        Require(longSelection["2026-01-01"]=="2026-01-31","delivery range selector honors the supported 31-day window");
        Require(PowerHistory.SelectableThrough([DateOnly.MaxValue])["9999-12-31"]=="9999-12-31","last supported operating date does not overflow availability");
        var priorCulture=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture=new("ar-SA");
            var localized=PowerHistory.SelectableThrough([new(2026,1,1)]);
            Require(localized.TryGetValue("2026-01-01",out var end)&&end=="2026-01-01","delivery availability uses ISO dates independently of server culture");
        }
        finally {System.Globalization.CultureInfo.CurrentCulture=priorCulture;}
        var revision=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var unit=new PriceUnit(new(revision,"usd"),new(revision,"power_mwh"),ExactDecimal.Parse("1"));
        var pjm=JsonSerializer.SerializeToElement(new{pnode_id=51288,datetime_beginning_utc="2026-11-01T05:00:00",total_lmp_da="-17.125",system_energy_price_da="20",congestion_price_da="-37",marginal_loss_price_da="-0.125",version_nbr=2});
        var parsed=PowerImportProtocol.Pjm(pjm,"DA","51288",60,unit);
        Require(parsed.Price.Value.ToString()=="-17.125"&&parsed.Price.Unit==unit&&parsed.Start==DateTimeOffset.Parse("2026-11-01T05:00:00Z"),"PJM exact negative price and UTC interval");
        Reject(()=>PowerImportProtocol.Pjm(pjm,"DA","51217",60,unit));
        var source=TimeZoneDatabase.Installed();
        foreach(var offset in new object[]{-18000,"-18000"})
        {
            var row=JsonSerializer.SerializeToElement(new{code="synthetic_fixed",kind="fixed_offset",fixed_offset_seconds=offset,iana_zone=(string?)null,tzdb_version=(string?)null});
            var retained=ReferenceClockJson.Read(row);
            Require(PowerClock.FromRule(retained,source).StartOfDay(new(2026,11,2))==DateTimeOffset.Parse("2026-11-02T05:00:00Z"),"raw and exact-string clock rows retain the same operating-day boundary");
        }
        var clock=PowerClock.FromRule(new("ercot","iana",null,"America/Chicago",source.Version()),source);
        var fall=PowerImportProtocol.Window(new(2026,11,1),new(2026,11,1),clock,60);
        Require(PowerImportProtocol.Window(new(2026,10,2),new(2026,11,1),clock,60).Length==745,"31 operating days crossing fall DST have 745 hours");
        Require(fall.Length==25,"fall-back operating day has 25 hourly prices");
        Require(PowerImportProtocol.Window(new(2026,3,8),new(2026,3,8),clock,15).Length==92,"spring operating day has 92 settlement intervals");
        Reject(()=>PowerImportProtocol.Window(DateOnly.MaxValue,DateOnly.MaxValue,clock,60),"1–31 operating days");
        JsonElement Report(bool repeat,string price)=>JsonSerializer.SerializeToElement(new{fields=new[]{new{name="deliveryDate"},new{name="hourEnding"},new{name="settlementPoint"},new{name="settlementPointPrice"},new{name="DSTFlag"}},data=new object[][]{new object[]{"2026-11-01","02:00","HB_NORTH",price,repeat}}});
        var first=PowerImportProtocol.Ercot(Report(false,"0"),"DA","HB_NORTH",fall,unit).Single();
        var second=PowerImportProtocol.Ercot(Report(true,"-2.375"),"DA","HB_NORTH",fall,unit).Single();
        Require(first.Start==DateTimeOffset.Parse("2026-11-01T06:00:00Z")&&second.Start==DateTimeOffset.Parse("2026-11-01T07:00:00Z"),"ERCOT repeated hours have distinct UTC identities");
        Require(first.Price.Value.ToString()=="0"&&second.Price.Value.ToString()=="-2.375","zero and negative SPP remain exact typed prices");
        Reject(()=>PowerImportProtocol.Ercot(Report(false,"1"),"DA","HB_HOUSTON",fall,unit));
        Reject(()=>PowerImportProtocol.Ercot(Report(true,"1"),"DA","HB_NORTH",PowerImportProtocol.Window(new(2026,11,2),new(2026,11,2),clock,60),unit));
        Reject(()=>PowerImportProtocol.ValidateFeed("ERCOT","np6-905-cd/spp_node_zone_hub","RT",60));
        var provider=new PowerProviderSettings("PJM","https://example.invalid/api","synthetic-key",4,null,null,null,null,null);
        var hourly=Enumerable.Range(0,24).Select(h=>new {pnode_id=51288,datetime_beginning_utc=$"2026-11-02T{h:D2}:00:00",total_lmp_da="-0.125",version_nbr=1}).ToArray();
        var response=JsonSerializer.Serialize(new{totalRows=24,items=hourly});
        using var http=new HttpClient(new PayloadHandler(response));
        var utc=PowerClock.Capture(TimeZoneInfo.Utc);
        var client=new PowerPriceClient(http,()=>Task.CompletedTask,provider,50,100000);
        var imported=client.Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult();
        Require(imported.Length==24&&imported[23].Price.Value.ToString()=="-0.125","complete exact typed HTTP report");
        foreach(var encoding in new[]{"gzip","deflate","br"})
        {
            using var compressedHttp=new HttpClient(new EncodedPayloadHandler(response,encoding));
            var decoded=new PowerPriceClient(compressedHttp,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult();
            Require(decoded.Length==24&&decoded.All(p=>p.Price.Value.ToString()=="-0.125"&&p.Price.Unit==unit),"HTTP compressed reports preserve complete typed prices: "+encoding);
        }
        using(var bomb=new HttpClient(new EncodedPayloadHandler(response+new string(' ',16*1024*1024+1),"gzip")))
            Reject(()=>new PowerPriceClient(bomb,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult(),"response limit");
        using(var corrupt=new HttpClient(new PayloadHandler("not a gzip stream","gzip")))
            Reject(()=>new PowerPriceClient(corrupt,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult(),"invalid compressed");
        // RFC 1950 fixture produced independently with Python's zlib.compress.
        using(var zlibHttp=new HttpClient(new PayloadHandler("","deflate",Convert.FromBase64String("eJy91EEKwjAQheG7zDqVzNjWmmOIO5HQmlACNilt1EXp3S16Al08yGIIw/y7b6Gccns/pddMRkpFIfthGy8LjTE5b4MjU7E0jSLXZp/D4G3n+xBjiL195BsZEi11wVxoOWttPo/U97C9D6N17bZU6B1Ltf0//TSHFG3sJjK8qn9LDCsJrLSHlUpYqYKValjpACs1sNIRVWKYEQwzgmFGMMwIhhnBMCMYZgTDjGCYEQwzQmBGCMwIgRkhPxtxXd8jWg6b"))))
        {
            var decoded=new PowerPriceClient(zlibHttp,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult();
            Require(decoded.Length==24&&decoded[23].Price.Value.ToString()=="-0.125","independently encoded zlib HTTP deflate report");
        }
        foreach(var encoding in new[]{"zstd","gzip, br"})
        {
            using var unsupported=new HttpClient(new PayloadHandler(response,encoding));
            Reject(()=>new PowerPriceClient(unsupported,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult(),"unsupported content encoding");
        }
        using var incompleteHttp=new HttpClient(new PayloadHandler(JsonSerializer.Serialize(new{totalRows=25,items=hourly})));
        Reject(()=>new PowerPriceClient(incompleteHttp,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult());
        using var malformedHttp=new HttpClient(new PayloadHandler("{\"error\":\"synthetic malformed report\"}"));
        Reject(()=>new PowerPriceClient(malformedHttp,()=>Task.CompletedTask,provider,50,100000).Fetch("da_hrl_lmps","DA","51288",60,new(2026,11,2),new(2026,11,2),utc,unit,CancellationToken.None).GetAwaiter().GetResult());
        Console.WriteLine("PASS power imports: exact typed PJM LMP/ERCOT SPP, source identity, native resolution and independent DST expectations");
        DeliveryDesk(unit);
        ComponentFeeds();
    }
    // Collected ISO components: the same paged feeds, every published component, the sealed contract's sum rule.
    static void ComponentFeeds()
    {
        var revision=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        ReferenceKey Key(string code)=>new(revision,code);
        var pjm=new IsoMarketContract(revision,"pjm","PJM Interconnection",Key("utc"),Key("usd"),Key("power_mwh"),Key("power_mw"),Key("holidays"),
            60,5,null,IsoVirtualRtBasis.HourlyIntegratedRtLmp,IsoLmpStructure.EnergyCongestionLoss,+1,
            IsoFtrSettlementMeasure.CongestionComponent,true,IsoFtrBillingStyle.ProRataMonthly,IsoCapacityMarketKind.Rpm,ExactDecimal.Parse("0.01"));
        var ercot=new IsoMarketContract(revision,"ercot","ERCOT",Key("utc"),Key("usd"),Key("power_mwh"),Key("power_mw"),Key("holidays"),
            60,15,null,IsoVirtualRtBasis.HourlyMean15mSpp,IsoLmpStructure.SingleSpp,+1,
            IsoFtrSettlementMeasure.SettlementPointPrice,true,IsoFtrBillingStyle.UpfrontInvoice,IsoCapacityMarketKind.NotApplicable,ExactDecimal.Parse("0.01"));
        var utc=PowerClock.Capture(TimeZoneInfo.Utc);
        // Hand-built hours: total = energy + congestion + loss, with a negative congestion hour and a revised hour.
        var hours=Enumerable.Range(0,24).Select(h=>new{pnode_id=51288,datetime_beginning_utc=$"2026-11-02T{h:D2}:00:00",
            total_lmp_rt=h==3?"18.75":"30.5",system_energy_price_rt="25",congestion_price_rt=h==3?"-6.5":"5",marginal_loss_price_rt=h==3?"0.25":"0.5",version_nbr=h==7?2:1}).ToArray();
        var report=JsonSerializer.Serialize(new{totalRows=24,items=hours});
        var pjmProvider=new PowerProviderSettings("PJM","https://example.invalid/api","synthetic-key",4,null,null,null,null,null);
        var recorder=new RecordingHandler(report);
        using(var http=new HttpClient(recorder))
        {
            var rows=new PowerPriceClient(http,()=>Task.CompletedTask,pjmProvider,50,100000)
                .FetchComponents("rt_hrl_lmps","RT","51288",60,new(2026,11,2),new(2026,11,2),utc,pjm,CancellationToken.None).GetAwaiter().GetResult();
            Require(rows.Length==24&&rows[3].TotalLmp!.Value.ToString()=="18.75"&&rows[3].CongestionComponent!.Value.ToString()=="-6.5"
                &&rows[3].MarginalLossComponent!.Value.ToString()=="0.25"&&rows[3].SettlementPointPrice is null,"PJM components keep every exact published value");
            Require(rows[7].ProviderRevision==2&&rows[0].ProviderRevision==1,"PJM components keep the provider version");
            Require(recorder.Requests.Single().Contains("fields=datetime_beginning_utc,pnode_id,total_lmp_rt,system_energy_price_rt,congestion_price_rt,marginal_loss_price_rt,version_nbr",StringComparison.Ordinal),
                "PJM component collection requests every component of the selected market");
            var row=JsonSerializer.SerializeToElement(PowerComponentCollection.Row(rows[3]));
            Require(row.GetProperty("startsAtUtc").GetString()=="2026-11-02T03:00:00Z"&&row.GetProperty("endsAtUtc").GetString()=="2026-11-02T04:00:00Z"
                &&row.GetProperty("energyComponent").GetString()=="25"&&row.GetProperty("settlementPointPrice").ValueKind==JsonValueKind.Null,"component payload rows carry exact UTC instants and values");
        }
        var broken=JsonSerializer.Serialize(new{totalRows=24,items=hours.Select((h,i)=>i==5?h with{total_lmp_rt="31.5"}:h).ToArray()});
        using(var http=new HttpClient(new PayloadHandler(broken)))
        {
            var refused=false;
            try{new PowerPriceClient(http,()=>Task.CompletedTask,pjmProvider,50,100000).FetchComponents("rt_hrl_lmps","RT","51288",60,new(2026,11,2),new(2026,11,2),utc,pjm,CancellationToken.None).GetAwaiter().GetResult();}
            catch(MarketDataException e)when(e.Code=="iso_lmp_component_mismatch"){refused=true;}
            Require(refused,"components that do not sum to the total under the sealed tolerance are refused");
        }
        var missing=JsonSerializer.Serialize(new{totalRows=23,items=hours.Take(23).ToArray()});
        using(var http=new HttpClient(new PayloadHandler(missing)))
            Reject(()=>new PowerPriceClient(http,()=>Task.CompletedTask,pjmProvider,50,100000).FetchComponents("rt_hrl_lmps","RT","51288",60,new(2026,11,2),new(2026,11,2),utc,pjm,CancellationToken.None).GetAwaiter().GetResult(),"complete, unique native interval coverage");
        // ERCOT publishes one settlement point price per interval and no provider revision.
        var ercotProvider=new PowerProviderSettings("ERCOT","https://example.invalid/api","synthetic-key",4,"https://example.invalid/token","client","scope","account","secret");
        var spp=JsonSerializer.Serialize(new{_meta=new{totalRecords=24,currentPage=1},fields=new[]{new{name="deliveryDate"},new{name="hourEnding"},new{name="settlementPoint"},new{name="settlementPointPrice"},new{name="DSTFlag"}},
            data=Enumerable.Range(1,24).Select(h=>new object[]{"2026-11-02",$"{h:D2}:00","HB_NORTH",h==1?"-2.125":"40",false}).ToArray()});
        using(var http=new HttpClient(new ErcotHandler(spp)))
        {
            var rows=new PowerPriceClient(http,()=>Task.CompletedTask,ercotProvider,1000,100000)
                .FetchComponents("np4-190-cd/dam_stlmnt_pnt_prices","DA","HB_NORTH",60,new(2026,11,2),new(2026,11,2),utc,ercot,CancellationToken.None).GetAwaiter().GetResult();
            Require(rows.Length==24&&rows.All(r=>r is {TotalLmp:null,EnergyComponent:null,CongestionComponent:null,MarginalLossComponent:null,ProviderRevision:null})
                &&rows[0].SettlementPointPrice!.Value.ToString()=="-2.125","ERCOT components are exact settlement point prices without a provider revision");
        }
        Console.WriteLine("PASS ISO component collection: PJM total/energy/congestion/loss with versions, sum-rule refusal, complete coverage, ERCOT settlement point prices");
    }
    static void DeliveryDesk(PriceUnit unit)
    {
        Guid Id(int n)=>Guid.Parse($"00000000-0000-0000-0000-{n:D12}");
        Require(PowerHistory.Opening([])is null,"no delivery sources open on no selection");
        Require(PowerHistory.Opening([new(Id(1),"Synthetic without prices",[])])is null,"a source without available days is not an opening");
        // The newest day wins; equal newest days fall to the ordinal name, then the identity.
        var opening=PowerHistory.Opening([
            new(Id(9),"Synthetic older",[new(2026,11,1),new(2026,10,30)]),
            new(Id(2),"Synthetic b",[new(2026,11,2),new(2026,10,31)]),
            new(Id(4),"Synthetic B",[new(2026,10,31),new(2026,11,2)]),
            new(Id(3),"Synthetic B",[new(2026,11,2)]),
            new(Id(1),"Synthetic Z",[new(2026,11,2)])]);
        Require(opening==new DeliveryOpening(Id(3),new(2026,11,2),new(2026,11,2),"newest_available_delivery_day_v1"),"delivery opening is the newest day, ties by ordinal source name then identity");

        var tz=TimeZoneDatabase.Installed();
        var eastern=PowerClock.FromRule(new("eastern","iana",null,"America/New_York",tz.Version()),tz);
        var central=PowerClock.FromRule(new("central","iana",null,"America/Chicago",tz.Version()),tz);
        var published=DateTimeOffset.Parse("2026-11-03T12:00:00Z");
        IntervalActual Row(PowerInterval interval,string price,int minutesLater=0)=>new(interval.Start,interval.End,new(ExactDecimal.Parse(price),unit),published.AddMinutes(minutesLater),Guid.Empty,1);

        // 2026-11-01 in Chicago repeats an hour: 25 hours of quarter-hours, the last four priced 10.
        var fallDay=PowerImportProtocol.Window(new(2026,11,1),new(2026,11,1),central,15);
        var fall=PowerHistory.Summarize(fallDay,[..fallDay.Select((interval,i)=>Row(interval,i>=96?"10":"1"))]);
        Require(fall.Intervals==100&&fall.ExpectedIntervals==100&&fall.MissingIntervals==0,"a fall-back day of quarter-hours expects 100 intervals from its operating-day bounds");
        Require(fall.Average=="1.36"&&fall.Policy=="exact_rational_half_even_18_v1","fall-back average weights every published quarter-hour by its duration");

        // 2026-03-08 skips an hour: 23 hours, or 92 quarter-hours, expected.
        var springHours=PowerImportProtocol.Window(new(2026,3,8),new(2026,3,8),eastern,60);
        var springQuarters=PowerImportProtocol.Window(new(2026,3,8),new(2026,3,8),central,15);
        var spring=PowerHistory.Summarize(springHours,[..springHours.Select(interval=>Row(interval,"2"))]);
        Require(spring is {Intervals:23,ExpectedIntervals:23,MissingIntervals:0,Average:"2"},"a spring-forward day of hours expects 23 intervals from its operating-day bounds");
        Require(PowerHistory.Summarize(springQuarters,[])is {ExpectedIntervals:92,MissingIntervals:92},"a spring-forward day of quarter-hours expects 92 intervals from its operating-day bounds");

        // 2026-11-02 in New York, hour 5 unpublished. Hand total 286.5 over 23 published hours.
        var day=PowerImportProtocol.Window(new(2026,11,2),new(2026,11,2),eastern,60);
        string?[] prices=["-2.5","4","7.25","-2.50","0",null,..Enumerable.Range(6,14).Select(h=>h.ToString(System.Globalization.CultureInfo.InvariantCulture)),"31.125","21","22","31.125"];
        var rows=day.Zip(prices).Where(p=>p.Second is not null).Select((p,i)=>Row(p.First,p.Second!,i)).ToArray();
        var summary=PowerHistory.Summarize(day,rows);
        Require(summary.Intervals==23&&summary.ExpectedIntervals==24&&summary.MissingIntervals==1,"one unpublished hour is one missing interval");
        Require(summary.Average=="12.456521739130434783","average is over published intervals only, rounded half to even at 18 places");
        Require(summary.Low==new DeliveryPriceExtreme("-2.5",day[0].Start)&&summary.High==new DeliveryPriceExtreme("31.125",day[20].Start),"low and high report the earliest instant among equal prices");
        Require(summary.LatestKnownAt==published.AddMinutes(22),"summary states the latest knowledge instant it used");
        var empty=PowerHistory.Summarize(day,[]);
        Require(empty is {Intervals:0,ExpectedIntervals:24,MissingIntervals:24,Low:null,High:null,Average:null,LatestKnownAt:null},"an unpublished period has no statistics");

        // Overlays see the unpublished hour as a missing point: windows that touch it have no value.
        var overlay=OpenEtrm.Shared.Analytics.Overlays.Compute(PowerHistory.OverlayPoints(day,rows),[new("simple_moving_average_v1",new Dictionary<string,int>{["window"]=2})]).Single();
        var values=string.Join(",",overlay.Series["value"].Take(8).Select(v=>v.Value??"null"));
        Require(values=="null,0.75,5.625,2.375,-1.25,null,null,6.5",$"period overlays equal the hand-computed moving average: {values}");
        // The chart has a point for every expected interval: over 2026-11-02 and 2026-11-03, the first day's first and last hours and the
        // whole second day are unpublished, and each of those 26 intervals is a point without a price that states why.
        var range=PowerImportProtocol.Window(new(2026,11,2),new(2026,11,3),eastern,60);
        var edges=range.Take(24).Select((interval,h)=>(interval,h)).Where(p=>p.h is > 0 and < 23).Select(p=>Row(p.interval,p.h.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var chart=PowerHistory.Chart(range,edges);
        Require(chart.Length==48&&chart.Select(p=>p.At).SequenceEqual(range.Select(i=>i.Start)),"the period chart has one point per expected interval, at its start");
        Require(chart.Select((p,i)=>i is > 0 and < 23?p.Value==i.ToString(System.Globalization.CultureInfo.InvariantCulture)&&p.UnavailableReason is null:p.Value is null&&p.UnavailableReason=="not_published_at_cutoff").All(ok=>ok),
            "unpublished intervals at a day's edges and on a whole day are chart points without a price, with their reason");
        Require(PowerHistory.OverlayPoints(range,edges).SequenceEqual(chart.Select(p=>new OpenEtrm.Shared.Analytics.OverlayPoint(p.At,p.Value))),"overlays run over exactly the chart's points");
        // A published row that is not an expected interval of the period (its start is no interval start, or its end is not that
        // interval's end, as after a market-clock change) is refused by the summary, the chart and the overlays alike, never dropped.
        bool RefusesInterval(Action read,string named){try{read();}catch(MarketDataException e)when(e.Code=="power_period_interval"&&e.Message.Contains(named,StringComparison.Ordinal)){return true;}return false;}
        var offStart=new IntervalActual(day[5].Start.AddMinutes(30),day[5].End.AddMinutes(30),new(ExactDecimal.Parse("5"),unit),published,Guid.Empty,1);
        var offEnd=new IntervalActual(day[5].Start,day[5].Start.AddMinutes(30),new(ExactDecimal.Parse("5"),unit),published,Guid.Empty,1);
        foreach(var stray in new[]{offStart,offEnd})
        {
            IntervalActual[] read=[..rows,stray];var named=stray.Start.ToString("O",System.Globalization.CultureInfo.InvariantCulture);
            Require(RefusesInterval(()=>PowerHistory.Summarize(day,read),named)&&RefusesInterval(()=>PowerHistory.Chart(day,read),named)&&RefusesInterval(()=>PowerHistory.OverlayPoints(day,read),named),
                $"a published row that is not an expected interval is refused, naming it: {named}");
        }
        Console.WriteLine("PASS delivery desk: newest-day opening with ties, DST-aware expected intervals, missing intervals, exact time-weighted average, earliest extremes, a chart point per expected interval, refusal of rows outside the expected intervals and period overlays");
    }
    public static async Task<int> MalformedCollection()
    {
        using var http=new HttpClient(new PayloadHandler("{\"error\":\"synthetic malformed report\"}"));
        return await PowerCollection.Run(["now","PJM"],http);
    }
    sealed class EncodedPayloadHandler(string payload,string encoding):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            using var output=new MemoryStream();
            using(Stream compressor=encoding switch {"gzip"=>new GZipStream(output,CompressionMode.Compress,true),"deflate"=>new ZLibStream(output,CompressionMode.Compress,true),"br"=>new BrotliStream(output,CompressionMode.Compress,true),_=>throw new Exception("Unknown test encoding")})
                compressor.Write(Encoding.UTF8.GetBytes(payload));
            var content=new ByteArrayContent(output.ToArray());content.Headers.ContentEncoding.Add(encoding);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
        }
    }
    sealed class PayloadHandler(string payload,string? encoding=null,byte[]? bytes=null):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
            HttpContent content=bytes is null?new StringContent(payload):new ByteArrayContent(bytes);if(encoding is not null)foreach(var item in encoding.Split(','))content.Headers.ContentEncoding.Add(item.Trim());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
        }
    }
    sealed class RecordingHandler(string payload):HttpMessageHandler
    {
        public List<string> Requests{get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(payload)});
        }
    }
    // The token request answers with a synthetic token; report pages answer with the report.
    sealed class ErcotHandler(string report):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(
                request.Method==HttpMethod.Post?"{\"id_token\":\"synthetic-token\"}":report)});
    }
    static void Require(bool accepted,string message){if(!accepted)throw new Exception(message);}
    static void Reject(Action action,string? message=null){try{action();}catch(MarketDataException e) when(e.Code=="power_import"&&(message is null||e.Message.Contains(message,StringComparison.Ordinal))){return;}throw new Exception("Accepted invalid power import");}
}
