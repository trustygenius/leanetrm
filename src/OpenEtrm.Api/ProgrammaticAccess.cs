using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

public sealed class ApiTokenUnauthorizedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record ProgrammaticIdentity(
    Guid TokenId,
    Guid PrincipalId,
    string PrincipalKind,
    string LoginKind,
    string Issuer,
    string Subject,
    string Login,
    string Name,
    Guid TenantId,
    Guid WorkspaceId,
    string TokenName,
    string TokenPrefix,
    ImmutableArray<string> Scopes,
    DateTimeOffset ExpiresAt,
    string TokenDigest);

// Pure credential, scope and explicit context-input rules for the v1 programmatic API.
// No token secret is stored or echoed outside its single creation response.
public static partial class ProgrammaticAccess
{
    public const int MaxLifetimeDays = 366;

    // Exact scopes actively consumed by /api/v1/* endpoints (no unconsumed scopes).
    public static readonly ImmutableArray<string> AllowedScopes =
    [
        "ReadMarketData",
        "ReadTrades",
        "RunScenario"
    ];

    private static readonly ImmutableHashSet<string> AllowedScopeSet = AllowedScopes.ToImmutableHashSet(StringComparer.Ordinal);

    [GeneratedRegex("^oet_[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ApiTokenPattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    public static string NewToken() => "oet_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string TokenPrefix(string value)
    {
        if (value is null || !ApiTokenPattern().IsMatch(value))
            throw new ArgumentException("The programmatic API token format is invalid.");
        return value[..12];
    }

    public static string TokenDigest(string value)
    {
        if (value is null || !ApiTokenPattern().IsMatch(value))
            throw new ArgumentException("The programmatic API token format is invalid.");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
    }

    public static bool IsHexDigest(string? value) => value is not null && DigestPattern().IsMatch(value);

    public static bool IsPlainText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var ch in value)
            if (char.IsControl(ch)) return false;
        return value.Trim().Length is >= 1 and var len && len <= maxLength;
    }

    public static bool TryParseBearer(IHeaderDictionary headers, out string? token, out string? failureCode)
    {
        token = null;
        if (!headers.TryGetValue("Authorization", out var values) || values.Count == 0)
        {
            failureCode = "api_token_required";
            return false;
        }
        if (values.Count != 1)
        {
            failureCode = "api_token_invalid";
            return false;
        }
        var header = values[0];
        if (header is null || header.Length != 7 + 68 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            failureCode = "api_token_invalid";
            return false;
        }
        var candidate = header[7..];
        if (!ApiTokenPattern().IsMatch(candidate))
        {
            failureCode = "api_token_invalid";
            return false;
        }
        token = candidate;
        failureCode = null;
        return true;
    }

