using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

/// <summary>What one engine with one signature set reported for one file. Clean is not a statement that the file is safe.</summary>
public sealed record ScanVerdict(string Engine,string EngineVersion,string SignatureVersion,string? Detection)
{
    public bool Clean=>Detection is null;
}

/// <summary>The scan every file passes before it is stored. A scanner that cannot answer refuses the file.</summary>
public interface IDocumentScanner
{
    Task<ScanVerdict> Scan(ReadOnlyMemory<byte> content,CancellationToken ct);
}

public sealed class DocumentScanException(string code,string message,Exception? inner=null):MarketDataException(code,message,inner);

/// <summary>An installation without a configured scanner stores no file.</summary>
public sealed class MissingDocumentScanner:IDocumentScanner
{
    public Task<ScanVerdict> Scan(ReadOnlyMemory<byte> content,CancellationToken ct)=>
        throw new DocumentScanException("document_scanner_unavailable",ClamdScanner.Unavailable);
}

/// <summary>Client of the ClamAV daemon's stream-scan protocol over TCP. It links none of the engine's code.</summary>
public sealed class ClamdScanner(string host,int port,TimeSpan timeout):IDocumentScanner
{
    internal const string Unavailable="The malware scanner did not answer, so the file was not stored. Try again, or ask an administrator to check the scanner.";
    const int Chunk=64*1024,ReplyLimit=4096;

    /// <summary>`host:port` of the daemon on the internal scanner network.</summary>
    public static ClamdScanner Parse(string endpoint,TimeSpan timeout)
    {
        var cut=endpoint.LastIndexOf(':');
        if(cut<=0||!int.TryParse(endpoint.AsSpan(cut+1),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var port)||port is <1 or >65535)
            throw new InvalidOperationException("The scanner endpoint must be host:port.");
        return new ClamdScanner(endpoint[..cut],port,timeout);
    }

    public async Task<ScanVerdict> Scan(ReadOnlyMemory<byte> content,CancellationToken ct)
    {
        using var bounded=CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(timeout);
        try
        {
            // The version is read on both sides of the scan: a signature reload in between would mislabel the receipt.
            var before=await Exchange("zVERSION\0"u8.ToArray(),default,bounded.Token);
            var reply=await Exchange("zINSTREAM\0"u8.ToArray(),content,bounded.Token);
            var after=await Exchange("zVERSION\0"u8.ToArray(),default,bounded.Token);
            if(before!=after)throw new DocumentScanException("document_scanner_unavailable",Unavailable);
            var (engine,engineVersion,signatures)=Version(before);
            const string prefix="stream: ";
            if(reply=="stream: OK")return new ScanVerdict(engine,engineVersion,signatures,null);
            if(reply.StartsWith(prefix,StringComparison.Ordinal)&&reply.EndsWith(" FOUND",StringComparison.Ordinal)&&reply.Length>prefix.Length+6)
                return new ScanVerdict(engine,engineVersion,signatures,reply[prefix.Length..^6]);
            throw new DocumentScanException("document_scanner_unavailable",Unavailable);
        }
        catch(Exception error) when(error is SocketException or IOException or FormatException||(error is OperationCanceledException&&!ct.IsCancellationRequested))
        {
            throw new DocumentScanException("document_scanner_unavailable",Unavailable,error);
        }
    }

    static (string Engine,string Version,string Signatures) Version(string reply)
    {
        // "ClamAV <engine>/<signature set>/<signature date>"
        var parts=reply.Split('/',3);
        var name=parts[0].Split(' ',2);
        if(parts.Length!=3||name.Length!=2||name.Any(string.IsNullOrWhiteSpace)||parts.Skip(1).Any(string.IsNullOrWhiteSpace))
            throw new FormatException("The scanner did not state its engine and signature versions.");
        return (name[0],name[1],parts[1]+" ("+parts[2].Trim()+")");
    }

    async Task<string> Exchange(byte[] command,ReadOnlyMemory<byte> stream,CancellationToken ct)
    {
        using var client=new TcpClient{NoDelay=true};
        await client.ConnectAsync(host,port,ct);
        await using var wire=client.GetStream();
        await wire.WriteAsync(command,ct);
        if(command.Length==10)
        {
            var length=new byte[4];
            for(var offset=0;offset<stream.Length;offset+=Chunk)
            {
                var part=stream.Slice(offset,Math.Min(Chunk,stream.Length-offset));
                BinaryPrimitives.WriteUInt32BigEndian(length,(uint)part.Length);
                await wire.WriteAsync(length,ct);await wire.WriteAsync(part,ct);
            }
            await wire.WriteAsync(new byte[4],ct);
        }
        await wire.FlushAsync(ct);
        var reply=new byte[ReplyLimit];var read=0;
        while(true)
        {
            var count=await wire.ReadAsync(reply.AsMemory(read),ct);
            if(count==0)throw new IOException("The scanner closed the connection before answering.");
            read+=count;
            var end=Array.IndexOf(reply,(byte)0,0,read);
            if(end>=0)return Encoding.ASCII.GetString(reply,0,end);
            if(read==reply.Length)throw new IOException("The scanner's answer was not terminated.");
        }
    }
}

/// <summary>What the application admits into the content store, decided from the content.</summary>
public static class DocumentFile
{
    public const int MaximumBytes=8*1024*1024;
    public const string Refusal="Choose a PDF of at most 8 MB with a plain filename ending in .pdf.";
    public const string OfficeRefusal="Choose a PDF, or a .docx or .xlsx file without macros, of at most 8 MB with a plain filename.";

    /// <summary>A PDF, for a kind of document that takes nothing else.</summary>
    public static byte[] RequirePdf(string? base64,string? filename)=>Admit(base64,filename,false).Content;

    /// <summary>
    /// The bytes and kind (<c>pdf</c>, <c>docx</c> or <c>xlsx</c>) of an offered file. The kind comes from the content, and
    /// the filename's extension must agree with it. <paramref name="office"/> is whether packaged office files may be offered at all.
    /// </summary>
    public static (byte[] Content,string Kind) Admit(string? base64,string? filename,bool office)
    {
        var refusal=office?OfficeRefusal:Refusal;
        byte[] content;
        try{content=Convert.FromBase64String(base64??"");}
        catch(FormatException){throw new MarketDataException("desk_document",refusal);}
        if(content.Length is <10 or >MaximumBytes||filename is null||filename.Length>180||filename.Any(c=>c is '/' or '\\'||char.IsControl(c)))
            throw new MarketDataException("desk_document",refusal);
        var stated=Path.GetExtension(filename).ToLowerInvariant() switch{".pdf"=>"pdf",".docx" when office=>"docx",".xlsx" when office=>"xlsx",
            _=>throw new MarketDataException("desk_document",refusal)};
        if(stated=="pdf")
        {
            // A file that is a PDF and an archive at once is neither.
            if(!content.AsSpan().StartsWith("%PDF-"u8)||OfficeFile.EndsInArchive(content))throw new MarketDataException("desk_document",refusal);
            return (content,stated);
        }
        if(OfficeFile.Validate(content)!=stated)
            throw new OfficeFileRefusal("extension","The file's name says one kind of file and its content another. Save it again under the right extension, or file a PDF.");
        return (content,stated);
    }
}
