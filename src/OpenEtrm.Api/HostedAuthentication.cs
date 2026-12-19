using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

namespace OpenEtrm.Api;

public sealed record HostedIdentity(Guid PrincipalId, string Issuer, string Subject, string Login, string Name, DateTimeOffset Ends);
// The sign-in session an application session belongs to: the digest that names it to the database, and when it ends
// (docs/ai-assistant.md §11).
public sealed record HostedSignIn(string Digest, DateTimeOffset Ends);

public sealed class HostedAuthentication : IAsyncDisposable
{
    private const string Scheme = "LocalAccount";
    private readonly NpgsqlDataSource source;
    private readonly HostedConfiguration settings;
    // Unknown accounts perform the same supported password verification work.
    private readonly string dummyHash = HostedAccess.RehashPassword(HostedAccess.NewToken());
    private readonly SemaphoreSlim hashWork;
    public HostedAuthentication(HostedConfiguration settings)
    {
        this.settings = settings;
        hashWork=new(settings.Limits.PasswordHashers,settings.Limits.PasswordHashers);
        source = NpgsqlDataSource.Create(HostedConfiguration.Connection(settings.AuthenticatorConnectionFile).ConnectionString);
    }
    public static void Configure(WebApplicationBuilder builder, HostedConfiguration settings)
    {
        builder.Services.AddDataProtection().SetApplicationName("OpenEtrm:" + settings.InstallationId)
            .PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(settings.StateDirectory, "keys")))
            .ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(settings.ProtectionCertificateFile,null));
        builder.Services.AddHttpContextAccessor();
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1; o.KnownProxies.Clear(); o.KnownIPNetworks.Clear();
            o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(settings.TrustedProxyNetwork));
        });
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy("local-auth", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
                { PermitLimit = settings.Limits.SignInAttemptsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
        });
        builder.Services.AddAuthentication(Scheme).AddCookie(Scheme, o =>
        {
            o.Cookie.Name = "__Host-openetrm_account"; o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy = CookieSecurePolicy.Always; o.Cookie.Path = "/";
            o.SlidingExpiration = false;
            o.Events.OnValidatePrincipal = async c =>
            {
                var authentication = c.HttpContext.RequestServices.GetRequiredService<HostedAuthentication>();
                var token = c.Principal?.FindFirstValue("session");
                var identity = token is null ? null : await authentication.Identity(token, c.HttpContext.RequestAborted);
                if (identity is null || c.Principal?.FindFirstValue(ClaimTypes.NameIdentifier) != identity.Subject)
                { c.RejectPrincipal(); await c.HttpContext.SignOutAsync(Scheme); }
                else c.HttpContext.Items[typeof(HostedIdentity)] = identity;
            };
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
        });
    }
    public static HostedIdentity Current(HttpContext context) => context.Items[typeof(HostedIdentity)] as HostedIdentity
        ?? throw new PreviewDeniedException();
    public static string SessionDigest(HttpContext context) => HostedAccess.TokenDigest(context.User.FindFirstValue("session")??throw new PreviewDeniedException());
    public static HostedSignIn SignIn(HttpContext context) => new(SessionDigest(context), Current(context).Ends);
    public async Task<HostedIdentity?> Identity(string token, CancellationToken ct)
    {
        string digest;
        try { digest = HostedAccess.TokenDigest(token); } catch (ArgumentException) { return null; }
        await using var command = source.CreateCommand("SELECT * FROM security.hosted_session_info($1)");
        command.Parameters.AddWithValue(digest);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        if (reader.GetString(1) != settings.IdentityIssuer || reader.GetGuid(5) != Tenant || reader.GetGuid(6) != Workspace) return null;
        return new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(7));
    }
    public Guid Tenant { private get; set; }
    public Guid Workspace { private get; set; }
    public async Task<string[]> EndedSessions(string[] digests,CancellationToken ct)
    {
        if(digests.Length==0)return [];
        await using var command=source.CreateCommand("SELECT d.digest FROM unnest($1::text[]) d(digest) WHERE NOT EXISTS(SELECT 1 FROM security.hosted_session_info(d.digest))");
        command.Parameters.AddWithValue(digests);var ended=new List<string>();
        await using var reader=await command.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))ended.Add(reader.GetString(0));
        return ended.ToArray();
    }
    // Told of each sign-out once its session is revoked, with the session's digest and subject, so the session's streams
    // end at once (docs/ai-assistant.md §11).
    public Action<string, string>? SignedOut { private get; set; }
    public void Map(WebApplication app)
    {
        var auth = app.MapGroup("/auth");
        auth.MapGet("", async (HttpContext c, IAntiforgery antiforgery) =>
        {
            var csrf = HtmlEncoder.Default.Encode(antiforgery.GetAndStoreTokens(c).RequestToken!);
            var policy=await AccessPolicy(c.RequestAborted);
            return Results.Content(Page(csrf,policy.GetProperty("values").GetProperty("passwordMinimum").GetInt32()), "text/html; charset=utf-8");
        });
        auth.MapGet("/script.js", () => Results.Content("""
            const signin=document.getElementById('signin'),claim=document.getElementById('claim'),message=document.getElementById('message'),wait=document.getElementById('auth-wait'),waitTitle=document.getElementById('wait-title'),waitStatus=document.getElementById('wait-status'),waitLog=document.getElementById('wait-log');
            let mode='signin',pending=false;
            const token=location.hash.startsWith('#invite=')?location.hash.slice(8):'';
            if(token){document.getElementById('invitation').value=token;mode='claim';claim.hidden=false;signin.hidden=true;history.replaceState(null,'','/auth');}
            if(location.search==='?claimed=1')message.textContent='Password set. Sign in with your chosen login.';
            if(location.search==='?failed=1')message.textContent='Sign-in or invitation could not be verified. Check your details or request a new invitation.';
            function showWait(title,status,steps){
              pending=true;signin.hidden=true;claim.hidden=true;message.hidden=true;
              waitTitle.textContent=title;waitStatus.textContent=status;
              waitLog.replaceChildren(...steps.map(([state,label])=>{
                const li=document.createElement('li'),mark=document.createElement('span'),text=document.createElement('span');
                li.dataset.state=state;mark.className=state==='active'?'step-mark step-spin':'step-mark';mark.setAttribute('aria-hidden','true');
                if(state==='done')mark.textContent='✓';else if(state==='pending')mark.textContent='·';
                text.textContent=label;li.append(mark,text);return li;
              }));
              wait.hidden=false;
            }
            signin.addEventListener('submit',event=>{
              if(pending){event.preventDefault();return;}
              showWait('Signing in','Verifying credentials and establishing session…',[
                ['done','Credentials submitted'],
                ['active','Verifying credentials and access policy'],
                ['pending','Opening authenticated workspace'],
              ]);
            });
            claim.addEventListener('submit',event=>{
              if(pending){event.preventDefault();return;}
              showWait('Setting up account','Verifying invitation and saving credentials…',[
                ['done','Invitation details submitted'],
                ['active','Validating invitation and password policy'],
                ['pending','Returning to sign-in'],
              ]);
            });
            window.addEventListener('pageshow',event=>{
              if(!event.persisted||!pending)return;
              pending=false;wait.hidden=true;message.hidden=false;signin.hidden=mode!=='signin';claim.hidden=mode!=='claim';
            });
            """, "text/javascript"));
        auth.MapGet("/style.css",()=>Results.Content("""
            /* The application's theme (web/src/app.css), whose stylesheet this page is served without: its colours are that theme's tokens. */
            :root{color-scheme:dark}*{box-sizing:border-box}body{margin:0;background:#070a13;color:#f3f5fa;font:16px/1.5 "Avenir Next","Segoe UI",system-ui,-apple-system,sans-serif;min-height:100vh;display:grid;place-items:center;padding:24px}main{width:100%;max-width:440px;background:#0d1220;border:1px solid #1e2740;border-radius:14px;padding:36px;box-shadow:0 12px 40px rgb(0 0 0/.6)}
            h1{display:flex;align-items:center;gap:10px;font:700 27px/1.2 "Iowan Old Style","Palatino Linotype",Georgia,serif;margin:0 0 12px;letter-spacing:-.7px}
            .brand-icon{width:32px;height:32px;fill:#f5661b}
            .brand-name sup{margin-left:.12em;font:600 .54em/0 system-ui,sans-serif;vertical-align:super;letter-spacing:0}
            #message{font-size:14px;color:#b9c1d6;margin-bottom:24px}label{display:grid;gap:7px;font-size:14px;font-weight:600;color:#b9c1d6}input{width:100%;padding:11px 12px;border:1px solid #2f3b5c;border-radius:6px;background:#111728;color:#f3f5fa;font:inherit}input:focus,button:focus-visible{outline:2px solid #8bb6ff;outline-offset:2px}button{width:100%;border:0;border-radius:6px;background:#3462ff;color:#fff;padding:12px;font:600 15px system-ui;cursor:pointer;margin-top:10px}button:hover{background:#2a54e6}.wait{display:grid;gap:16px;margin-top:12px;padding-top:18px;border-top:1px solid #1e2740}.wait-head{display:flex;align-items:center;justify-content:space-between;gap:12px}.eyebrow{font-size:11px;font-weight:600;letter-spacing:.08em;text-transform:uppercase;color:#a9c8ff;margin-bottom:2px}.wait h2{font-size:18px;font-weight:600;margin:0;color:#f3f5fa}.spinner{width:24px;height:24px;flex-shrink:0;border-radius:50%;border:2.5px solid #2f3b5c;border-top-color:#8bb6ff;border-right-color:#3462ff;animation:auth-spin .85s linear infinite}.wait-status{margin:0;font-size:13.5px;color:#b9c1d6}.progress{position:relative;height:6px;width:100%;overflow:hidden;border-radius:999px;background:#182035;border:1px solid #1e2740}.progress-bar{position:absolute;inset:0 auto 0 0;width:38%;border-radius:999px;background:linear-gradient(90deg,#3462ff,#8bb6ff);animation:auth-progress 1.2s ease-in-out -.35s infinite}.wait-log{list-style:none;margin:0;padding:12px 14px;background:#111728;border:1px solid #1e2740;border-radius:8px;display:grid;gap:9px;font-size:13px;line-height:1.45;color:#b9c1d6}.wait-log li{display:grid;grid-template-columns:16px minmax(0,1fr);gap:10px;align-items:start}.wait-log li[data-state=active]{color:#f3f5fa;font-weight:600}.wait-log li[data-state=pending]{color:#8d97b0}.step-mark{display:inline-grid;place-items:center;width:14px;height:14px;margin-top:2px;font-size:12px;font-weight:700;color:#8d97b0}.wait-log li[data-state=done] .step-mark{color:#8fe0b4}.step-spin{width:12px;height:12px;margin:4px 0 0 1px;border-radius:50%;border:2px solid #2f3b5c;border-top-color:#8bb6ff;animation:auth-spin .8s linear infinite}@keyframes auth-spin{to{transform:rotate(360deg)}}@keyframes auth-progress{from{transform:translateX(-100%)}to{transform:translateX(280%)}}@media(prefers-reduced-motion:reduce){.spinner,.step-spin{animation:none}.progress-bar{animation:none;width:100%;opacity:.55}}[hidden]{display:none!important}
            ""","text/css"));
        auth.MapPost("/claim", async (HttpContext c) =>
        {
            if(c.User.Identity?.IsAuthenticated==true)return Results.StatusCode(409);
            var form = await c.Request.ReadFormAsync(c.RequestAborted);
            string login, digest, hash;int passwordLength;Guid expectedPolicy;
            try
            {
                login = HostedAccess.Login(form["login"].ToString());
                digest = HostedAccess.TokenDigest(form["invitation"].ToString());
                var policy=await AccessPolicy(c.RequestAborted,digest);
                expectedPolicy=policy.GetProperty("revisionId").GetGuid();
                var minimum=policy.GetProperty("values").GetProperty("passwordMinimum").GetInt32();
                var password = form["password"].ToString();passwordLength=password.Length;HostedAccess.Password(password,minimum);
                await hashWork.WaitAsync(c.RequestAborted);
                try { hash = HostedAccess.HashPassword(password,minimum); } finally { hashWork.Release(); }
            }
            catch (ArgumentException) { return Results.Redirect("/auth?failed=1"); }
            await using var command = source.CreateCommand("SELECT security.claim_hosted_invitation($1,$2,$3,$4,$5,$6)");
            foreach (var value in new[] { digest, login, form["name"].ToString(), hash }) command.Parameters.AddWithValue(value);
            command.Parameters.AddWithValue(passwordLength);command.Parameters.AddWithValue(expectedPolicy);
            return Results.Redirect(await command.ExecuteScalarAsync(c.RequestAborted) is Guid ? "/auth?claimed=1" : "/auth?failed=1");
        }).RequireRateLimiting("local-auth");
        auth.MapPost("/login", async (HttpContext c) =>
        {
            if(c.User.Identity?.IsAuthenticated==true)return Results.Redirect("/");
            var form = await c.Request.ReadFormAsync(c.RequestAborted);
            string? login;
            try { login = HostedAccess.Login(form["login"].ToString()); }
            catch (ArgumentException) { login = null; }
            Guid id = Guid.Empty; long version = 0; string hash = dummyHash;
            await using (var lookup = source.CreateCommand("SELECT * FROM security.hosted_login_lookup($1)"))
            {
                lookup.Parameters.AddWithValue(login??"");
                await using var reader = await lookup.ExecuteReaderAsync(c.RequestAborted);
                if (await reader.ReadAsync(c.RequestAborted)) { id = reader.GetGuid(0); hash = reader.GetString(1); version = reader.GetInt64(2); }
            }
            PasswordVerificationResult verification;string replacement;
            await hashWork.WaitAsync(c.RequestAborted);
            try { verification=HostedAccess.CheckPassword(hash,form["password"].ToString());replacement=verification==PasswordVerificationResult.SuccessRehashNeeded?HostedAccess.RehashPassword(form["password"].ToString()):hash; } finally { hashWork.Release(); }
            var token = HostedAccess.NewToken();
            await using var finish = source.CreateCommand("SELECT security.finish_hosted_login($1,$2,$3,$4,$5,$6)");
            finish.Parameters.AddWithValue(id); finish.Parameters.AddWithValue(version); finish.Parameters.AddWithValue(hash);
            finish.Parameters.AddWithValue(verification!=PasswordVerificationResult.Failed && id != Guid.Empty); finish.Parameters.AddWithValue(HostedAccess.TokenDigest(token));finish.Parameters.AddWithValue(replacement);
            if (await finish.ExecuteScalarAsync(c.RequestAborted) is not Guid || await Identity(token, c.RequestAborted) is not {} identity)
                return Results.Redirect("/auth?failed=1");
            var claims = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, identity.Subject), new("session", token)], Scheme);
            c.Response.Cookies.Delete("__Host-openetrm_workspace",new CookieOptions{Secure=true,Path="/"});
            await c.SignInAsync(Scheme, new ClaimsPrincipal(claims), new AuthenticationProperties { IsPersistent = false, ExpiresUtc=identity.Ends });
            return Results.Redirect("/");
        }).RequireRateLimiting("local-auth");
        app.MapPost("/api/logout", async (HttpContext c) =>
        {
            var token = c.User.FindFirstValue("session") ?? throw new PreviewDeniedException();
            var digest = HostedAccess.TokenDigest(token);
            await using var command = source.CreateCommand("SELECT security.revoke_hosted_session($1)");
            command.Parameters.AddWithValue(digest); await command.ExecuteNonQueryAsync(c.RequestAborted);
            SignedOut?.Invoke(digest, Current(c).Subject);
            await c.SignOutAsync(Scheme); c.Response.Cookies.Delete("__Host-openetrm_workspace",new CookieOptions{Secure=true,Path="/"}); return Results.Ok(new{signedOut=true});
        }).WithMetadata(new PreviewScope("baseline"));
    }
    async Task<System.Text.Json.JsonElement> AccessPolicy(CancellationToken ct,string? invitation=null)
    {
        await using var command=source.CreateCommand(invitation is null?"SELECT security.hosted_access_policy($1,$2)::text":"SELECT security.invitation_access_policy($1)::text");
        if(invitation is null){command.Parameters.AddWithValue(Tenant);command.Parameters.AddWithValue(Workspace);}
        else command.Parameters.AddWithValue(invitation);
        if(await command.ExecuteScalarAsync(ct) is not string text)throw new ArgumentException("The invitation could not be verified.");
        var policy=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(text);
        if(invitation is not null&&(policy.GetProperty("tenantId").GetGuid()!=Tenant||policy.GetProperty("workspaceId").GetGuid()!=Workspace))
            throw new ArgumentException("The invitation belongs to another workspace.");
        return policy;
    }
    public static bool IsWorkspacePath(PathString path, Microsoft.Extensions.FileProviders.IFileProvider files)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value) || value == "/") return true;
        var file = files.GetFileInfo(value);
        return file.Exists && !file.IsDirectory;
    }
    public static string Page(string csrf,int minimum) => $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="dark"><meta name="robots" content="noindex, nofollow"><title>LeanETRM · Sign in</title><link rel="stylesheet" href="/auth/style.css"></head>
        <body><main><h1><svg class="brand-icon" viewBox="0 0 36 36" aria-hidden="true"><path d="M2 17a16 16 0 0 1 32 0H2ZM0 20h36l-4 4H4ZM6 27h24l-5 3H11ZM13 33h10l-3 3h-4Z"/></svg><span class="brand-name">LeanETRM<sup aria-hidden="true">™</sup></span></h1><p id="message">Private workspace. Sign in with your invited account.</p>
        <form id="signin" method="post" action="/auth/login"><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><p><label>Login <input name="login" autocomplete="username" required maxlength="48"></label></p><p><label>Password <input name="password" type="password" autocomplete="current-password" required maxlength="1024"></label></p><button>Sign in</button></form>
        <form id="claim" method="post" action="/auth/claim" hidden><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><input id="invitation" type="hidden" name="invitation"><p><label>Login <input name="login" autocomplete="username" pattern="[a-z][a-z0-9_]{0,47}" required maxlength="48"></label></p><p><label>Display name <input name="name" autocomplete="name" required maxlength="80"></label></p><p><label>Choose password <input name="password" type="password" autocomplete="new-password" required minlength="{{minimum}}" maxlength="1024"></label></p><button>Set password</button></form>
        <section id="auth-wait" class="wait" hidden aria-live="polite"><div class="wait-head"><div><div class="eyebrow">AUTHENTICATION</div><h2 id="wait-title">Signing in</h2></div><span class="spinner" aria-hidden="true"></span></div><p id="wait-status" class="wait-status" role="status">Verifying credentials and establishing session…</p><div class="progress" role="progressbar" aria-labelledby="wait-status" aria-valuetext="In progress"><span class="progress-bar"></span></div><ol id="wait-log" class="wait-log" aria-label="Sign-in activity log"></ol></section>
        </main><script src="/auth/script.js"></script></body></html>
        """;
    public async ValueTask DisposeAsync() { await source.DisposeAsync(); hashWork.Dispose(); }
}
