using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.Shared.Configuration;

static class HostedMailChecks
{
    public static async Task Run()
    {
        CheckEmailValidation();
        CheckConfigurationValidation();
        CheckAwsSigV4Vector();
        CheckAccountCommandDigest();
        await CheckSesV2Transport();
        await CheckHttpRelayTransport();
        Console.WriteLine("PASS hosted mail checks: email validation, config bounds, AWS SES v2 SigV4 signing, retry digests, HTTPS relay and error classification");
    }

    static void CheckEmailValidation()
    {
        Assert(HostedAccess.Email("  User.Name+Tag@Example.Invalid  ") == "user.name+tag@example.invalid", "Email normalization failed.");
        foreach (var bad in new[]
        {
            "", "not-an-email", "@example.invalid", "user@", "user@localhost", "user@bad..example.invalid",
            "user@.example.invalid", ".user@example.invalid", "user.@example.invalid", "a..b@example.invalid",
            "user@example.invalid\r\nBcc: evil@example.invalid", "user@example.invalid\n", "user <a@example.invalid>",
            "user@example.123", new string('a', 65) + "@example.invalid", "user@" + new string('a', 250) + ".com"
        })
        {
            AssertThrows<ArgumentException>(() => HostedAccess.Email(bad), $"Expected invalid email refusal for '{bad}'");
        }
    }