    public static ImmutableArray<string> ValidateScopes(ImmutableArray<string> scopes)
    {
        if (scopes.IsDefaultOrEmpty || scopes.Length > AllowedScopes.Length)
            throw new MarketDataException("api_token_scope_invalid", Refusal("api_token_scope_invalid"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in scopes)
        {
            if (scope is null || !AllowedScopeSet.Contains(scope) || !seen.Add(scope))
                throw new MarketDataException("api_token_scope_invalid", Refusal("api_token_scope_invalid"));
        }
        return [.. seen.OrderBy(static s => s, StringComparer.Ordinal)];
    }

    public static string Refusal(string code, string? detail = null) => code switch
    {
        "api_token_required" => "Supply a programmatic API bearer token in the Authorization header.",
        "api_token_invalid" => "The programmatic API token is invalid, expired, revoked or unavailable for this workspace.",
        "api_token_input" => "Supply an explicit operation identity, target principal, plain-text token name/reason, scopes and expiry timestamp.",
        "api_token_scope_invalid" => "Select one to three distinct v1 read/risk scopes (ReadMarketData, ReadTrades, RunScenario) explicitly; administrative and write scopes are unsupported.",
        "api_token_scope_unavailable" => string.IsNullOrWhiteSpace(detail)
            ? "The target principal does not currently hold every requested token scope."
            : $"The target principal does not currently hold the requested scope '{detail}'.",
        "api_token_expiry" => $"Choose an explicit future UTC expiry timestamp within {MaxLifetimeDays} days.",
        "api_token_principal" => "Choose an enabled human or service member of this workspace with a single bound workspace identity.",
        "api_token_limit" => "This workspace has reached its active programmatic API token limit. Revoke unused tokens before issuing another.",
        "api_token_conflict" => "This operation identity was already used for a different API token command.",
        "api_token_not_found" => "The requested programmatic API token does not exist in this workspace.",
        _ => "The programmatic API token operation was refused."
    };

    public static ProgrammaticIdentity Current(HttpContext context) =>
        context.Items[typeof(ProgrammaticIdentity)] as ProgrammaticIdentity
        ?? throw new ApiTokenUnauthorizedException("api_token_required", Refusal("api_token_required"));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiContextInput(
    [property: JsonRequired] string Mode,
    string? EffectiveOn = null,
    string? KnownAt = null,
    string? TimeZone = null,
    int? KnownThrough = null,
    string? RestoreKey = null)
{
    [JsonIgnore]
    public bool IsCurrent => Mode == "current";

    public void Validate()
    {
        if (KnownThrough is < 0)
            throw new TemporalException("temporal_context", "KnownThrough must be nonnegative when supplied.");
        if (RestoreKey is not null && !ProgrammaticAccess.IsHexDigest(RestoreKey))
            throw new TemporalException("temporal_context", "RestoreKey must be a 64-character lowercase hex digest when supplied.");
        switch (Mode)
        {
            case "current":
                if (EffectiveOn is not null || KnownAt is not null || TimeZone is not null || KnownThrough is not null || RestoreKey is not null)
                    throw new TemporalException("temporal_context", "Current mode cannot carry historical coordinates, time zone or restore key.");
                break;
            case "at":
                if (EffectiveOn is null || KnownAt is null || TimeZone is not null)
                    throw new TemporalException("temporal_context", "Historical 'at' mode requires explicit effectiveOn and UTC knownAt without timeZone.");
                _ = DateWorkspace.Date(EffectiveOn);
                _ = TradingInstant.Parse(KnownAt, "temporal_context");
                break;
            case "end_of_day":
                if (EffectiveOn is null || string.IsNullOrWhiteSpace(TimeZone) || KnownAt is not null)
                    throw new TemporalException("temporal_context", "Historical 'end_of_day' mode requires explicit effectiveOn and IANA timeZone without knownAt.");
                var day = DateWorkspace.Date(EffectiveOn);
                _ = UserTime.EndOfDay(day, TimeZone);
                break;
            default:
                throw new TemporalException("temporal_context", "Choose an explicit context mode: 'current', 'at' or 'end_of_day'.");
        }
    }

    public ContextCaptureRequest ToCaptureRequest()
    {
        Validate();
        if (IsCurrent)
            throw new TemporalException("temporal_context", "Current mode requires a business date before capturing a knowledge snapshot.");
        return new(EffectiveOn, KnownAt, Mode, TimeZone);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTokenIssueRequest(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid PrincipalId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] ImmutableArray<string> Scopes,
    [property: JsonRequired] string ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTokenRevokeRequest(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Reason);

// Fail-closed sliding-window limiter for failed bearer authentication attempts in hosted mode.
// IPv6 clients are normalized to /64 prefixes, expired entries sweep at most once per minute,
// overflow keys share a bounded fail-closed bucket, and a global ceiling bounds total DB load.
public sealed class BearerFailureLimiter
{
    private const int MaxTrackedKeys = 4096;
    private const string OverflowKey = "__overflow__";
    private readonly int maxFailuresPerMinute;
    private readonly int maxGlobalFailuresPerMinute;
    private readonly Func<DateTimeOffset> clock;
    private readonly ConcurrentDictionary<string, Bucket> windows = new(StringComparer.Ordinal);
    private readonly object globalGate = new();
    private Bucket globalBucket = new(0, 0, 0);
    private long lastSweepMinute = -1;

    private sealed record Bucket(long Minute, int Current, int Previous);

    public BearerFailureLimiter(int maxFailuresPerMinute, Func<DateTimeOffset>? clock = null)
    {
        this.maxFailuresPerMinute = maxFailuresPerMinute;
        this.maxGlobalFailuresPerMinute = maxFailuresPerMinute <= 0 ? 0 : checked(maxFailuresPerMinute * 64);
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static string NormalizeClientKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(address))
        {
            Span<byte> bytes = stackalloc byte[16];
            address.TryWriteBytes(bytes, out _);
            return "v6:" + Convert.ToHexStringLower(bytes[..8]);
        }
        return address.ToString();
    }

    public bool IsBlocked(string key)
    {
        if (maxFailuresPerMinute <= 0) return true;
        var now = clock();
        var minute = now.ToUnixTimeSeconds() / 60;
        var second = (int)(now.ToUnixTimeSeconds() % 60);
        lock (globalGate)
        {
            if (EffectiveCount(globalBucket, minute, second) >= maxGlobalFailuresPerMinute) return true;
        }
        if (windows.TryGetValue(key, out var state))
            return EffectiveCount(state, minute, second) >= maxFailuresPerMinute;
        if (windows.Count >= MaxTrackedKeys && windows.TryGetValue(OverflowKey, out var overflow))
            return EffectiveCount(overflow, minute, second) >= maxFailuresPerMinute;
        return false;
    }

    public void RecordFailure(string key)
    {
        if (maxFailuresPerMinute <= 0) return;
        var now = clock();
        var minute = now.ToUnixTimeSeconds() / 60;
        lock (globalGate) globalBucket = Advance(globalBucket, minute);
        SweepIfDue(minute);
        var effectiveKey = windows.ContainsKey(key) || windows.Count < MaxTrackedKeys ? key : OverflowKey;
        windows.AddOrUpdate(
            effectiveKey,
            static (_, m) => new Bucket(m, 1, 0),
            static (_, existing, m) => Advance(existing, m),
            minute);
    }

    private void SweepIfDue(long minute)
    {
        var previous = Volatile.Read(ref lastSweepMinute);
        if (previous >= minute || Interlocked.CompareExchange(ref lastSweepMinute, minute, previous) != previous)
            return;
        foreach (var entry in windows)
        {
            if (entry.Value.Minute <= minute - 2)
                windows.TryRemove(KeyValuePair.Create(entry.Key, entry.Value));
        }
    }

    private static Bucket Advance(Bucket existing, long minute)
    {
        if (existing.Minute == minute) return existing with { Current = existing.Current + 1 };
        if (existing.Minute == minute - 1) return new Bucket(minute, 1, existing.Current);
        return new Bucket(minute, 1, 0);
    }

    private static double EffectiveCount(Bucket bucket, long minute, int second)
    {
        if (bucket.Minute == minute)
            return bucket.Current + bucket.Previous * ((60.0 - second) / 60.0);
        if (bucket.Minute == minute - 1)
            return bucket.Current * ((60.0 - second) / 60.0);
        return 0.0;
    }
}
