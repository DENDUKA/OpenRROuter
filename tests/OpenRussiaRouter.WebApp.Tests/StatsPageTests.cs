using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AuthGrpc = OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService;
using AuthProto = OpenRussiaRouter.Contracts.Grpc.Auth.V1;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using BillingProto = OpenRussiaRouter.Contracts.Grpc.Billing.V1;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class StatsPageTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string CultureCookie = ".AspNetCore.Culture";

    [Fact]
    public async Task Guest_GetStats_RedirectsToLogin()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/workspace/stats");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.AbsolutePath.Should().Be("/Login");
        response.Headers.Location!.Query.Should().Contain("ReturnUrl=%2Fworkspace%2Fstats");
    }

    [Fact]
    public async Task OwnStats_RendersAllBlocksAndTooltipScript()
    {
        var billing = new FakeBillingClient();
        var auth = new FakeAuthClient(user: null);
        using var authed = CreateAuthedFactory(billing, auth);
        using var client = authed.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AddIdentityHeaders(client, "user-1", "User");

        using var response = await client.GetAsync("/workspace/stats");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        body.Should().Contain("Всего токенов");
        body.Should().Contain("Token Usage Heatmap");
        body.Should().Contain("st-stat-grid");
        body.Should().Contain("st-hm-grid");
        body.Should().Contain("st-day-tpl-0");
        body.Should().Contain("st-hm-tooltip");
        body.Should().Contain("/js/stats-heatmap.js");
        body.Should().Contain("ORR/Test-Model");
        body.Should().Contain("30 дней");
        body.Should().NotContain("Наведите курсор на квадратик");
        body.Should().NotContain("st-hm-note");
        billing.LastRequest!.UserId.Should().Be("user-1");
        auth.Calls.Should().Be(0);
    }

    [Fact]
    public async Task OwnStats_EnglishCulture_RendersEnglishCopy()
    {
        var billing = new FakeBillingClient();
        using var authed = CreateAuthedFactory(billing, new FakeAuthClient(user: null));
        using var client = authed.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AddIdentityHeaders(client, "user-1", "User");
        client.DefaultRequestHeaders.Add("Cookie", $"{CultureCookie}=c=en|uic=en");

        using var response = await client.GetAsync("/workspace/stats?period=7d");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        body.Should().Contain("Total tokens");
        body.Should().Contain("Token Usage Heatmap");
        body.Should().Contain("By model");
        body.Should().Contain("7 days");
        body.Should().Contain("input + output");
        body.Should().Contain("st-hm-tooltip");
        body.Should().NotContain("Всего токенов");
        body.Should().NotMatchRegex("[\\u0400-\\u04FF]");
        // Английская дата дня открывается заглавной буквой дня недели.
        body.Should().MatchRegex(">(Mon|Tue|Wed|Thu|Fri|Sat|Sun), (January|February|March|April|May|June|July|August|September|October|November|December) \\d{1,2}, \\d{4}<");
    }

    [Fact]
    public async Task AdminViewingOtherUser_RendersAdminContextAndUserStats()
    {
        var billing = new FakeBillingClient();
        var auth = new FakeAuthClient(new AuthProto.UserInfo
        {
            Id = "user-2",
            Email = "other@example.com",
            Role = "User",
            Status = "Active",
            DisplayName = "Other User",
            CreatedAtUnixTimeSeconds = 1767225600
        });
        using var authed = CreateAuthedFactory(billing, auth);
        using var client = authed.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AddIdentityHeaders(client, "admin-1", "Admin");

        using var response = await client.GetAsync("/workspace/stats/user-2");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        body.Should().Contain("Просмотр пользователя");
        body.Should().Contain("other@example.com");
        body.Should().Contain("← Все пользователи");
        body.Should().Contain("Статистика пользователя");
        billing.LastRequest!.UserId.Should().Be("user-2");
        auth.Calls.Should().Be(1);
    }

    [Fact]
    public async Task AdminViewingMissingUser_Returns404WithNotFoundBlock()
    {
        var billing = new FakeBillingClient();
        using var authed = CreateAuthedFactory(billing, new FakeAuthClient(user: null));
        using var client = authed.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AddIdentityHeaders(client, "admin-1", "Admin");

        using var response = await client.GetAsync("/workspace/stats/ghost");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        body.Should().Contain("Пользователь не найден");
        body.Should().Contain("noindex");
        billing.Calls.Should().Be(0);
    }

    [Fact]
    public async Task NonAdminViewingOtherUser_Returns403WithoutRedirect()
    {
        var billing = new FakeBillingClient();
        using var authed = CreateAuthedFactory(billing, new FakeAuthClient(user: null));
        using var client = authed.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AddIdentityHeaders(client, "user-1", "User");

        using var response = await client.GetAsync("/workspace/stats/user-2");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Headers.Location.Should().BeNull();
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        body.Should().Contain("Недостаточно прав для просмотра статистики другого пользователя");
        billing.Calls.Should().Be(0);
    }

    [Fact]
    public async Task HeatmapScriptAndStyles_AreServedFromBothCssFiles()
    {
        using var client = factory.CreateClient();

        using var script = await client.GetAsync("/js/stats-heatmap.js");
        script.StatusCode.Should().Be(HttpStatusCode.OK);
        var scriptBody = await script.Content.ReadAsStringAsync();
        scriptBody.Should().Contain("st-hm-tooltip");
        scriptBody.Should().Contain("st-day-tpl-");

        using var css = await client.GetAsync("/app.css");
        css.StatusCode.Should().Be(HttpStatusCode.OK);
        var cssBody = await css.Content.ReadAsStringAsync();
        cssBody.Should().Contain(".st-hm-cal {");
        cssBody.Should().Contain(".st-hm-cell {");
        cssBody.Should().Contain(".st-hm-tooltip {");
        cssBody.Should().Contain(".st-tt-models-table");
        cssBody.Should().Contain(".st-stat-grid {");
        // Длинные model_id переносятся внутри ячейки тултипа, не растягивая его за viewport.
        cssBody.Should().Contain("overflow-wrap: anywhere;");

        using var minCss = await client.GetAsync("/app.min.css");
        minCss.StatusCode.Should().Be(HttpStatusCode.OK);
        var minBody = await minCss.Content.ReadAsStringAsync();
        minBody.Should().Contain(".st-hm-cal{");
        minBody.Should().Contain(".st-hm-cell{");
        minBody.Should().Contain(".st-hm-tooltip{");
        minBody.Should().Contain(".st-tt-models-table");
        minBody.Should().Contain(".st-stat-grid{");
        minBody.Should().Contain(".st-tt-models-table td.st-tt-model{color:var(--color-ink);font-family:var(--font-mono);font-size:11.5px;white-space:normal;overflow-wrap:anywhere}");
    }

    [Fact]
    public void LayoutEntryPoints_ContainStatsLinks()
    {
        var root = FindRepositoryRoot();
        var layout = File.ReadAllText(Path.Combine(root, "src", "OpenRussiaRouter.WebApp", "Pages", "Shared", "_Layout.cshtml"));
        layout.Should().Contain("href=\"/workspace/stats\"");
        layout.Should().Contain("Nav_MyStats");

        var workspaceLayout = File.ReadAllText(Path.Combine(root, "src", "OpenRussiaRouter.WebApp", "Pages", "Shared", "_WorkspaceLayout.cshtml"));
        workspaceLayout.Should().Contain("href=\"/workspace/stats\"");
        workspaceLayout.Should().Contain("Nav_Stats");

        var users = File.ReadAllText(Path.Combine(root, "src", "OpenRussiaRouter.WebApp", "Pages", "Admin", "Users.cshtml"));
        users.Should().Contain("class=\"adm-user-email\" href=\"/workspace/stats/@user.Id\"");
    }

    private WebApplicationFactory<Program> CreateAuthedFactory(FakeBillingClient billing, FakeAuthClient auth) =>
        factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BillingGrpc.BillingServiceClient>();
                services.AddSingleton<BillingGrpc.BillingServiceClient>(billing);
                services.RemoveAll<AuthGrpc.AuthServiceClient>();
                services.AddSingleton<AuthGrpc.AuthServiceClient>(auth);
                services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = HeaderAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                        options.DefaultScheme = HeaderAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(HeaderAuthHandler.SchemeName, _ => { });
            }));

    private static void AddIdentityHeaders(HttpClient client, string userId, string role)
    {
        client.DefaultRequestHeaders.Add("X-Test-User", userId);
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenRussiaRouter.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root was not found.");
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "StatsHeaderAuth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var userId = Request.Headers["X-Test-User"].ToString();
            if (string.IsNullOrEmpty(userId))
                return Task.FromResult(AuthenticateResult.NoResult());

            var role = Request.Headers["X-Test-Role"].ToString();
            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId),
                    new Claim(ClaimTypes.Role, string.IsNullOrEmpty(role) ? "User" : role),
                    new Claim(ClaimTypes.Email, userId + "@example.com")
                ], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class FakeBillingClient : BillingGrpc.BillingServiceClient
    {
        public int Calls { get; private set; }
        public BillingProto.GetUserUsageStatsRequest? LastRequest { get; private set; }

        public override AsyncUnaryCall<BillingProto.GetBalanceResponse> GetBalanceAsync(
            BillingProto.GetBalanceRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default) =>
            UnaryCall(new BillingProto.GetBalanceResponse
            {
                UserId = request.UserId,
                BalanceUsd = "10"
            });

        public override AsyncUnaryCall<BillingProto.GetUserUsageStatsResponse> GetUserUsageStatsAsync(
            BillingProto.GetUserUsageStatsRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;

            var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime).ToString("yyyy-MM-dd");
            var response = new BillingProto.GetUserUsageStatsResponse
            {
                TotalRequests = 5,
                TotalInputTokens = 1_000,
                TotalOutputTokens = 100,
                TotalCacheTokens = 200,
                TotalCostUsd = "0.5"
            };
            response.Models.Add(new BillingProto.ActivityModelSummary
            {
                ModelId = "ORR/Test-Model",
                Requests = 5,
                InputTokens = 1_000,
                OutputTokens = 100,
                CacheTokens = 200,
                CostUsd = "0.5"
            });
            var bucket = new BillingProto.DailyTokenUsageBucket
            {
                Date = today,
                Requests = 5,
                InputTokens = 1_000,
                OutputTokens = 100,
                CacheTokens = 200,
                CostUsd = "0.5"
            };
            bucket.Models.Add(new BillingProto.DailyModelUsage
            {
                ModelId = "ORR/Test-Model",
                Requests = 5,
                InputTokens = 1_000,
                OutputTokens = 100,
                CacheTokens = 200,
                CostUsd = "0.5"
            });
            response.DailyBuckets.Add(bucket);
            return UnaryCall(response);
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(T response) =>
            new(Task.FromResult(response), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }

    private sealed class FakeAuthClient(AuthProto.UserInfo? user) : AuthGrpc.AuthServiceClient
    {
        public int Calls { get; private set; }

        public override AsyncUnaryCall<AuthProto.GetUserResponse> GetUserAsync(
            AuthProto.GetUserRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return new AsyncUnaryCall<AuthProto.GetUserResponse>(
                Task.FromResult(new AuthProto.GetUserResponse { User = user }),
                Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }
    }
}
