using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageRatchetInput([property:JsonRequired]string Lower,[property:JsonRequired]string Upper,
    [property:JsonRequired]string MaximumDailyInjection,[property:JsonRequired]string MaximumDailyWithdrawal);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageTermsInput([property:JsonRequired]Guid DefinitionRevisionId,[property:JsonRequired]Guid ReferenceCatalogId,
    [property:JsonRequired]Guid ReferenceRevisionId,[property:JsonRequired]string Quantity,[property:JsonRequired]string InjectionCurve,[property:JsonRequired]string WithdrawalCurve,
    [property:JsonRequired]string MinimumInventory,[property:JsonRequired]string MaximumInventory,[property:JsonRequired]ImmutableArray<GasStorageRatchetInput> Ratchets,
    [property:JsonRequired]string InjectionFuel,[property:JsonRequired]string WithdrawalFuel,[property:JsonRequired]string RatchetBasis,[property:JsonRequired]string FlowPolicy,
    [property:JsonRequired]string FuelBasis,[property:JsonRequired]string OpeningInventory,[property:JsonRequired]string TerminalMinimum,[property:JsonRequired]string TerminalMaximum,
    [property:JsonRequired]string InjectionCharge,[property:JsonRequired]string WithdrawalCharge,[property:JsonRequired]string MonthlyCapacityCharge,
    [property:JsonRequired]string TermFrom,[property:JsonRequired]string TermTo,[property:JsonRequired]string Clock,[property:JsonRequired]int DayStartMinute,
    [property:JsonRequired]PpaPaymentInput PaymentRule,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]Guid? FacilityProfileId=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageBookRequest([property:JsonRequired]FuturesReadRequest Context,[property:JsonRequired]Guid OperationId,[property:JsonRequired]Guid BookId,
    [property:JsonRequired]Guid LegalEntityId,[property:JsonRequired]int LegalEntityRevision,[property:JsonRequired]Guid CounterpartyId,[property:JsonRequired]int CounterpartyRevision,
    [property:JsonRequired]string Reason,[property:JsonRequired]GasStorageTermsInput Terms);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageStatusRequest([property:JsonRequired]Guid OperationId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageReadRequest([property:JsonRequired]FuturesReadRequest Context,[property:JsonRequired]Guid TradeId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageStatementRequest([property:JsonRequired]FuturesReadRequest Context,[property:JsonRequired]Guid TradeId,
    [property:JsonRequired]GasStorageStatementInput Statement);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageStatementInput([property:JsonRequired]string Convention,[property:JsonRequired]Guid InstrumentId,
    [property:JsonRequired]Guid PlanId,[property:JsonRequired]string Quantity,[property:JsonRequired]string Currency,
    [property:JsonRequired]string Opening,[property:JsonRequired]ImmutableArray<GasStorageStatementDayInput> Days);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageStatementDayInput([property:JsonRequired]string GasDay,[property:JsonRequired]string Injection,
    [property:JsonRequired]string Withdrawal,[property:JsonRequired]string Closing,[property:JsonRequired]string? InjectionPrice,
    [property:JsonRequired]string? WithdrawalPrice,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]ImmutableArray<Guid>? FacilityAllocationPlanIds=null);

internal sealed record GasStorageStatementDay(string GasDay,string Opening,string Injection,string Withdrawal,string InjectionFuel,
    string WithdrawalFuel,string CalculatedClosing,string ReportedClosing,string ClosingVariance,string PlanVariance,ImmutableArray<string> Exceptions);
internal sealed record GasStorageStatementPayment(string From,string ThroughExclusive,string PaymentAt,bool Complete,string InjectionCharge,
    string WithdrawalCharge,string Capacity,string Charges,string? Commodity,string? Net);
internal sealed record GasStorageReconciliation(string OpeningVariance,ImmutableArray<GasStorageStatementDay> Days,
    ImmutableArray<GasStorageStatementPayment> Payments);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStoragePlanDayInput([property:JsonRequired]string GasDay,[property:JsonRequired]string Injection,[property:JsonRequired]string Withdrawal);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStoragePlanSourceInput([property:JsonRequired]string Kind,[property:JsonRequired]string? InventoryStep);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStoragePlanRequest([property:JsonRequired]FuturesReadRequest Context,[property:JsonRequired]Guid OperationId,[property:JsonRequired]Guid TradeId,
    [property:JsonRequired]int ExpectedRevision,[property:JsonRequired]string Reason,[property:JsonRequired]GasStoragePlanSourceInput Source,
    [property:JsonRequired]ImmutableArray<GasStoragePlanDayInput> Days,
    string? Convention=null,Guid? ActualsId=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageProposeRequest([property:JsonRequired]FuturesReadRequest Context,[property:JsonRequired]Guid TradeId,[property:JsonRequired]string InventoryStep);
public sealed record GasStorageReceipt(Guid OperationId,Guid TradeId,int Revision,Guid InstrumentId,bool Changed);
public sealed record GasStoragePlanReceipt(Guid OperationId,Guid TradeId,Guid PlanId,int Revision,bool Changed,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]int? ActualRevision=null);
public sealed record GasStoragePreparedDay(string GasDay,string StartsAt,string EndsAt,string PaymentAt,Guid InjectionContractId,Guid WithdrawalContractId);
public sealed record GasStoragePrepared(Guid InstrumentId,ImmutableArray<GasStoragePreparedDay> Days);
internal sealed record GasStorageCompiled(GasStoragePrepared Prepared,GasStorageContract Contract);

// Booking resolves the contract's reference terms once, expands its gas days with their curve contracts and payment
// instants, and hands both to the native operation. A plan is admitted by the managed entitlement before it is retained.
public sealed partial class GasStorageStore(PreviewDatabase database)
{
    public const string Convention="gas_storage_trade_v1",PlanConvention="gas_storage_plan_v1",
        InTermPlanConvention="gas_storage_in_term_plan_v1",
        AllInStatementConvention="gas_storage_all_in_statement_v1",
        VolumeStatementConvention="gas_storage_volume_statement_v1",
        BundledSettlementConvention="gas_storage_monthly_exact_v1",
        ServiceFeeSettlementConvention="gas_storage_monthly_service_fees_v1";
    internal static bool IsSupportedStatementConvention(string? convention)=>
        convention is AllInStatementConvention or VolumeStatementConvention;
    internal static bool IsSupportedSettlementConvention(string? convention)=>
        convention is BundledSettlementConvention or ServiceFeeSettlementConvention;
    internal static string ExpectedSettlementConvention(string statementConvention)=>statementConvention switch{
        VolumeStatementConvention=>ServiceFeeSettlementConvention,
        AllInStatementConvention=>BundledSettlementConvention,
        _=>throw StatementError()};
    private static readonly string[] PlanSearches=[GasStoragePlanProposals.Implementation,GasStoragePlanProposals.RangeImplementation];
    private Guid Catalog=>database.Manifest.CatalogId;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static MarketDataException Invalid(string message)=>new("gas_storage_terms",message);
    // One sentence a trader can act on for each native refusal; an unlisted code keeps the general wording.
    internal static string Refusal(string code)=>code switch{
        "gas_storage_denied"=>"This account lacks authority for the selected storage operation.",
        "gas_storage_actuals_stale"=>"Refresh the statement and its plan. Reconcile any superseded facility allocations and retain all previously reported days.",
        "gas_storage_settlement_stale"=>"Refresh the monthly posting and confirm its current revision.",
        "gas_storage_statement"=>"Supply the exact booked gas days, completed in order, with nonnegative measured flows.",
        "gas_storage_settlement_balance"=>"Resolve the opening, inventory, fuel, flow or terminal exceptions through the selected month.",
        "gas_storage_settlement_convention"=>"Match the monthly settlement basis to the statement: volumetric lease statements use monthly service fees and bundled statements use monthly bundled settlement.",
        "gas_storage_settlement_incomplete"=>"Complete the selected contract month and supply prices for all active flows.",
        "gas_storage_settlement_value"=>"Review the exact signed amount for this month and currency before posting.",
        "gas_storage_request_conflict"=>"This request identity was already used for a different command. Recover its outcome or send a new request.",
        "gas_storage_policy"=>"Select the supported ratchet, flow and fuel policy versions.",
        "gas_storage_terms"=>"Supply a coherent inventory range, opening and terminal inventory inside it, fuel fractions below one, nonnegative charges and two outright curves priced in the contract's quantity.",
        "gas_storage_ratchets"=>"Ratchet bands must cover the contracted inventory range in order, with no gap or overlap and nonnegative daily limits.",
        "gas_storage_day"=>"The term must start after the booking instant and its gas days must be whole and contiguous.",
        "gas_storage_contract"=>"Each gas day needs exactly one contract delivering it on the injection curve and on the withdrawal curve.",
        "gas_storage_source"=>"The selected market definition or reference revision is not available to this account.",
        "gas_storage_book"=>"Select a book that existed at the booking instant.",
        "gas_storage_unavailable"=>"The storage contract is not available under the selected context.",
        "gas_storage_plan"=>"A plan states every gas day of the term once, in order, flowing one way each day.",
        "gas_storage_plan_stale"=>"The plan changed since it was read. Reload it and record again.",
        "gas_storage_plan_time"=>"A plan cannot take effect before the one it replaces.",
        "gas_storage_started"=>"The term has started: pre-term plan and draft operations require a forward term; record an in-term plan revision against reconciled actuals.",
        "gas_storage_actuals_missing"=>"Record complete operator actuals covering every completed gas day before valuing or revising a started storage contract.",
        "gas_storage_actuals_breach"=>"Resolve the opening, inventory, fuel, flow or ratchet exceptions in recorded operator actuals before valuing or revising a started storage contract.",
        "gas_storage_in_term_plan_breach"=>"The active plan's flow on the current gas day is not admissible from actual closing inventory, or a completed day differs from recorded actuals.",
        "gas_storage_matured"=>"The storage term has completed with no remaining forward gas days to value or optimize.",
        "gas_storage_facility"=>"Select an available storage facility profile and retain its quantity, clock, pricing points and inventory bounds.",
        "gas_storage_facility_activity"=>"Select a visible physical storage facility movement recorded at or before the effective instant.",
        "gas_storage_facility_activity_stale"=>"The physical storage facility movement has been revised. Reload the latest activity revision before allocating.",
        "gas_storage_facility_alloc_stale"=>"The facility allocation plan changed since it was read. Reload the activity allocations and confirm the expected revision.",
        "gas_storage_facility_link"=>"Only commercial storage contracts explicitly linked to this physical storage facility can receive allocations from its activity.",
        "gas_storage_facility_unit"=>"The commercial storage contract quantity unit and reference revision must match the physical storage facility.",
        "gas_storage_facility_window"=>"The physical storage movement window must fall entirely within the selected commercial contract gas day.",
        "gas_storage_facility_conservation"=>"Total allocated commercial storage quantities cannot exceed the measured physical facility movement.",
        "gas_storage_facility_adoption"=>"Cited facility allocation plans must be current for this contract gas day and sum exactly to the reported statement flow.",
        "gas_storage_facility_reconciliation_required"=>"The underlying physical facility movement was revised after allocation. Reconcile and re-record the facility allocation before adopting it into statements.",
        "gas_storage_owned_policy"=>"Confirm the current title or dispatch policy on the selected account and a loss policy for any fuel.",
        "gas_storage_owned_evidence"=>"Storage title and fuel evidence cannot be revised or consumed separately. Reconcile the transfer against the statement.",
        "gas_storage_owned_account"=>"Select an active owned-inventory Gas Owned Holdings account matching this contract's book, legal entity, quantity unit, currency and reference revision.",
        "gas_storage_owned_idle_day"=>"An idle gas day with zero injection and zero withdrawal cannot create or consume Owned Gas Holdings stock.",
        "gas_storage_owned_lot"=>"Select an available working-gas lot in the target Owned Gas Holdings account to consume for this withdrawal.",
        "gas_storage_owned_stock_capacity"=>"The selected working-gas lot does not have enough unreserved stock to cover the gross withdrawal draw (delivered gas plus in-kind withdrawal fuel).",
        "gas_storage_owned_already_transferred"=>"This gas day was already transferred to Owned Gas Holdings. Accepted title and consumptions are immutable; record any offsetting inventory adjustment separately rather than revising the storage title evidence directly.",
        "gas_storage_extrinsic_policy"=>"Select a supported stochastic storage valuation model and supply its complete typed parameters explicitly.",
        "gas_storage_extrinsic_marks"=>"Record monthly curve volatility marks (and cross-curve correlations when curves differ) for every month in the storage term.",
        "gas_storage_extrinsic_price"=>"Log-normal stochastic storage models require strictly positive forward prices on every gas day.",
        "gas_storage_extrinsic_correlation"=>"Supply a complete, valid, positive semi-definite inter-month correlation matrix for the contract term.",
        "gas_storage_extrinsic_numeric"=>"The stochastic storage model exceeded its exact numerical range for the selected volatility and horizon.",
        "gas_storage_policy_stale"=>"The valuation policy changed since it was read. Reload the contract and record again.",
        "gas_storage_policy_time"=>"A valuation policy cannot take effect before the revision it replaces.",
        "gas_storage_infeasible"=>"No admissible daily flow path satisfies the contracted ratchets, fuel, inventory bounds and terminal range.",
        "gas_storage_step"=>"Choose a positive inventory step compatible with the contract's opening, capacity, ratchets and in-kind fuel.",
        "gas_storage_work"=>"The requested inventory step or path count exceeds the storage valuation work budget.",
        "gas_storage_input"=>"Supply the complete gas storage command with a clear reason.",
        _=>"Supply the complete, exact gas storage command."};
    private static void Context(FuturesReadRequest context)
    {
        if(context is null||context.SnapshotId==Guid.Empty||context.Convention!=Convention||context.KnowledgeMode!="current"||context.ContextId is not null)
            throw new MarketDataException("historical_read_only","Select the working financial snapshot under the gas storage convention.");
    }
    private static string Command(GasStorageBookRequest r)=>JsonSerializer.Serialize(new{r.OperationId,convention=Convention,r.BookId,r.LegalEntityId,r.LegalEntityRevision,
        r.CounterpartyId,r.CounterpartyRevision,r.Reason,r.Terms},Json);
    private static string Command(GasStoragePlanRequest r)
    {
        var convention=string.IsNullOrEmpty(r.Convention)?PlanConvention:r.Convention;
        if(convention==PlanConvention)
        {
            if(r.ActualsId is not null)throw new MarketDataException("gas_storage_input","Pre-term plans do not carry an actualsId; select gas_storage_in_term_plan_v1 for started terms.");
            return JsonSerializer.Serialize(new{r.OperationId,convention=PlanConvention,r.TradeId,r.ExpectedRevision,r.Reason,r.Source,r.Days},Json);
        }
        if(convention==InTermPlanConvention)
            return JsonSerializer.Serialize(new{r.OperationId,convention=InTermPlanConvention,r.TradeId,r.ExpectedRevision,r.Reason,r.Source,r.Days,actualsId=r.ActualsId},Json);
        throw new MarketDataException("gas_storage_input","Select a supported gas storage plan convention explicitly.");
    }
    private static ExactDecimal Number(string text)
    {try{return ExactDecimal.Parse(text);}catch(Exception e)when(e is FormatException or OverflowException or ArgumentException or MarketDataException){throw Invalid("Supply exact decimal terms.");}}
    private static string Day(DateOnly day)=>day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private static string Instant(DateTimeOffset at)=>at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",CultureInfo.InvariantCulture);

    public GasStoragePrepared Prepare(PreviewData data,InputFrame frame,GasStorageBookRequest request)
    {
        Context(request.Context);
        if(request.OperationId==Guid.Empty||request.BookId==Guid.Empty)throw Invalid("Supply the complete storage contract command.");
        // Booking retains the daily terms; the native facility membership owns
        // its exact price adjustments. This preparation performs no valuation.
        return Compile(data,frame,request.Terms,OperationIdentity.For("gas_storage_instrument_v1",request.OperationId),default,default).Prepared;
    }
    internal static GasStorageCompiled Compile(PreviewData data,InputFrame frame,GasStorageTermsInput t,Guid instrument,
        ExactDecimal injectionAdjustment,ExactDecimal withdrawalAdjustment)
    {
        if(t?.PaymentRule is null||t.Ratchets.IsDefaultOrEmpty||t.Ratchets.Any(b=>b is null))throw Invalid("Supply the complete storage terms.");
        if(t.DefinitionRevisionId!=data.DefinitionRevision.RevisionId||new ReferenceRevision(t.ReferenceCatalogId,t.ReferenceRevisionId)!=data.ReferenceRevision)
            throw Invalid("Book against the selected snapshot's exact market definition and reference revision.");
        var from=DateWorkspace.Date(t.TermFrom);var to=DateWorkspace.Date(t.TermTo);
        if(from>=to||to.DayNumber-from.DayNumber>GasStoragePlans.MaximumDays)throw Invalid("The term must end after it starts and stay within the supported length.");
        var unit=new ReferenceKey(data.ReferenceRevision,t.Quantity);
        Quantity Amount(string text)=>new(Number(text),unit);
        // The same terms the native operation retains must already form a valid managed entitlement, quote and payment rule.
        var entitlement=new GasStorageEntitlement(data.DefinitionRevision,"contract",unit,Amount(t.MinimumInventory),Amount(t.MaximumInventory),
            [..t.Ratchets.Select(b=>new GasStorageRatchet(Amount(b.Lower),Amount(b.Upper),Amount(b.MaximumDailyInjection),Amount(b.MaximumDailyWithdrawal)))],
            Number(t.InjectionFuel),Number(t.WithdrawalFuel),t.RatchetBasis,t.FlowPolicy,t.FuelBasis);
        GasStoragePlans.ValidateEntitlement(entitlement);
        QuoteSpecification Quote(string curve)
        {
            var definitions=data.DefinitionRows("curves","code",curve).ToArray();
            return definitions.Length==1&&data.QuoteRows(definitions[0].Text("quote_code")).ToArray() is [var quote]?quote:throw Invalid("Select one exact injection curve and one exact withdrawal curve.");
        }
        var quote=Quote(t.InjectionCurve);
        if(Quote(t.WithdrawalCurve)!=quote||quote.Quantity!=unit)throw Invalid("Both curves must be priced under one quote in the contract's quantity.");
        UnitPrice Charge(string text)
        {
            var amount=Number(text);
            if(amount.CompareTo(default)<0)throw Invalid("Storage charges must be nonnegative.");
            return new(amount,quote);
        }
        var charges=new GasStorageCharges(Charge(t.InjectionCharge),Charge(t.WithdrawalCharge),Charge(t.MonthlyCapacityCharge));
        var payment=ReferenceLookups.OperatingPayment(t.PaymentRule);
        var clock=new GasDayClock(new(data.ReferenceRevision,t.Clock),ReferenceLookups.GasClockRules(data,t.Clock),t.DayStartMinute);
        ImmutableArray<MarketContract> Contracts(string curve)=>
            [..data.Requests(frame,curve).Select(r=>data.ContractRows(r.Contract.Id).ToArray() is [var contract]?contract:throw Invalid("Every curve contract needs one exact definition."))];
        var injection=Contracts(t.InjectionCurve);var withdrawal=Contracts(t.WithdrawalCurve);
        Guid Delivering(ImmutableArray<MarketContract> contracts,DateOnly day)=>contracts.Where(c=>c.DeliveryFrom<=day&&day<c.DeliveryTo).ToArray() is [var one]?one.Key.Id:
            throw new MarketDataException("gas_storage_contract","Each gas day needs exactly one contract delivering it on the injection curve and on the withdrawal curve.");
        var days=ImmutableArray.CreateBuilder<GasStoragePreparedDay>();
        var contractDays=ImmutableArray.CreateBuilder<GasStorageContractDay>();
        for(var day=from;day<to;day=day.AddDays(1))
        {
            var month=new DateOnly(day.Year,day.Month,1);
            var start=clock.Boundary(day);var end=clock.Boundary(day.AddDays(1));
            var injectionContract=Delivering(injection,day);var withdrawalContract=Delivering(withdrawal,day);
            days.Add(new(Day(day),Instant(start),Instant(end),Instant(GasStorageInstrument.PaymentAt(payment,month,month.AddMonths(1))),
                injectionContract,withdrawalContract));
            contractDays.Add(new(new(start,end,day,t.DayStartMinute/60,t.DayStartMinute%60,1),month,month.AddMonths(1),
                new(new(data.DefinitionRevision,t.InjectionCurve),new(data.DefinitionRevision,injectionContract)),
                new(new(data.DefinitionRevision,t.WithdrawalCurve),new(data.DefinitionRevision,withdrawalContract)),injectionAdjustment,withdrawalAdjustment));
        }
        var schedule=contractDays.ToImmutable();
        return new(new(instrument,days.ToImmutable()),new(entitlement,new(schedule[0].GasDay.Start,ExactQuantity.FromQuantity(Amount(t.OpeningInventory))),
            new(Amount(t.TerminalMinimum),Amount(t.TerminalMaximum)),quote,payment,charges,schedule));
    }
    public Task<GasStorageReceipt?> Replay(NpgsqlConnection c,GasStorageBookRequest request,CancellationToken ct)=>
        Receipt<GasStorageReceipt>(c,"SELECT security.gas_storage_request_replay($1,$2::jsonb)::text",ct,Catalog,Command(request));
    public Task<JsonElement?> Status(NpgsqlConnection c,GasStorageStatusRequest request,CancellationToken ct)=>
        Receipt<JsonElement?>(c,"SELECT security.gas_storage_request_status($1,$2)::text",ct,Catalog,request.OperationId);
    public async Task<GasStorageReceipt> Save(NpgsqlConnection c,InputFrame frame,GasStorageBookRequest request,GasStoragePrepared prepared,CancellationToken ct)=>
        await Receipt<GasStorageReceipt>(c,"SELECT security.book_gas_storage($1,$2::jsonb,$3::jsonb,$4)::text",ct,Catalog,Command(request),JsonSerializer.Serialize(prepared,Json),frame.At)
            ??throw Invalid("The booking returned no outcome.");
    private static async Task<T?> Receipt<T>(NpgsqlConnection c,string sql,CancellationToken ct,params object[] values)
    {await using var query=ScheduleStore.Command(c,sql,values);return await query.ExecuteScalarAsync(ct) is string text?JsonSerializer.Deserialize<T>(text,Json):default;}

    private async Task<GasStoragePosition> Position(NpgsqlConnection c,Guid trade,CancellationToken ct)=>
        await GasStoragePositions.Read(c,database.Manifest,[],[],ct,trades:[trade]) is [var position]?position:
            throw new MarketDataException("gas_storage_unavailable","The storage contract is not available under the selected context.");
    private static readonly AmountFormat SixPlaces=new(6,CashTieRule.ToEven,false,true);
    private static string Shown(ExactQuantity value)=>value.ToQuantity(SixPlaces).Amount.ToString();
    // What a plan does to the contract day by day: the band each day opens in, its limits, and inventory before and after.
    private static object Path(GasStorageContract contract,GasStoragePlanResult plan)=>plan.Days.Select(d=>
    {
        var band=contract.Entitlement.Ratchets[d.Band];
        // Inventory with fuel in kind can be a fraction no decimal ends: the exact value is returned beside a decimal to read and draw.
        return new{gasDay=Day(d.Day.GasDay.OperatingDate),injection=d.Day.Injection.Amount.ToString(),withdrawal=d.Day.Withdrawal.Amount.ToString(),band=d.Band,
            maximumDailyInjection=band.MaximumDailyInjection.Amount.ToString(),maximumDailyWithdrawal=band.MaximumDailyWithdrawal.Amount.ToString(),
            opening=Shown(d.Opening),closing=Shown(d.Closing),injectionFuel=Shown(d.InjectionFuel),withdrawalFuel=Shown(d.WithdrawalFuel),
            openingExact=d.Opening.ToExactString(),closingExact=d.Closing.ToExactString()};
    }).ToArray();

    private static MarketDataException StatementError()=>new("gas_storage_statement",
        "Select the exact instrument, plan and units. Supply an ordered statement from the first gas day through a completed day, with nonnegative flows and prices only for active flows.");

    // Statement prices are explicitly all-in at the contract point for bundled statements,
    // and forbidden for volumetric lease statements (which settle service fees only).
    internal static GasStorageReconciliation Reconcile(GasStorageContract contract,GasStoragePlanResult plan,DateTimeOffset at,
        string opening,ImmutableArray<GasStorageStatementDayInput> rows,string convention=AllInStatementConvention)
    {
        if(!IsSupportedStatementConvention(convention)||rows.IsDefaultOrEmpty||rows.Length>contract.Days.Length||plan.Days.Length!=contract.Days.Length)
            throw StatementError();
        var isVolumeOnly=convention==VolumeStatementConvention;
        var unit=contract.Entitlement.Quantity;
        var minus=ExactDecimal.Parse("-1");
        ExactQuantity Q(string text)=>ExactQuantity.FromQuantity(new(Number(text),unit));
        string Difference(ExactQuantity a,ExactQuantity b)=>a.Add(b.Scale(minus)).ToExactString();
        var inventory=Q(opening);
        var openingVariance=Difference(inventory,contract.Opening.Inventory);
        var days=ImmutableArray.CreateBuilder<GasStorageStatementDay>();
        var payments=ImmutableArray.CreateBuilder<GasStorageStatementPayment>();
        var zero=ExactMoney.Parse("0",contract.Quote.Currency);
        ExactMoney? Amount(Quantity volume,string? price)
        {
            if(isVolumeOnly)return price is null?zero:throw StatementError();
            if(volume.Amount.CompareTo(default)==0)return price is null?zero:throw StatementError();
            return price is null?null:ExactQuantity.FromQuantity(volume).Times(new UnitPrice(Number(price),contract.Quote));
        }
        var capacityDays=GasStorageInstrument.CapacityDays(contract.Days).Select(d=>d.GasDay).ToHashSet();
        var charges=contract.Charges;
        var injection=zero;var withdrawal=zero;var capacity=zero;ExactMoney? commodity=zero;
        for(var i=0;i<rows.Length;i++)
        {
            var term=contract.Days[i];var row=rows[i];
            if(row is null||row.GasDay!=Day(term.GasDay.OperatingDate)||term.GasDay.End>at)throw StatementError();
            var flow=new GasStorageDay(term.GasDay,new(Number(row.Injection),unit),new(Number(row.Withdrawal),unit));
            var reported=Q(row.Closing);
            var observed=GasStoragePlans.Observe(contract.Entitlement,inventory,flow,reported,
                i==contract.Days.Length-1?contract.Terminal:null);
            days.Add(new(row.GasDay,inventory.ToExactString(),flow.Injection.Amount.ToString(),flow.Withdrawal.Amount.ToString(),
                observed.InjectionFuel.ToExactString(),observed.WithdrawalFuel.ToExactString(),observed.Closing.ToExactString(),
                reported.ToExactString(),Difference(reported,observed.Closing),Difference(reported,plan.Days[i].Closing),observed.Exceptions));
            inventory=reported;

            if(capacityDays.Contains(term.GasDay))
                capacity=ExactQuantity.FromQuantity(contract.Entitlement.MaximumInventory).Times(charges.MonthlyCapacity).Scale(minus);
            injection=injection.Subtract(ExactQuantity.FromQuantity(flow.Injection).Times(charges.Injection));
            withdrawal=withdrawal.Subtract(ExactQuantity.FromQuantity(flow.Withdrawal).Times(charges.Withdrawal));
            var buy=Amount(flow.Injection,row.InjectionPrice);var sell=Amount(flow.Withdrawal,row.WithdrawalPrice);
            commodity=isVolumeOnly?zero:buy is null||sell is null?null:commodity?.Add(sell).Subtract(buy);
            var complete=i+1==contract.Days.Length||contract.Days[i+1].PaymentFrom!=term.PaymentFrom;
            if(!complete&&i+1!=rows.Length)continue;
            var fees=injection.Add(withdrawal).Add(capacity);
            var payment=GasStorageInstrument.PaymentAt(contract.Payment,term.PaymentFrom,term.PaymentTo);
            var net=isVolumeOnly?fees:commodity?.Add(fees);
            payments.Add(new(Day(term.PaymentFrom),Day(term.PaymentTo),Instant(payment),complete,injection.ToExactString(),
                withdrawal.ToExactString(),capacity.ToExactString(),fees.ToExactString(),commodity?.ToExactString(),net?.ToExactString()));
            injection=withdrawal=capacity=zero;commodity=zero;
        }
        return new(openingVariance,days.ToImmutable(),payments.ToImmutable());
    }

    // This is an authorized comparison against a pinned plan. No valuation or
    // live curve is required to reconcile a completed day against a statement.
    public async Task<object> Statement(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageStatementRequest request,CancellationToken ct)
    {
        var position=await Position(c,request.TradeId,ct);
        data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
        var statement=request.Statement;
        var formats=(await DealAmountFormats.All(c,Catalog,ct)).GetValueOrDefault(request.TradeId);
        var moneyFormat=new AmountFormat(DealAmountFormats.Resolve(formats,"trade").Money,CashTieRule.ToEven,true,true);
        var reconciliation=FormatReconciliation(CompareStatement(data,frame,position,statement),position.Currency,moneyFormat);
        return new{request.TradeId,statement.InstrumentId,statement.PlanId,statement.Convention,statement.Quantity,statement.Currency,
            frame.ContextId,asOf=Instant(frame.At),preview=true,reconciliation};
    }

    // The booked contract as the blotter lists it, with its ratchets and gas days and, when a plan is in force,
    // that plan's inventory path: valued, or with the reason it cannot be.
    public async Task<object> Read(NpgsqlConnection c,PreviewData data,InputFrame frame,Guid trade,CancellationToken ct)
    {
        var position=await Position(c,trade,ct);
        data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
        var policies=await GasStorageExtrinsicStore.ReadActivePolicies(c,Catalog,[position.Binding],ct);
        policies.TryGetValue(position.Binding,out var activePolicy);
        var actualsHeads=await GasStoragePortfolio.ReadActualsHeads(c,Catalog,[position.Binding],ct);
        actualsHeads.TryGetValue(position.Binding,out var actualsHead);
        var run=new GasStorageBlotter.ContractRun(c,database,frame,[position]);
        await foreach(var unit in run.Units(ct))
        {
            object? path=null;string? planRefusal=null;object? inTerm=null;bool hasForwardDays=false;
            try
            {
                var contract=GasStoragePortfolio.Contract(data,position);
                GasStorageRemainingTermResult? slice=null;
                if(contract.Opening.At<=frame.At)
                {
                    try
                    {
                        slice=GasStoragePortfolio.SliceForValuation(contract,position,frame.At,actualsHead);
                        inTerm=new{started=true,matured=slice.Matured,hasForwardDays=slice.HasForwardDays,
                            completedDayCount=slice.CompletedDayCount,inProgressDayCount=slice.InProgressDayCount,
                            firstForwardGasDay=slice.RemainingDays.IsEmpty?null:Day(slice.RemainingDays[0].GasDay.OperatingDate),
                            reconciledOpeningInventory=Shown(slice.RemainingOpening.Inventory),
                            reconciledOpeningInventoryExact=slice.RemainingOpening.Inventory.ToExactString(),
                            actualsId=slice.AppliedActuals?.Id,actualsRevision=slice.AppliedActuals?.Revision,
                            planConvention=InTermPlanConvention,refusal=slice.Matured?"gas_storage_matured":(string?)null};
                    }
                    catch(MarketDataException error)when(GasStoragePortfolio.Unpriced(error))
                    {
                        inTerm=new{started=true,matured=false,hasForwardDays=false,
                            completedDayCount=contract.Days.Count(d=>d.GasDay.End<=frame.At),
                            inProgressDayCount=contract.Days.Count(d=>d.GasDay.Start<=frame.At&&frame.At<d.GasDay.End),
                            firstForwardGasDay=(string?)null,reconciledOpeningInventory=(string?)null,reconciledOpeningInventoryExact=(string?)null,
                            actualsId=actualsHead?.ActualsId,actualsRevision=actualsHead?.Revision,
                            planConvention=InTermPlanConvention,refusal=error.Code};
                        planRefusal=error.Code;
                    }
                }
                // An active option can reoptimize future flows even if the fixed path is no longer feasible.
                hasForwardDays=contract.Opening.At>frame.At||slice is {HasForwardDays:true};
                if(position.Planned&&planRefusal is null)
                    try
                    {
                        if(slice is {Started:true})
                        {
                            var activePlan=GasStoragePortfolio.Plan(contract,position.Plan.GetProperty("flows").EnumerateArray().Select(f=>(f[0].GetString()!,f[1].GetString()!)));
                            var remainingEvaluated=slice.HasForwardDays?GasStoragePlans.Evaluate(contract.Entitlement,slice.RemainingOpening,contract.Terminal,slice.RemainingPlan!.Value,GasStoragePlans.Implementation):null;
                            path=Path(contract,StitchInTermPlan(contract,slice,activePlan,remainingEvaluated));
                        }
                        else
                        {
                            path=Path(contract,GasStoragePortfolio.Instrument(data,position).Plan);
                        }
                    }
                    catch(MarketDataException error)when(GasStoragePortfolio.Unpriced(error)||error.Code=="gas_storage_market_context"){planRefusal=error.Code;}
            }
            catch(MarketDataException error)when(GasStoragePortfolio.Unpriced(error)||error.Code=="gas_storage_market_context"){planRefusal=error.Code;}
            object? extrinsicValuation=null;string? extrinsicRefusal=null;
            if(hasForwardDays&&activePolicy is {IsExtrinsic:true})
                try
                {
                    extrinsicValuation=await new GasStorageExtrinsicStore(database).TryReadActiveExtrinsicView(c,data,frame,position,activePolicy,ct);
                }
                catch(MarketDataException error)when(GasStoragePortfolio.Unpriced(error)||error.Code=="gas_storage_market_context"){extrinsicRefusal=error.Code;}
            return new{position=unit[0],terms=position.Terms,ratchets=position.Ratchets,days=position.Days,
                plan=position.Planned?position.Plan:(JsonElement?)null,path,planRefusal,planSearches=PlanSearches,inTerm,
                valuationPolicy=activePolicy?.ToView(),extrinsicValuation,extrinsicRefusal,
                extrinsicModels=GasStorageExtrinsicStore.ModelDescriptors()};
        }
        throw new MarketDataException("gas_storage_unavailable","The storage contract is not available under the selected context.");
    }
    // A plan is admitted by the contract's entitlement before it is recorded; an inadmissible plan records nothing.
    public async Task<GasStoragePlanReceipt?> PreparePlan(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStoragePlanRequest request,CancellationToken ct)
    {
        Context(request.Context);
        if(request.OperationId==Guid.Empty||request.TradeId==Guid.Empty||request.Source is null||request.Days.IsDefaultOrEmpty)throw Invalid("Supply the complete plan command.");
        var commandJson=Command(request);
        if(await Receipt<GasStoragePlanReceipt>(c,"SELECT security.gas_storage_request_replay($1,$2::jsonb)::text",ct,Catalog,commandJson) is {} replayed)return replayed;
        var position=await Position(c,request.TradeId,ct);
        data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
        var contract=GasStoragePortfolio.Contract(data,position);
        if(request.Days.Length!=contract.Days.Length||request.Days.Where((d,i)=>d?.Injection is null||d.Withdrawal is null||d.GasDay!=Day(contract.Days[i].GasDay.OperatingDate)).Any())
            throw new MarketDataException("gas_storage_plan","A plan states every gas day of the term once, in order.");
        var plan=GasStoragePortfolio.Plan(contract,request.Days.Select(d=>(d.Injection,d.Withdrawal)));
        var convention=string.IsNullOrEmpty(request.Convention)?PlanConvention:request.Convention;
        if(convention==PlanConvention)
        {
            if(contract.Opening.At<=frame.At)throw new MarketDataException("gas_storage_started",Refusal("gas_storage_started"));
            GasStoragePlans.Evaluate(contract.Entitlement,contract.Opening,contract.Terminal,plan,GasStoragePlans.Implementation);
            return null;
        }
        // Started-term explicit plan revision (D602): completed days must match the pinned breach-free
        // D600 actuals head verbatim; in-progress + forward days are admitted from actual closing inventory.
        if(frame.At<contract.Days[0].GasDay.Start)
            throw new MarketDataException("gas_storage_input","Use gas_storage_plan_v1 before the first gas day starts.");
        var completedCount=0;
        while(completedCount<contract.Days.Length&&contract.Days[completedCount].GasDay.End<=frame.At)completedCount++;
        if(completedCount>=contract.Days.Length)
            throw new MarketDataException("gas_storage_matured",Refusal("gas_storage_matured"));
        GasStorageActualsRecord? actualsRecord=null;
        if(completedCount==0)
        {
            if(request.ActualsId is not null)throw new MarketDataException("gas_storage_actuals_stale",Refusal("gas_storage_actuals_stale"));
        }
        else
        {
            if(request.ActualsId is not {} actualsId)throw new MarketDataException("gas_storage_actuals_missing",Refusal("gas_storage_actuals_missing"));
            var heads=await GasStoragePortfolio.ReadActualsHeads(c,Catalog,[position.Binding],ct);
            if(!heads.TryGetValue(position.Binding,out var actualsHead))
                throw new MarketDataException("gas_storage_actuals_missing",Refusal("gas_storage_actuals_missing"));
            // Defer older-actuals repeats to the native writer under advisory lock so D238 same-fact
            // idempotency can return changed=false while distinct facts still refuse with 409 stale.
            if(actualsHead.ActualsId!=actualsId)return null;
            actualsRecord=actualsHead.ToDomainRecord(contract);
        }
        GasStorageInTerm.ValidateInTermPlan(contract.Entitlement,contract.Opening,contract.Terminal,contract.Days,frame.At,actualsRecord,plan);
        return null;
    }
    public async Task<GasStoragePlanReceipt> SavePlan(NpgsqlConnection c,InputFrame frame,GasStoragePlanRequest request,CancellationToken ct)=>
        await Receipt<GasStoragePlanReceipt>(c,"SELECT security.record_gas_storage_plan($1,$2::jsonb,$3)::text",ct,Catalog,Command(request),frame.At)
            ??throw Invalid("The plan returned no outcome.");

    private static GasStoragePlanResult StitchInTermPlan(GasStorageContract contract,GasStorageRemainingTermResult slice,
        ImmutableArray<GasStorageDay>? activePlan,GasStoragePlanResult? remainingPlan)
    {
        var stitched=ImmutableArray.CreateBuilder<GasStorageDay>(contract.Days.Length);
        for(var i=0;i<slice.CompletedDayCount;i++)
        {
            var actual=slice.AppliedActuals!.Days[i];
            stitched.Add(new GasStorageDay(contract.Days[i].GasDay,actual.Injection,actual.Withdrawal));
        }
        for(var i=0;i<slice.InProgressDayCount;i++)
            stitched.Add(activePlan!.Value[slice.CompletedDayCount+i]);
        foreach(var day in remainingPlan?.Days??[])
            stitched.Add(day.Day);
        return GasStoragePlans.Evaluate(contract.Entitlement,contract.Opening,contract.Terminal,stitched.MoveToImmutable(),GasStoragePlans.Implementation);
    }

    // The plan worth most on the stated inventory lattice at this snapshot's forwards, net of the contract's commodity
    // charges. It is returned for the desk to review and record; it changes no valuation by itself.
    public async Task<object> Propose(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageProposeRequest request,CancellationToken ct)
    {
        var position=await Position(c,request.TradeId,ct);
        (data,frame)=await MarketInputSelection.DefinitionInput(database,c,data,frame,position.Definition,ct);
        var contract=GasStoragePortfolio.Contract(data,position);
        var search=new GasStorageSearchInput(GasStoragePlanProposals.Implementation,request.InventoryStep);
        if(contract.Opening.At<=frame.At)
        {
            var heads=await GasStoragePortfolio.ReadActualsHeads(c,Catalog,[position.Binding],ct);
            heads.TryGetValue(position.Binding,out var actualsHead);
            var slice=GasStoragePortfolio.SliceForValuation(contract,position,frame.At,actualsHead);
            if(slice.Matured||!slice.HasForwardDays)throw new MarketDataException("gas_storage_matured",Refusal("gas_storage_matured"));
            var remaining=GasStoragePortfolio.RemainingContract(contract,slice);
            var value=GasStorageDraft.Price(data,frame,remaining,position.Binding,search,ct,slice.UncompletedDays);
            ImmutableArray<GasStorageDay>? activePlan=position.Planned
                ? GasStoragePortfolio.Plan(contract,position.Plan.GetProperty("flows").EnumerateArray().Select(f=>(f[0].GetString()!,f[1].GetString()!)))
                : null;
            var fullPlan=StitchInTermPlan(contract,slice,activePlan,value.Plan);
            return new{tradeId=request.TradeId,implementation=value.Implementation,inventoryStep=value.InventoryStep,
                objective=value.Objective,objectiveBasis="forward_net_of_commodity_charges_undiscounted_v1",
                currency=position.Terms.Text("currency"),inTerm=true,planConvention=InTermPlanConvention,
                actualsId=slice.AppliedActuals?.Id,actualsRevision=slice.AppliedActuals?.Revision,
                completedDayCount=slice.CompletedDayCount,inProgressDayCount=slice.InProgressDayCount,
                firstForwardGasDay=Day(slice.RemainingDays[0].GasDay.OperatingDate),
                reconciledOpeningInventory=Shown(slice.RemainingOpening.Inventory),
                reconciledOpeningInventoryExact=slice.RemainingOpening.Inventory.ToExactString(),
                path=Path(contract,fullPlan),
                prices=value.Prices.Select(p=>new{gasDay=Day(p.GasDay.OperatingDate),injectionCost=p.InjectionCost.ToString(),withdrawalValue=p.WithdrawalValue.ToString()}).ToArray()};
        }
        var build=data.Build(frame,[..new[]{position.InjectionCurve,position.WithdrawalCurve}.Distinct()]);
        var forwards=build.Values.ToDictionary(v=>v.Request,v=>v.Price);
        UnitPrice Forward(CurveRequest request)=>forwards.TryGetValue(request,out var price)&&price.Unit==PriceUnit.FromQuote(contract.Quote)?price:
            throw new MarketDataException("gas_storage_price","Every gas day needs its forward price in the contract's quote at this snapshot.");
        var mult=contract.Quote.Multiplier;
        var prices=contract.Days.Select(day=>new GasStorageDayPrice(day.GasDay,
            (Forward(day.Injection).Value+day.InjectionAdjustment+contract.Charges.Injection.Value)*mult,
            (Forward(day.Withdrawal).Value+day.WithdrawalAdjustment-contract.Charges.Withdrawal.Value)*mult)).ToImmutableArray();
        var step=new Quantity(Number(request.InventoryStep),contract.Entitlement.Quantity);
        var proposal=GasStoragePlanProposals.Propose(contract.Entitlement,contract.Opening,contract.Terminal,prices,step,GasStoragePlanProposals.Implementation,ct);
        return new{tradeId=request.TradeId,implementation=proposal.Implementation,inventoryStep=step.Amount.ToString(),
            objective=proposal.ObjectiveText,objectiveBasis="forward_net_of_commodity_charges_undiscounted_v1",
            currency=position.Terms.Text("currency"),inTerm=false,planConvention=PlanConvention,
            actualsId=(Guid?)null,actualsRevision=(int?)null,completedDayCount=0,inProgressDayCount=0,
            firstForwardGasDay=(string?)null,reconciledOpeningInventory=(string?)null,reconciledOpeningInventoryExact=(string?)null,
            path=Path(contract,proposal.Plan),
            prices=prices.Select(p=>new{gasDay=Day(p.GasDay.OperatingDate),injectionCost=p.InjectionCost.ToString(),withdrawalValue=p.WithdrawalValue.ToString()}).ToArray()};
    }

    private static object DraftView(GasStorageContract contract,GasStorageDraftValue value,
        GasStoragePlanResult? fullPlan=null,GasStorageRemainingTermResult? slice=null)=>new
    {
        value.Implementation,value.InventoryStep,value.Objective,value.PresentValue,value.Currency,
        objectiveBasis="forward_net_of_commodity_charges_undiscounted_v1",measure="planned_contract_value_undiscounted_v1",
        inTerm=slice?.Started??false,
        planConvention=slice is {Started:true}?InTermPlanConvention:PlanConvention,
        actualsId=slice?.AppliedActuals?.Id,
        actualsRevision=slice?.AppliedActuals?.Revision,
        completedDayCount=slice?.CompletedDayCount??0,
        inProgressDayCount=slice?.InProgressDayCount??0,
        firstForwardGasDay=slice is {Started:true,RemainingDays.Length:>0}?Day(slice.RemainingDays[0].GasDay.OperatingDate):null,
        reconciledOpeningInventory=slice is {Started:true}?Shown(slice.RemainingOpening.Inventory):null,
        reconciledOpeningInventoryExact=slice is {Started:true}?slice.RemainingOpening.Inventory.ToExactString():null,
        path=Path(contract,fullPlan??value.Plan),
        prices=value.Prices.Select(p=>new{gasDay=Day(p.GasDay.OperatingDate),injectionCost=p.InjectionCost.ToString(),withdrawalValue=p.WithdrawalValue.ToString()}).ToArray()
    };
    public async Task<object> ProposeSelected(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageProposalRequest request,CancellationToken ct)
    {
        var position=await Position(c,request.TradeId,ct);
        (data,frame)=await MarketInputSelection.DefinitionInput(database,c,data,frame,position.Definition,ct);
        var contract=GasStoragePortfolio.Contract(data,position);
        if(contract.Opening.At<=frame.At)
        {
            var heads=await GasStoragePortfolio.ReadActualsHeads(c,Catalog,[position.Binding],ct);
            heads.TryGetValue(position.Binding,out var actualsHead);
            var slice=GasStoragePortfolio.SliceForValuation(contract,position,frame.At,actualsHead);
            if(slice.Matured||!slice.HasForwardDays)throw new MarketDataException("gas_storage_matured",Refusal("gas_storage_matured"));
            var remaining=GasStoragePortfolio.RemainingContract(contract,slice);
            var value=GasStorageDraft.Price(data,frame,remaining,position.Binding,request.Search,ct,slice.UncompletedDays);
            ImmutableArray<GasStorageDay>? activePlan=position.Planned
                ? GasStoragePortfolio.Plan(contract,position.Plan.GetProperty("flows").EnumerateArray().Select(f=>(f[0].GetString()!,f[1].GetString()!)))
                : null;
            var fullPlan=StitchInTermPlan(contract,slice,activePlan,value.Plan);
            return DraftView(contract,value,fullPlan,slice);
        }
        return DraftView(contract,GasStorageDraft.Price(data,frame,contract,position.Binding,request.Search,ct));
    }
    public async Task<object> Preview(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageDraftRequest request,CancellationToken ct)
    {
        var profiles=await LifecycleNative.Read(c,"SELECT desk.profiles($1,$2)::text",ct,Catalog,data.DefinitionRevision.RevisionId);
        var terms=request.Terms;
        var selected=terms?.FacilityProfileId is {} id?profiles.EnumerateArray().Where(p=>p.Id("id")==id&&p.Text("kind")=="storage").ToArray():[];
        if(selected.Length!=1)throw new MarketDataException("gas_storage_facility",Refusal("gas_storage_facility"));
        var profile=selected[0];
        if(terms!.Quantity!=profile.Text("quantity")||terms.Clock!=profile.Text("clock")||terms.DayStartMinute!=profile.GetProperty("dayStartMinute").GetInt32()||
            terms.InjectionCurve!=profile.Text("inputCurve")||terms.WithdrawalCurve!=profile.Text("outputCurve")||
            Number(terms.MinimumInventory).CompareTo(profile.Number("minimum"))<0||Number(terms.MaximumInventory).CompareTo(profile.Number("maximum"))>0)
            throw new MarketDataException("gas_storage_facility",Refusal("gas_storage_facility"));
        // This identifier belongs only to this unsaved calculation. No trade,
        // booking party, plan or facility activity is created by a preview.
        var instrument=Guid.NewGuid();
        var compiled=Compile(data,frame,terms,instrument,profile.Number("inputAdjustment"),profile.Number("outputAdjustment"));
        return DraftView(compiled.Contract,GasStorageDraft.Price(data,frame,compiled.Contract,instrument,request.Search,ct));
    }

    // What the entry ticket chooses from: every listed value is one the booking accepts as stated, and none is chosen for the person.
    public async Task<object> Choices(NpgsqlConnection c,PreviewData data,InputFrame frame,CancellationToken ct)
    {
        var directory=await FuturesStore.ReadBookingDirectory(c,Catalog,ct);
        var curves=data.Definitions["curves"].Where(curve=>frame.CurveContracts.ContainsKey(curve.Text("code"))).SelectMany(curve=>
            data.QuoteRows(curve.Text("quote_code")).ToArray() is [{Kind:QuoteKind.Outright} quote]&&quote.Multiplier.CompareTo(default)>0
                ?new[]{new{code=curve.Text("code"),name=curve.Text("name"),quote=quote.Key.Code,quantity=quote.Quantity.Code,
                    commodity=data.References["quote_specifications"].Single(q=>q.Text("code")==quote.Key.Code).Text("commodity_code"),
                    currency=quote.Currency.Code,priceUnit=data.PriceUnit(curve.Text("code")),quantityUnit=data.QuantityUnit(quote.Quantity.Code),
                    contracts=data.Requests(frame,curve.Text("code")).SelectMany(r=>data.ContractRows(r.Contract.Id)).Select(k=>new{from=Day(k.DeliveryFrom),to=Day(k.DeliveryTo)}).ToArray()}}:[])
            .OrderBy(curve=>curve.name,StringComparer.Ordinal).ToArray();
        var facilityProfiles=await LifecycleNative.Read(c,"SELECT desk.profiles($1,$2)::text",ct,Catalog,data.DefinitionRevision.RevisionId);
        return new{kind="gas_storage",facilityProfiles,convention=Convention,planConvention=PlanConvention,inTermPlanConvention=InTermPlanConvention,directory.Books,directory.BookingActor,directory.LegalEntities,directory.Counterparties,
            definitionRevisionId=data.DefinitionRevision.RevisionId,referenceCatalogId=data.ReferenceRevision.CatalogId,referenceRevisionId=data.ReferenceRevision.RevisionId,curves,
            clocks=data.References["clock_rules"].Where(r=>r.Text("kind")=="fixed_offset"||(r.Text("kind")=="iana"&&data.References.GetValueOrDefault("clock_captures",[]).Any(cap=>cap.Text("clock_code")==r.Text("code")))).Select(r=>r.Text("code")).Order(StringComparer.Ordinal).ToArray(),
            maximumRatchets=GasStoragePlans.MaximumRatchets,maximumDays=GasStoragePlans.MaximumDays,
            payment=new{frequency="monthly",rule="days_after_period_end",dayBasis="calendar_days",adjustment="unadjusted",implementation=PaymentRule.Implementation,maximumDays=366},
            policies=new{ratchetBases=new[]{GasStorageEntitlement.OpeningInventoryBand},flowPolicies=new[]{GasStorageEntitlement.SingleDirection},fuelBases=new[]{GasStorageEntitlement.InKindAtPoint},
                planSearches=PlanSearches}};
    }
}
