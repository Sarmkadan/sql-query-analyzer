#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;
using SqlQueryAnalyzer.Events;
using SqlQueryAnalyzer.Models;

namespace SqlQueryAnalyzer.Integration;

/// <summary>
/// Sends webhook notifications for important analysis events.
/// Integrates with external systems (Slack, Teams, Discord, custom APIs).
/// Implements retry logic and failure tracking.
/// </summary>
public class WebhookNotificationService : IAnalysisEventSubscriber
{
    /// <summary>
    /// Per-request timeout applied to each webhook POST, in addition to any caller cancellation.
    /// </summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly ILogger<WebhookNotificationService> _logger;
    private readonly object _webhooksLock = new();
    // Copy-on-write: Register/Unregister replace the list under _webhooksLock and never mutate a
    // published instance, so readers can enumerate a captured reference without holding the lock.
    private List<WebhookConfiguration> _webhooks = new();
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookNotificationService"/> class.
    /// </summary>
    /// <param name="logger">The logger used for webhook diagnostics.</param>
    /// <param name="httpClient">
    /// Optional client used for webhook POSTs. When null, a default client with an infinite
    /// client-level timeout is created; each request is bounded by a 10-second per-request timeout.
    /// </param>
    public WebhookNotificationService(ILogger<WebhookNotificationService> logger, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Registers a webhook endpoint for notifications.
    /// </summary>
    public void RegisterWebhook(WebhookConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrEmpty(config.Name))
        {
            throw new ArgumentException("Name is required", nameof(config.Name));
        }
        if (string.IsNullOrEmpty(config.Url))
        {
            _logger.LogWarning("Cannot register webhook with empty URL");
            return;
        }

        lock (_webhooksLock)
        {
            var updated = new List<WebhookConfiguration>(_webhooks) { config };
            _webhooks = updated;
        }
        _logger.LogInformation($"Registered webhook: {config.Name} ({config.Type})");
    }

    /// <summary>
    /// Unregisters a webhook by name.
    /// </summary>
    public void UnregisterWebhook(string webhookName)
    {
        ArgumentException.ThrowIfNullOrEmpty(webhookName);
        int removed;
        lock (_webhooksLock)
        {
            var updated = new List<WebhookConfiguration>(_webhooks);
            removed = updated.RemoveAll(w => w.Name == webhookName);
            if (removed > 0)
            {
                _webhooks = updated;
            }
        }
        if (removed > 0)
        {
            _logger.LogInformation($"Unregistered webhook: {webhookName}");
        }
    }

    /// <summary>
    /// Handles analysis events and sends relevant webhooks.
    /// Filters events based on webhook configuration.
    /// </summary>
    public Task OnEventAsync(AnalysisEvent @event) => OnEventAsync(@event, CancellationToken.None);

    /// <summary>
    /// Handles analysis events and sends relevant webhooks, honoring the supplied cancellation token.
    /// Webhooks registered after this call starts are not notified for this event.
    /// </summary>
    /// <param name="event">The analysis event to dispatch.</param>
    /// <param name="cancellationToken">Cancels pending sends and retry delays.</param>
    /// <returns>A task that completes when every matching webhook has been attempted.</returns>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled.</exception>
    public async Task OnEventAsync(AnalysisEvent @event, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);

        List<WebhookConfiguration> snapshot;
        lock (_webhooksLock)
        {
            snapshot = _webhooks;
        }

        foreach (var webhook in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!ShouldNotifyWebhook(@event, webhook))
                continue;

