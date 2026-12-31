using System.Text.Json.Serialization;
using System.Text.Json;
using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CalendarBindingInput([property:JsonRequired]bool Applicable,[property:JsonRequired]ReferenceKey? Calendar);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SideCalendarPolicyInput([property:JsonRequired]string Implementation,
    [property:JsonRequired]CalendarBindingInput Delivery,[property:JsonRequired]CalendarBindingInput Observation,
    [property:JsonRequired]CalendarBindingInput Payment)
{
    [JsonIgnore]internal SideCalendarPolicy? Retained { get; init; }
}

public sealed record SideCalendarChoice(ReferenceKey Reference,string Code,DateOnly CoverageFrom,DateOnly CoverageTo,
        int WeekendMask,ImmutableArray<CalendarException> Exceptions,string DefinitionDigest,CalendarPublicationProof Publication);

internal static class SideCalendarPolicies
{
    internal static async Task<ImmutableArray<SideCalendarChoice>> Catalog(NpgsqlConnection connection,CancellationToken ct)
    {
        await using var command=ScheduleStore.Command(connection,"SELECT value::text FROM security.list_side_calendars() value");
        await using var reader=await command.ExecuteReaderAsync(ct);
        var choices=ImmutableArray.CreateBuilder<SideCalendarChoice>();
        while(await reader.ReadAsync(ct))
        {
            using var document=JsonDocument.Parse(reader.GetString(0));var row=document.RootElement;
            var key=row.GetProperty("reference");
            var calendar=Read(new(new(key.GetProperty("catalogId").GetGuid(),key.GetProperty("revisionId").GetGuid()),key.Text("code")),row);
            AsyncReadVisibility.Calendar(calendar.Key,calendar.Publication!);
            choices.Add(new(calendar.Key,calendar.Key.Code,calendar.From,calendar.To,calendar.WeekendMask,calendar.Exceptions,calendar.Digest,calendar.Publication!));
        }
        return choices.ToImmutable();
    }

