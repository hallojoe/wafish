using System.Text.Json.Serialization;

namespace Wafish.Models;

// ──────────────── Route-scoped plugin binding configs ────────────────

/// <summary>
/// A route binding excludes one parsed field from one named rule. JSON fields use JSON Pointer syntax.
/// </summary>
/// <param name="RuleId">The rule ID included in this WAF rule exclusion.</param>
/// <param name="Target">The target included in this WAF rule exclusion.</param>
/// <param name="Field">The field included in this WAF rule exclusion.</param>
public sealed record WafRuleExclusion(string RuleId, string Target, string Field);

/// <summary>
/// Route-scoped WAF configuration stored in a plugin binding.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WafBindingOptions
{
    public List<string> DetectionOnlyRules { get; set; } = [];
    public List<WafRuleExclusion> Exclusions { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public List<string> IpWhitelist { get; set; } = [];
    public List<string> IpBlacklist { get; set; } = [];
    public long MaxRequestBodySize { get; set; } = 10 * 1024 * 1024;
    public int MaxHeaderCount { get; set; } = 64;
    public int MaxHeaderSize { get; set; } = 8192;
    public bool EnableSqlInjectionDetection { get; set; } = true;
    public bool EnableXssDetection { get; set; } = true;
    public bool EnablePathTraversalDetection { get; set; } = true;
    public bool EnableIpCheck { get; set; } = true;
    public bool EnableRequestSizeValidation { get; set; } = true;
}

/// <summary>
/// Route-scoped request retry configuration stored in a plugin binding.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RequestRetryBindingOptions
{
    public bool Enabled { get; set; } = true;
    public int MaxRetries { get; set; } = 3;
    public int BackoffBaseMs { get; set; } = 100;
    public int BackoffJitterMs { get; set; } = 50;
    public int TimeoutSeconds { get; set; } = 30;
    public int TotalTimeoutSeconds { get; set; } = 120;
    public int MaxRetryAfterSeconds { get; set; } = 60;
    public bool RetryOnExceptions { get; set; } = true;
    public bool UseDifferentDestination { get; set; }
    public bool RetryNonIdempotent { get; set; }
    public List<int> RetryOnStatusCodes { get; set; } = [502, 503, 504];
}

// ──────────────── Compiled execution configs ────────────────

/// <summary>
/// Holds the validated request quota and partition settings for a route or cluster.
/// </summary>
public sealed record RateLimitExecutionConfig
{
    /// <summary>
    /// Trusted route cost per request. Unit cost preserves existing behavior.
    /// </summary>
    public int RequestCost { get; init; } = 1;
    public bool Enabled { get; init; }
    public RateLimitAlgorithm Algorithm { get; init; } = RateLimitAlgorithm.FixedWindow;
    public int PermitLimit { get; init; } = 100;
    public string Window { get; init; } = "1m";
    public int QueueLimit { get; init; }
    public string PartitionKey { get; init; } = "IpAddress";
    public int SegmentsPerWindow { get; init; } = 4;
    public int TokenLimit { get; init; } = 100;
    public int TokensPerPeriod { get; init; } = 100;
    public string ReplenishmentPeriod { get; init; } = "1s";
    public string RouteUid { get; init; } = string.Empty;
    public string? QuotaGroup { get; init; }
    /// <summary>
    /// Derived during compilation. User-supplied values are ignored.
    /// </summary>
    public string? QuotaGroupPolicy { get; init; }
}

/// <summary>
/// Compiled route-scoped configuration for the Redis distributed rate-limit plugin.
/// </summary>
public sealed record RedisRateLimitExecutionConfig
{
    public string FailureMode { get; init; } = "FailClosed";
    public bool Enabled { get; init; } = true;
    public string? RedisConnectionString { get; init; }
    public string Algorithm { get; init; } = "FixedWindow";
    public int Limit { get; init; } = 100;
    public int WindowSeconds { get; init; } = 60;
    public string KeyPrefix { get; init; } = "wafish:rl";
    public int BurstBalance { get; init; }
    public int? BurstLimit { get; init; }
    public int? BurstWindowSeconds { get; init; }
    /// <summary>
    /// Optional authenticated tenant partition. Omission preserves client-IP quotas.
    /// </summary>
    public RedisTenantPartitionOptions? TenantPartition { get; init; }
    /// <summary>
    /// Derived during compilation. Serialized input cannot provide trusted keys.
    /// </summary>
    [JsonIgnore]
    public RedisTenantPartitionPolicy? CompiledTenantPartition { get; init; }
}

/// <summary>
/// Holds the effective logging settings for the bound route or cluster.
/// </summary>
public sealed record ProxyLogBindingExecutionConfig
{
    public string[] RedactHeaders { get; init; } = [];
    public string[] RedactJsonPaths { get; init; } = [];
    public bool? CaptureRequestHeaders { get; init; }
    public bool? CaptureResponseHeaders { get; init; }
    public bool? RequestBodyCaptureEnabled { get; init; }
    public bool? EnableRequestBodyCapture { get; init; }
    public bool? EnableProxyRequestBodyCapture { get; init; }
    public bool? ResponseBodyCaptureEnabled { get; init; }
    public bool? EnableResponseBodyCapture { get; init; }
    public bool? EnableProxyResponseBodyCapture { get; init; }
    public int? MaxBodyLength { get; init; }
    public int? LogMaxBodyLength { get; init; }
    public int? MaxBodyBufferBytes { get; init; }
    public int? LogMaxBodyBufferBytes { get; init; }
    public bool? ErrorsOnly { get; init; }
    public bool? LogErrorsOnly { get; init; }
    public bool? SamplingEnabled { get; init; }
    public bool? EnableSampling { get; init; }
    public bool? EnableLogSampling { get; init; }
    public double? SamplingRate { get; init; }
    public double? LogSamplingRate { get; init; }
}

/// <summary>
/// Holds the effective cache eligibility, freshness, and memory limits for a route.
/// </summary>
public sealed record ResponseCacheExecutionConfig
{
    public int FillWaitMilliseconds { get; init; } = 1000;
    public string[] Tags { get; init; } = [];
    public bool Enabled { get; init; } = true;
    public int TtlSeconds { get; init; } = 60;
    public int MaxBodyBytes { get; init; } = 1_048_576;
    public bool VaryByQuery { get; init; } = true;
    public string[] VaryHeaders { get; init; } = [];
    public int[] CacheStatusCodes { get; init; } = [200];
}

/// <summary>
/// Selects which request metrics a route or cluster collects.
/// </summary>
public sealed record MetricsExecutionConfig
{
    public bool Enabled { get; init; } = true;
    public bool IncludeRequestBytes { get; init; } = true;
    public bool IncludeResponseBytes { get; init; } = true;
    public bool IncludeDestination { get; init; } = true;
}

/// <summary>
/// Route-scoped response compression configuration stored in a plugin binding.
/// </summary>
public sealed record CompressionExecutionConfig
{
    public bool Enabled { get; init; } = true;
    public int MinResponseSize { get; init; } = 1024;
    /// <summary>
    /// Flush each compressed write for incremental delivery. Requires a zero minimum response size.
    /// </summary>
    public bool FlushAfterWrite { get; init; }
    public string CompressionLevel { get; init; } = "Optimal";
    public string[]? AllowedEncodings { get; init; }
    public string? BrotliCompressionLevel { get; init; }
    public string? GzipCompressionLevel { get; init; }
    public string[] MimeTypes { get; init; } =
    [
        "text/plain",
        "text/css",
        "text/javascript",
        "application/json",
        "application/xml",
        "text/xml",
        "application/javascript",
        "image/svg+xml"
    ];
}

/// <summary>
/// Holds the provider settings and refresh policy for a configured cluster.
/// </summary>
public sealed record ServiceDiscoveryExecutionConfig
{
    public bool Enabled { get; init; } = true;
    public string Mode { get; init; } = "Static";
    public string[] StaticEndpoints { get; init; } = [];
    public string? Endpoint { get; init; }
    public string? ServiceName { get; init; }
    public string Namespace { get; init; } = "default";
    public string? PortName { get; init; }
    public bool UseServiceAccountToken { get; init; }
    public string Scheme { get; init; } = "http";
    public int RefreshSeconds { get; init; } = 30;
    public int RequestTimeoutSeconds { get; init; } = 5;
    public int MaxStaleSeconds { get; init; }
    public string StalePolicy { get; init; } = "RetainLastKnown";
}
