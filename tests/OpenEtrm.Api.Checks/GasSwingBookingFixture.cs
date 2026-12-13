using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api;

// Generate and publish retained programs using the same managed staging and native commands as booking.
// The preview runner owns these disposable databases, including its synthetic roles and close frames.
internal static class GasSwingBookingFixture
{
    private static async Task<(PreviewManifest Manifest, NpgsqlConnectionStringBuilder Authenticator, NpgsqlConnectionStringBuilder Runtime, GasCompositionRequest Body)> Load(string root, string input)
    {
        var runtime = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("OPENETRM_PREVIEW_RUNTIME"));
        var authenticator = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("OPENETRM_PREVIEW_AUTHENTICATOR"));
        if(authenticator.Database!=runtime.Database || authenticator.Host!=root || authenticator.Port!=runtime.Port ||
            authenticator.Username!="preview_authenticator" || runtime.Username!="preview_runtime" || runtime.Database is not ("postgres" or "preview_swing_0402" or "preview_swing_fresh") || runtime.Host!=root || !File.Exists(Path.Combine(root,".openetrm-preview")))
            throw new InvalidOperationException("Require an owned gas swing fixture database of this preview.");
        authenticator.Timezone = runtime.Timezone = "UTC";
        // The 1200-day program seal takes 12-54 s on a shared two-lane CI runner; the 30 s driver default is a hang guard, not a budget.
        authenticator.CommandTimeout = runtime.CommandTimeout = 150;
        var manifest = JsonSerializer.Deserialize<PreviewManifest>(await File.ReadAllTextAsync(Path.Combine(root,"manifest.json")),JsonSerializerOptions.Web)!;
        var body = JsonSerializer.Deserialize<GasCompositionRequest>(await File.ReadAllTextAsync(input),JsonSerializerOptions.Web)!;
        if(runtime.Database!="postgres" && body.SwingRights is {Length:>0})throw new InvalidOperationException("Use ordinary published terms for predecessor setup.");
        return (manifest,authenticator,runtime,body);
    }

    internal static async Task Book(string root,string input)
    {
        var (manifest,authenticator,runtime,body)=await Load(root,input);
        await using var database = new PreviewDatabase(manifest,authenticator,runtime);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var frame=await database.WithIdentity("trader",null,(connection,ct)=>
            MarketCloses.Frame(connection,database.Manifest.CatalogId,body.SnapshotId,null,ct),timeout.Token);
        var receipt=await new GasCompositionStore(database).Book("trader",frame,body,false,timeout.Token);
        Console.WriteLine(receipt.GetRawText());
    }

    internal static async Task BookManifest(string root,string input,string at)
    {
        var (manifest,authenticator,runtime,body)=await Load(root,input);
        var instant=DateTimeOffset.Parse(at,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal);
        var session=new PreviewSession(manifest);
        var frame=session.Frames.Values.Single(f=>f.PpaBundle is null && f.At==instant);
        await using var database = new PreviewDatabase(manifest,authenticator,runtime);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var receipt=await new GasCompositionStore(database).Book("trader",frame,body with{SnapshotId=frame.Id},false,timeout.Token);
        Console.WriteLine(receipt.GetRawText());
    }
}
