using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenEtrm.Shared.Configuration;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial record HostedMailConfiguration(
    [property: JsonRequired] string Provider,
    [property: JsonRequired] string FromAddress,
    string? FromDisplayName,
    string? Region,
    string? AccessKeyIdFile,
    string? SecretAccessKeyFile,
    string? RelayUrl,
    string? RelayTokenFile,
    [property: JsonRequired] int ConnectSeconds,
    [property: JsonRequired] int ResponseSeconds,
    [property: JsonRequired] int MaximumResponseBytes)
{
    [GeneratedRegex(@"^[a-z]{2}(?:-[a-z]+)+-[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex AwsRegionPattern();
    [GeneratedRegex(@"^[A-Za-z0-9 ._+&/'-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DisplayNamePattern();

    public override string ToString() => $"Hosted mail ({Provider})";

    public IEnumerable<string> PrivateFiles() => Provider switch
    {
        "aws_ses_v2" => [AccessKeyIdFile!, SecretAccessKeyFile!],
        "http_relay" => [RelayTokenFile!],
        _ => []
    };

    public void Validate()
    {
        if (ConnectSeconds is < 1 or > 10 || ResponseSeconds is < 5 or > 30 || MaximumResponseBytes is < 4096 or > 1048576)
            throw new InvalidOperationException("Mail transport timeouts and response byte bounds are out of range.");
        if (string.IsNullOrWhiteSpace(FromAddress))
            throw new InvalidOperationException("A valid mail sender address is required.");
        try { HostedAccess.Email(FromAddress); }
        catch (ArgumentException e) { throw new InvalidOperationException(e.Message, e); }
        if (FromDisplayName is not null && (FromDisplayName.Trim() != FromDisplayName || !DisplayNamePattern().IsMatch(FromDisplayName)))
            throw new InvalidOperationException("Mail sender display name must be 1–128 safe printable ASCII characters.");
        switch (Provider)
        {
            case "aws_ses_v2":
                if (RelayUrl is not null || RelayTokenFile is not null)
                    throw new InvalidOperationException("AWS SES v2 mail configuration must not include HTTP relay fields.");
                if (Region is null || Region.Length > 32 || !AwsRegionPattern().IsMatch(Region))
                    throw new InvalidOperationException("Supply an explicit AWS region for SES v2 mail delivery.");
                if (string.IsNullOrWhiteSpace(AccessKeyIdFile) || !Path.IsPathFullyQualified(AccessKeyIdFile)
                    || string.IsNullOrWhiteSpace(SecretAccessKeyFile) || !Path.IsPathFullyQualified(SecretAccessKeyFile))
                    throw new InvalidOperationException("AWS SES v2 credential files must be absolute paths.");
                if (Path.GetFullPath(AccessKeyIdFile) == Path.GetFullPath(SecretAccessKeyFile))
                    throw new InvalidOperationException("AWS SES v2 access key id and secret access key must be two different files.");
                break;
            case "http_relay":
                if (Region is not null || AccessKeyIdFile is not null || SecretAccessKeyFile is not null)
                    throw new InvalidOperationException("HTTP relay mail configuration must not include AWS SES v2 fields.");
                if (string.IsNullOrWhiteSpace(RelayUrl) || RelayUrl.Any(c => c < ' ' || c >= '\u007f')
                    || !Uri.TryCreate(RelayUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https"
                    || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
                    || string.IsNullOrEmpty(uri.Host))
                    throw new InvalidOperationException("HTTP relay URL must be an HTTPS URL without userinfo, query or fragment.");
                if (string.IsNullOrWhiteSpace(RelayTokenFile) || !Path.IsPathFullyQualified(RelayTokenFile))
                    throw new InvalidOperationException("HTTP relay token file must be an absolute path.");
                break;
            default:
                throw new InvalidOperationException("Mail provider must be 'aws_ses_v2' or 'http_relay'.");
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HostedConfiguration(Guid InstallationId, string PublicOrigin, string StateDirectory,
    string WebDirectory, string ManifestDirectory, string RuntimeConnectionFile,
    string AuthenticatorConnectionFile, int ListenPort, string TrustedProxyNetwork, string ProtectionCertificateFile,
    string CredentialKeyFile, string CredentialRetryKeyFile, [property:JsonRequired] ProcessLimits Limits,
    HostedMailConfiguration? Mail = null)
{
    public Uri Origin => new(PublicOrigin);
    public string IdentityIssuer => PublicOrigin + "/local";
    public static HostedConfiguration Read(string path)
    {
        var value = JsonSerializer.Deserialize<HostedConfiguration>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidOperationException("Hosted configuration is required.");
        value.Validate();
        return value;
    }
    public void Validate()
    {
        if(Limits is null)throw new InvalidOperationException("Complete explicit limits are required.");
        Limits.Validate();
        if (InstallationId == Guid.Empty || !Uri.TryCreate(PublicOrigin, UriKind.Absolute, out var origin)
            || origin.Scheme != "https" || origin.AbsolutePath != "/" || origin.Query != "" || origin.Fragment != ""
            || origin.UserInfo != "" || PublicOrigin.EndsWith('/') || ListenPort is < 1024 or > 65535
            || !IPNetwork.TryParse(TrustedProxyNetwork, out var network) || network.PrefixLength == 0)
            throw new InvalidOperationException("Supply an explicit installation, HTTPS origin, unprivileged listener and trusted proxy network.");
        // The page assistant's credential key files are private like the logins (docs/ai-assistant.md §5.2, §11). A
        // configuration from before the assistant ran hosted names neither.
        if (CredentialKeyFile is null || CredentialRetryKeyFile is null)
            throw new InvalidOperationException("Name the page assistant's credentialKeyFile and credentialRetryKeyFile; tools/provision_hosted.py --credential-keys writes them.");
        Mail?.Validate();
        IEnumerable<string> privatePaths = [StateDirectory, ManifestDirectory, RuntimeConnectionFile, AuthenticatorConnectionFile, ProtectionCertificateFile, CredentialKeyFile, CredentialRetryKeyFile];
        if (Mail is not null) privatePaths = privatePaths.Concat(Mail.PrivateFiles());
        var privateList = privatePaths.ToArray();
        foreach (var path in privateList.Append(WebDirectory))
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new InvalidOperationException("Hosted paths must be absolute.");
        var publicRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(WebDirectory)) + Path.DirectorySeparatorChar;
        foreach (var path in privateList)
            if ((Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar).StartsWith(publicRoot, StringComparison.Ordinal))
                throw new InvalidOperationException("Private hosted state cannot live inside served assets.");
        if (Path.GetFullPath(CredentialKeyFile) == Path.GetFullPath(CredentialRetryKeyFile))
            throw new InvalidOperationException("The credential key and its retry key must be two different files.");
    }
    public static Npgsql.NpgsqlConnectionStringBuilder Connection(string file)
    {
        var value = new Npgsql.NpgsqlConnectionStringBuilder(File.ReadAllText(file).Trim());
        if (string.IsNullOrWhiteSpace(value.Host) || string.IsNullOrWhiteSpace(value.Database) || string.IsNullOrWhiteSpace(value.Username)
            || value.Username is "postgres" or "preview_owner" || value.PersistSecurityInfo)
            throw new InvalidOperationException("A dedicated hosted database login is required.");
        RequireBudget(value,new(5,30,8));
        value.Timezone = "UTC";
        return value;
    }
    public static void RequireBudget(Npgsql.NpgsqlConnectionStringBuilder value,ConnectionBudget ceiling)
    {
        var keys=value.Keys.Cast<string>().Select(key=>key.Replace(" ","",StringComparison.Ordinal).ToLowerInvariant()).ToHashSet();
        if(!keys.Contains("timeout")||!keys.Contains("commandtimeout")||!keys.Contains("maximumpoolsize")||
            !new ConnectionBudget(value.Timeout,value.CommandTimeout,value.MaxPoolSize).IsWithin(ceiling))
            throw new InvalidOperationException("State explicit bounded Timeout, Command Timeout and Maximum Pool Size in each protected connection file.");
    }
}
