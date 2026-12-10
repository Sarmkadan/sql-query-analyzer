#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using SqlQueryAnalyzer.Events;
using SqlQueryAnalyzer.Integration;
using Xunit;

namespace SqlQueryAnalyzer.Tests.Integration;

/// <summary>
/// Contains unit tests for the WebhookNotificationService class.
/// Tests cover status-code retry classification and registration while an event is being dispatched.
/// </summary>
public class WebhookNotificationServiceTests
{
    private const string WebhookUrl = "https://hooks.example.test/notify";

    private readonly Mock<ILogger<WebhookNotificationService>> _loggerMock = new();

    /// <summary>
    /// Tests that a 404 response is treated as permanent: exactly one request is sent and no retry happens.
    /// </summary>
    [Fact]
    public async Task OnEventAsync_NotFoundResponse_SendsExactlyOneRequest()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var service = new WebhookNotificationService(_loggerMock.Object, new HttpClient(handler));
        service.RegisterWebhook(CreateWebhook("hook"));

        await service.OnEventAsync(CreateCompletedEvent());

        handler.CallCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that repeated 503 responses are retried until the attempt budget is exhausted: three requests in total.
    /// </summary>
    [Fact]
    public async Task OnEventAsync_RepeatedServiceUnavailable_SendsThreeRequests()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var service = new WebhookNotificationService(_loggerMock.Object, new HttpClient(handler));
        service.RegisterWebhook(CreateWebhook("hook"));

        await service.OnEventAsync(CreateCompletedEvent());

        handler.CallCount.Should().Be(3);
    }

    /// <summary>
    /// Tests that registering a webhook from inside a send (i.e. while OnEventAsync is enumerating) does not throw.
    /// The webhook registered mid-dispatch is not notified for the in-flight event.
    /// </summary>
    [Fact]
    public async Task OnEventAsync_RegisterDuringDispatch_DoesNotThrow()
    {
        WebhookNotificationService? service = null;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            service!.RegisterWebhook(CreateWebhook("late"));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        service = new WebhookNotificationService(_loggerMock.Object, new HttpClient(handler));
        service.RegisterWebhook(CreateWebhook("first"));

        var act = () => service.OnEventAsync(CreateCompletedEvent());

        await act.Should().NotThrowAsync();
        handler.CallCount.Should().Be(1);
        service.GetWebhookCount().Should().Be(2);
    }

    private static WebhookConfiguration CreateWebhook(string name) => new()
    {
        Name = name,
        Url = WebhookUrl,
        Type = WebhookType.Custom
    };

    private static AnalysisCompletedEvent CreateCompletedEvent() => new()
    {
        QueryId = "query-1",
        PerformanceScore = 90,
        IssuesFound = 0,
        AnalysisDuration = TimeSpan.FromMilliseconds(5)
    };

    /// <summary>
    /// Test double that returns a canned response per request and counts how many requests were sent.
    /// </summary>
    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        private int _callCount;

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public int CallCount => Volatile.Read(ref _callCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(_respond(request));
        }
    }
}
