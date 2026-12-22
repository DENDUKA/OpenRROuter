using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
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

public sealed class TelegramChannelBonusWebTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string TelegramToken = "123456:TEST-BOT-TOKEN";
    private const string TelegramBot = "rawrtersupbot";
    private const string ChannelUrl = "https://t.me/rawrter_channel";
    private const string ChannelChatId = "@rawrter_channel";

    [Fact]
    public async Task Settings_RegularActiveUser_AdminOnlyFalse_RendersChannelBonusBlockWithLinkWidget()
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: true, adminOnly: false, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://t.me/rawrter_channel");
        body.Should().Contain("$0.40");
        body.Should().Contain("https://telegram.org/js/telegram-widget.js?22");
        body.Should().Contain($"data-telegram-login=\"{TelegramBot}\"");
        body.Should().Contain("data-onauth=\"onOrrTelegramChannelLink(user)\"");
        body.Should().NotContain("data-request-access");
        body.Should().Contain("id=\"telegram-channel-link-form\"");
        body.Should().Contain("action=\"/Workspace/Settings?handler=LinkChannelTelegram\"");
        body.Should().Contain("name=\"TelegramInput.Hash\"");
        body.Should().Contain("name=\"__RequestVerificationToken\"");
    }

    [Fact]
    public async Task Settings_RegularActiveUser_AdminOnlyTrue_HidesChannelBonusBlock()
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: true, adminOnly: true, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("https://t.me/rawrter_channel");
        body.Should().NotContain("onOrrTelegramChannelLink");
        body.Should().NotContain("handler=LinkChannelTelegram");
        body.Should().NotContain("handler=CheckTelegramChannel");
    }

    [Fact]
    public async Task Settings_Admin_AdminOnlyTrue_RendersChannelBonusBlock()
    {
        using var configuredFactory = CreateFactory(
            factory, "Admin", "Active",
            enabled: true, adminOnly: true, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://t.me/rawrter_channel");
        body.Should().Contain("handler=LinkChannelTelegram");
    }

    [Fact]
    public async Task Settings_LinkedTelegram_NotGranted_RendersCheckSubscriptionButton()
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: true, adminOnly: false, hasBonus: false, linked: true);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://t.me/rawrter_channel");
        body.Should().Contain("action=\"/Workspace/Settings?handler=CheckTelegramChannel\"");
        body.Should().NotContain("onOrrTelegramChannelLink");
        body.Should().NotContain("handler=LinkChannelTelegram");
    }

    [Fact]
    public async Task Settings_AlreadyGranted_RendersStatusWithoutCheckButtonOrWidget()
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: true, adminOnly: false, hasBonus: true, linked: true);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("https://t.me/rawrter_channel");
        body.Should().NotContain("handler=CheckTelegramChannel");
        body.Should().NotContain("handler=LinkChannelTelegram");
        body.Should().NotContain("telegram-widget.js");
    }

    [Fact]
    public async Task AdminPromotionsPage_RendersTelegramChannelBonusSection()
    {
        using var configuredFactory = CreateFactory(
            factory, "Admin", "Active",
            enabled: true, adminOnly: true, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/Admin");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("Telegram Channel Bonus");
        body.Should().Contain("name=\"TelegramChannelEnabled\"");
        body.Should().Contain("name=\"TelegramChannelAmountUsd\"");
        body.Should().Contain("name=\"TelegramChannelUrl\"");
        body.Should().Contain("name=\"TelegramChannelChatId\"");
        body.Should().Contain("name=\"TelegramChannelAdminOnly\"");
        body.Should().Contain("Save Promotions");
    }

    [Fact]
    public async Task AdminPromotionsPage_RendersTelegramChannelBonusSection_EvenWhenBonusDisabled()
    {
        using var configuredFactory = CreateFactory(
            factory, "Admin", "Active",
            enabled: false, adminOnly: true, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/Admin");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("Telegram Channel Bonus");
        body.Should().Contain("name=\"TelegramChannelEnabled\"");
        body.Should().Contain("name=\"TelegramChannelAmountUsd\"");
        body.Should().Contain("name=\"TelegramChannelUrl\"");
        body.Should().Contain("name=\"TelegramChannelChatId\"");
        body.Should().Contain("name=\"TelegramChannelAdminOnly\"");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Home_UserWhoAlreadyReceivedChannelBonus_HidesQuickstartTelegramInvite(
        bool hasBonus,
        bool inviteVisible)
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: true, adminOnly: false, hasBonus: hasBonus, linked: hasBonus);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/ru");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        if (inviteVisible)
        {
            body.Should().Contain("class=\"quickstart-telegram\"");
            body.Should().Contain("class=\"quickstart-telegram-icon\"");
        }
        else
        {
            body.Should().NotContain("class=\"quickstart-telegram\"");
            body.Should().NotContain("class=\"quickstart-telegram-icon\"");
        }
    }

    [Theory]
    [InlineData("User", "PendingVerification", false)]
    [InlineData("User", "Disabled", false)]
    [InlineData("User", "Active", true)]
    [InlineData("Admin", "Disabled", true)]
    public async Task Settings_NonEligibleUser_PostsAreForbiddenAtTheServer(
        string role, string status, bool adminOnly)
    {
        using var configuredFactory = CreateFactory(
            factory, role, status,
            enabled: true, adminOnly: adminOnly, hasBonus: false, linked: true);
        using var client = configuredFactory.CreateClient();

        using var check = await client.PostAsync(
            "/workspace/settings?handler=CheckTelegramChannel",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        using var link = await client.PostAsync(
            "/workspace/settings?handler=LinkChannelTelegram",
            new FormUrlEncodedContent(new Dictionary<string, string>()));

        check.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        link.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Settings_DisabledBonus_HidesChannelBonusBlock()
    {
        using var configuredFactory = CreateFactory(
            factory, "User", "Active",
            enabled: false, adminOnly: false, hasBonus: false, linked: false);
        using var client = configuredFactory.CreateClient();
        using var response = await client.GetAsync("/workspace/settings");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("https://t.me/rawrter_channel");
        body.Should().NotContain("handler=LinkChannelTelegram");
        body.Should().NotContain("handler=CheckTelegramChannel");
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateFactory(
        WebAppFactory baseFactory,
        string role,
        string userStatus,
        bool enabled,
        bool adminOnly,
        bool hasBonus,
        bool linked)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Telegram:BotToken"] = TelegramToken,
            ["Telegram:BotUsername"] = TelegramBot,
            ["Support:Bot:Endpoint"] = "http://support-bot:8080/v1/events/support",
            ["Support:Bot:AuthToken"] = "test-token"
        };
        var billing = new FakeBillingClient
        {
            HasBonus = hasBonus
        };
        billing.Settings["promotions.telegram_channel.enabled"] = enabled.ToString();
        billing.Settings["promotions.telegram_channel.amount_usd"] = "0.40";
        billing.Settings["promotions.telegram_channel.url"] = ChannelUrl;
        billing.Settings["promotions.telegram_channel.chat_id"] = ChannelChatId;
        billing.Settings["promotions.telegram_channel.admin_only"] = adminOnly.ToString();
        var auth = new FakeAuthClient(role, userStatus, linked);

        return baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<AuthGrpc.AuthServiceClient>();
                services.AddSingleton<AuthGrpc.AuthServiceClient>(auth);
                services.RemoveAll<BillingGrpc.BillingServiceClient>();
                services.AddSingleton<BillingGrpc.BillingServiceClient>(billing);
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
                        options.DefaultAuthenticateScheme = ChannelRoleAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = ChannelRoleAuthenticationHandler.SchemeName;
                    }).AddScheme<AuthenticationSchemeOptions, ChannelRoleAuthenticationHandler>(
                        ChannelRoleAuthenticationHandler.SchemeName, _ => { });
                }
            });
        });
    }

    private sealed class ChannelRoleAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestChannelUser";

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
        private readonly string _role;
        private readonly string _status;
        private readonly bool _linked;

        public FakeAuthClient(string role, string status, bool linked)
        {
            _role = role;
            _status = status;
            _linked = linked;
        }

        public override AsyncUnaryCall<AuthProto.GetUserResponse> GetUserAsync(
            AuthProto.GetUserRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            return UnaryCall(Task.FromResult(new AuthProto.GetUserResponse
            {
                User = new AuthProto.UserInfo
                {
                    Id = request.UserId,
                    Email = "user@example.com",
                    Role = _role,
                    Status = _status,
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
            if (_linked)
            {
                response.Providers.Add(new AuthProto.ExternalProviderInfo
                {
                    Provider = "telegram",
                    ProviderSub = "1234567890",
                    CreatedAtUnixTimeSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                });
            }
            return UnaryCall(Task.FromResult(response));
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(Task<T> response) =>
            new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }

    private sealed class FakeBillingClient : BillingGrpc.BillingServiceClient
    {
        public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);
        public bool HasBonus { get; set; }

        public override AsyncUnaryCall<BillingProto.GetBalanceResponse> GetBalanceAsync(
            BillingProto.GetBalanceRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            return UnaryCall(Task.FromResult(new BillingProto.GetBalanceResponse { BalanceUsd = "0.00" }));
        }

        public override AsyncUnaryCall<BillingProto.GetPlatformSettingResponse> GetPlatformSettingAsync(
            BillingProto.GetPlatformSettingRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            var found = Settings.TryGetValue(request.Key, out var value);
            return UnaryCall(Task.FromResult(new BillingProto.GetPlatformSettingResponse
            {
                Found = found,
                Value = value ?? string.Empty
            }));
        }

        public override AsyncUnaryCall<BillingProto.GetTelegramChannelBonusStatusResponse> GetTelegramChannelBonusStatusAsync(
            BillingProto.GetTelegramChannelBonusStatusRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            return UnaryCall(Task.FromResult(new BillingProto.GetTelegramChannelBonusStatusResponse
            {
                HasBonus = HasBonus,
                AmountUsd = HasBonus ? "0.40" : string.Empty,
                GrantedAtUtc = HasBonus ? DateTimeOffset.UtcNow.ToString("O") : string.Empty,
                LedgerEntryId = HasBonus ? "ledger-1" : string.Empty
            }));
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(Task<T> response) =>
            new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }
}
