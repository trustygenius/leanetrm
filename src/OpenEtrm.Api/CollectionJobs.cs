using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.Automation;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CollectionJobUpdate(Guid RequestId,Guid Id,Guid ExpectedGeneration,string Name,
    [property:JsonRequired]bool ScheduleEnabled,[property:JsonRequired]int FromDay,[property:JsonRequired]int ThroughDay);

public static class CollectionJobs
{
    public static async Task<JsonObject> Directory(NpgsqlConnection connection,CancellationToken ct,int page,int collectionPage)
    {
        var result=JsonNode.Parse((await JobOperations.List(connection,ct,page)).GetRawText())!.AsObject();
        var provider=HostProductModules.Default.SingleCollectionJob();
        result["collectionJobs"]=provider is null?new JsonObject{["jobs"]=new JsonArray(),["total"]=0}:await provider.ReadDirectoryAsync(connection,collectionPage,ct);
        return result;
    }
    public static async Task<JsonElement> Update(NpgsqlConnection connection,CollectionJobUpdate request,CancellationToken ct)
    {
        if(request.RequestId==Guid.Empty||request.Id==Guid.Empty||request.ExpectedGeneration==Guid.Empty)
            throw new AutomationException("job_input","Choose an existing collection job and its current generation.");
        var provider=HostProductModules.Default.SingleCollectionJob()
            ??throw new AutomationException("job_input","No collection job module is enabled.");
        return await provider.UpdateAsync(connection,request,ct);
    }
}