    private static CalendarDefinition Read(ReferenceKey reference,JsonElement row)
    {
        var proof=row.GetProperty("publication");
        return new(reference,DateWorkspace.Date(row.Text("coverageFrom")),DateWorkspace.Date(row.Text("coverageTo")),row.GetProperty("weekendMask").GetInt32(),
            [..row.GetProperty("exceptions").EnumerateArray().Select(day=>new CalendarException(DateWorkspace.Date(day.Text("date")),day.GetProperty("open").GetBoolean()))],
            CalendarDefinition.Implementation,new(proof.GetProperty("CatalogId").GetGuid(),proof.GetProperty("EventOrder").GetInt32(),proof.GetProperty("KnownFrom").GetDateTimeOffset()));
    }
    internal static async Task RequirePublication(NpgsqlConnection connection,ReferenceKey reference,CalendarPublicationProof publication,CancellationToken ct)
    {
        // Calendar publication has its own historical visibility contract. Reuse
        // that native reader and retain the exact source selected by this read.
        await using var query=ScheduleStore.Command(connection,"SELECT security.read_side_calendar($1,$2,$3)::text",
            reference.Revision.CatalogId,reference.Revision.RevisionId,reference.Code);
        if(await query.ExecuteScalarAsync(ct) is not string text)throw new PreviewDeniedException();
        using var document=JsonDocument.Parse(text);
        if(Read(reference,document.RootElement).Publication!=publication)throw new PreviewDeniedException();
    }
    // The narrow exact reader captures a certified publication proof independently
    // of the pricing reference revision. General reference visibility is unchanged.
    internal static Task<PreviewData> Prepare(NpgsqlConnection connection,PreviewData data,IEnumerable<SideCalendarPolicyInput?> policies,CancellationToken ct)
    {
        var references=policies.Where(p=>p is not null&&p.Retained is null).SelectMany(p=>new[]{p!.Delivery,p.Observation,p.Payment})
            .Where(b=>b?.Calendar is not null).Select(b=>b.Calendar!.Value).Distinct().ToArray();
        return PrepareReferences(connection,data,references,ct);
    }
    internal static async Task<PreviewData> PrepareReferences(NpgsqlConnection connection,PreviewData data,IEnumerable<ReferenceKey> references,CancellationToken ct)
    {
        var resolved=data.CapturedCalendars.ToBuilder();
        foreach(var reference in references.Distinct())
        {
            resolved[reference]=await Exact(connection,reference,ct);
        }
        return data.WithCalendars(resolved.ToImmutable());
    }
    // Interactive and queued risk may both read one exact calendar. Only an
    // interactive user may list the catalogue.
    internal static async Task<CalendarDefinition> Exact(NpgsqlConnection connection,ReferenceKey reference,CancellationToken ct)
    {
        await using var query=ScheduleStore.Command(connection,"SELECT security.read_side_calendar($1,$2,$3)::text",
            reference.Revision.CatalogId,reference.Revision.RevisionId,reference.Code);
        if(await query.ExecuteScalarAsync(ct) is not string text)
            throw new MarketDataException("calendar_reference","An exact selected calendar is unavailable under this operation's authority and historical context.");
        using var document=JsonDocument.Parse(text);
        var calendar=Read(reference,document.RootElement);
        AsyncReadVisibility.Calendar(reference,calendar.Publication!);
        return calendar;
    }
    internal static IEnumerable<SideCalendarPolicyInput?> Inputs(SwapWriteRequest input)=>input.Scheduled is {} scheduled?
        [scheduled.First?.CalendarPolicy,scheduled.Second?.CalendarPolicy]:[input.Fixed?.CalendarPolicy,input.Floating?.CalendarPolicy,input.FirstFloating?.CalendarPolicy];
    internal static SideCalendarPolicy Resolve(PreviewData data,SideCalendarPolicyInput? input,string? sideLabel=null)
    {
        var prefix=string.IsNullOrWhiteSpace(sideLabel)?"":$"{sideLabel}: ";
        if(input is null)throw new MarketDataException("side_calendar_policy",$"{prefix}Select explicit versioned calendar bindings for this Side.");
        if(input.Retained is {} retained){RequireInput(input,retained);return retained;}
        CalendarBinding Binding(CalendarBindingInput value,string purpose)
        {
            if(value is null||value.Applicable!=(value.Calendar is not null))
                throw new MarketDataException("side_calendar_policy",$"{prefix}Select one exact {purpose} calendar when applicable, or mark {purpose} not applicable.");
            return value.Calendar is {} key?CalendarBinding.Owned(CalendarDefinitions.From(data,key)):CalendarBinding.NotApplicable();
        }
        return new(Binding(input.Delivery,"delivery"),Binding(input.Observation,"observation"),Binding(input.Payment,"payment"),input.Implementation);
    }
    private static void RequireInput(SideCalendarPolicyInput input,SideCalendarPolicy retained)
    {
        bool Matches(CalendarBindingInput supplied,CalendarBinding original)=>supplied is not null&&supplied.Applicable==original.Applicable&&supplied.Calendar==original.Calendar?.Key;
        if(input.Implementation!=SideCalendarPolicy.Implementation||!Matches(input.Delivery,retained.Delivery)||
            !Matches(input.Observation,retained.Observation)||!Matches(input.Payment,retained.Payment))
            throw new MarketDataException("side_calendar_conflict","Authoring terms must agree with the exact retained Side calendar policy.");
    }
    // Call only with an identity supplied by a verified, authorized retained
    // program/publication. Reconstruction never selects another publication proof.
    internal static SideCalendarPolicyInput FromRetained(string economicIdentity,SideCalendarPolicyInput? authored=null,RetainedCalendarPolicies? policies=null)=>
        FromRetained((policies??new()).Read(economicIdentity),authored);
    private static SideCalendarPolicyInput FromRetained(SideCalendarPolicy retained,SideCalendarPolicyInput? authored)
    {
        if(new[]{retained.Delivery,retained.Observation,retained.Payment}.Any(binding=>binding.Applicable&&binding.Calendar?.Publication is null))
            throw new MarketDataException("side_calendar_policy","The retained program requires the captured native calendar publication evidence.");
        if(authored is not null)RequireInput(authored,retained);
        CalendarBindingInput Input(CalendarBinding binding)=>new(binding.Applicable,binding.Calendar?.Key);
        return new(SideCalendarPolicy.Implementation,Input(retained.Delivery),Input(retained.Observation),Input(retained.Payment)){Retained=retained};
    }
    internal static SwapWriteRequest Retain(SwapWriteRequest input,Func<int,string> identity,RetainedCalendarPolicies? policies=null)
    {
        var read=policies??new();
        return Retain(input,slot=>read.Read(identity(slot)),identity);
    }
    // A retained instrument's sides already hold the policies their identities state.
    internal static SwapWriteRequest Retain(SwapWriteRequest input,SidedInstrument retained)=>
        Retain(input,slot=>retained.Sides[slot].Side.CalendarPolicy,slot=>retained.Sides[slot].Side.EconomicIdentity.Canonical);
    private static SwapWriteRequest Retain(SwapWriteRequest input,Func<int,SideCalendarPolicy> policy,Func<int,string> identity)
    {
        SideCalendarPolicyInput Policy(int slot,SideCalendarPolicyInput? authored)=>FromRetained(policy(slot),authored);
        if(input.Scheduled is {} scheduled)return input with{Scheduled=scheduled with
        {
            First=scheduled.First with{CalendarPolicy=Policy(0,scheduled.First.CalendarPolicy),RetainedPowerQuantity=ScheduledPowerParameters.FromRetained(identity(0))},
            Second=scheduled.Second with{CalendarPolicy=Policy(1,scheduled.Second.CalendarPolicy),RetainedPowerQuantity=ScheduledPowerParameters.FromRetained(identity(1))}
        }};
        return input with
        {
            Fixed=input.Fixed is {} fixedSide?fixedSide with{CalendarPolicy=Policy(0,fixedSide.CalendarPolicy)}:null,
            FirstFloating=input.FirstFloating is {} first?first with{CalendarPolicy=Policy(0,first.CalendarPolicy)}:null,
            Floating=input.Floating is {} second?second with{CalendarPolicy=Policy(1,second.CalendarPolicy)}:null
        };
    }

}
