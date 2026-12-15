using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using OpenEtrm.Api;

/// <summary>The workspace's own files alone are compressed, and one cut short never looks whole (D428).</summary>
internal static class SiteFileChecks
{
    internal static async Task Run()
    {
        var script=Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0,20_000).Select(n=>$"const synthetic{n}={n};\n")));
        var files=new Script(script);
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app=builder.Build();
        // Stands in for the request deadline, which ends a request by cancelling it, here halfway through the file.
        app.Use(async(context,next)=>
        {
            using var deadline=new CancellationTokenSource();context.RequestAborted=deadline.Token;
            files.HalfRead=context.Request.Query.ContainsKey("late")?deadline.Cancel:()=>{};
            await next(context);
        });
        app.MapGet("/sign-in",()=>Results.Content("<p>"+new string('t',5_000)+"</p>","text/html"));
        SiteFiles.Use(app,files);
        await app.StartAsync();
        using var client=new HttpClient(new SocketsHttpHandler{AutomaticDecompression=DecompressionMethods.None}){BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(10)};
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip, deflate, br, zstd");

        using(var file=await client.GetAsync("/app.js"))
        {
            await using var sent=new BrotliStream(await file.Content.ReadAsStreamAsync(),CompressionMode.Decompress);
            using var content=new MemoryStream();await sent.CopyToAsync(content);
            if(!file.Content.Headers.ContentEncoding.SequenceEqual(["br"])||!content.ToArray().AsSpan().SequenceEqual(script))
                throw new Exception("A browser must receive a workspace file in Brotli, with the same content.");
        }
        using(var page=await client.GetAsync("/sign-in"))
            if(page.Content.Headers.ContentEncoding.Count!=0)throw new Exception("A page that a route answers must not be compressed.");
        var whole=true;
        try{await client.GetByteArrayAsync("/app.js?late");}
        catch(HttpRequestException){whole=false;}
        if(whole)throw new Exception("A file cut short at the request deadline must not look whole.");
        await app.StopAsync();
        Console.WriteLine("PASS workspace files: compressed for a browser with the same content, no answer of a route compressed, and a file cut short at the request deadline broken off");
    }

    /// <summary>One script, which reports when half of it has been read.</summary>
    sealed class Script(byte[] content):IFileProvider,IFileInfo
    {
        internal Action HalfRead{get;set;}=()=>{};
        public bool Exists=>true;
        public long Length=>content.Length;
        public string? PhysicalPath=>null;
        public string Name=>"app.js";
        public DateTimeOffset LastModified{get;}=new(2020,12,18,0,0,0,TimeSpan.Zero);
        public bool IsDirectory=>false;
        public Stream CreateReadStream()=>new Content(content,HalfRead);
        public IFileInfo GetFileInfo(string path)=>path=="/app.js"?this:new NotFoundFileInfo(path);
        public IDirectoryContents GetDirectoryContents(string path)=>NotFoundDirectoryContents.Singleton;
        public IChangeToken Watch(string filter)=>NullChangeToken.Singleton;

        sealed class Content(byte[] content,Action halfRead):MemoryStream(content,writable:false)
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellation=default)
            {
                if(Position>Length/2)halfRead();
                return base.ReadAsync(buffer,cancellation);
            }
        }
    }
}
