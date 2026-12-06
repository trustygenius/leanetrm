using System.Text.Json;
using Npgsql;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

internal static class ExecutionBrokerSubmissionChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    internal static void Run()
    {
        var id=Guid.Parse("f1000000-0000-0000-0000-000000000001");
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var common=new Dictionary<string,object?>{["operationId"]=id,["snapshotId"]=id,["bookId"]=id,["definitionRevisionId"]=id,
            ["lots"]="2",["knowledgeMode"]="current",["convention"]="contract_lot_execution_pnl_v2",
            ["legalEntityId"]=id,["legalEntityRevision"]=1,["counterpartyId"]=id,["counterpartyRevision"]=1};
        var future=new Dictionary<string,object?>(common){["curve"]="synthetic_future",["contractId"]=id,["executionPrice"]="3"};
        var amend=new Dictionary<string,object?>(future){["tradeId"]=id,["expectedRevision"]=1,["effectiveAt"]="2020-12-18T16:00:00Z",
            ["reason"]="Synthetic amendment",["amendmentConvention"]="unprocessed_futures_booking_amendment_v1"};
        var option=new Dictionary<string,object?>(common){["series"]="synthetic_option",["side"]="buy",["premium"]="0.1",
            ["premiumPaymentDate"]="2020-12-21",["premiumStyle"]="premium_paid_up_front",["convention"]="futures_option_premium_v1"};
        var booked=JsonSerializer.Deserialize<FuturesBookRequest>(JsonSerializer.Serialize(future),json)!;
        var amended=JsonSerializer.Deserialize<FuturesAmendRequest>(JsonSerializer.Serialize(amend),json)!;
        var optioned=JsonSerializer.Deserialize<FuturesOptionBookRequest>(JsonSerializer.Serialize(option),json)!;
        // A booking, an amendment and an option booking naming no broker, then partial choices: each names no complete clearing broker.
        var refused=new[]{
            new ExecutionBrokerSubmission(booked.ClearingBrokerId,booked.ClearingBrokerRevision,booked.ExecutingBrokerId,booked.ExecutingBrokerRevision,booked.PositionEffect),
            new ExecutionBrokerSubmission(amended.ClearingBrokerId,amended.ClearingBrokerRevision,amended.ExecutingBrokerId,amended.ExecutingBrokerRevision,amended.PositionEffect),
            new ExecutionBrokerSubmission(optioned.ClearingBrokerId,optioned.ClearingBrokerRevision,optioned.ExecutingBrokerId,optioned.ExecutingBrokerRevision,optioned.PositionEffect),
            new ExecutionBrokerSubmission(id,null,null,null,null),new ExecutionBrokerSubmission(null,null,id,1,null),
            new ExecutionBrokerSubmission(null,null,null,null,"open")};
        using var connection=new NpgsqlConnection();
        foreach(var submission in refused)
        {
            try{using var ignored=submission.Command(connection,"SELECT brokered($1,$2)",id);throw new Exception("A command naming no complete clearing broker was accepted.");}
            catch(MarketDataException error)when(error.Code=="execution_brokers"){}
        }
        var complete=new ExecutionBrokerSubmission(id,2,null,null,null);
        using var submitted=complete.Command(connection,"SELECT brokered($1,$2)",id);
        var serialized=submitted.Parameters[1].Value as string??throw new Exception("The broker submission was not serialized.");
        using var payload=JsonDocument.Parse(serialized);
        Check(submitted.CommandText=="SELECT brokered($1,$2)"&&payload.RootElement.GetProperty("clearingBrokerId").GetGuid()==id&&
            payload.RootElement.GetProperty("clearingBrokerRevision").GetInt32()==2&&payload.RootElement.GetProperty("executingBrokerId").ValueKind==JsonValueKind.Null,
            "A request retains its explicitly selected broker version and explicit optional absence.");
        Console.WriteLine("PASS execution broker submissions: a command naming no complete clearing broker refuses, an exact choice stays unchanged");
    }
}
