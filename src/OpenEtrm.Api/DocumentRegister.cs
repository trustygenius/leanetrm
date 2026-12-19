using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentRegisterRequest(Guid SnapshotId,JsonElement Filter);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentReadRequest(Guid SnapshotId,string Source,Guid Id);
/// <summary>A download; a file whose latest scan reported a detection is handed over only once the reader has acknowledged that.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentDownloadRequest(Guid SnapshotId,string Source,Guid Id,bool AcknowledgeDetection=false);

/// <summary>The scan gate in front of the content store, and the store's one download path.</summary>
internal static class DocumentRegister
{
    internal const string Detected="The malware scanner reported a detection in this file, so it was not stored.";

    internal static IDocumentScanner Scanner(string? endpoint)=>
        string.IsNullOrWhiteSpace(endpoint)?new MissingDocumentScanner():ClamdScanner.Parse(endpoint,TimeSpan.FromSeconds(30));

    /// <summary>States a verdict for these exact bytes. A clean receipt admits them to the store in this transaction only.</summary>
    internal static async Task Record(NpgsqlConnection connection,Guid catalog,byte[] content,string kind,ScanVerdict verdict,CancellationToken ct)
    {
        var receipt=JsonSerializer.Serialize(new{digest=Convert.ToHexStringLower(SHA256.HashData(content)),fileKind=kind,byteSize=content.Length,
            engine=verdict.Engine,engineVersion=verdict.EngineVersion,signatureVersion=verdict.SignatureVersion,
            verdict=verdict.Clean?"clean":"detected",detection=verdict.Detection is {Length:>200} name?name[..200]:verdict.Detection});
        await using var command=ScheduleStore.Command(connection,"SELECT desk.record_scan($1,$2::jsonb)",catalog,receipt);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Whether a command carries a file, told without reading it.</summary>
    internal static bool Offers(JsonElement record,string member)=>record.TryGetProperty(member,out var encoded)&&encoded.ValueKind!=JsonValueKind.Null;

    /// <summary>The file a command offers for storage and its kind, or null when the command carries none.</summary>
    internal static (byte[] Content,string Kind)? Offered(JsonElement record,string member,bool office)=>
        record.TryGetProperty(member,out var encoded)&&encoded.ValueKind!=JsonValueKind.Null
            ?DocumentFile.Admit(encoded.ValueKind==JsonValueKind.String?encoded.GetString():null,
                record.TryGetProperty("filename",out var name)&&name.ValueKind==JsonValueKind.String?name.GetString():null,office)
            :null;

    /// <summary>
    /// Hands over one stored file and records the download. A file stored before the scan gate is scanned first.
    /// A file with a detection is handed over only with the reader's acknowledgement; without it the answer carries
    /// the scan and no content, and no download is recorded.
    /// </summary>
    internal static async Task<object> Download(NpgsqlConnection connection,Guid catalog,IDocumentScanner scanner,DocumentDownloadRequest body,CancellationToken ct)
    {
        async Task<(string Filename,byte[] Content)> Read(bool handed)
        {
            await using var read=ScheduleStore.Command(connection,"SELECT filename,content FROM desk.document_content($1,$2,$3,$4,$5)",
                catalog,body.Source,body.Id,handed,body.AcknowledgeDetection);
            await using var row=await read.ExecuteReaderAsync(ct);
            if(!await row.ReadAsync(ct))throw new MarketDataException("desk_denied",BilateralDesk.Error("desk_denied"));
            return (row.GetString(0),row.GetFieldValue<byte[]>(1));
        }
        var details=JsonDocument.Parse((string)(await ScheduleStore.Command(connection,"SELECT desk.document_details($1,$2,$3)::text",catalog,body.Source,body.Id).ExecuteScalarAsync(ct))!).RootElement;
        var revision=details.GetProperty("revisions").EnumerateArray().First(r=>r.GetProperty("id").GetGuid()==body.Id);
        var scan=revision.GetProperty("scan").Clone();var filename=revision.GetProperty("filename").GetString()!;
        if(scan.GetProperty("state").GetString()=="not_scanned")
        {
            var unscanned=await Read(false);
            var verdict=await scanner.Scan(unscanned.Content,ct);
            await Record(connection,catalog,unscanned.Content,Path.GetExtension(unscanned.Filename).TrimStart('.').ToLowerInvariant(),verdict,ct);
            // No runtime read answers for a bare digest, so the state shown is the verdict just recorded.
            scan=JsonSerializer.SerializeToElement(new{state=verdict.Clean?"clean":"detected",engine=verdict.Engine,engineVersion=verdict.EngineVersion,
                signatureVersion=verdict.SignatureVersion,detection=verdict.Detection});
        }
        if(scan.GetProperty("state").GetString()=="detected"&&!body.AcknowledgeDetection)
            return new{filename,content=(byte[]?)null,scan,needsAcknowledgement=true};
        var handed=await Read(true);
        return new{filename=handed.Filename,content=(byte[]?)handed.Content,scan,needsAcknowledgement=false};
    }
}
