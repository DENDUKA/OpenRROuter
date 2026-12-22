using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using FluentAssertions;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AuthGrpc = OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService;
using AuthProto = OpenRussiaRouter.Contracts.Grpc.Auth.V1;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using BillingProto = OpenRussiaRouter.Contracts.Grpc.Billing.V1;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramWebTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string TelegramToken = "123456:TEST-BOT-TOKEN";
    private const string TelegramBot = "rawrtersupbot";

    [Fact]
    public async Task LoginPage_WithoutTelegramConfig_HidesWidgetAndKeepsCspWithoutTelegramHosts()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/login");
        var body = await response.Content.ReadAsStringAsync();
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("telegram-widget.js");
        body.Should().NotContain("telegram-login-form");
        csp.Should().NotContain("telegram.org");
        csp.Should().NotContain("'unsafe-eval'");
    }

    [Fact]
    public async Task LoginPage_WithTelegramConfig_RendersWidgetPostFormAndExtendsCsp()
    {
        using var configuredFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotToken"] = TelegramToken,
                ["Telegram:BotUsername"] = TelegramBot
            })));
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/login");
        var body = await response.Content.ReadAsStringAsync();
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        var directives = csp.Split(';').Select(d => d.Trim()).ToList();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://telegram.org/js/telegram-widget.js?22");
        body.Should().Contain($"data-telegram-login=\"{TelegramBot}\"");
        body.Should().Contain("data-onauth=\"onOrrTelegramAuth(user)\"");
        body.Should().Contain("id=\"telegram-login-form\"");
        body.Should().Contain("action=\"/Login?handler=Telegram\"");
        body.Should().NotContain("data-request-access");
        body.Should().Contain("name=\"TelegramInput.Id\"");
        body.Should().Contain("name=\"TelegramInput.AuthDate\"");
        body.Should().Contain("name=\"TelegramInput.Hash\"");
        body.Should().Contain("name=\"__RequestVerificationToken\"");
        body.Should().NotContain("TelegramInput.Hash\" value=");
        directives.Should().Contain(d => d.StartsWith("script-src ", StringComparison.Ordinal)
                                          && d.Contains("https://telegram.org", StringComparison.Ordinal)
                                          && d.Contains("'unsafe-eval'", StringComparison.Ordinal));
        directives.Should().Contain(d => d.StartsWith("frame-src ", StringComparison.Ordinal)
                                          && d.Contains("https://oauth.telegram.org", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SettingsPage_AdminWithoutLinkedTelegram_RendersLinkWidgetAndPostForm()
    {
        using var configuredFactory = CreateSettingsFactory(factory, "Admin", new FakeAuthClient());
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://telegram.org/js/telegram-widget.js?22");
        body.Should().Contain($"data-telegram-login=\"{TelegramBot}\"");
        body.Should().Contain("data-onauth=\"onOrrTelegramLink(user)\"");
        body.Should().NotContain("data-request-access");
        body.Should().Contain("id=\"telegram-link-form\"");
        body.Should().Contain("action=\"/Workspace/Settings?handler=LinkTelegram\"");
        body.Should().Contain("name=\"TelegramInput.Hash\"");
        body.Should().Contain("onOrrTelegramLink");
    }

    [Fact]
    public async Task SettingsPage_AdminWithLinkedTelegram_RendersUnlinkForm()
    {
        var authClient = new FakeAuthClient
        {
            Linked =
            {
                new AuthProto.ExternalProviderInfo
                {
                    Provider = "telegram",
                    ProviderSub = "1234567890",
                    CreatedAtUnixTimeSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                }
            }
        };
        using var configuredFactory = CreateSettingsFactory(factory, "Admin", authClient);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("telegram-widget.js");
        body.Should().Contain("action=\"/Workspace/Settings?handler=UnlinkTelegram\"");
        body.Should().Contain("name=\"providerSub\" value=\"1234567890\"");
    }

    [Fact]
    public async Task SettingsPage_NonAdmin_HidesTelegramUiEvenWhenConfigured()
    {
        using var configuredFactory = CreateSettingsFactory(factory, "User", new FakeAuthClient());
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("telegram-widget.js");
        body.Should().NotContain("onOrrTelegramLink");
        body.Should().NotContain("handler=LinkTelegram");
        body.Should().NotContain("handler=UnlinkTelegram");
    }

    [Fact]
    public async Task LoginTelegramPost_RequiresAntiforgeryToken_AndValidTokenReachesHandler()
    {
        using var strictFactory = new AntiforgeryEnabledFactory();
        using var client = strictFactory.CreateClient();
        using var get = await client.GetAsync("/login");
        var page = await get.Content.ReadAsStringAsync();
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokenMatch = Regex.Match(
            page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        tokenMatch.Success.Should().BeTrue();
        var token = tokenMatch.Groups[1].Value;

        var fields = new Dictionary<string, string>
        {
            ["TelegramInput.Id"] = "1234567890",
            ["TelegramInput.FirstName"] = "Test",
            ["TelegramInput.LastName"] = "User",
            ["TelegramInput.Username"] = "test_user",
            ["TelegramInput.PhotoUrl"] = "",
            ["TelegramInput.AuthDate"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["TelegramInput.Hash"] = new string('0', 64)
        };

        using var withoutToken = await client.PostAsync("/Login?handler=Telegram", new FormUrlEncodedContent(fields));
        withoutToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        fields["__RequestVerificationToken"] = token;
        using var withToken = await client.PostAsync("/Login?handler=Telegram", new FormUrlEncodedContent(fields));
        withToken.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await withToken.Content.ReadAsStringAsync();
        body.Should().Contain("alert-danger");
        body.Should().Contain("Telegram");
        if (withToken.Headers.TryGetValues("Set-Cookie", out var cookieHeaders))
        {
            cookieHeaders.Should().NotContain(header =>
                header.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
        }
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateSettingsFactory(
        WebAppFactory baseFactory, string role, FakeAuthClient authClient)
    {
        return baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotToken"] = TelegramToken,
                ["Telegram:BotUsername"] = TelegramBot
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<AuthGrpc.AuthServiceClient>();
                services.AddSingleton<AuthGrpc.AuthServiceClient>(authClient);
                services.RemoveAll<BillingGrpc.BillingServiceClient>();
                services.AddSingleton<BillingGrpc.BillingServiceClient>(new FakeBillingClient());
                if (role == "Admin")
                {
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                    }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                        TestAuthenticationHandler.SchemeName, _ => { });
                }
                else
                {
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = RoleAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = RoleAuthenticationHandler.SchemeName;
                    }).AddScheme<AuthenticationSchemeOptions, RoleAuthenticationHandler>(
                        RoleAuthenticationHandler.SchemeName, _ => { });
                }
            });
        });
    }

    private sealed class AntiforgeryEnabledFactory : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotToken"] = TelegramToken,
                ["Telegram:BotUsername"] = TelegramBot
            }));
        }
    }

    private sealed class RoleAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestUser";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, "user-1"),
                    new Claim(ClaimTypes.Email, "user@example.com"),
                    new Claim(ClaimTypes.Role, "User")
                ], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class FakeAuthClient : AuthGrpc.AuthServiceClient
    {
        public List<AuthProto.ExternalProviderInfo> Linked { get; } = [];

        public override AsyncUnaryCall<AuthProto.GetUserResponse> GetUserAsync(
            AuthProto.GetUserRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            var role = request.UserId == "user-1" ? "User" : "Admin";
            return UnaryCall(Task.FromResult(new AuthProto.GetUserResponse
            {
                User = new AuthProto.UserInfo
                {
                    Id = request.UserId,
                    Email = role == "Admin" ? "admin@example.com" : "user@example.com",
                    Role = role,
                    Status = "Active",
                    CreatedAtUnixTimeSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    DisplayName = "Test",
                    MaxApiKeys = 10,
                    DisplayCurrency = "RUB"
                }
            }));
        }

        public override AsyncUnaryCall<AuthProto.ListExternalProvidersResponse> ListExternalProvidersAsync(
            AuthProto.ListExternalProvidersRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            var response = new AuthProto.ListExternalProvidersResponse();
            response.Providers.AddRange(Linked);
            return UnaryCall(Task.FromResult(response));
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(Task<T> response) =>
            new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }

    private sealed class FakeBillingClient : BillingGrpc.BillingServiceClient
    {
        public override AsyncUnaryCall<BillingProto.GetBalanceResponse> GetBalanceAsync(
            BillingProto.GetBalanceRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            return UnaryCall(Task.FromResult(new BillingProto.GetBalanceResponse { BalanceUsd = "0.00" }));
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(Task<T> response) =>
            new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }
}
