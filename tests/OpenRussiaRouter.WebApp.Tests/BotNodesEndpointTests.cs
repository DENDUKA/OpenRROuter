using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenRussiaRouter.BuildingBlocks.Errors;
using OpenRussiaRouter.Contracts.Grpc.ControlPlane.V1;
using OpenRussiaRouter.WebApp.Services.ControlPlane;
using OpenRussiaRouter.WebApp.Support;
using ControlGrpc = OpenRussiaRouter.Contracts.Grpc.ControlPlane.V1.RouterControlPlane;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class BotNodesEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Token = "test-bot-token-123";
    private const string ControlToken = "node-1-secret-control-token";
    private const string Node1Name = "Node One";
    private const string Node2Name = "Node Two";

    private readonly WebApplicationFactory<Program> _baseFactory;
    private readonly WebApplicationFactory<Program> _factory;

    public BotNodesEndpointTests(WebApplicationFactory<Program> factory)
    {
        _baseFactory = factory;
        _factory = CreateFactory(factory, Token, new FakeControlPlaneProvider());
    }

    [Fact]
    public async Task Nodes_returns_401_without_token()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync("/internal/bot/nodes");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("unauthorized");
    }

    [Theory]
    [InlineData("/internal/bot/nodes")]
    [InlineData("/internal/bot/nodes/node-1/provider-quotas")]
    public async Task Bot_endpoints_require_valid_token(string url)
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");
        request.Headers.Add("X-Bot-Token", "wrong-token");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("unauthorized");
    }

    [Theory]
    [InlineData("/internal/bot/nodes")]
    [InlineData("/internal/bot/nodes/node-1/provider-quotas")]
    public async Task Bot_endpoints_return_503_when_bot_token_not_configured(string url)
    {
        using var factory = CreateFactory(_baseFactory, "", new FakeControlPlaneProvider());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("service_unavailable");
    }

    [Fact]
    public async Task Nodes_returns_only_contract_fields_and_no_control_token()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(ControlToken);
        body.Should().NotContain("controlToken");
        body.Should().NotContain("endpointUrl");

        using var doc = JsonDocument.Parse(body);
        var nodes = doc.RootElement.GetProperty("nodes");
        nodes.GetArrayLength().Should().Be(2);

        var first = nodes[0];
        first.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("nodeId", "name", "status");
        first.GetProperty("nodeId").GetString().Should().Be("node-1");
        first.GetProperty("name").GetString().Should().Be(Node1Name);
        first.GetProperty("status").GetString().Should().Be("healthy");

        var second = nodes[1];
        second.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("nodeId", "name", "status");
        second.GetProperty("nodeId").GetString().Should().Be("node-2");
        second.GetProperty("name").GetString().Should().Be(Node2Name);
        second.GetProperty("status").GetString().Should().Be("degraded");
    }

    [Fact]
    public async Task Nodes_accepts_x_bot_token_header()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes");
        request.Headers.Add("X-Bot-Token", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Provider_quotas_parses_usage_json_and_projects_provider_metadata()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes/node-1/provider-quotas");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(ControlToken);
        body.Should().NotContain("controlToken");
        body.Should().NotContain("endpointUrl");
        body.Should().NotContain("keyPreview");
        body.Should().NotContain("authType");
        body.Should().NotContain("testStatus");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        root.GetProperty("nodeId").GetString().Should().Be("node-1");
        root.GetProperty("nodeName").GetString().Should().Be(Node1Name);
        root.GetProperty("apiError").GetString().Should().Be("Provider quota unavailable: timeout");

        var providers = root.GetProperty("providers");
        providers.GetArrayLength().Should().Be(3);

        var first = providers[0];
        first.GetProperty("connectionId").GetString().Should().Be("conn-1");
        first.GetProperty("provider").GetString().Should().Be("antigravity");
        first.GetProperty("name").GetString().Should().Be("Antigravity main");
        first.GetProperty("isActive").GetBoolean().Should().BeTrue();
        first.GetProperty("quotaSupported").GetBoolean().Should().BeTrue();
        first.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);

        var quotas = first.GetProperty("quotas");
        quotas.GetArrayLength().Should().Be(2);

        var fiveHour = quotas[0];
        fiveHour.GetProperty("label").GetString().Should().Be("5-hour");
        fiveHour.GetProperty("remainingPercentage").GetDouble().Should().Be(73.5);
        fiveHour.GetProperty("resetAt").GetString().Should().Be("2026-12-21T00:00:00Z");
        fiveHour.GetProperty("unlimited").GetBoolean().Should().BeFalse();

        var weekly = quotas[1];
        weekly.GetProperty("label").GetString().Should().Be("weekly");
        weekly.GetProperty("remainingPercentage").GetDouble().Should().Be(100);
        weekly.GetProperty("resetAt").ValueKind.Should().Be(JsonValueKind.Null);
        weekly.GetProperty("unlimited").GetBoolean().Should().BeTrue();

        var second = providers[1];
        second.GetProperty("connectionId").GetString().Should().Be("conn-2");
        second.GetProperty("provider").GetString().Should().Be("minimax");
        second.GetProperty("isActive").GetBoolean().Should().BeFalse();
        second.GetProperty("quotaSupported").GetBoolean().Should().BeFalse();
        second.GetProperty("error").GetString().Should().Be("quota not supported");
        second.GetProperty("quotas").GetArrayLength().Should().Be(0);

        var third = providers[2];
        third.GetProperty("connectionId").GetString().Should().Be("conn-3");
        third.GetProperty("quotaSupported").GetBoolean().Should().BeTrue();
        third.GetProperty("quotas").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Provider_quotas_returns_empty_providers_and_null_api_error()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes/node-2/provider-quotas");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        root.GetProperty("nodeId").GetString().Should().Be("node-2");
        root.GetProperty("nodeName").GetString().Should().Be(Node2Name);
        root.GetProperty("apiError").ValueKind.Should().Be(JsonValueKind.Null);
        root.GetProperty("providers").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Provider_quotas_returns_404_for_missing_node()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes/missing-node/provider-quotas");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("node_not_found");
    }

    [Theory]
    [InlineData("unavailable-node", HttpStatusCode.ServiceUnavailable, "control_plane_unavailable")]
    [InlineData("error-node", HttpStatusCode.BadGateway, "control_plane_error")]
    public async Task Provider_quotas_maps_control_plane_failures_to_json_errors(
        string nodeId,
        HttpStatusCode expectedStatus,
        string expectedError)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/internal/bot/nodes/{nodeId}/provider-quotas");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("<html");
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("error").GetString().Should().Be(expectedError);
    }

    [Fact]
    public async Task Nodes_maps_control_plane_failure_to_json_error()
    {
        using var factory = CreateFactory(_baseFactory, Token, new FakeControlPlaneProvider
        {
            ListFailure = new RpcException(new Status(StatusCode.Unavailable, "control plane down"))
        });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("control_plane_unavailable");
    }

    [Fact]
    public async Task Nodes_maps_non_unavailability_rpc_to_control_plane_error()
    {
        using var factory = CreateFactory(_baseFactory, Token, new FakeControlPlaneProvider
        {
            ListFailure = new RpcException(new Status(StatusCode.Internal, "control plane internal error"))
        });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/bot/nodes");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("error").GetString().Should().Be("control_plane_error");
    }

    [Fact]
    public async Task Control_plane_provider_surfaces_validation_failed_error_code()
    {
        var provider = new ControlPlaneProvider(new MissingNodeControlPlaneClient());

        var act = () => provider.GetRouterNodeDetailsAsync("missing-node");

        var exception = await act.Should().ThrowAsync<ControlPlaneProviderException>();
        exception.Which.ErrorCode.Should().Be(ErrorCodes.ValidationFailed);
        exception.Which.Message.Should().Be("GetRouterNodeDetails failed: validation_failed");
    }

    private static WebApplicationFactory<Program> CreateFactory(
        WebApplicationFactory<Program> factory,
        string? authToken,
        ControlPlaneProvider controlPlaneProvider)
    {
        return factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.Configure<SupportBotSettings>(opts =>
                {
                    opts.Enabled = true;
                    opts.AuthToken = authToken;
                });

                services.AddSingleton(controlPlaneProvider);
            });
        });
    }

    private sealed class TestControlPlaneClient : ControlGrpc.RouterControlPlaneClient { }

    private sealed class MissingNodeControlPlaneClient : ControlGrpc.RouterControlPlaneClient
    {
        public override AsyncUnaryCall<GetRouterNodeDetailsResponse> GetRouterNodeDetailsAsync(
            GetRouterNodeDetailsRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            var response = new GetRouterNodeDetailsResponse { ErrorCode = ErrorCodes.ValidationFailed };
            return new AsyncUnaryCall<GetRouterNodeDetailsResponse>(
                Task.FromResult(response),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeControlPlaneProvider : ControlPlaneProvider
    {
        public FakeControlPlaneProvider() : base(new TestControlPlaneClient()) { }

        public Exception? ListFailure { get; init; }

        public override Task<IReadOnlyList<RouterNodeInfo>> ListRouterNodesAsync(CancellationToken cancellationToken = default)
        {
            if (ListFailure is not null)
            {
                throw ListFailure;
            }

            IReadOnlyList<RouterNodeInfo> nodes =
            [
                new RouterNodeInfo(
                    "node-1",
                    Node1Name,
                    "http://node-1.internal:20128",
                    "healthy",
                    2,
                    new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
                    ControlToken,
                    10,
                    ""),
                new RouterNodeInfo(
                    "node-2",
                    Node2Name,
                    "http://node-2.internal:20128",
                    "degraded",
                    0,
                    null,
                    "node-2-secret-control-token",
                    5,
                    "timeout")
            ];
            return Task.FromResult(nodes);
        }

        public override Task<RouterNodeDetails> GetRouterNodeDetailsAsync(
            string nodeId,
            bool includeInactiveProviders = true,
            CancellationToken cancellationToken = default)
        {
            return nodeId switch
            {
                "node-1" => Task.FromResult(CreateNode1Details()),
                "node-2" => Task.FromResult(CreateNode2Details()),
                "unavailable-node" => throw new RpcException(new Status(StatusCode.Unavailable, "control plane down")),
                "error-node" => throw new ControlPlaneProviderException("GetRouterNodeDetails", "router_unavailable"),
                "missing-node" => throw new ControlPlaneProviderException("GetRouterNodeDetails", ErrorCodes.ValidationFailed),
                _ => throw new ControlPlaneProviderException("GetRouterNodeDetails", ErrorCodes.ValidationFailed)
            };
        }

        private static RouterNodeDetails CreateNode1Details()
        {
            const string usageJson = """
                {
                  "quotas": {
                    "5-hour": { "remainingPercentage": 73.5, "resetAt": "2026-12-21T00:00:00Z", "unlimited": false },
                    "weekly": { "remainingPercentage": 100.0, "resetAt": null, "unlimited": true }
                  }
                }
                """;

            var node = new RouterNodeInfo(
                "node-1",
                Node1Name,
                "http://node-1.internal:20128",
                "healthy",
                2,
                new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
                ControlToken,
                10,
                "");

            IReadOnlyList<RouterProviderQuotaInfo> providers =
            [
                new RouterProviderQuotaInfo(
                    "conn-1",
                    "antigravity",
                    "Antigravity main",
                    "oauth",
                    true,
                    "ok",
                    true,
                    usageJson,
                    null),
                new RouterProviderQuotaInfo(
                    "conn-2",
                    "minimax",
                    "MiniMax",
                    "api_key",
                    false,
                    null,
                    false,
                    null,
                    "quota not supported"),
                new RouterProviderQuotaInfo(
                    "conn-3",
                    "claude",
                    "Claude Code",
                    "oauth",
                    true,
                    null,
                    true,
                    "not-json",
                    null)
            ];

            IReadOnlyList<RouterIntegrationKeyInfo> keys =
            [
                new RouterIntegrationKeyInfo(
                    "key-1",
                    "user-key",
                    "sk-or-…preview",
                    "machine-1",
                    true,
                    "service",
                    "2026-01-01T00:00:00Z")
            ];

            return new RouterNodeDetails(
                node,
                providers,
                keys,
                "Provider quota unavailable: timeout");
        }

        private static RouterNodeDetails CreateNode2Details()
        {
            var node = new RouterNodeInfo(
                "node-2",
                Node2Name,
                "http://node-2.internal:20128",
                "degraded",
                0,
                null,
                "node-2-secret-control-token",
                5,
                "timeout");

            return new RouterNodeDetails(
                node,
                Array.Empty<RouterProviderQuotaInfo>(),
                Array.Empty<RouterIntegrationKeyInfo>(),
                null);
        }
    }
}
