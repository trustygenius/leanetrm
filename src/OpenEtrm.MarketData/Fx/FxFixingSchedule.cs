using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.MarketData.Fx;

public sealed record FxScheduledRelease(DateTimeOffset Anchor,DateTimeOffset ReleaseAt);

public sealed class FxFixingSchedule
{
    public const string FinalMid="fx_scheduled_final_mid_v1",FinalMidAtAnchor="fx_scheduled_final_mid_v2",FrozenCarry="fx_scheduled_gap_frozen_curves_v1";
    public const int MaximumAgeHours=168;
    public ReferenceKey Key{get;}
    public CalendarDefinition Calendar{get;}
    public PowerClock Clock{get;}
    public TimeOnly AnchorTime{get;}
    public TimeOnly ReleaseTime{get;}
    public string FixingPolicy{get;}
    // FinalMid converts cash only with a bundle whose scheduled release has passed at the conversion instant.
    // FinalMidAtAnchor converts it with the bundle of the latest anchor, so an instant has one rate whether it is
    // an endpoint or a payment; the payment instant then no longer limits what can be read, and the knowledge cutoff
    // decides. A bundle published before its scheduled release is refused under either.
    public bool RequiresRelease=>FixingPolicy==FinalMid;
    public FxFixingSchedule(ReferenceKey key,CalendarDefinition calendar,PowerClock clock,TimeOnly anchorTime,TimeOnly releaseTime,
        string fixingPolicy,string carryPolicy)
    {
        if(fixingPolicy is not(FinalMid or FinalMidAtAnchor)||carryPolicy!=FrozenCarry||calendar is null||clock is null||releaseTime<anchorTime||
            key.Revision.CatalogId==Guid.Empty||key.Revision.RevisionId==Guid.Empty||string.IsNullOrWhiteSpace(key.Code))
            throw new MarketDataException("fx_fixing_policy","Select the named publication calendar, captured clock, same-day anchor/release times and supported fixing/carry policies.");
        Key=key;Calendar=calendar;Clock=clock;AnchorTime=anchorTime;ReleaseTime=releaseTime;FixingPolicy=fixingPolicy;
    }
    // The schedule decides which bundle is due, independently of the bundles
    // actually present. Missing an expected bundle can never select an older one.
    public FxScheduledRelease Expected(DateTimeOffset at)
    {
        if(!TradingInstant.IsSupported(at))throw new MarketDataException("fx_date","Supply an exact UTC conversion instant.");
        var day=Clock.OperatingDate(at);
        Calendar.RequireCoverage(day,day.AddDays(1));
        for(var n=0;n<=8;n++,day=day.AddDays(-1))
        {
            Calendar.RequireCoverage(day,day.AddDays(1));
            if(!Calendar.BusinessDays.Contains(day))continue;
            // Only the deciding time is read for a day that is passed over: its other time need not be a valid local time.
            if(Clock.AtLocal(day,RequiresRelease?ReleaseTime:AnchorTime).ToUniversalTime()>at)continue;
            var anchor=Clock.AtLocal(day,AnchorTime).ToUniversalTime();
            var release=Clock.AtLocal(day,ReleaseTime).ToUniversalTime();
            RequireAge(anchor,at);
            return new(anchor,release);
        }
        throw new MarketDataException("fx_carry_age","No scheduled bundle lies within the selected 168-hour carry ceiling.");
    }
    public void RequireAge(DateTimeOffset anchor,DateTimeOffset at)
    {
        if(!TradingInstant.IsSupported(anchor)||!TradingInstant.IsSupported(at)||at<anchor||at-anchor>TimeSpan.FromHours(MaximumAgeHours))
            throw new MarketDataException("fx_carry_age","The original bundle anchor must be at or before conversion, no more than 168 elapsed hours earlier.");
    }
}