            try
            {
                var payload = CreatePayload(@event, webhook);
                await SendWebhookAsync(webhook, payload, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to send webhook to {webhook.Name}");
            }
        }
    }

    /// <summary>
    /// Determines if an event should trigger a webhook notification.
    /// </summary>
    private bool ShouldNotifyWebhook(AnalysisEvent @event, WebhookConfiguration config)
    {
        if (!config.Enabled)
            return false;

        return @event switch
        {
            CriticalIssueDetectedEvent => config.NotifyOnCriticalIssues,
            AnalysisFailedEvent => config.NotifyOnFailures,
            AnalysisCompletedEvent => config.NotifyOnCompletion,
            _ => false
        };
    }

    /// <summary>
    /// Creates webhook payload in the appropriate format.
    /// </summary>
    private string CreatePayload(AnalysisEvent @event, WebhookConfiguration config)
    {
        return config.Type switch
        {
            WebhookType.Slack => CreateSlackPayload(@event),
            WebhookType.MicrosoftTeams => CreateTeamsPayload(@event),
            WebhookType.Custom => CreateCustomPayload(@event),
            _ => throw new ArgumentException($"Unknown webhook type: {config.Type}")
        };
    }

    /// <summary>
    /// Creates Slack webhook payload format.
    /// </summary>
    private string CreateSlackPayload(AnalysisEvent @event)
    {
        var color = @event switch
        {
            CriticalIssueDetectedEvent => "#FF0000",
            AnalysisFailedEvent => "#FFA500",
            AnalysisCompletedEvent => "#00FF00",
            _ => "#808080"
        };

        var text = GetEventDescription(@event);

        return $$"""
        {
          "attachments": [{
            "color": "{{color}}",
            "title": "{{@event.EventType}}",
            "text": "{{text}}",
            "ts": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}
          }]
        }
        """;
    }

    /// <summary>
    /// Creates Microsoft Teams webhook payload format.
    /// </summary>
    private string CreateTeamsPayload(AnalysisEvent @event)
    {
        var theme = @event switch
        {
            CriticalIssueDetectedEvent => "danger",
            AnalysisFailedEvent => "warning",
            AnalysisCompletedEvent => "success",
            _ => "default"
        };

        var text = GetEventDescription(@event);

        return $$"""
        {
          "@type": "MessageCard",
          "@context": "https://schema.org/extensions",
          "themeColor": "{{theme}}",
          "summary": "{{@event.EventType}}",
          "sections": [{
            "activityTitle": "{{@event.EventType}}",
            "text": "{{text}}"
          }]
        }
        """;
    }

    /// <summary>
    /// Creates generic JSON webhook payload.
    /// </summary>
    private string CreateCustomPayload(AnalysisEvent @event)
    {
        return $$"""
        {
          "event": "{{@event.EventType}}",
          "timestamp": "{{@event.Timestamp:O}}",
          "correlationId": "{{@event.CorrelationId}}",
          "data": {{@event switch {
            CriticalIssueDetectedEvent critical => $$"""
            {
              "queryId": "{{critical.QueryId}}",
              "issueType": "{{critical.IssueType}}",
              "description": "{{critical.Description}}",
              "impact": {{critical.ImpactPercentage}}
            }
            """,
            AnalysisCompletedEvent completed => $$"""
            {
              "queryId": "{{completed.QueryId}}",
              "score": {{completed.PerformanceScore}},
              "issuesFound": {{completed.IssuesFound}},
              "duration": {{completed.AnalysisDuration.TotalMilliseconds}}
            }
            """,
            AnalysisFailedEvent failed => $$"""
            {
              "queryId": "{{failed.QueryId}}",
              "error": "{{failed.ErrorMessage}}",
              "type": "{{failed.ExceptionType}}"
            }
            """,
            _ => "{}"
          }}}
        }
        """;
    }

    /// <summary>
    /// Gets human-readable description of an event.
    /// </summary>
    private string GetEventDescription(AnalysisEvent @event)
    {
        return @event switch
        {
            CriticalIssueDetectedEvent c => $"{c.IssueType}: {c.Description}",
            AnalysisCompletedEvent a => $"Score: {a.PerformanceScore:F1}/100, Issues: {a.IssuesFound}",
            AnalysisFailedEvent f => f.ErrorMessage,
            _ => "Analysis event"
        };
    }

    /// <summary>
    /// Sends webhook payload to endpoint with retry logic.
    /// Retries only transient failures (5xx, 408, 429, and network errors); any other non-success
    /// status is treated as permanent and stops further attempts.
    /// </summary>
    private async Task SendWebhookAsync(WebhookConfiguration config, string payload, CancellationToken cancellationToken, int retries = 3)
    {
        for (int attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                using var content = new StringContent(
                    payload,
                    System.Text.Encoding.UTF8,
                    "application/json");

                using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestCts.CancelAfter(RequestTimeout);

                using var response = await _httpClient.PostAsync(config.Url, content, requestCts.Token);

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogDebug($"Webhook sent successfully: {config.Name}");
                    return;
                }

                if (!IsRetryableStatus(response.StatusCode))
                {
                    _logger.LogWarning($"Webhook request rejected: {config.Name} returned {response.StatusCode}; not retrying");
                    return;
                }

                _logger.LogWarning($"Webhook request failed: {config.Name} returned {response.StatusCode}");

                if (attempt < retries - 1)
                {
                    // Transient failure - back off and retry
                    await Task.Delay(1000 * (attempt + 1), cancellationToken);
                }
            }
            catch (HttpRequestException ex) when (attempt < retries - 1)
            {
                _logger.LogWarning($"Webhook request failed: {ex.Message}. Retrying...");
                await Task.Delay(1000 * (attempt + 1), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to send webhook: {config.Name}");
                return;
            }
        }

        _logger.LogError($"Webhook failed after {retries} attempts: {config.Name}");
    }

    /// <summary>
    /// Determines whether an HTTP status code represents a transient failure worth retrying.
    /// </summary>
    private static bool IsRetryableStatus(System.Net.HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return code >= 500 || code == 408 || code == 429;
    }

    /// <summary>
    /// Gets count of registered webhooks.
    /// </summary>
    public int GetWebhookCount()
    {
        lock (_webhooksLock)
        {
            return _webhooks.Count;
        }
    }
}

/// <summary>
/// Configuration for a webhook endpoint.
/// </summary>
public class WebhookConfiguration
{
    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the URL.
    /// </summary>
    public string Url { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the type.
    /// </summary>
    public WebhookType Type { get; set; } = WebhookType.Custom;
    /// <summary>
    /// Gets or sets a value indicating whether enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// Gets or sets a value indicating whether notify on completion.
    /// </summary>
    public bool NotifyOnCompletion { get; set; } = true;
    /// <summary>
    /// Gets or sets a value indicating whether notify on critical issues.
    /// </summary>
    public bool NotifyOnCriticalIssues { get; set; } = true;
    /// <summary>
    /// Gets or sets a value indicating whether notify on failures.
    /// </summary>
    public bool NotifyOnFailures { get; set; } = true;
    /// <summary>
    /// Gets or sets the custom headers.
    /// </summary>
    public Dictionary<string, string>? CustomHeaders { get; set; }

    /// <summary>
    /// Returns a string that represents the current object.
    /// </summary>
    public override string ToString() => $"WebhookConfiguration {{ Name = {Name}, Url = {Url}, Type = {Type}, Enabled = {Enabled}, NotifyOnCompletion = {NotifyOnCompletion}, NotifyOnCriticalIssues = {NotifyOnCriticalIssues} }}";
}

/// <summary>
/// Type of webhook service.
/// </summary>
public enum WebhookType
{
    /// <summary>
    /// The slack.
    /// </summary>
    Slack,
    /// <summary>
    /// The microsoft teams.
    /// </summary>
    MicrosoftTeams,
    /// <summary>
    /// The discord.
    /// </summary>
    Discord,
    /// <summary>
    /// The custom.
    /// </summary>
    Custom
}
