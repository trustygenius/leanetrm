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
        if(statement is null||statement.Convention!="gas_storage_all_in_statement_v1"||statement.InstrumentId!=position.Binding||
            !position.Planned||statement.PlanId!=position.Plan.Id("plan_id")||statement.Quantity!=position.Quantity.Code||
            statement.Currency!=position.Currency.Code)throw StatementError();
        var contract=GasStoragePortfolio.Contract(data,position);
        var plan=GasStoragePortfolio.Instrument(data,position).Plan;
        return Reconcile(contract,plan,frame.At,statement.Opening,statement.Days);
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

    internal async Task<object> Activity(NpgsqlConnection c,PreviewData data,InputFrame frame,GasStorageActivityRequest request,CancellationToken ct)
    {
        var position=await Position(c,request.TradeId,ct);
        var ledger=await Ledger(c,request.TradeId,request.ActualsId,request.BeforePublication,ct);
        var actuals=ledger.GetProperty("actuals");
        var reconciliation=actuals.ValueKind==JsonValueKind.Null?null:CompareRetained(data,frame,position,actuals);
        return new{request.TradeId,instrumentId=position.Binding,quantity=position.Quantity.Code,currency=position.Currency.Code,
            frame.ContextId,asOf=Instant(frame.At),actuals,reconciliation,currentRevision=ledger.GetProperty("currentRevision"),
            settlements=ledger.GetProperty("settlements"),history=ledger.GetProperty("history"),
            nextBeforePublication=ledger.GetProperty("nextBeforePublication")};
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
            if(request.Statement is null||!position.Planned)throw StatementError();
            // An older plan can only identify a repeat. The native writer matches the
            // whole retained fact under lock and rejects any new fact for that plan.
            if(request.Statement.PlanId==position.Plan.Id("plan_id"))
                _=CompareStatement(data,frame,position,request.Statement);
        }
        return command;
    }

    internal static GasStorageStatementPayment Settlement(GasStorageReconciliation statement,string month,string expectedNet,ReferenceKey currency)
    {
        static MarketDataException Failure(string code)=>new(code,Refusal(code));
        var payment=statement.Payments.SingleOrDefault(p=>p.From==month);
        if(payment is not {Complete:true,Net:not null})
            throw Failure("gas_storage_settlement_incomplete");
        // Previous reported closes become opening inventory. A later correction
        // cannot legitimize an earlier unresolved balance by merely netting it out.
        if(statement.OpeningVariance!="0"||statement.Days.Any(d=>string.CompareOrdinal(d.GasDay,payment.ThroughExclusive)<0&&!d.Exceptions.IsEmpty))
            throw Failure("gas_storage_settlement_balance");
        if(string.IsNullOrWhiteSpace(expectedNet)||expectedNet.Length>256)throw Failure("gas_storage_settlement_value");
        ExactMoney reviewed;
        try{reviewed=ExactMoney.Parse(expectedNet,currency);}
        catch(MarketDataException e)when(e.Code is "numeric_format" or "numeric_range")
        {throw Failure("gas_storage_settlement_value");}
        if(ExactMoney.Parse(payment.Net,currency).CompareTo(reviewed)!=0)throw Failure("gas_storage_settlement_value");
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
        if(request.Convention!="gas_storage_monthly_exact_v1"||request.Currency!=position.Currency.Code)
            throw Invalid("Confirm the monthly exact settlement convention and the contract currency.");
        var ledger=await Ledger(c,request.TradeId,request.ActualsId,null,ct);
        var statement=CompareRetained(data,frame,position,ledger.GetProperty("actuals"));
        _=Settlement(statement,request.Month,request.ExpectedNet,position.Currency);
        return command;
    }

    // Recheck authority and request identity under the publication lock, including on replay.
    internal async Task<JsonElement> SaveActivity(NpgsqlConnection c,string command,CancellationToken ct)=>
        await Receipt<JsonElement?>(c,"SELECT security.record_gas_storage_activity($1,$2::jsonb)::text",ct,
            Catalog,command)??throw Invalid("Storage activity returned no outcome.");
}
