using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.WebApp.Support;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramChannelMembershipClientTests
{
    [Fact]
    public async Task Check_EndpointNotConfigured_ReturnsNotConfiguredWithoutHttpCall()
    {
        var handler = new RecordingHandler();
        var client = CreateClient(new SupportBotSettings { Endpoint = null, AuthToken = "test-token" }, handler);

        client.IsConfigured.Should().BeFalse();
        var result = await client.CheckAsync("@rawrter_channel", "1234567890");

        result.Succeeded.Should().BeFalse();
        result.IsMember.Should().BeFalse();
        result.ErrorCode.Should().Be("not_configured");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Check_TokenNotConfigured_ReturnsNotConfigured()
    {
        var handler = new RecordingHandler();
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = ""
        }, handler);

        client.IsConfigured.Should().BeFalse();
        (await client.CheckAsync("@rawrter_channel", "1234567890")).ErrorCode.Should().Be("not_configured");
        handler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://support-bot/v1/events/support")]
    public async Task Check_InvalidEndpoint_ReturnsNotConfigured(string endpoint)
    {
        var handler = new RecordingHandler();
        var client = CreateClient(new SupportBotSettings { Endpoint = endpoint, AuthToken = "test-token" }, handler);

        client.IsConfigured.Should().BeFalse();
        (await client.CheckAsync("@rawrter_channel", "1234567890")).ErrorCode.Should().Be("not_configured");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Check_Member_PostsContractRequestToEndpointOriginWithBearerToken()
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = async (_, _) =>
            {
                await Task.CompletedTask;
                return JsonResponse(200, """{"isMember":true,"status":"member"}""");
            }
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        client.IsConfigured.Should().BeTrue();
        var result = await client.CheckAsync("@rawrter_channel", "1234567890");

        result.Succeeded.Should().BeTrue();
        result.IsMember.Should().BeTrue();
        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.Url.Should().Be("http://support-bot:8080/v1/telegram/channel-member");
        request.Authorization.Should().Be("Bearer test-token");
        using var body = JsonDocument.Parse(request.Body);
        body.RootElement.GetProperty("chatId").GetString().Should().Be("@rawrter_channel");
        body.RootElement.GetProperty("userId").GetString().Should().Be("1234567890");
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["chatId", "userId"]);
    }

    [Theory]
    [InlineData("""{"isMember":false,"status":"left"}""", false)]
    [InlineData("""{"isMember":true,"status":"creator"}""", true)]
    [InlineData("""{"isMember":true,"status":"administrator"}""", true)]
    [InlineData("""{"isMember":true,"status":"restricted"}""", true)]
    [InlineData("""{"isMember":false,"status":"restricted"}""", false)]
    [InlineData("""{"isMember":false,"status":"kicked"}""", false)]
    public async Task Check_KnownStatuses_RespectIsMember(string json, bool expectedMember)
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = (_, _) => Task.FromResult(JsonResponse(200, json))
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "https://bot.example.test/base/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        var result = await client.CheckAsync("@rawrter_channel", "42");

        result.Succeeded.Should().BeTrue();
        result.IsMember.Should().Be(expectedMember);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"isMember":true}""")]
    [InlineData("""{"status":"member"}""")]
    [InlineData("""{"isMember":"true","status":"member"}""")]
    [InlineData("""{"isMember":true,"status":""}""")]
    [InlineData("""{"isMember":true,"status":"unknown"}""")]
    [InlineData("""{"isMember":false,"status":"member"}""")]
    [InlineData("""{"isMember":true,"status":"left"}""")]
    public async Task Check_InvalidResponse_FailsClosed(string json)
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = (_, _) => Task.FromResult(JsonResponse(200, json))
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        var result = await client.CheckAsync("@rawrter_channel", "42");

        result.Succeeded.Should().BeFalse();
        result.IsMember.Should().BeFalse();
        result.ErrorCode.Should().Be("invalid_response");
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable")]
    [InlineData(HttpStatusCode.BadGateway, "unavailable")]
    [InlineData(HttpStatusCode.Unauthorized, "http_error")]
    [InlineData(HttpStatusCode.BadRequest, "http_error")]
    public async Task Check_NonSuccessStatus_FailsClosed(HttpStatusCode status, string expectedError)
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = (_, _) => Task.FromResult(new HttpResponseMessage(status))
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        var result = await client.CheckAsync("@rawrter_channel", "42");

        result.Succeeded.Should().BeFalse();
        result.IsMember.Should().BeFalse();
        result.ErrorCode.Should().Be(expectedError);
    }

    [Fact]
    public async Task Check_NetworkError_FailsClosed()
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = (_, _) => throw new HttpRequestException("boom")
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        var result = await client.CheckAsync("@rawrter_channel", "42");

        result.Succeeded.Should().BeFalse();
        result.IsMember.Should().BeFalse();
        result.ErrorCode.Should().Be("network_error");
    }

    [Fact]
    public async Task Check_Timeout_FailsClosed()
    {
        var handler = new RecordingHandler
        {
            ResponseFactory = (_, _) => throw new TaskCanceledException("timeout")
        };
        var client = CreateClient(new SupportBotSettings
        {
            Endpoint = "http://support-bot:8080/v1/events/support",
            AuthToken = "test-token"
        }, handler);

        var result = await client.CheckAsync("@rawrter_channel", "42");

        result.Succeeded.Should().BeFalse();
        result.IsMember.Should().BeFalse();
        result.ErrorCode.Should().Be("network_error");
    }

    private static TelegramChannelMembershipClient CreateClient(
        SupportBotSettings settings, RecordingHandler handler)
    {
        var factory = new StubHttpClientFactory(handler);
        return new TelegramChannelMembershipClient(
            Options.Create(settings), factory, NullLogger<TelegramChannelMembershipClient>.Instance);
    }

    private static HttpResponseMessage JsonResponse(int status, string json)
    {
        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> ResponseFactory { get; set; } =
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri?.ToString() ?? string.Empty,
                request.Headers.Authorization?.ToString() ?? string.Empty,
                body));
            return await ResponseFactory(request, cancellationToken);
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method, string Url, string Authorization, string Body);
}
