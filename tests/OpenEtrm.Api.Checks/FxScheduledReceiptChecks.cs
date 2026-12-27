using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.Rates;

/// <summary>Scheduled FX cash receipts against an owned preview's recorded close.</summary>
/// <remarks>
/// Weekend cash converts with the Friday bundle, read once per report. Each receipt still states the business day its own
/// payment resolved, so its replay rereads that day's definitions rather than another payment's.
/// </remarks>
internal static class FxScheduledReceiptChecks
{
    internal static async Task Run(string fixturePath)
    {
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable("OPENETRM_PREVIEW_ROOT")!);
        if(!File.Exists(Path.Combine(root,".openetrm-preview"))||Path.GetDirectoryName(Path.GetFullPath(fixturePath))!=root)
            throw new Exception("Scheduled FX receipt checks require an owned preview.");
        using var document=JsonDocument.Parse(File.ReadAllText(fixturePath));var input=document.RootElement;
        await using var database=new PreviewDatabase(root);
        var reference=new ReferenceRevision(input.GetProperty("referenceCatalogId").GetGuid(),input.GetProperty("referenceRevisionId").GetGuid());
        var leg=new FxReportingLegSelection(input.GetProperty("definitionRevisionId").GetGuid(),"fx_eur_usd",input.GetProperty("session").GetString()!,
            input.GetProperty("sessionVersion").GetInt32(),false);
        var eur=new ReferenceKey(reference,"eur");
        var selection=new FxReportingSelection(new(reference,"usd"),FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[new(eur,[leg])]);
        var knownAt=DateTimeOffset.Parse(input.GetProperty("knownAt").GetString()!,System.Globalization.CultureInfo.InvariantCulture);
        FxPnlRateQuery Cash(string at)=>new(eur,DateTimeOffset.Parse(at,System.Globalization.CultureInfo.InvariantCulture),knownAt,FxPnlRateUse.Cash);
        var saturday=Cash("2020-12-19T12:00:00Z");var sunday=Cash("2020-12-20T12:00:00Z");
        await database.WithIdentity("risk","RunScenario",async(connection,ct)=>
        {
            var store=new FxReportingStore(database);
            foreach(var order in new[]{new[]{saturday,sunday},[sunday,saturday]})
            {
                var prepared=await store.Prepare(connection,selection,[..order],new(sunday.At,knownAt),ct);
                if(prepared.Receipts.Length!=2)throw new Exception($"Two weekend payments need two receipts, not {prepared.Receipts.Length}.");
                foreach(var receipt in prepared.Receipts)
                {
                    var day=DateOnly.FromDateTime(receipt.Query.At.UtcDateTime);
                    if(receipt.ProfileInputs.BusinessOn!=day)
                        throw new Exception($"The receipt for cash on {day:yyyy-MM-dd} states the profile of {receipt.ProfileInputs.BusinessOn:yyyy-MM-dd}.");
                    if(receipt.SourceInputs.BusinessOn!=new DateOnly(2020,12,18))
                        throw new Exception($"Weekend cash must read the Friday bundle, not {receipt.SourceInputs.BusinessOn:yyyy-MM-dd}.");
                }
                if(prepared.Receipts.Select(r=>(r.CloseId,r.SourceInputs)).Distinct().Count()!=1)
                    throw new Exception("Both weekend payments must read the one Friday close at the same source coordinates.");
                await store.Reauthorize(connection,prepared.Receipts,ct);
            }
            return 0;
        },CancellationToken.None);
        Console.WriteLine("PASS scheduled FX cash receipts: Saturday and Sunday cash read the Friday close at one cutoff in either order, "+
            "each receipt states its own payment's business day, and every receipt replays.");
    }
}
