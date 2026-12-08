using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenEtrm.Api;

public sealed record HostedMailMessage(string To, string Subject, string TextBody, string Kind, Guid RequestId);

public sealed record HostedMailOutcome(bool Sent, string? MessageId, string? ErrorCode, bool DefiniteFailure = false);

public sealed record AwsSigV4Signature(string AmzDate, string PayloadHash, string Authorization);

// Optional outbound HTTPS transactional mail sender for hosted account recovery and verification.
// Uses ModelTransport's proxy-ignoring, redirect-refusing handler so outbound calls honor the
// hosted egress boundary (HTTPS only; no SMTP sockets, no third-party SDK).
public sealed class HostedMailSender : IDisposable
{
    const int MaximumSecretBytes = 4096;
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    readonly HttpMessageHandler handler;
    readonly HttpMessageInvoker http;
    readonly HostedMailConfiguration settings;
    readonly ModelTransportLimits limits;
    readonly string fromAddress;
    readonly string formattedFrom;
    readonly string? accessKeyId;
    readonly byte[]? secretAccessKeyBytes;
    readonly byte[]? relayTokenBytes;
    bool disposed;

    HostedMailSender(
        HttpMessageHandler handler,
        HostedMailConfiguration settings,
        string fromAddress,
        string? accessKeyId,
        byte[]? secretAccessKeyBytes,
        byte[]? relayTokenBytes)
    {
        this.handler = handler;
        http = new HttpMessageInvoker(handler, disposeHandler: false);
        this.settings = settings;
        limits = new ModelTransportLimits(TimeSpan.FromSeconds(settings.ResponseSeconds), settings.MaximumResponseBytes);
        this.fromAddress = fromAddress;
        formattedFrom = settings.FromDisplayName is { Length: > 0 } name ? $"\"{name}\" <{fromAddress}>" : fromAddress;
        this.accessKeyId = accessKeyId;
        this.secretAccessKeyBytes = secretAccessKeyBytes;
        this.relayTokenBytes = relayTokenBytes;
    }