    static void CheckConfigurationValidation()
    {
        var temp = Directory.CreateTempSubdirectory("openetrm-mail-cfg-");
        try
        {
            var web = Path.Combine(temp.FullName, "web");
            var priv = Path.Combine(temp.FullName, "private");
            Directory.CreateDirectory(web);
            Directory.CreateDirectory(priv);
            var keyIdFile = Path.Combine(priv, "ses-key-id");
            var secretFile = Path.Combine(priv, "ses-secret");
            var relayTokenFile = Path.Combine(priv, "relay-token");
            WritePrivate(keyIdFile, "AKIASYNTHETICTEST001\n");
            WritePrivate(secretFile, "SyntheticSecretAccessKeyForTestingOnly0123456789\n");
            WritePrivate(relayTokenFile, "synthetic-relay-bearer-token-0123456789\n");

            var limits = new ProcessLimits("bounded_process_limits_v2", 10, 30, 5, 16384, 65536, 16, 10, 2, 5, 5, 15, 65536, 10);
            HostedConfiguration BaseConfig(HostedMailConfiguration? mail) => new(
                Guid.NewGuid(), "https://workspace.synthetic.invalid", Path.Combine(priv, "state"), web,
                Path.Combine(priv, "manifest"), Path.Combine(priv, "runtime.conn"), Path.Combine(priv, "auth.conn"),
                8080, "127.0.0.1/32", Path.Combine(priv, "cert.pfx"),
                Path.Combine(priv, "cred.key"), Path.Combine(priv, "retry.key"), limits, mail);

            // Omitted mail stays valid (disabled).
            BaseConfig(null).Validate();

            // Valid AWS SES v2 config.
            var validSes = new HostedMailConfiguration(
                "aws_ses_v2", "no-reply@workspace.synthetic.invalid", "Synthetic Workspace",
                "us-east-1", keyIdFile, secretFile, null, null, 5, 10, 65536);
            BaseConfig(validSes).Validate();

            // Valid HTTPS relay config.
            var validRelay = new HostedMailConfiguration(
                "http_relay", "no-reply@workspace.synthetic.invalid", "Synthetic Workspace",
                null, null, null, "https://mail.synthetic.invalid/v1/send", relayTokenFile, 5, 10, 65536);
            BaseConfig(validRelay).Validate();

            // Unknown provider refused.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { Provider = "smtp" }).Validate(), "Unknown provider");
            // Invalid region refused.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { Region = "us-east-1/evil" }).Validate(), "Bad region");
            // Same key file refused.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { SecretAccessKeyFile = keyIdFile }).Validate(), "Same key file");
            // Relay URL must be https with no query/userinfo.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validRelay with { RelayUrl = "http://mail.synthetic.invalid/v1/send" }).Validate(), "HTTP relay URL");
            AssertThrows<InvalidOperationException>(() => BaseConfig(validRelay with { RelayUrl = "https://mail.synthetic.invalid/v1/send?x=1" }).Validate(), "Query in relay URL");
            // Mixed provider fields refused.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { RelayUrl = "https://mail.synthetic.invalid/v1/send" }).Validate(), "Mixed SES+relay");
            AssertThrows<InvalidOperationException>(() => BaseConfig(validRelay with { Region = "us-east-1" }).Validate(), "Mixed relay+SES");
            // Header injection in display name refused.
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { FromDisplayName = "Bad\r\nName" }).Validate(), "CRLF display name");
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { FromDisplayName = "Bad <Name>" }).Validate(), "Angle bracket display name");
            // Secret file inside WebDirectory refused (including when WebDirectory has a trailing slash).
            var insideWeb = Path.Combine(web, "secret");
            WritePrivate(insideWeb, "SyntheticSecretAccessKeyForTestingOnly0123456789\n");
            AssertThrows<InvalidOperationException>(() => BaseConfig(validSes with { SecretAccessKeyFile = insideWeb }).Validate(), "Secret in web dir");
            var trailingWebConfig = BaseConfig(validSes with { SecretAccessKeyFile = insideWeb }) with { WebDirectory = web + Path.DirectorySeparatorChar };
            AssertThrows<InvalidOperationException>(() => trailingWebConfig.Validate(), "Secret in trailing-slash web dir");

            // Invalid RFC 6750 Bearer token syntax refused at startup in Open().
            var badRelayToken = Path.Combine(priv, "bad-relay-token");
            WritePrivate(badRelayToken, "invalid\"token;value\n");
            AssertThrows<InvalidOperationException>(() => HostedMailSender.Open(validRelay with { RelayTokenFile = badRelayToken }, null), "Invalid relay bearer token");

            // Insecure file mode refused on Open.
            var worldReadable = Path.Combine(priv, "open-secret");
            File.WriteAllText(worldReadable, "SyntheticSecretAccessKeyForTestingOnly0123456789\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(worldReadable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            AssertThrows<InvalidOperationException>(() => HostedMailSender.Open(validSes with { SecretAccessKeyFile = worldReadable }, null), "World-readable secret");

            // Symlink refused on Open.
            var symlink = Path.Combine(priv, "link-secret");
            File.CreateSymbolicLink(symlink, secretFile);
            AssertThrows<InvalidOperationException>(() => HostedMailSender.Open(validSes with { SecretAccessKeyFile = symlink }, null), "Symlink secret");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    static void CheckAwsSigV4Vector()
    {
        var now = new DateTimeOffset(2026, 12, 7, 16, 30, 0, TimeSpan.Zero);
        var body = Encoding.UTF8.GetBytes("""{"test":true}""");
        var signed = HostedMailSender.SignAwsSesV2(
            "us-east-1", "AKIASYNTHETICTEST001", "SyntheticSecretAccessKeyForTestingOnly0123456789", body, now);

        // Independent AWS SigV4 calculation.
        var amzDate = "20261207T163000Z";
        var dateStamp = "20261207";
        var payloadHash = Convert.ToHexStringLower(SHA256.HashData(body));
        var canonical = string.Join("\n",
            "POST",
            "/v2/email/outbound-emails",
            "",
            "content-type:application/json",
            "host:email.us-east-1.amazonaws.com",
            $"x-amz-content-sha256:{payloadHash}",
            $"x-amz-date:{amzDate}",
            "",
            "content-type;host;x-amz-content-sha256;x-amz-date",
            payloadHash);
        var scope = $"{dateStamp}/us-east-1/ses/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4SyntheticSecretAccessKeyForTestingOnly0123456789"), dateStamp);
        var kRegion = Hmac(kDate, "us-east-1");
        var kService = Hmac(kRegion, "ses");
        var kSigning = Hmac(kService, "aws4_request");
        var expectedSig = Convert.ToHexStringLower(Hmac(kSigning, stringToSign));
        var expectedAuth = $"AWS4-HMAC-SHA256 Credential=AKIASYNTHETICTEST001/{scope}, SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, Signature={expectedSig}";

        Assert(signed.AmzDate == amzDate, "AmzDate mismatch");
        Assert(signed.PayloadHash == payloadHash, "PayloadHash mismatch");
        Assert(signed.Authorization == expectedAuth, $"SigV4 mismatch: {signed.Authorization} != {expectedAuth}");
    }

    static void CheckAccountCommandDigest()
    {
        var temp = Directory.CreateTempSubdirectory("openetrm-retry-digest-");
        try
        {
            var encFile = Path.Combine(temp.FullName, "enc.key");
            var retryFile = Path.Combine(temp.FullName, "retry.key");
            File.WriteAllBytes(encFile, RandomNumberGenerator.GetBytes(32));
            File.WriteAllBytes(retryFile, RandomNumberGenerator.GetBytes(32));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(encFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(retryFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var custody = new CredentialCustody(encFile, retryFile);
            var (tenant, workspace, principal, operation) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var d1 = custody.AccountCommandDigest(tenant, workspace, principal, operation, "password_change", "15:old\n15:new");
            var d2 = custody.AccountCommandDigest(tenant, workspace, principal, operation, "password_change", "15:old\n15:new");
            var dDiffPayload = custody.AccountCommandDigest(tenant, workspace, principal, operation, "password_change", "15:old\n16:new2");
            var dDiffOp = custody.AccountCommandDigest(tenant, workspace, principal, Guid.NewGuid(), "password_change", "15:old\n15:new");
            var dDiffPrincipal = custody.AccountCommandDigest(tenant, workspace, Guid.NewGuid(), operation, "password_change", "15:old\n15:new");
            Assert(d1.Length == 64 && d1 == d2, "AccountCommandDigest should be deterministic 64-hex HMAC.");
            Assert(d1 != dDiffPayload && d1 != dDiffOp && d1 != dDiffPrincipal, "AccountCommandDigest must distinguish payload, operation, and principal.");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    static async Task CheckSesV2Transport()
    {
        var temp = Directory.CreateTempSubdirectory("openetrm-ses-live-");
        try
        {
            var keyIdFile = Path.Combine(temp.FullName, "key-id");
            var secretFile = Path.Combine(temp.FullName, "secret");
            WritePrivate(keyIdFile, "AKIASYNTHETICTEST002");
            WritePrivate(secretFile, "SyntheticSecretAccessKeyForLiveCheck0123456789");

            var captured = new List<(string Path, string Host, string Auth, string AmzDate, string PayloadHash, string ContentType, string Body)>();
            var nextStatus = 200;
            var nextResponse = """{"MessageId":"synthetic-ses-msg-001"}""";
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var cts = new CancellationTokenSource();
            var server = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                    catch (OperationCanceledException) { break; }
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var req = await ReadHttpRequest(stream, cts.Token);
                        captured.Add(req);
                        var respBytes = Encoding.UTF8.GetBytes(nextResponse);
                        var head = $"HTTP/1.1 {nextStatus} Test\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
                        await stream.WriteAsync(respBytes, cts.Token);
                    }
                }
            });

            var settings = new HostedMailConfiguration(
                "aws_ses_v2", "no-reply@workspace.synthetic.invalid", "Synthetic Co.",
                "us-west-2", keyIdFile, secretFile, null, null, 5, 10, 65536);
            using var sender = HostedMailSender.Open(settings, new Uri($"http://127.0.0.1:{port}"));
            var msg = new HostedMailMessage("user@recipient.synthetic.invalid", "Verify email", "Click https://workspace.synthetic.invalid/auth#verify-email=abc", "recovery_email_verify", Guid.NewGuid());
            var outcome = await sender.Send(msg, CancellationToken.None);
            Assert(outcome.Sent && outcome.MessageId == "synthetic-ses-msg-001", $"Expected SES send success, got {outcome}");
            Assert(captured.Count == 1, "Expected 1 SES request");
            var r = captured[0];
            Assert(r.Path == "/v2/email/outbound-emails", $"Unexpected path {r.Path}");
            Assert(r.Host == "email.us-west-2.amazonaws.com", $"Unexpected host {r.Host}");
            Assert(r.ContentType == "application/json", $"Unexpected Content-Type {r.ContentType}");
            Assert(r.Auth.StartsWith("AWS4-HMAC-SHA256 Credential=AKIASYNTHETICTEST002/", StringComparison.Ordinal), "Missing SigV4 prefix");
            Assert(r.PayloadHash == Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(r.Body))), "Payload hash mismatch");
            using (var doc = JsonDocument.Parse(r.Body))
            {
                Assert(doc.RootElement.GetProperty("FromEmailAddress").GetString() == "\"Synthetic Co.\" <no-reply@workspace.synthetic.invalid>", "FromEmailAddress mismatch");
                Assert(doc.RootElement.GetProperty("Destination").GetProperty("ToAddresses")[0].GetString() == "user@recipient.synthetic.invalid", "ToAddresses mismatch");
                Assert(doc.RootElement.GetProperty("Content").GetProperty("Simple").GetProperty("Subject").GetProperty("Data").GetString() == "Verify email", "Subject mismatch");
            }

            // 429 rate limit classification.
            nextStatus = 429; nextResponse = """{"message":"Rate exceeded"}""";
            var limited = await sender.Send(msg, CancellationToken.None);
            Assert(!limited.Sent && limited.ErrorCode == "mail_rate_limited", $"Expected mail_rate_limited, got {limited}");

            // 403 refusal classification.
            nextStatus = 403; nextResponse = """{"message":"Denied"}""";
            var refused = await sender.Send(msg, CancellationToken.None);
            Assert(!refused.Sent && refused.ErrorCode == "mail_refused", $"Expected mail_refused, got {refused}");

            // 500 unavailable classification.
            nextStatus = 500; nextResponse = """{"message":"Error"}""";
            var unavailable = await sender.Send(msg, CancellationToken.None);
            Assert(!unavailable.Sent && unavailable.ErrorCode == "mail_unavailable", $"Expected mail_unavailable, got {unavailable}");

            cts.Cancel();
            listener.Stop();
            await server;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    static async Task CheckHttpRelayTransport()
    {
        var temp = Directory.CreateTempSubdirectory("openetrm-relay-live-");
        try
        {
            var tokenFile = Path.Combine(temp.FullName, "relay-token");
            WritePrivate(tokenFile, "synthetic-bearer-relay-token-0123456789");

            var captured = new List<(string Path, string Host, string Auth, string AmzDate, string PayloadHash, string ContentType, string Body)>();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var cts = new CancellationTokenSource();
            var server = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                    catch (OperationCanceledException) { break; }
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var req = await ReadHttpRequest(stream, cts.Token);
                        captured.Add(req);
                        var respBytes = Encoding.UTF8.GetBytes("""{"messageId":"relay-msg-42"}""");
                        var head = $"HTTP/1.1 202 Accepted\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
                        await stream.WriteAsync(respBytes, cts.Token);
                    }
                }
            });

            var settings = new HostedMailConfiguration(
                "http_relay", "no-reply@workspace.synthetic.invalid", "Synthetic Workspace",
                null, null, null, "https://mail-relay.synthetic.invalid/api/mail/send", tokenFile, 5, 10, 65536);
            using var sender = HostedMailSender.Open(settings, new Uri($"http://127.0.0.1:{port}"));
            var reqId = Guid.NewGuid();
            var msg = new HostedMailMessage("user@recipient.synthetic.invalid", "Reset password", "Link here", "password_reset", reqId);
            var outcome = await sender.Send(msg, CancellationToken.None);
            Assert(outcome.Sent && outcome.MessageId == "relay-msg-42", $"Expected relay send success, got {outcome}");
            Assert(captured.Count == 1, "Expected 1 relay request");
            var r = captured[0];
            Assert(r.Path == "/api/mail/send", $"Unexpected relay path {r.Path}");
            Assert(r.Auth == "Bearer synthetic-bearer-relay-token-0123456789", $"Unexpected relay auth {r.Auth}");
            using (var doc = JsonDocument.Parse(r.Body))
            {
                Assert(doc.RootElement.GetProperty("from").GetString() == "no-reply@workspace.synthetic.invalid", "Relay from mismatch");
                Assert(doc.RootElement.GetProperty("fromName").GetString() == "Synthetic Workspace", "Relay fromName mismatch");
                Assert(doc.RootElement.GetProperty("to").GetString() == "user@recipient.synthetic.invalid", "Relay to mismatch");
                Assert(doc.RootElement.GetProperty("kind").GetString() == "password_reset", "Relay kind mismatch");
                Assert(doc.RootElement.GetProperty("requestId").GetGuid() == reqId, "Relay requestId mismatch");
            }

            cts.Cancel();
            listener.Stop();
            await server;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    static async Task<(string Path, string Host, string Auth, string AmzDate, string PayloadHash, string ContentType, string Body)> ReadHttpRequest(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            var n = await stream.ReadAsync(chunk, ct);
            if (n == 0) break;
            buffer.Write(chunk, 0, n);
            headerEnd = IndexOfHeaderEnd(buffer.GetBuffer(), (int)buffer.Length);
        }
        var headerText = Encoding.ASCII.GetString(buffer.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var path = lines[0].Split(' ')[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var sep = line.IndexOf(':');
            if (sep > 0) headers[line[..sep].Trim()] = line[(sep + 1)..].Trim();
        }
        var contentLength = headers.TryGetValue("Content-Length", out var lenText) ? int.Parse(lenText) : 0;
        var bodyStart = headerEnd + 4;
        while (buffer.Length - bodyStart < contentLength)
        {
            var n = await stream.ReadAsync(chunk, ct);
            if (n == 0) break;
            buffer.Write(chunk, 0, n);
        }
        var body = Encoding.UTF8.GetString(buffer.GetBuffer(), bodyStart, contentLength);
        return (
            path,
            headers.GetValueOrDefault("Host", ""),
            headers.GetValueOrDefault("Authorization", ""),
            headers.GetValueOrDefault("X-Amz-Date", ""),
            headers.GetValueOrDefault("X-Amz-Content-Sha256", ""),
            headers.GetValueOrDefault("Content-Type", ""),
            body);
    }

    static int IndexOfHeaderEnd(byte[] bytes, int length)
    {
        for (var i = 0; i <= length - 4; i++)
            if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                return i;
        return -1;
    }

    static void WritePrivate(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void AssertThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
    }
}
