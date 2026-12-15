using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace OpenEtrm.Api;

/// <summary>Sends the workspace's own pages, scripts and styles (D428).</summary>
internal static class SiteFiles
{
    /// <summary>Serves <paramref name="files"/> to requests that no route handles, compressed for a client that accepts it.
    /// These files hold no session or business data, which the size of a compressed answer could reveal.</summary>
    internal static void Use(WebApplication app,IFileProvider files)
    {
        // A visit downloads each file whole, so unlike a read a smaller answer is worth more processor time.
        var compression=new ResponseCompressionOptions{EnableForHttps=true,MimeTypes=["text/html","text/css","text/javascript"]};
        compression.Providers.Add(new BrotliCompressionProvider(Options.Create(new BrotliCompressionProviderOptions{Level=CompressionLevel.Optimal})));
        compression.Providers.Add(new GzipCompressionProvider(Options.Create(new GzipCompressionProviderOptions{Level=CompressionLevel.Optimal})));
        app.UseDefaultFiles(new DefaultFilesOptions{FileProvider=files});
        app.UseWhen(c=>c.GetEndpoint() is null,branch=>
        {
            branch.UseMiddleware<ResponseCompressionMiddleware>(new ResponseCompressionProvider(app.Services,Options.Create(compression)));
            // The file handler stops without an error at the request deadline. A compressed answer states no length to fall
            // short of, so one cut short there is broken off, or a browser would take it for the whole file.
            branch.Use(async(c,next)=>{await next(c);if(c.RequestAborted.IsCancellationRequested)c.Abort();});
        });
        app.UseStaticFiles(new StaticFileOptions{FileProvider=files});
    }
}
