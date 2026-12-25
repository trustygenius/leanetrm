using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

internal static class FxFixingScheduleChecks
{
    internal static void Run()
    {
        var revision=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        ReferenceKey R(string code)=>new(revision,code);
        var calendar=new CalendarDefinition(R("synthetic_fx_publication"),new(2026,11,1),new(2026,12,1),96,[],CalendarDefinition.Implementation);
        var clock=PowerClock.Capture(TimeZoneInfo.Utc);
        var profile=new FxFixingSchedule(R("synthetic_1605"),calendar,clock,new(16,0),new(16,5),FxFixingSchedule.FinalMid,FxFixingSchedule.FrozenCarry);
        var sunday=DateTimeOffset.Parse("2026-11-22T12:00:00Z");var friday=DateTimeOffset.Parse("2026-11-20T16:00:00Z");
        if(profile.Expected(sunday)!=new FxScheduledRelease(friday,friday.AddMinutes(5)))throw new Exception("A Sunday payment must expect Friday's scheduled complete bundle.");
        var endsSunday=new CalendarDefinition(R("bounded_publication"),new(2026,11,1),new(2026,11,23),96,[],CalendarDefinition.Implementation);
        var bounded=new FxFixingSchedule(R("bounded_1605"),endsSunday,clock,new(16,0),new(16,5),FxFixingSchedule.FinalMid,FxFixingSchedule.FrozenCarry);
        if(bounded.Expected(sunday).Anchor!=friday)throw new Exception("Covered Sunday conversion must not need next Monday's publication calendar.");
        var monday=DateTimeOffset.Parse("2026-11-23T16:05:00Z");
        if(profile.Expected(monday.AddTicks(-10)).Anchor!=friday||profile.Expected(monday).Anchor!=monday.AddMinutes(-5))
            throw new Exception("Release boundaries must select the latest due schedule occurrence, not the latest observation available.");
        // The anchor policy expects the latest scheduled anchor at or before the instant, whether or not its release
        // has passed. The released-bundle policy is unchanged beside it.
        var anchored=new FxFixingSchedule(R("synthetic_1600"),calendar,clock,new(16,0),new(16,5),FxFixingSchedule.FinalMidAtAnchor,FxFixingSchedule.FrozenCarry);
        var mondayAnchor=monday.AddMinutes(-5);
        if(anchored.Expected(mondayAnchor)!=new FxScheduledRelease(mondayAnchor,monday)||anchored.Expected(mondayAnchor.AddMinutes(2)).Anchor!=mondayAnchor||
            anchored.Expected(mondayAnchor.AddTicks(-10)).Anchor!=friday||anchored.Expected(sunday)!=new FxScheduledRelease(friday,friday.AddMinutes(5)))
            throw new Exception("The anchor policy must select the latest scheduled anchor at or before the instant.");
        if(profile.Expected(mondayAnchor.AddMinutes(2)).Anchor!=friday||profile.Expected(mondayAnchor).Anchor!=friday)
            throw new Exception("The released-bundle policy must not select a bundle before its release.");
        if(anchored.FixingPolicy!="fx_scheduled_final_mid_v2"||profile.FixingPolicy!="fx_scheduled_final_mid_v1")
            throw new Exception("A fixing schedule must state the policy it selects by.");
        // The carry ceiling counts from the selected anchor: with the following week closed, the previous Friday's
        // anchor serves exactly 168 hours and no longer.
        var closedWeek=new FxFixingSchedule(R("closed_week"),new(R("closed_week"),new(2026,11,1),new(2026,12,1),96,
            [..Enumerable.Range(16,5).Select(d=>new CalendarException(new(2026,11,d),false))],CalendarDefinition.Implementation),clock,new(16,0),new(16,5),
            FxFixingSchedule.FinalMidAtAnchor,FxFixingSchedule.FrozenCarry);
        if(closedWeek.Expected(friday).Anchor!=friday.AddDays(-7))throw new Exception("The anchor policy must carry the latest scheduled anchor across closed days.");
        Reject("fx_carry_age",()=>closedWeek.Expected(friday.AddTicks(10)));
        // A day that is not selected is passed over on its deciding time alone. Its other time may not exist or may
        // occur twice on the local clock that day, and that must not stop the walk back to the bundle that is due.
        var newYork=PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        FxFixingSchedule Nightly(string code,DateOnly from,string policy)=>new(R(code),
            new(R(code),from,from.AddDays(14),0,[],CalendarDefinition.Implementation),newYork,new(1,30),new(2,5),policy,FxFixingSchedule.FrozenCarry);
        // 1 November 2026, 00:10 local: that day's 01:30 anchor occurs twice, and its 02:05 release has not passed.
        var repeated=Nightly("repeated_anchor",new(2026,10,25),FxFixingSchedule.FinalMid).Expected(DateTimeOffset.Parse("2026-11-01T04:10:00Z"));
        if(repeated!=new FxScheduledRelease(DateTimeOffset.Parse("2026-10-31T05:30:00Z"),DateTimeOffset.Parse("2026-10-31T06:05:00Z")))
            throw new Exception("The released-bundle policy must expect the previous day's bundle before a release, whatever that day's anchor is.");
        // 8 March 2026, 00:10 local: that day's 02:05 release does not exist, and its 01:30 anchor has not been reached.
        var skipped=Nightly("skipped_release",new(2026,3,1),FxFixingSchedule.FinalMidAtAnchor).Expected(DateTimeOffset.Parse("2026-03-08T05:10:00Z"));
        if(skipped!=new FxScheduledRelease(DateTimeOffset.Parse("2026-03-07T06:30:00Z"),DateTimeOffset.Parse("2026-03-07T07:05:00Z")))
            throw new Exception("The anchor policy must expect the previous day's bundle before an anchor, whatever that day's release is.");
        // The walk back reaches the ninth local day: an anchor late on Friday 6 March still serves ten minutes into
        // Saturday 14 March after a closed week, 167 hours and 20 minutes later.
        var lateAnchor=new FxFixingSchedule(R("late_anchor"),new(R("late_anchor"),new(2026,3,1),new(2026,3,16),0,
            [..Enumerable.Range(7,7).Select(d=>new CalendarException(new(2026,3,d),false))],CalendarDefinition.Implementation),newYork,new(23,50),new(23,55),
            FxFixingSchedule.FinalMidAtAnchor,FxFixingSchedule.FrozenCarry);
        if(lateAnchor.Expected(DateTimeOffset.Parse("2026-03-14T04:10:00Z")).Anchor!=DateTimeOffset.Parse("2026-03-07T04:50:00Z"))
            throw new Exception("An anchor within the carry ceiling must be found on the ninth local day back.");
        profile.RequireAge(friday,friday.AddHours(168));
        Reject("fx_carry_age",()=>profile.RequireAge(friday,friday.AddHours(168).AddTicks(10)));
        Reject("calendar_coverage",()=>profile.Expected(DateTimeOffset.Parse("2026-12-01T12:00:00Z")));
        Reject("fx_fixing_policy",()=>new FxFixingSchedule(R("synthetic_1605"),calendar,clock,new(16,0),new(16,5),"latest",FxFixingSchedule.FrozenCarry));
        Console.WriteLine("PASS FX release selection: scheduled weekend carry, exact release and anchor boundaries under each fixing policy, a passed-over day with an undefined local time, calendar coverage and 168-hour age ceiling.");
    }
    private static void Reject(string code,Action action)
    {try{action();}catch(MarketDataException e)when(e.Code==code){return;}throw new Exception("Expected "+code);}
}
