using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.Api;

public sealed partial class PortfolioRiskPreview
{
    internal async Task<ImmutableArray<Prepared>> PrepareParts(NpgsqlConnection connection,PreviewData data,InputFrame frame,
        PortfolioRiskRequest request,CancellationToken ct)
    {
        if(request.PriceSettings is null||request.Joint is not null||request.Parametric is not null||request.Historical is not null||
            request.MonteCarlo is not null||request.Economic is not null||request.VolatilityBumps is {IsEmpty:false}||request.Bumps.IsDefaultOrEmpty)
            throw new MarketDataException("risk_settings_admission","A configured multipart run selects its complete price-factor universe in one admission.");
        var complete=await Prepare(connection,data,frame,request with{Detail="books"},ct,retainedReport:true);
        var manifest=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{complete.Request,complete.PriceSettings},RiskJobs.Json)));
        return [..RiskRunDefinitions.Parts(complete.Bumps).Select(part=>
        {
            var ids=part.Select(b=>b.Axis.Id).ToHashSet();
            return complete with{Request=complete.Request with{Detail="holdings",Bumps=[..complete.Request.Bumps.Where(b=>ids.Contains(CurveRiskAxes.Resolve(complete.Portfolio,b.Factor,ct).Id))]},
                Detail=RiskDetail.Holdings,Bumps=[..part],PriceSettings=[..complete.PriceSettings.Where(s=>ids.Contains(s.AxisId))],PriceSettingsAdmission=manifest};
        })];
    }
    public async Task<object> CalculateBatch(NpgsqlConnection connection,PreviewData data,InputFrame frame,PortfolioRiskRequest request,CancellationToken ct)
    {
        var parts=await PrepareParts(connection,data,frame,request,ct);
        var reports=new List<object>();
        foreach(var part in parts)
        {
            reports.Add(Calculate(part,ct));
            RiskReportEncoding.RequireSize(reports,RiskReportEncoding.MaximumBytes,ct);
        }
        return new{reports,admission=parts[0].PriceSettingsAdmission};
    }
}

public static class PortfolioRiskBatch
{
    public static async Task<object?> Replay(NpgsqlConnection connection,Guid catalog,SubmitPortfolioRiskJob body,CancellationToken ct)
    {
        if(body.RequestId==Guid.Empty||body.Run is not null)throw new MarketDataException("risk_settings_admission","Supply one stable request identity for the entire configured run.");
        await using(var guard=ScheduleStore.Command(connection,
            "SELECT pg_advisory_xact_lock(hashtextextended(tenant_id::text||workspace_id::text||principal_id::text||$1::text||'configured_batch',0)) FROM risk.batch_identity()",body.RequestId))
        await using(var reader=await guard.ExecuteReaderAsync(ct))
            if(!await reader.ReadAsync(ct))throw new PreviewDeniedException();
        Guid id;string admission;int count;
        await using(var read=ScheduleStore.Command(connection,
            "SELECT id,admission,parts,request=$3::jsonb FROM risk.configured_batches WHERE(catalog_id,request_id)=($1,$2)",
            catalog,body.RequestId,JsonSerializer.Serialize(body,RiskJobs.Json)))
        await using(var reader=await read.ExecuteReaderAsync(ct))
        {
            if(!await reader.ReadAsync(ct))return null;
            if(!reader.GetBoolean(3))throw new MarketDataException("risk_job_conflict","This request identity already admitted a different complete run.");
            id=reader.GetGuid(0);admission=reader.GetString(1);count=reader.GetInt32(2);
        }
        var commands=new List<(Guid Id,SubmitPortfolioRiskJob Command)>();
        await using(var read=ScheduleStore.Command(connection,"SELECT job_id,command::text FROM risk.configured_batch_jobs WHERE batch_id=$1 ORDER BY part",id))
        await using(var reader=await read.ExecuteReaderAsync(ct))
            while(await reader.ReadAsync(ct))commands.Add((reader.GetGuid(0),JsonSerializer.Deserialize<SubmitPortfolioRiskJob>(reader.GetString(1),RiskJobs.Json)!));
        if(commands.Count!=count)throw new MarketDataException("risk_settings_admission","The retained run has an incomplete admitted part set.");
        var jobs=new List<object>();
        foreach(var command in commands)
        {
            var job=await RiskJobs.Replay(connection,catalog,command.Command,ct);
            if(job is null||JsonSerializer.SerializeToElement(job,RiskJobs.Json).GetProperty("id").GetGuid()!=command.Id)
                throw new MarketDataException("risk_settings_admission","The retained part command does not identify its admitted job.");
            jobs.Add(job);
        }
        return new{jobs,admission};
    }
    public static async Task<object> Submit(NpgsqlConnection connection,PreviewManifest manifest,PortfolioRiskPreview calculator,PreviewData data,
        InputFrame frame,SubmitPortfolioRiskJob body,CancellationToken ct)
    {
        if(await Replay(connection,manifest.CatalogId,body,ct) is {} prior)return prior;
        var parts=await calculator.PrepareParts(connection,data,frame,body.Request,ct);
        var batch=Guid.NewGuid();
        await using(var remember=ScheduleStore.Command(connection,
            "INSERT INTO risk.configured_batches SELECT $1,tenant_id,workspace_id,principal_id,$2,$3,$4::jsonb,$5,$6 FROM risk.batch_identity()",
            batch,manifest.CatalogId,body.RequestId,JsonSerializer.Serialize(body,RiskJobs.Json),parts[0].PriceSettingsAdmission!,parts.Length))
            await remember.ExecuteNonQueryAsync(ct);
        var jobs=new List<object>();
        for(var i=0;i<parts.Length;i++)
        {
            var identity=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{body.RequestId,part=i+1},RiskJobs.Json));
            var chosen=parts[i].Bumps.Select(b=>b.Axis.Id).ToHashSet();
            var original=body.Request with{Detail="holdings",Bumps=[..body.Request.Bumps.Where(b=>chosen.Contains(CurveRiskAxes.Resolve(parts[i].Portfolio,b.Factor,ct).Id))],
                PriceSettings=body.Request.PriceSettings! with{Overrides=[..body.Request.PriceSettings!.Overrides.Where(b=>chosen.Contains(CurveRiskAxes.Resolve(parts[i].Portfolio,b.Factor,ct).Id))]}};
            var command=new SubmitPortfolioRiskJob(new Guid(identity.AsSpan(0,16)),original,new(body.RequestId,i+1,parts.Length));
            var job=await RiskJobs.Submit(connection,manifest,calculator,data,frame,command,ct,parts[i]);jobs.Add(job);
            var jobId=JsonSerializer.SerializeToElement(job,RiskJobs.Json).GetProperty("id").GetGuid();
            await using var remember=ScheduleStore.Command(connection,"INSERT INTO risk.configured_batch_jobs VALUES($1,$2,$3,$4,$5::jsonb)",batch,i+1,manifest.CatalogId,jobId,JsonSerializer.Serialize(command,RiskJobs.Json));
            await remember.ExecuteNonQueryAsync(ct);
        }
        return new{jobs,admission=parts[0].PriceSettingsAdmission};
    }
}
