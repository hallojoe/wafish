using Wafish.Dashboard.Infrastructure.Alert;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Modules.Dashboard.Services;

/// <summary>
/// Decorator around <see cref="IGatewayAlertService"/> that, when <c>AI.EnhanceNotif</c>
/// is enabled, asynchronously asks the LLM to add context and remediation suggestions for
/// each alert and emits an additional enriched notification through the inner service.
/// The raw alert is always forwarded first so no alert is ever lost.
/// </summary>
public class AIEnhancedAlertService : IGatewayAlertService
{
    private readonly IGatewayAlertService _inner;
    private readonly AIConfigStore _config;
    private readonly IServiceProvider _services;
    private readonly ILogger<AIEnhancedAlertService> _logger;

    /// <summary>
    /// Creates an instance of <see cref="AIEnhancedAlertService"/> with the supplied inputs.
    /// </summary>
    /// <param name="inner">The inner used for AI enhanced alert.</param>
    /// <param name="config">The config used for AI enhanced alert.</param>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public AIEnhancedAlertService(
        IGatewayAlertService inner,
        AIConfigStore config,
        IServiceProvider services,
        ILogger<AIEnhancedAlertService> logger)
    {
        _inner = inner;
        _config = config;
        _services = services;
        _logger = logger;
    }

    /// <inheritdoc/>
    public void AlertCircuitBreakerOpen(string clusterId, string? destinationId = null)
    {
        _inner.AlertCircuitBreakerOpen(clusterId, destinationId);
        Enhance("CircuitBreakerOpen", $"Circuit breaker opened cluster={clusterId}, destination={destinationId}");
    }

    /// <inheritdoc/>
    public void AlertRetryExhausted(string clusterId, string routeId, int attempts, int statusCode)
    {
        _inner.AlertRetryExhausted(clusterId, routeId, attempts, statusCode);
        Enhance("RetryExhausted", $"Retries exhausted cluster={clusterId}, route={routeId}, attempts={attempts}, status={statusCode}");
    }

    /// <inheritdoc/>
    public void AlertWafBlock(string clientIp, string blockReason, string? uri = null)
    {
        _inner.AlertWafBlock(clientIp, blockReason, uri);
        Enhance("WafBlock", $"WAF blocked request clientIp={clientIp}, reason={blockReason}, uri={uri}");
    }

    /// <inheritdoc/>
    public void AlertProxyError(string clusterId, string? destinationId, string errorMessage, string? stackTrace = null)
    {
        _inner.AlertProxyError(clusterId, destinationId, errorMessage, stackTrace);
        Enhance("ProxyError", $"Proxy error cluster={clusterId}, destination={destinationId}, error={errorMessage}");
    }

    /// <inheritdoc/>
    public void AlertRateLimitExceeded(string clientIp, string? routeId = null)
    {
        _inner.AlertRateLimitExceeded(clientIp, routeId);
        Enhance("RateLimitExceeded", $"Rate limit exceeded clientIp={clientIp}, route={routeId}");
    }

    /// <inheritdoc/>
    public void AlertCustom(string alertType, string title, string message, string severity = "Info")
    {
        _inner.AlertCustom(alertType, title, message, severity);
        Enhance(alertType, $"{title} - {message}");
    }

    /// <summary>
    /// Handles enhance AI enhanced alert.
    /// </summary>
    /// <param name="type">The type used for AI enhanced alert.</param>
    /// <param name="context">The context used for AI enhanced alert.</param>
    private void Enhance(string type, string context)
    {
        if (!_config.Current.EnhanceNotif || !_config.Current.IsConfigured)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var ai = scope.ServiceProvider.GetRequiredService<AIService>();
                const string systemPrompt =
                    "You are a gateway operations assistant. Analyze the alert in English using one to three sentences. Explain likely causes and give one or two actionable recommendations. Do not use bullets or Markdown.";
                var (ok, content) = await ai.CompleteAsync(systemPrompt, $"Alert type: {type}\nAlert details: {context}");
                if (ok && !string.IsNullOrWhiteSpace(content))
                {
                    _inner.AlertCustom(type, "AI analysis", content, "Info");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AI notification enhancement failed for alert {Type}", type);
            }
        });
    }
}