    public static HostedMailSender Open(HostedMailConfiguration settings, Uri? checkEndpoint)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var from = HostedAccess.Email(settings.FromAddress);
        var transport = ModelTransport.Handler(checkEndpoint, TimeSpan.FromSeconds(settings.ConnectSeconds));
        byte[]? secretBytes = null;
        byte[]? tokenBytes = null;
        try
        {
            if (settings.Provider == "aws_ses_v2")
            {
                var keyIdBytes = ReadSecretFile(settings.AccessKeyIdFile!, "AWS SES v2 access key id");
                string keyId;
                try { keyId = DecodeSingleLineSecret(keyIdBytes, "AWS SES v2 access key id"); }
                finally { CryptographicOperations.ZeroMemory(keyIdBytes); }
                secretBytes = ReadSecretFile(settings.SecretAccessKeyFile!, "AWS SES v2 secret access key");
                ValidateSingleLineSecret(secretBytes, "AWS SES v2 secret access key");
                var sender = new HostedMailSender(transport, settings, from, keyId, secretBytes, null);
                secretBytes = null;
                return sender;
            }
            tokenBytes = ReadSecretFile(settings.RelayTokenFile!, "HTTP mail relay bearer token");
            ValidateRelayBearerToken(tokenBytes);
            var relaySender = new HostedMailSender(transport, settings, from, null, null, tokenBytes);
            tokenBytes = null;
            return relaySender;
        }
        catch
        {
            if (secretBytes is not null) CryptographicOperations.ZeroMemory(secretBytes);
            if (tokenBytes is not null) CryptographicOperations.ZeroMemory(tokenBytes);
            transport.Dispose();
            throw;
        }
    }

    public static AwsSigV4Signature SignAwsSesV2(string region, string accessKeyId, string secretAccessKey, byte[] payload, DateTimeOffset utcNow)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secretAccessKey);
        try { return SignAwsSesV2(region, accessKeyId, secretBytes, payload, utcNow); }
        finally { CryptographicOperations.ZeroMemory(secretBytes); }
    }

    static AwsSigV4Signature SignAwsSesV2(string region, string accessKeyId, ReadOnlySpan<byte> secretAccessKeyBytes, byte[] payload, DateTimeOffset utcNow)
    {
        var utc = utcNow.ToUniversalTime();
        var amzDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var host = $"email.{region}.amazonaws.com";
        const string signedHeaders = "content-type;host;x-amz-content-sha256;x-amz-date";
        var canonical =
            $"POST\n/v2/email/outbound-emails\n\ncontent-type:application/json\nhost:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n\n{signedHeaders}\n{payloadHash}";
        var canonicalHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(canonical)));
        var scope = $"{dateStamp}/{region}/ses/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{canonicalHash}";

        var kSecret = new byte[4 + secretAccessKeyBytes.Length];
        byte[]? kDate = null, kRegion = null, kService = null, kSigning = null;
        try
        {
            kSecret[0] = (byte)'A';
            kSecret[1] = (byte)'W';
            kSecret[2] = (byte)'S';
            kSecret[3] = (byte)'4';
            secretAccessKeyBytes.CopyTo(kSecret.AsSpan(4));
            kDate = HMACSHA256.HashData(kSecret, Encoding.ASCII.GetBytes(dateStamp));
            kRegion = HMACSHA256.HashData(kDate, Encoding.ASCII.GetBytes(region));
            kService = HMACSHA256.HashData(kRegion, Encoding.ASCII.GetBytes("ses"));
            kSigning = HMACSHA256.HashData(kService, Encoding.ASCII.GetBytes("aws4_request"));
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(kSigning, Encoding.UTF8.GetBytes(stringToSign)));
            var authorization = $"AWS4-HMAC-SHA256 Credential={accessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";
            return new AwsSigV4Signature(amzDate, payloadHash, authorization);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kSecret);
            if (kDate is not null) CryptographicOperations.ZeroMemory(kDate);
            if (kRegion is not null) CryptographicOperations.ZeroMemory(kRegion);
            if (kService is not null) CryptographicOperations.ZeroMemory(kService);
            if (kSigning is not null) CryptographicOperations.ZeroMemory(kSigning);
        }
    }

    public async Task<HostedMailOutcome> Send(HostedMailMessage message, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var to = HostedAccess.Email(message.To);
        if (string.IsNullOrWhiteSpace(message.Subject) || message.Subject.Length > 256
            || message.Subject.Any(c => c is '\r' or '\n' || c < ' '))
            throw new ArgumentException("Mail subject must be 1–256 printable characters without line breaks.");
        if (string.IsNullOrWhiteSpace(message.TextBody) || message.TextBody.Length > 16384)
            throw new ArgumentException("Mail text body must be 1–16384 characters.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.ResponseSeconds));
        try
        {
            using var request = settings.Provider == "aws_ses_v2"
                ? BuildSesV2Request(to, message)
                : BuildRelayRequest(to, message);
            using var response = await http.SendAsync(request, deadline.Token);
            var code = (int)response.StatusCode;
            if (code is >= 200 and < 300)
            {
                var id = await ReadMessageId(response, settings.Provider == "aws_ses_v2" ? "MessageId" : "messageId", deadline.Token);
                return id is not null
                    ? new HostedMailOutcome(true, id, null, false)
                    : new HostedMailOutcome(false, null, "mail_unavailable", false);
            }
            if (code == 429) return new HostedMailOutcome(false, null, "mail_rate_limited", true);
            if (code is >= 300 and < 500) return new HostedMailOutcome(false, null, "mail_refused", true);
            return new HostedMailOutcome(false, null, "mail_unavailable", false);
        }
        catch (HttpRequestException e) when (NeverSent(e))
        {
            return new HostedMailOutcome(false, null, "mail_unavailable", true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (Unreadable(e))
        {
            return new HostedMailOutcome(false, null, "mail_unavailable", false);
        }
    }

    HttpRequestMessage BuildSesV2Request(string to, HostedMailMessage message)
    {
        var region = settings.Region!;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            FromEmailAddress = formattedFrom,
            Destination = new { ToAddresses = new[] { to } },
            Content = new
            {
                Simple = new
                {
                    Subject = new { Data = message.Subject, Charset = "UTF-8" },
                    Body = new { Text = new { Data = message.TextBody, Charset = "UTF-8" } }
                }
            }
        });
        var signed = SignAwsSesV2(region, accessKeyId!, secretAccessKeyBytes!, payload, DateTimeOffset.UtcNow);
        var host = $"email.{region}.amazonaws.com";
        var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v2/email/outbound-emails");
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation("Authorization", signed.Authorization);
        request.Headers.TryAddWithoutValidation("X-Amz-Date", signed.AmzDate);
        request.Headers.TryAddWithoutValidation("X-Amz-Content-Sha256", signed.PayloadHash);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("openetrm-hosted-mail");
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    HttpRequestMessage BuildRelayRequest(string to, HostedMailMessage message)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            from = fromAddress,
            fromName = settings.FromDisplayName,
            to,
            subject = message.Subject,
            text = message.TextBody,
            kind = message.Kind,
            requestId = message.RequestId
        });
        var request = new HttpRequestMessage(HttpMethod.Post, settings.RelayUrl!);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.ASCII.GetString(relayTokenBytes!));
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("openetrm-hosted-mail");
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    async Task<string?> ReadMessageId(HttpResponseMessage response, string field, CancellationToken ct)
    {
        await using var body = await ModelTransport.Body(response, limits, ct);
        using var document = ModelTransport.Parse(await ModelTransport.Text(body, ct));
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty(field, out var prop)
            || prop.ValueKind != JsonValueKind.String)
            return null;
        var id = prop.GetString();
        return id is { Length: >= 1 and <= 256 } && id.All(c => c is >= ' ' and < '\u007f') ? id : null;
    }

    static byte[] ReadSecretFile(string path, string label)
    {
        try
        {
            if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException($"{label} file must be a regular owner-only file on Unix.");
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length is < 1 or > MaximumSecretBytes)
                throw new InvalidOperationException($"{label} file must be a regular non-empty owner-only file.");
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read);
            if ((File.GetUnixFileMode(handle) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                throw new InvalidOperationException($"{label} file must only be readable by its owner.");
            var length = RandomAccess.GetLength(handle);
            if (length is < 1 or > MaximumSecretBytes)
                throw new InvalidOperationException($"{label} file length is out of bounds.");
            var raw = new byte[length];
            var read = RandomAccess.Read(handle, raw, 0);
            if (read != length)
            {
                CryptographicOperations.ZeroMemory(raw);
                throw new InvalidOperationException($"{label} file could not be read completely.");
            }
            // Strip optional trailing CR/LF from operator-written secret files.
            var trimmedLength = read;
            while (trimmedLength > 0 && (raw[trimmedLength - 1] is (byte)'\n' or (byte)'\r'))
                trimmedLength--;
            if (trimmedLength == 0)
            {
                CryptographicOperations.ZeroMemory(raw);
                throw new InvalidOperationException($"{label} file must not be empty.");
            }
            var result = new byte[trimmedLength];
            Buffer.BlockCopy(raw, 0, result, 0, trimmedLength);
            CryptographicOperations.ZeroMemory(raw);
            return result;
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidOperationException($"{label} file could not be opened safely.", e);
        }
    }

    static void ValidateSingleLineSecret(byte[] bytes, string label)
    {
        if (bytes.Length == 0 || bytes.Any(b => b <= (byte)' ' || b >= 0x7f))
            throw new InvalidOperationException($"{label} must be a single line of printable ASCII without spaces.");
    }

    static void ValidateRelayBearerToken(byte[] bytes)
    {
        ValidateSingleLineSecret(bytes, "HTTP mail relay bearer token");
        // RFC 6750 b64token: 1*( ALPHA / DIGIT / "-" / "." / "_" / "~" / "+" / "/" ) *"="
        var sawEquals = false;
        foreach (var b in bytes)
        {
            if (b == (byte)'=') { sawEquals = true; continue; }
            if (sawEquals)
                throw new InvalidOperationException("HTTP mail relay bearer token contains invalid characters.");
            var valid = b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9')
                or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~' or (byte)'+' or (byte)'/';
            if (!valid)
                throw new InvalidOperationException("HTTP mail relay bearer token contains invalid characters.");
        }
        if (bytes[0] == (byte)'=')
            throw new InvalidOperationException("HTTP mail relay bearer token contains invalid characters.");
    }

    static string DecodeSingleLineSecret(byte[] bytes, string label)
    {
        ValidateSingleLineSecret(bytes, label);
        return StrictUtf8.GetString(bytes);
    }

    static bool NeverSent(HttpRequestException e) =>
        e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError;

    static bool Unreadable(Exception e) =>
        e is HttpRequestException or OperationCanceledException or IOException or JsonException or ModelStreamException or DecoderFallbackException;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        http.Dispose();
        handler.Dispose();
        if (secretAccessKeyBytes is not null) CryptographicOperations.ZeroMemory(secretAccessKeyBytes);
        if (relayTokenBytes is not null) CryptographicOperations.ZeroMemory(relayTokenBytes);
    }
}
