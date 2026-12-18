using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageActivityRequest([property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid TradeId, Guid? ActualsId=null, int? BeforePublication=null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageActualsRequest([property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid OperationId, [property:JsonRequired] Guid TradeId,
    [property:JsonRequired] int ExpectedRevision, [property:JsonRequired] string Evidence,
    [property:JsonRequired] GasStorageStatementInput Statement);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageSettlementRequest([property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid OperationId, [property:JsonRequired] Guid TradeId,
    [property:JsonRequired] int ExpectedRevision, [property:JsonRequired] string Evidence,
    [property:JsonRequired] Guid ActualsId, [property:JsonRequired] string Month, [property:JsonRequired] string Convention,
    [property:JsonRequired] string Currency, [property:JsonRequired] string ExpectedNet);

public sealed partial class GasStorageStore
{
    private static GasStorageReconciliation CompareStatement(PreviewData data,InputFrame frame,GasStoragePosition position,
        GasStorageStatementInput statement)
    {
        if(statement is null||!IsSupportedStatementConvention(statement.Convention)||statement.InstrumentId!=position.Binding||
            !position.Planned||statement.PlanId!=position.Plan.Id("plan_id")||statement.Quantity!=position.Quantity.Code||
            statement.Currency!=position.Currency.Code)throw StatementError();
        var contract=GasStoragePortfolio.Contract(data,position);
        var plan=GasStoragePortfolio.Instrument(data,position).Plan;
        return Reconcile(contract,plan,frame.At,statement.Opening,statement.Days,statement.Convention);
    }

    private async Task<JsonElement> Ledger(NpgsqlConnection c,Guid trade,Guid? actuals,int? before,CancellationToken ct)
    {
        if(trade==Guid.Empty||actuals==Guid.Empty||before is <=0)throw StatementError();
        return await Receipt<JsonElement?>(c,"SELECT security.read_gas_storage_activity($1,$2,$3::uuid,$4::integer)::text",ct,
            Catalog,trade,(object?)actuals??DBNull.Value,(object?)before??DBNull.Value)??throw StatementError();
    }

    private static GasStorageReconciliation CompareRetained(PreviewData data,InputFrame frame,GasStoragePosition position,JsonElement actuals)
    {
        // A late correction of a pre-term plan must not change a recorded comparison.
        var statement=actuals.GetProperty("statement").Deserialize<GasStorageStatementInput>(Json)??throw StatementError();
        return CompareStatement(data,frame,position with{Plan=actuals.GetProperty("plan")},statement);
    }

    private static string? FormatExactMoney(string? exact,ReferenceKey currency,AmountFormat format)=>
        exact is null?null:ExactMoney.Parse(exact,currency).Format(format);

    private static object FormatReconciliation(GasStorageReconciliation rec,ReferenceKey currency,AmountFormat moneyFormat)=>new{
        rec.OpeningVariance,
        rec.Days,
        payments=rec.Payments.Select(p=>new{
            p.From,p.ThroughExclusive,p.PaymentAt,p.Complete,
            p.InjectionCharge,injectionChargeDisplay=FormatExactMoney(p.InjectionCharge,currency,moneyFormat),
            p.WithdrawalCharge,withdrawalChargeDisplay=FormatExactMoney(p.WithdrawalCharge,currency,moneyFormat),
            p.Capacity,capacityDisplay=FormatExactMoney(p.Capacity,currency,moneyFormat),
            p.Charges,chargesDisplay=FormatExactMoney(p.Charges,currency,moneyFormat),
            p.Commodity,commodityDisplay=FormatExactMoney(p.Commodity,currency,moneyFormat),
            p.Net,netDisplay=FormatExactMoney(p.Net,currency,moneyFormat),
        }).ToArray(),
    };

    internal async Task<object> Activity(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageActivityRequest request,CancellationToken ct)
    {
        var position=await Position(c,request.TradeId,ct);
        data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
        var ledger=await Ledger(c,request.TradeId,request.ActualsId,request.BeforePublication,ct);
        var formats=(await DealAmountFormats.All(c,Catalog,ct)).GetValueOrDefault(request.TradeId);
        var moneyFormat=new AmountFormat(DealAmountFormats.Resolve(formats,"trade").Money,CashTieRule.ToEven,true,true);
        var actuals=ledger.GetProperty("actuals");
        var reconciliation=actuals.ValueKind==JsonValueKind.Null?null:CompareRetained(data,frame,position,actuals);
        var currentRevision=ledger.GetProperty("currentRevision").GetInt32();
        var posted=ledger.GetProperty("settlements");
        var completedGasDays=position.Days.EnumerateArray().Where(d=>d.Instant("ends_at")<=frame.At)
            .Select(d=>d.Text("gas_day")).ToArray();
        // Advisory capabilities only. Both writes reauthorize and compare revisions under lock.
        var canRecord=await PreviewDatabase.HasPermission(c,"RecordGasOperations",ct);
        var canPost=await PreviewDatabase.HasPermission(c,"PostGasStorageSettlements",ct);
        var settlements=posted.EnumerateArray().Select(s=>new{
            id=s.Text("id"),month=s.Text("month"),revision=s.GetProperty("revision").GetInt32(),
            actualsId=s.Text("actualsId"),requiresReview=s.GetProperty("requiresReview").GetBoolean(),
            convention=s.Text("convention"),effectiveAt=s.Text("effectiveAt"),paymentAt=s.Text("paymentAt"),
            commodity=s.Text("commodity"),commodityDisplay=FormatExactMoney(s.Text("commodity"),position.Currency,moneyFormat),
            capacity=s.Text("capacity"),capacityDisplay=FormatExactMoney(s.Text("capacity"),position.Currency,moneyFormat),
            injectionCharge=s.Text("injectionCharge"),injectionChargeDisplay=FormatExactMoney(s.Text("injectionCharge"),position.Currency,moneyFormat),
            withdrawalCharge=s.Text("withdrawalCharge"),withdrawalChargeDisplay=FormatExactMoney(s.Text("withdrawalCharge"),position.Currency,moneyFormat),
            net=s.Text("net"),netDisplay=FormatExactMoney(s.Text("net"),position.Currency,moneyFormat),
            change=s.Text("change"),changeDisplay=FormatExactMoney(s.Text("change"),position.Currency,moneyFormat),
        }).ToArray();
        var history=ledger.GetProperty("history").EnumerateArray().Select(h=>new{
            kind=h.Text("kind"),id=h.Text("id"),revision=h.GetProperty("revision").GetInt32(),
            actorId=h.Text("actorId"),evidence=h.Text("evidence"),publicationOrder=h.GetProperty("publicationOrder").GetInt32(),
            effectiveAt=h.Text("effectiveAt"),actualsId=h.Text("actualsId"),
            month=h.OptionalText("month"),
            net=h.OptionalText("net"),netDisplay=FormatExactMoney(h.OptionalText("net"),position.Currency,moneyFormat),
            change=h.OptionalText("change"),changeDisplay=FormatExactMoney(h.OptionalText("change"),position.Currency,moneyFormat),
        }).ToArray();
        return new{request.TradeId,instrumentId=position.Binding,planId=position.Planned?position.Plan.Id("plan_id"):(Guid?)null,
            quantity=position.Quantity.Code,currency=position.Currency.Code,
            frame.ContextId,asOf=Instant(frame.At),actuals,currentRevision,completedGasDays,canRecord,canPost,
            reconciliation=reconciliation is null?null:FormatReconciliation(reconciliation,position.Currency,moneyFormat),
            reviews=reconciliation is null?Array.Empty<MonthReview>():Reviews(reconciliation,posted,actuals,
                actuals.GetProperty("revision").GetInt32()==currentRevision),
            settlements,history,nextBeforePublication=ledger.GetProperty("nextBeforePublication"),
            statementConventions=new[]{VolumeStatementConvention,AllInStatementConvention},
            settlementConventions=new[]{ServiceFeeSettlementConvention,BundledSettlementConvention}};
    }

    internal Task<JsonElement?> ActivityStatus(NpgsqlConnection c,Guid operation,string? command,CancellationToken ct)=>
        Receipt<JsonElement?>(c,"SELECT security.gas_storage_activity_status($1,$2,$3::jsonb)::text",ct,
            Catalog,operation,(object?)command??DBNull.Value);

    internal async Task<string> PrepareActuals(NpgsqlConnection c,PreviewData data,InputFrame frame,
        GasStorageActualsRequest request,CancellationToken ct)
    {
        Context(request.Context);
        var command=JsonSerializer.Serialize(new{kind="actuals",request.OperationId,request.TradeId,request.ExpectedRevision,
            request.Evidence,effectiveAt=Instant(frame.At),request.Statement},Json);
        var prior=await ActivityStatus(c,request.OperationId,command,ct);
        if(prior is null)
        {
            var position=await Position(c,request.TradeId,ct);
            data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
            if(request.Statement is null||!position.Planned)throw StatementError();
            // An older plan can only identify a repeat. The native writer matches the
            // whole retained fact under lock and rejects any new fact for that plan.
            if(request.Statement.PlanId==position.Plan.Id("plan_id"))
                _=CompareStatement(data,frame,position,request.Statement);
        }
        return command;
    }

    private sealed record MonthReview(string Month,string State,int ExpectedRevision,string? PreviousNet,
        string? Refusal,string? Reason);

    private static MonthReview[] Reviews(GasStorageReconciliation statement,JsonElement settlements,JsonElement actuals,bool current)
    {
        var firstStale=actuals.GetProperty("facilitySources").EnumerateArray()
            .Where(source=>source.GetProperty("reconciliationRequired").GetBoolean())
            .Select(source=>source.Text("gasDay")).Min(StringComparer.Ordinal);
        var posted=settlements.EnumerateArray().ToDictionary(p=>p.Text("month"),StringComparer.Ordinal);
        return statement.Payments.Select(payment=>
        {
            var found=posted.TryGetValue(payment.From,out var prior);
            var code=firstStale is not null&&string.CompareOrdinal(firstStale,payment.ThroughExclusive)<0
                ?"gas_storage_actuals_stale":SettlementRefusal(statement,payment);
            var state=!current?"historical":code is not null?"blocked":!found?"ready":
                prior.GetProperty("requiresReview").GetBoolean()?"review":"posted";
            return new MonthReview(payment.From,state,found?prior.GetProperty("revision").GetInt32():0,
                found?prior.Text("net"):null,code,code is null?null:Refusal(code));
        }).ToArray();
    }

    internal static string? SettlementRefusal(GasStorageReconciliation statement,GasStorageStatementPayment payment)
    {
        if(!payment.Complete||payment.Net is null)return "gas_storage_settlement_incomplete";
        // Previous reported closes become opening inventory. A later correction
        // cannot legitimize an earlier unresolved balance by merely netting it out.
        return statement.OpeningVariance!="0"||statement.Days.Any(d=>
            string.CompareOrdinal(d.GasDay,payment.ThroughExclusive)<0&&!d.Exceptions.IsEmpty)
            ?"gas_storage_settlement_balance":null;
    }

    internal static GasStorageStatementPayment Settlement(GasStorageReconciliation statement,string month,string expectedNet,ReferenceKey currency,
        string settlementConvention=BundledSettlementConvention,string statementConvention=AllInStatementConvention)
    {
        static MarketDataException Failure(string code)=>new(code,Refusal(code));
        if(!IsSupportedSettlementConvention(settlementConvention)||!IsSupportedStatementConvention(statementConvention))
            throw Failure("gas_storage_settlement_convention");
        if(ExpectedSettlementConvention(statementConvention)!=settlementConvention)
            throw Failure("gas_storage_settlement_convention");
        var payment=statement.Payments.SingleOrDefault(p=>p.From==month);
        if(payment is null)throw Failure("gas_storage_settlement_incomplete");
        if(SettlementRefusal(statement,payment) is { } refusal)throw Failure(refusal);
        if(string.IsNullOrWhiteSpace(expectedNet)||expectedNet.Length>256)throw Failure("gas_storage_settlement_value");
        ExactMoney reviewed;
        try{reviewed=ExactMoney.Parse(expectedNet,currency);}
        catch(MarketDataException e)when(e.Code is "numeric_format" or "numeric_range")
        {throw Failure("gas_storage_settlement_value");}
        if(ExactMoney.Parse(payment.Net!,currency).CompareTo(reviewed)!=0)throw Failure("gas_storage_settlement_value");
        return payment;
    }

    internal async Task<string> PrepareSettlement(NpgsqlConnection c,PreviewData data,InputFrame frame,
        GasStorageSettlementRequest request,CancellationToken ct)
    {
        Context(request.Context);
        var command=JsonSerializer.Serialize(new{kind="settlement",request.OperationId,request.TradeId,request.ExpectedRevision,
            request.Evidence,effectiveAt=Instant(frame.At),request.ActualsId,request.Month,request.Convention,request.Currency,request.ExpectedNet},Json);
        var prior=await ActivityStatus(c,request.OperationId,command,ct);
        if(prior is not null)return command;
        var position=await Position(c,request.TradeId,ct);
        data=await GasStoragePortfolio.Terms(database,c,data,position,ct);
        if(!IsSupportedSettlementConvention(request.Convention)||request.Currency!=position.Currency.Code)
            throw Invalid("Confirm the monthly settlement convention and the contract currency.");
        var ledger=await Ledger(c,request.TradeId,request.ActualsId,null,ct);
        var actuals=ledger.GetProperty("actuals");
        var statementConvention=actuals.GetProperty("statement").Text("convention");
        var statement=CompareRetained(data,frame,position,actuals);
        _=Settlement(statement,request.Month,request.ExpectedNet,position.Currency,request.Convention,statementConvention);
        return command;
    }

    // Recheck authority and request identity under the publication lock, including on replay.
    internal async Task<JsonElement> SaveActivity(NpgsqlConnection c,string command,CancellationToken ct)=>
        await Receipt<JsonElement?>(c,"SELECT security.record_gas_storage_activity($1,$2::jsonb)::text",ct,
            Catalog,command)??throw Invalid("Storage activity returned no outcome.");
}
