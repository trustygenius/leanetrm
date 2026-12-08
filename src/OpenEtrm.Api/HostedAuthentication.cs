using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace OpenEtrm.Api;

public sealed record HostedIdentity(Guid PrincipalId, string Issuer, string Subject, string Login, string Name, DateTimeOffset Ends);
// The sign-in session an application session belongs to: the digest that names it to the database, and when it ends
// (docs/ai-assistant.md §11).
public sealed record HostedSignIn(string Digest, DateTimeOffset Ends);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangePasswordRequest(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string CurrentPassword,
    [property: JsonRequired] string NewPassword);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetRecoveryEmailRequest(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Email);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RemoveRecoveryEmailRequest(
    [property: JsonRequired] Guid OperationId);

public sealed class HostedAuthentication : IAsyncDisposable
{
    private sealed record ForgotMailWork(string TokenDigest, HostedMailMessage Message);
    private const string Scheme = "LocalAccount";
    private readonly NpgsqlDataSource source;
    private readonly HostedConfiguration settings;
    private readonly CredentialCustody custody;
    private readonly HostedMailSender? mail;
    private readonly Channel<ForgotMailWork>? forgotChannel;
    private readonly CancellationTokenSource? forgotShutdown;
    private readonly Task? forgotWorker;
    // Unknown accounts perform the same supported password verification work.
    private readonly string dummyHash = HostedAccess.RehashPassword(HostedAccess.NewToken());
    private readonly SemaphoreSlim hashWork;
    public HostedAuthentication(HostedConfiguration settings, CredentialCustody custody, HostedMailSender? mail = null)
    {
        this.settings = settings;
        this.custody = custody;
        this.mail = mail;
        hashWork=new(settings.Limits.PasswordHashers,settings.Limits.PasswordHashers);
        source = NpgsqlDataSource.Create(HostedConfiguration.Connection(settings.AuthenticatorConnectionFile).ConnectionString);
        if (mail is not null)
        {
            forgotChannel = Channel.CreateBounded<ForgotMailWork>(new BoundedChannelOptions(64)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
            forgotShutdown = new CancellationTokenSource();
            forgotWorker = RunForgotMailWorker(forgotChannel.Reader, forgotShutdown.Token);
        }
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
            return Results.Content(Page(csrf,policy.GetProperty("values").GetProperty("passwordMinimum").GetInt32(), mail is not null), "text/html; charset=utf-8");
        });
        auth.MapGet("/script.js", () => Results.Content("""
            const signin=document.getElementById('signin'),claim=document.getElementById('claim'),msg=document.getElementById('message'),wait=document.getElementById('auth-wait'),waitTitle=document.getElementById('wait-title'),waitStatus=document.getElementById('wait-status'),waitLog=document.getElementById('wait-log');
            const forms=['signin','claim','forgot','reset','verify-email'].map(id=>document.getElementById(id)).filter(Boolean);
            let mode='signin',pending=false;
            function showForm(id,text){mode=id;for(const f of forms)f.hidden=f.id!==id;if(text)msg.textContent=text;}
            const hash=location.hash;
            if(hash.startsWith('#invite=')){document.getElementById('invitation').value=hash.slice(8);showForm('claim');history.replaceState(null,'','/auth');}
            else if(hash.startsWith('#reset=')){document.getElementById('reset-token').value=hash.slice(7);showForm('reset','Choose a new password for your account.');history.replaceState(null,'','/auth');}
            else if(hash.startsWith('#verify-email=')){document.getElementById('verify-token').value=hash.slice(14);showForm('verify-email','Confirm this email address as the recovery address for your account.');history.replaceState(null,'','/auth');}
            else if(hash==='#forgot'&&document.getElementById('forgot')){showForm('forgot','Enter your workspace login or verified recovery email to receive a reset link.');history.replaceState(null,'','/auth');}
            const forgotLink=document.getElementById('forgot-link');
            if(forgotLink)forgotLink.addEventListener('click',e=>{e.preventDefault();showForm('forgot','Enter your workspace login or verified recovery email to receive a reset link.');});
            const backLink=document.getElementById('back-signin-forgot');
            if(backLink)backLink.addEventListener('click',e=>{e.preventDefault();showForm('signin','Private workspace. Sign in with your invited account.');});
            const messages={'?claimed=1':'Password set. Sign in with your chosen login.',
              '?reset=1':'Password reset. Sign in with your new password.',
              '?forgot=1':'If an active account matches and has a verified recovery email, a reset link has been sent.',
              '?verified=1':'Recovery email verified. You can return to your workspace tab or sign in below.',
              '?failed=1':'Sign-in or verification link could not be verified. Check your details or request a new link.'};
            if(messages[location.search])msg.textContent=messages[location.search];
            function showWait(title,status,steps){
              pending=true;for(const f of forms)f.hidden=true;msg.hidden=true;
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
            const forgotForm=document.getElementById('forgot');
            if(forgotForm)forgotForm.addEventListener('submit',event=>{
              if(pending){event.preventDefault();return;}
              showWait('Requesting password reset','Checking account recovery settings…',[
                ['done','Reset request submitted'],
                ['active','Scheduling recovery email if an active account matches'],
                ['pending','Returning to sign-in'],
              ]);
            });
            const resetForm=document.getElementById('reset');
            if(resetForm)resetForm.addEventListener('submit',event=>{
              if(pending){event.preventDefault();return;}
              const pw=document.getElementById('reset-password').value,cf=document.getElementById('reset-confirm').value;
              if(pw!==cf){event.preventDefault();msg.textContent='The two new password entries do not match.';return;}
              showWait('Resetting password','Verifying reset link and saving new password…',[
                ['done','New password submitted'],
                ['active','Validating reset token and revoking prior sessions'],
                ['pending','Returning to sign-in'],
              ]);
            });
            const verifyForm=document.getElementById('verify-email');
            if(verifyForm)verifyForm.addEventListener('submit',event=>{
              if(pending){event.preventDefault();return;}
              showWait('Confirming recovery email','Verifying link and updating account…',[
                ['done','Confirmation submitted'],
                ['active','Validating single-use verification link'],
                ['pending','Returning to sign-in'],
              ]);
            });
            window.addEventListener('pageshow',event=>{
              if(!event.persisted||!pending)return;
              pending=false;wait.hidden=true;msg.hidden=false;showForm(mode);
            });
            """, "text/javascript"));
        auth.MapGet("/style.css",()=>Results.Content("""
            /* The application's theme (web/src/app.css), whose stylesheet this page is served without: its colours are that theme's tokens. */
            :root{color-scheme:dark}*{box-sizing:border-box}body{margin:0;background:#070a13;color:#f3f5fa;font:16px/1.5 "Avenir Next","Segoe UI",system-ui,-apple-system,sans-serif;min-height:100vh;display:grid;place-items:center;padding:24px}main{width:100%;max-width:440px;background:#0d1220;border:1px solid #1e2740;border-radius:14px;padding:36px;box-shadow:0 12px 40px rgb(0 0 0/.6)}h1{display:flex;align-items:center;gap:10px;font-size:27px;font-weight:650;margin:0 0 12px;letter-spacing:-.7px}.mark{display:inline-grid;place-items:center;width:27px;height:30px;padding-right:2px;border-radius:6px;background:linear-gradient(135deg,#8bb6ff,#ffb267);color:#070a13;font:italic 25px/1 "Iowan Old Style","Palatino Linotype",Georgia,serif;letter-spacing:0}#message{font-size:14px;color:#b9c1d6;margin-bottom:24px}label{display:grid;gap:7px;font-size:14px;font-weight:600;color:#b9c1d6}input{width:100%;padding:11px 12px;border:1px solid #2f3b5c;border-radius:6px;background:#111728;color:#f3f5fa;font:inherit}input:focus,button:focus-visible,a:focus-visible{outline:2px solid #8bb6ff;outline-offset:2px}button{width:100%;border:0;border-radius:6px;background:#3462ff;color:#fff;padding:12px;font:600 15px system-ui;cursor:pointer;margin-top:10px}button:hover{background:#2a54e6}.auth-links{margin:16px 0 0;font-size:14px;text-align:center}.auth-links a{color:#8bb6ff;text-decoration:none}.auth-links a:hover{text-decoration:underline}.wait{display:grid;gap:16px;margin-top:12px;padding-top:18px;border-top:1px solid #1e2740}.wait-head{display:flex;align-items:center;justify-content:space-between;gap:12px}.eyebrow{font-size:11px;font-weight:600;letter-spacing:.08em;text-transform:uppercase;color:#a9c8ff;margin-bottom:2px}.wait h2{font-size:18px;font-weight:600;margin:0;color:#f3f5fa}.spinner{width:24px;height:24px;flex-shrink:0;border-radius:50%;border:2.5px solid #2f3b5c;border-top-color:#8bb6ff;border-right-color:#3462ff;animation:auth-spin .85s linear infinite}.wait-status{margin:0;font-size:13.5px;color:#b9c1d6}.progress{position:relative;height:6px;width:100%;overflow:hidden;border-radius:999px;background:#182035;border:1px solid #1e2740}.progress-bar{position:absolute;inset:0 auto 0 0;width:38%;border-radius:999px;background:linear-gradient(90deg,#3462ff,#8bb6ff);animation:auth-progress 1.2s ease-in-out -.35s infinite}.wait-log{list-style:none;margin:0;padding:12px 14px;background:#111728;border:1px solid #1e2740;border-radius:8px;display:grid;gap:9px;font-size:13px;line-height:1.45;color:#b9c1d6}.wait-log li{display:grid;grid-template-columns:16px minmax(0,1fr);gap:10px;align-items:start}.wait-log li[data-state=active]{color:#f3f5fa;font-weight:600}.wait-log li[data-state=pending]{color:#8d97b0}.step-mark{display:inline-grid;place-items:center;width:14px;height:14px;margin-top:2px;font-size:12px;font-weight:700;color:#8d97b0}.wait-log li[data-state=done] .step-mark{color:#8fe0b4}.step-spin{width:12px;height:12px;margin:4px 0 0 1px;border-radius:50%;border:2px solid #2f3b5c;border-top-color:#8bb6ff;animation:auth-spin .8s linear infinite}@keyframes auth-spin{to{transform:rotate(360deg)}}@keyframes auth-progress{from{transform:translateX(-100%)}to{transform:translateX(280%)}}@media(prefers-reduced-motion:reduce){.spinner,.step-spin{animation:none}.progress-bar{animation:none;width:100%;opacity:.55}}[hidden]{display:none!important}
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
                if(policy.TryGetProperty("channel",out var ch)&&ch.GetString()=="self_service")
                    return Results.Redirect("/auth?failed=1");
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
        auth.MapPost("/forgot", async (HttpContext c) =>
        {
            if (mail is null || forgotChannel is null) return Results.StatusCode(StatusCodes.Status404NotFound);
            if (c.User.Identity?.IsAuthenticated == true) return Results.Redirect("/");
            try
            {
                var form = await c.Request.ReadFormAsync(c.RequestAborted);
                var identifier = form["identifier"].ToString().Trim();
                if (identifier.Length is >= 1 and <= 254)
                {
                    var rawTokens = Enumerable.Range(0, 5).Select(_ => HostedAccess.NewToken()).ToArray();
                    var digests = rawTokens.Select(HostedAccess.TokenDigest).ToArray();
                    await using var command = source.CreateCommand("SELECT security.request_hosted_password_reset($1,$2,$3,$4,$5)::text");
                    command.Parameters.AddWithValue(identifier);
                    command.Parameters.AddWithValue(settings.IdentityIssuer);
                    command.Parameters.AddWithValue(Tenant);
                    command.Parameters.AddWithValue(Workspace);
                    command.Parameters.AddWithValue(digests);
                    if (await command.ExecuteScalarAsync(c.RequestAborted) is string json)
                    {
                        using var doc = JsonDocument.Parse(json);
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            var login = item.GetProperty("login").GetString()!;
                            var email = item.GetProperty("email").GetString()!;
                            var idx = item.GetProperty("tokenIndex").GetInt32();
                            var link = $"{settings.PublicOrigin}/auth#reset={rawTokens[idx]}";
                            var body = $"A password reset was requested for LeanETRM workspace login '{login}'.\n\n"
                                + $"Open this link within 30 minutes to choose a new password:\n{link}\n\n"
                                + "If you did not request this reset, you can ignore this email; your current password remains unchanged.";
                            var work = new ForgotMailWork(
                                digests[idx],
                                new HostedMailMessage(email, "Reset your LeanETRM password", body, "password_reset", Guid.NewGuid()));
                            if (!forgotChannel.Writer.TryWrite(work))
                            {
                                await using var revoke = source.CreateCommand("SELECT security.revoke_hosted_invitation($1)");
                                revoke.Parameters.AddWithValue(digests[idx]);
                                await revoke.ExecuteNonQueryAsync(CancellationToken.None);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (c.RequestAborted.IsCancellationRequested)
            {
                // Return the identical neutral redirect rather than leaking existence via 503.
            }
            return Results.Redirect("/auth?forgot=1");
        }).RequireRateLimiting("local-auth");
        auth.MapPost("/reset", async (HttpContext c) =>
        {
            if (c.User.Identity?.IsAuthenticated == true) return Results.Redirect("/");
            var form = await c.Request.ReadFormAsync(c.RequestAborted);
            string digest, hash; int passwordLength; Guid expectedPolicy;
            try
            {
                digest = HostedAccess.TokenDigest(form["token"].ToString());
                var password = form["password"].ToString();
                var confirm = form["confirm"].ToString();
                if (!string.Equals(password, confirm, StringComparison.Ordinal))
                    return Results.Redirect("/auth?failed=1");
                var policy = await AccessPolicy(c.RequestAborted, digest);
                if (!policy.TryGetProperty("purpose", out var purpose) || purpose.GetString() != "reset")
                    return Results.Redirect("/auth?failed=1");
                expectedPolicy = policy.GetProperty("revisionId").GetGuid();
                var minimum = policy.GetProperty("values").GetProperty("passwordMinimum").GetInt32();
                passwordLength = password.Length;
                HostedAccess.Password(password, minimum);
                await hashWork.WaitAsync(c.RequestAborted);
                try { hash = HostedAccess.HashPassword(password, minimum); } finally { hashWork.Release(); }
            }
            catch (ArgumentException) { return Results.Redirect("/auth?failed=1"); }
            await using var command = source.CreateCommand("SELECT security.complete_hosted_password_reset($1,$2,$3,$4,$5,$6,$7)::text");
            command.Parameters.AddWithValue(digest);
            command.Parameters.AddWithValue(settings.IdentityIssuer);
            command.Parameters.AddWithValue(Tenant);
            command.Parameters.AddWithValue(Workspace);
            command.Parameters.AddWithValue(hash);
            command.Parameters.AddWithValue(passwordLength);
            command.Parameters.AddWithValue(expectedPolicy);
            if (await command.ExecuteScalarAsync(CancellationToken.None) is not string resultJson)
                return Results.Redirect("/auth?failed=1");
            using var result = JsonDocument.Parse(resultJson);
            var subject = result.RootElement.GetProperty("subject").GetString()!;
            foreach (var revoked in result.RootElement.GetProperty("revokedDigests").EnumerateArray())
                if (revoked.GetString() is { } revokedDigest) SignedOut?.Invoke(revokedDigest, subject);
            return Results.Redirect("/auth?reset=1");
        }).RequireRateLimiting("local-auth");
        auth.MapPost("/verify-email", async (HttpContext c) =>
        {
            var form = await c.Request.ReadFormAsync(c.RequestAborted);
            string digest;
            try { digest = HostedAccess.TokenDigest(form["token"].ToString()); }
            catch (ArgumentException) { return Results.Redirect("/auth?failed=1"); }
            await using var command = source.CreateCommand("SELECT security.verify_hosted_recovery_email($1,$2,$3,$4)");
            command.Parameters.AddWithValue(digest);
            command.Parameters.AddWithValue(settings.IdentityIssuer);
            command.Parameters.AddWithValue(Tenant);
            command.Parameters.AddWithValue(Workspace);
            return Results.Redirect(await command.ExecuteScalarAsync(c.RequestAborted) is Guid ? "/auth?verified=1" : "/auth?failed=1");
        }).RequireRateLimiting("local-auth");
        app.MapPost("/api/logout", async (HttpContext c) =>
        {
            if (c.Features.Get<AssistantInvocation>() is not null) throw new PreviewDeniedException();
            var token = c.User.FindFirstValue("session") ?? throw new PreviewDeniedException();
            var digest = HostedAccess.TokenDigest(token);
            await using var command = source.CreateCommand("SELECT security.revoke_hosted_session($1)");
            command.Parameters.AddWithValue(digest); await command.ExecuteNonQueryAsync(c.RequestAborted);
            SignedOut?.Invoke(digest, Current(c).Subject);
            await c.SignOutAsync(Scheme); c.Response.Cookies.Delete("__Host-openetrm_workspace",new CookieOptions{Secure=true,Path="/"}); return Results.Ok(new{signedOut=true});
        }).WithMetadata(new PreviewScope("baseline"));
        app.MapGet("/api/account/security", async (HttpContext c) =>
        {
            if (c.Features.Get<AssistantInvocation>() is not null) throw new PreviewDeniedException();
            var digest = SessionDigest(c);
            await using var command = source.CreateCommand("SELECT security.hosted_account_security($1,$2,$3,$4)::text");
            command.Parameters.AddWithValue(digest);
            command.Parameters.AddWithValue(settings.IdentityIssuer);
            command.Parameters.AddWithValue(Tenant);
            command.Parameters.AddWithValue(Workspace);
            if (await command.ExecuteScalarAsync(c.RequestAborted) is not string json)
                return Results.Json(new { code = "sign_in_required", message = "Sign in to this private workspace." }, statusCode: 401);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return Results.Ok(new
            {
                hosted = true,
                mailConfigured = mail is not null,
                login = root.GetProperty("login").GetString(),
                passwordMinimum = root.GetProperty("passwordMinimum").GetInt32(),
                recoveryEmail = root.GetProperty("recoveryEmail").ValueKind == JsonValueKind.String ? root.GetProperty("recoveryEmail").GetString() : null,
                recoveryEmailVerifiedAt = root.GetProperty("recoveryEmailVerifiedAt").ValueKind == JsonValueKind.String ? root.GetProperty("recoveryEmailVerifiedAt").GetString() : null,
                pendingRecoveryEmail = root.GetProperty("pendingRecoveryEmail").ValueKind == JsonValueKind.String ? root.GetProperty("pendingRecoveryEmail").GetString() : null,
                pendingExpiresAt = root.GetProperty("pendingExpiresAt").ValueKind == JsonValueKind.String ? root.GetProperty("pendingExpiresAt").GetString() : null
            });
        }).WithMetadata(new PreviewScope("baseline"));
        app.MapPost("/api/account/password", async (HttpContext c, ChangePasswordRequest body) =>
        {
            if (c.Features.Get<AssistantInvocation>() is not null) throw new PreviewDeniedException();
            if (body.OperationId == Guid.Empty || body.CurrentPassword is null || body.NewPassword is null
                || body.CurrentPassword.Length is < 1 or > 1024 || body.NewPassword.Length is < 1 or > 1024)
                return Results.Json(new { code = "account_input", message = "Supply your current password, a new password, and a valid request identifier." }, statusCode: 422);
            var identity = Current(c);
            var digest = SessionDigest(c);
            var requestDigest = custody.AccountCommandDigest(
                Tenant, Workspace, identity.PrincipalId, body.OperationId, "password_change",
                $"{body.CurrentPassword.Length}:{body.CurrentPassword}\n{body.NewPassword.Length}:{body.NewPassword}");
            await using var lookup = source.CreateCommand("SELECT security.hosted_session_credentials($1,$2,$3,$4,$5)::text");
            lookup.Parameters.AddWithValue(digest);
            lookup.Parameters.AddWithValue(settings.IdentityIssuer);
            lookup.Parameters.AddWithValue(Tenant);
            lookup.Parameters.AddWithValue(Workspace);
            lookup.Parameters.AddWithValue(body.OperationId);
            if (await lookup.ExecuteScalarAsync(c.RequestAborted) is not string credsJson)
                return Results.Json(new { code = "sign_in_required", message = "Sign in to this private workspace." }, statusCode: 401);
            using var credsDoc = JsonDocument.Parse(credsJson);
            var creds = credsDoc.RootElement;
            if (creds.TryGetProperty("existingCommand", out var existing) && existing.ValueKind == JsonValueKind.Object)
            {
                var prevAction = existing.GetProperty("action").GetString();
                var prevDigest = existing.GetProperty("requestDigest").GetString() ?? "";
                if (prevAction == "password_change" && prevDigest.Length == requestDigest.Length
                    && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(prevDigest), Encoding.ASCII.GetBytes(requestDigest)))
                    return Results.Content(existing.GetProperty("response").GetRawText(), "application/json; charset=utf-8");
                return Results.Json(new { code = "account_command_conflict", message = "This request identifier was already used for a different account change." }, statusCode: 409);
            }
            var storedHash = creds.GetProperty("passwordHash").GetString()!;
            var expectedVersion = creds.GetProperty("credentialVersion").GetInt64();
            var expectedPolicy = creds.GetProperty("policyRevisionId").GetGuid();
            var minimum = creds.GetProperty("passwordMinimum").GetInt32();
            PasswordVerificationResult verified;
            await hashWork.WaitAsync(c.RequestAborted);
            try { verified = HostedAccess.CheckPassword(storedHash, body.CurrentPassword); } finally { hashWork.Release(); }
            if (verified == PasswordVerificationResult.Failed)
            {
                await using var fail = source.CreateCommand("SELECT security.record_hosted_password_change_failure($1,$2,$3,$4)::text");
                fail.Parameters.AddWithValue(digest);
                fail.Parameters.AddWithValue(settings.IdentityIssuer);
                fail.Parameters.AddWithValue(Tenant);
                fail.Parameters.AddWithValue(Workspace);
                if (await fail.ExecuteScalarAsync(CancellationToken.None) is string failJson)
                {
                    using var failDoc = JsonDocument.Parse(failJson);
                    var failRoot = failDoc.RootElement;
                    if (failRoot.TryGetProperty("lockedOut", out var lo) && lo.GetBoolean())
                    {
                        var subject = failRoot.GetProperty("subject").GetString()!;
                        foreach (var revoked in failRoot.GetProperty("revokedDigests").EnumerateArray())
                            if (revoked.GetString() is { } revokedDigest) SignedOut?.Invoke(revokedDigest, subject);
                        await c.SignOutAsync(Scheme);
                        c.Response.Cookies.Delete("__Host-openetrm_workspace", new CookieOptions { Secure = true, Path = "/" });
                        return Results.Json(new { code = "sign_in_required", message = "Too many failed password attempts. Your session has been signed out." }, statusCode: 401);
                    }
                }
                return Results.Json(new { code = "current_password_invalid", message = "Your current password is incorrect." }, statusCode: 422);
            }
            if (string.Equals(body.CurrentPassword, body.NewPassword, StringComparison.Ordinal))
                return Results.Json(new { code = "password_unchanged", message = "Choose a new password that differs from your current password." }, statusCode: 422);
            string newHash;
            try
            {
                HostedAccess.Password(body.NewPassword, minimum);
                await hashWork.WaitAsync(c.RequestAborted);
                try { newHash = HostedAccess.HashPassword(body.NewPassword, minimum); } finally { hashWork.Release(); }
            }
            catch (ArgumentException e)
            {
                return Results.Json(new { code = "password_policy", message = e.Message }, statusCode: 422);
            }
            try
            {
                await using var change = source.CreateCommand("SELECT security.change_hosted_password($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)::text");
                change.Parameters.AddWithValue(digest);
                change.Parameters.AddWithValue(settings.IdentityIssuer);
                change.Parameters.AddWithValue(Tenant);
                change.Parameters.AddWithValue(Workspace);
                change.Parameters.AddWithValue(body.OperationId);
                change.Parameters.AddWithValue(requestDigest);
                change.Parameters.AddWithValue(expectedVersion);
                change.Parameters.AddWithValue(storedHash);
                change.Parameters.AddWithValue(newHash);
                change.Parameters.AddWithValue(body.NewPassword.Length);
                change.Parameters.AddWithValue(expectedPolicy);
                var resultJson = (string)(await change.ExecuteScalarAsync(CancellationToken.None))!;
                using var resultDoc = JsonDocument.Parse(resultJson);
                var resultRoot = resultDoc.RootElement;
                if (!resultRoot.GetProperty("replayed").GetBoolean())
                {
                    foreach (var revoked in resultRoot.GetProperty("revokedDigests").EnumerateArray())
                        if (revoked.GetString() is { } revokedDigest) SignedOut?.Invoke(revokedDigest, identity.Subject);
                }
                return Results.Content(resultRoot.GetProperty("response").GetRawText(), "application/json; charset=utf-8");
            }
            catch (PostgresException p) when (p.SqlState == "42501")
            {
                return Results.Json(new { code = "sign_in_required", message = "Your session ended. Sign in again to continue." }, statusCode: 401);
            }
            catch (PostgresException p) when (p.SqlState == "40001")
            {
                var code = p.MessageText == "account_command_conflict" ? "account_command_conflict" : "account_state_changed";
                var msg = code == "account_command_conflict"
                    ? "This request identifier was already used for a different account change."
                    : "Your account security settings changed while saving. Refresh your profile and try again.";
                return Results.Json(new { code, message = msg }, statusCode: 409);
            }
        }).RequireRateLimiting("local-auth").WithMetadata(new PreviewScope("baseline"));
        app.MapPost("/api/account/recovery-email", async (HttpContext c, SetRecoveryEmailRequest body) =>
        {
            if (c.Features.Get<AssistantInvocation>() is not null) throw new PreviewDeniedException();
            if (mail is null)
                return Results.Json(new { code = "mail_not_configured", message = "Outbound email is not configured for this workspace." }, statusCode: 503);
            if (body.OperationId == Guid.Empty || body.Email is null)
                return Results.Json(new { code = "account_input", message = "Enter a valid email address." }, statusCode: 422);
            string email;
            try { email = HostedAccess.Email(body.Email); }
            catch (ArgumentException e) { return Results.Json(new { code = "invalid_email", message = e.Message }, statusCode: 422); }
            var identity = Current(c);
            var digest = SessionDigest(c);
            var requestDigest = custody.AccountCommandDigest(Tenant, Workspace, identity.PrincipalId, body.OperationId, "recovery_email_set", email);
            var rawToken = HostedAccess.NewToken();
            var tokenDigest = HostedAccess.TokenDigest(rawToken);
            string admitJson;
            try
            {
                await using var admit = source.CreateCommand("SELECT security.admit_hosted_recovery_email($1,$2,$3,$4,$5,$6,$7,$8)::text");
                admit.Parameters.AddWithValue(digest);
                admit.Parameters.AddWithValue(settings.IdentityIssuer);
                admit.Parameters.AddWithValue(Tenant);
                admit.Parameters.AddWithValue(Workspace);
                admit.Parameters.AddWithValue(body.OperationId);
                admit.Parameters.AddWithValue(requestDigest);
                admit.Parameters.AddWithValue(email);
                admit.Parameters.AddWithValue(tokenDigest);
                admitJson = (string)(await admit.ExecuteScalarAsync(c.RequestAborted))!;
            }
            catch (PostgresException p) when (p.SqlState == "42501")
            {
                return Results.Json(new { code = "sign_in_required", message = "Your session ended. Sign in again to continue." }, statusCode: 401);
            }
            catch (PostgresException p) when (p.SqlState == "40001")
            {
                return Results.Json(new { code = "account_command_conflict", message = "This request identifier was already used for a different account change." }, statusCode: 409);
            }
            catch (PostgresException p) when (p.SqlState == "22023" && p.MessageText == "account_email_unchanged")
            {
                return Results.Json(new { code = "account_email_unchanged", message = "That email address is already your verified recovery email." }, statusCode: 422);
            }
            using var admitDoc = JsonDocument.Parse(admitJson);
            var root = admitDoc.RootElement;
            if (root.TryGetProperty("rateLimited", out var rateLimited) && rateLimited.GetBoolean())
                return Results.Json(new { code = "account_mail_rate_limited", message = "Too many verification emails requested recently. Wait a moment and try again." }, statusCode: 429);
            var expiresAt = root.GetProperty("expiresAt").GetString()!;
            if (!root.GetProperty("shouldSend").GetBoolean())
            {
                var state = root.GetProperty("deliveryState").GetString();
                if (state == "sent")
                    return Results.Ok(new { verificationSent = true, email, expiresAt });
                if (state == "failed")
                {
                    var err = root.TryGetProperty("errorCode", out var ec) && ec.ValueKind == JsonValueKind.String ? ec.GetString() : "mail_unavailable";
                    return Results.Json(new { code = err, message = "The verification email could not be sent for that request. Submit again to send a new link." }, statusCode: 503);
                }
                return Results.Json(new { code = "mail_outcome_unknown", message = "Delivery of that verification email was not confirmed. Check your inbox or submit again shortly for a new link." }, statusCode: 503);
            }
            var login = root.GetProperty("login").GetString()!;
            var verifyLink = $"{settings.PublicOrigin}/auth#verify-email={rawToken}";
            var mailBody = $"You requested to set this address as the recovery email for LeanETRM workspace login '{login}'.\n\n"
                + $"Open this link within 30 minutes to confirm:\n{verifyLink}\n\n"
                + "If you did not request this change, you can ignore this email.";
            var outcome = await mail.Send(
                new HostedMailMessage(email, "Verify your LeanETRM recovery email", mailBody, "recovery_email_verify", body.OperationId),
                c.RequestAborted);
            await using (var complete = source.CreateCommand("SELECT security.complete_hosted_email_verification_delivery($1,$2,$3,$4)"))
            {
                complete.Parameters.AddWithValue(tokenDigest);
                complete.Parameters.AddWithValue(outcome.Sent);
                complete.Parameters.AddWithValue((object?)outcome.ErrorCode ?? DBNull.Value);
                complete.Parameters.AddWithValue(outcome.DefiniteFailure);
                await complete.ExecuteNonQueryAsync(CancellationToken.None);
            }
            if (!outcome.Sent)
                return Results.Json(new { code = outcome.ErrorCode ?? "mail_unavailable", message = "The verification email could not be sent right now. Try again shortly." }, statusCode: 503);
            return Results.Ok(new { verificationSent = true, email, expiresAt });
        }).RequireRateLimiting("local-auth").WithMetadata(new PreviewScope("baseline"));
        app.MapPost("/api/account/recovery-email/remove", async (HttpContext c, RemoveRecoveryEmailRequest body) =>
        {
            if (c.Features.Get<AssistantInvocation>() is not null) throw new PreviewDeniedException();
            if (body.OperationId == Guid.Empty)
                return Results.Json(new { code = "account_input", message = "Supply a valid request identifier." }, statusCode: 422);
            var identity = Current(c);
            var digest = SessionDigest(c);
            var requestDigest = custody.AccountCommandDigest(Tenant, Workspace, identity.PrincipalId, body.OperationId, "recovery_email_remove", "");
            try
            {
                await using var remove = source.CreateCommand("SELECT security.remove_hosted_recovery_email($1,$2,$3,$4,$5,$6)::text");
                remove.Parameters.AddWithValue(digest);
                remove.Parameters.AddWithValue(settings.IdentityIssuer);
                remove.Parameters.AddWithValue(Tenant);
                remove.Parameters.AddWithValue(Workspace);
                remove.Parameters.AddWithValue(body.OperationId);
                remove.Parameters.AddWithValue(requestDigest);
                var resultJson = (string)(await remove.ExecuteScalarAsync(c.RequestAborted))!;
                using var doc = JsonDocument.Parse(resultJson);
                return Results.Content(doc.RootElement.GetProperty("response").GetRawText(), "application/json; charset=utf-8");
            }
            catch (PostgresException p) when (p.SqlState == "42501")
            {
                return Results.Json(new { code = "sign_in_required", message = "Your session ended. Sign in again to continue." }, statusCode: 401);
            }
            catch (PostgresException p) when (p.SqlState == "40001")
            {
                return Results.Json(new { code = "account_command_conflict", message = "This request identifier was already used for a different account change." }, statusCode: 409);
            }
        }).RequireRateLimiting("local-auth").WithMetadata(new PreviewScope("baseline"));
    }
    async Task<JsonElement> AccessPolicy(CancellationToken ct,string? invitation=null)
    {
        await using var command=source.CreateCommand(invitation is null?"SELECT security.hosted_access_policy($1,$2)::text":"SELECT security.invitation_access_policy($1)::text");
        if(invitation is null){command.Parameters.AddWithValue(Tenant);command.Parameters.AddWithValue(Workspace);}
        else command.Parameters.AddWithValue(invitation);
        if(await command.ExecuteScalarAsync(ct) is not string text)throw new ArgumentException("The invitation could not be verified.");
        var policy=JsonSerializer.Deserialize<JsonElement>(text);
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
    public static string Page(string csrf, int minimum, bool mailConfigured = false)
    {
        var forgotLink = mailConfigured
            ? """<p class="auth-links"><a id="forgot-link" href="#forgot">Forgot password?</a></p>"""
            : "";
        var forgotForm = mailConfigured
            ? $$"""<form id="forgot" method="post" action="/auth/forgot" hidden><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><p><label>Login or recovery email <input name="identifier" autocomplete="username" required maxlength="254"></label></p><button>Send reset link</button><p class="auth-links"><a id="back-signin-forgot" href="/auth">Back to sign in</a></p></form>"""
            : "";
        return $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="dark"><meta name="robots" content="noindex, nofollow"><title>LeanETRM · Sign in</title><link rel="stylesheet" href="/auth/style.css"></head>
        <body><main><h1><span class="mark" aria-hidden="true">L</span>LeanETRM</h1><p id="message">Private workspace. Sign in with your invited account.</p>
        <form id="signin" method="post" action="/auth/login"><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><p><label>Login <input name="login" autocomplete="username" required maxlength="48"></label></p><p><label>Password <input name="password" type="password" autocomplete="current-password" required maxlength="1024"></label></p><button>Sign in</button>{{forgotLink}}</form>
        <form id="claim" method="post" action="/auth/claim" hidden><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><input id="invitation" type="hidden" name="invitation"><p><label>Login <input name="login" autocomplete="username" pattern="[a-z][a-z0-9_]{0,47}" required maxlength="48"></label></p><p><label>Display name <input name="name" autocomplete="name" required maxlength="80"></label></p><p><label>Choose password <input name="password" type="password" autocomplete="new-password" required minlength="{{minimum}}" maxlength="1024"></label></p><button>Set password</button></form>
        {{forgotForm}}
        <form id="reset" method="post" action="/auth/reset" hidden><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><input id="reset-token" type="hidden" name="token"><p><label>New password <input id="reset-password" name="password" type="password" autocomplete="new-password" required minlength="{{minimum}}" maxlength="1024"></label></p><p><label>Confirm new password <input id="reset-confirm" name="confirm" type="password" autocomplete="new-password" required minlength="{{minimum}}" maxlength="1024"></label></p><button>Reset password</button></form>
        <form id="verify-email" method="post" action="/auth/verify-email" hidden><input type="hidden" name="__RequestVerificationToken" value="{{csrf}}"><input id="verify-token" type="hidden" name="token"><button>Confirm recovery email</button></form>
        <section id="auth-wait" class="wait" hidden aria-live="polite"><div class="wait-head"><div><div class="eyebrow">AUTHENTICATION</div><h2 id="wait-title">Signing in</h2></div><span class="spinner" aria-hidden="true"></span></div><p id="wait-status" class="wait-status" role="status">Verifying credentials and establishing session…</p><div class="progress" role="progressbar" aria-labelledby="wait-status" aria-valuetext="In progress"><span class="progress-bar"></span></div><ol id="wait-log" class="wait-log" aria-label="Sign-in activity log"></ol></section>
        </main><script src="/auth/script.js"></script></body></html>
        """;
    }
    async Task RunForgotMailWorker(ChannelReader<ForgotMailWork> reader, CancellationToken ct)
    {
        try
        {
            await foreach (var item in reader.ReadAllAsync(ct))
            {
                var definiteFailure = false;
                try
                {
                    var outcome = await mail!.Send(item.Message, ct);
                    definiteFailure = !outcome.Sent && outcome.DefiniteFailure;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Uncertain transport error: leave token live until its 30-minute TTL expires.
                }
                if (definiteFailure)
                {
                    try
                    {
                        await using var revoke = source.CreateCommand("SELECT security.revoke_hosted_invitation($1)");
                        revoke.Parameters.AddWithValue(item.TokenDigest);
                        await revoke.ExecuteNonQueryAsync(CancellationToken.None);
                    }
                    catch { /* Best-effort cleanup on definite delivery failure; token still expires in 30 minutes. */ }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        if (forgotChannel is not null && forgotShutdown is not null && forgotWorker is not null)
        {
            forgotChannel.Writer.TryComplete();
            try { await forgotWorker.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { await forgotShutdown.CancelAsync(); await forgotWorker; }
            forgotShutdown.Dispose();
        }
        await source.DisposeAsync();
        hashWork.Dispose();
    }
}
