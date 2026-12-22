using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.WebApp.Pages;
using OpenRussiaRouter.WebApp.Pages.Workspace;
using OpenRussiaRouter.WebApp.Services.Auth;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramLoginHandlerTests
{
    private const string BotToken = "123456:TEST-BOT-TOKEN";
    private const string BotUsername = "rawrtersupbot";

    [Fact]
    public void LoginModel_TelegramKeysDoNotDisableGoogleAndYandex()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:ClientId"] = "google-id",
            ["Google:ClientSecret"] = "google-secret",
            ["Yandex:ClientId"] = "yandex-id",
            ["Yandex:ClientSecret"] = "yandex-secret",
            ["Telegram:BotToken"] = BotToken,
            ["Telegram:BotUsername"] = BotUsername
        }).Build();

        var model = new LoginModel(
            new FakeAuthProvider(), new NullStringLocalizer<SharedResource>(),
            NullLogger<LoginModel>.Instance, config);

        model.GoogleEnabled.Should().BeTrue();
        model.YandexEnabled.Should().BeTrue();
        model.TelegramEnabled.Should().BeTrue();
        model.TelegramBotUsername.Should().Be(BotUsername);
    }

    [Fact]
    public void LoginModel_NoTelegramKeys_DisablesFeature()
    {
        var config = new ConfigurationBuilder().Build();
        var model = new LoginModel(
            new FakeAuthProvider(), new NullStringLocalizer<SharedResource>(),
            NullLogger<LoginModel>.Instance, config);

        model.GoogleEnabled.Should().BeFalse();
        model.YandexEnabled.Should().BeFalse();
        model.TelegramEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Login_TelegramDisabled_HandlerReturnsNotFound()
    {
        var config = new ConfigurationBuilder().Build();
        var fake = new FakeAuthProvider();
        var (model, authService) = CreateLoginModel(config, fake, new TelegramLoginInput());

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<NotFoundResult>();
        fake.LoginCalls.Should().Be(0);
        authService.SignInCount.Should().Be(0);
    }

    [Fact]
    public async Task Login_TelegramValidLinkedAdmin_SignsInAndRedirectsToAdmin()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLinkedLogin = (provider, sub) =>
            {
                provider.Should().Be("telegram");
                sub.Should().Be("1234567890");
                return Task.FromResult(new LoginResponse(
                    "orr_session_admin", "admin-1", "Admin", "admin@example.com", IsNewUser: false));
            }
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, authService) = CreateLoginModel(config, fake, ToInput(payload));

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        ((RedirectToPageResult)result).PageName.Should().Be("/Admin/Index");
        fake.LoginCalls.Should().Be(1);
        authService.SignInCount.Should().Be(1);
        var principal = authService.LastPrincipal!;
        principal.Should().NotBeNull();
        principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be("admin-1");
        principal.FindFirstValue(ClaimTypes.Email).Should().Be("admin@example.com");
        principal.FindFirstValue(ClaimTypes.Role).Should().Be("Admin");
        principal.FindFirstValue("session_token").Should().Be("orr_session_admin");
    }

    [Fact]
    public async Task Login_TelegramNotLinked_ShowsErrorAndDoesNotIssueCookie()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLinkedLogin = (_, _) => throw new AuthException("external_login_not_linked")
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, authService) = CreateLoginModel(config, fake, ToInput(payload));

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Be("Auth_TelegramNotLinked");
        fake.LoginCalls.Should().Be(1);
        authService.SignInCount.Should().Be(0);
    }

    [Fact]
    public async Task Login_TelegramNonAdmin_ShowsAdminOnlyErrorAndDoesNotIssueCookie()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLinkedLogin = (_, _) => throw new AuthException("telegram_admin_only")
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, authService) = CreateLoginModel(config, fake, ToInput(payload));

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Be("Auth_TelegramAdminOnly");
        authService.SignInCount.Should().Be(0);
    }

    [Fact]
    public async Task Login_TelegramInvalidSignature_RejectedBeforeRpc()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLinkedLogin = (_, _) => throw new InvalidOperationException("RPC must not be called")
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var tampered = payload with { Hash = new string('0', 64) };
        var (model, authService) = CreateLoginModel(config, fake, ToInput(tampered));

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Be("Auth_TelegramFailed");
        fake.LoginCalls.Should().Be(0);
        authService.SignInCount.Should().Be(0);
    }

    [Fact]
    public async Task Login_TelegramExpired_ShowsExpiredErrorBeforeRpc()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLinkedLogin = (_, _) => throw new InvalidOperationException("RPC must not be called")
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-6));
        var (model, authService) = CreateLoginModel(config, fake, ToInput(payload));

        var result = await model.OnPostTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Be("Auth_TelegramExpired");
        fake.LoginCalls.Should().Be(0);
        authService.SignInCount.Should().Be(0);
    }

    [Fact]
    public async Task Settings_TelegramDisabled_HandlersReturnNotFound()
    {
        var config = new ConfigurationBuilder().Build();
        var fake = new FakeAuthProvider();
        var (model, _) = CreateSettingsModel(config, fake, "Admin");

        var link = await model.OnPostLinkTelegramAsync();
        var unlink = await model.OnPostUnlinkTelegramAsync("1234567890");

        link.Should().BeOfType<NotFoundResult>();
        unlink.Should().BeOfType<NotFoundResult>();
        fake.LinkCalls.Should().Be(0);
        fake.UnlinkCalls.Should().Be(0);
    }

    [Fact]
    public async Task Settings_NonAdmin_LinkAndUnlinkRejectedWith403()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider();
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, _) = CreateSettingsModel(config, fake, "User", ToInput(payload));

        var link = await model.OnPostLinkTelegramAsync();
        var unlink = await model.OnPostUnlinkTelegramAsync("1234567890");

        link.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        unlink.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        fake.LinkCalls.Should().Be(0);
        fake.UnlinkCalls.Should().Be(0);
    }

    [Fact]
    public async Task Settings_AdminValidPayload_LinksTelegram()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider();
        fake.Links.Add(new LinkedExternalProviderInfo("telegram", "1234567890", DateTimeOffset.UtcNow));
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, _) = CreateSettingsModel(config, fake, "Admin", ToInput(payload));

        var result = await model.OnPostLinkTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramMessage.Should().Be("Settings_TelegramLinked");
        model.TelegramErrorMessage.Should().BeNull();
        fake.LinkCalls.Should().Be(1);
        fake.LastLink.Should().Be(("admin-1", "telegram", "1234567890"));
        model.TelegramLinks.Should().ContainSingle(l => l.ProviderSub == "1234567890");
    }

    [Fact]
    public async Task Settings_AdminLinkConflict_ShowsConflictError()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnLink = (_, _, _) => throw new AuthException("external_login_conflict")
        };
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, _) = CreateSettingsModel(config, fake, "Admin", ToInput(payload));

        var result = await model.OnPostLinkTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramErrorMessage.Should().Be("Settings_TelegramConflict");
        model.TelegramMessage.Should().BeNull();
    }

    [Fact]
    public async Task Settings_AdminInvalidTelegramSignature_DoesNotCallRpc()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider();
        var payload = Sign(BotToken, "1234567890", DateTimeOffset.UtcNow.AddMinutes(-1));
        var (model, _) = CreateSettingsModel(config, fake, "Admin", ToInput(payload with { Hash = new string('f', 64) }));

        var result = await model.OnPostLinkTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramErrorMessage.Should().Be("Auth_TelegramFailed");
        fake.LinkCalls.Should().Be(0);
    }

    [Fact]
    public async Task Settings_AdminUnlink_RemovesTelegramLink()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider();
        fake.Links.Add(new LinkedExternalProviderInfo("telegram", "1234567890", DateTimeOffset.UtcNow));
        var (model, _) = CreateSettingsModel(config, fake, "Admin");

        var result = await model.OnPostUnlinkTelegramAsync("1234567890");

        result.Should().BeOfType<PageResult>();
        model.TelegramMessage.Should().Be("Settings_TelegramUnlinked");
        fake.UnlinkCalls.Should().Be(1);
        fake.LastUnlink.Should().Be(("admin-1", "telegram", "1234567890"));
    }

    [Fact]
    public async Task Settings_AdminUnlinkMissingLink_ShowsNotFoundError()
    {
        var config = TelegramConfig();
        var fake = new FakeAuthProvider
        {
            OnUnlink = (_, _, _) => throw new AuthException("external_login_not_found")
        };
        var (model, _) = CreateSettingsModel(config, fake, "Admin");

        var result = await model.OnPostUnlinkTelegramAsync("1234567890");

        result.Should().BeOfType<PageResult>();
        model.TelegramErrorMessage.Should().Be("Settings_TelegramUnlinkNotFound");
    }

    [Fact]
    public async Task Settings_OnGet_AdminLoadsOnlyTelegramLinks_NonAdminSkipsList()
    {
        var config = TelegramConfig();
        var adminFake = new FakeAuthProvider();
        adminFake.Links.Add(new LinkedExternalProviderInfo("google", "g-1", DateTimeOffset.UtcNow));
        adminFake.Links.Add(new LinkedExternalProviderInfo("telegram", "1234567890", DateTimeOffset.UtcNow));
        var (adminModel, _) = CreateSettingsModel(config, adminFake, "Admin");

        await adminModel.OnGetAsync();

        adminFake.ListCalls.Should().Be(1);
        adminModel.TelegramLinks.Should().ContainSingle(l => l.Provider == "telegram" && l.ProviderSub == "1234567890");

        var userFake = new FakeAuthProvider();
        var (userModel, _) = CreateSettingsModel(config, userFake, "User");

        await userModel.OnGetAsync();

        userModel.IsAdmin.Should().BeFalse();
        userFake.ListCalls.Should().Be(0);
        userModel.TelegramLinks.Should().BeEmpty();
    }

    private static IConfiguration TelegramConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Telegram:BotToken"] = BotToken,
            ["Telegram:BotUsername"] = BotUsername
        }).Build();

    private static (LoginModel Model, RecordingAuthenticationService AuthService) CreateLoginModel(
        IConfiguration config, FakeAuthProvider authProvider, TelegramLoginInput input)
    {
        var httpContext = new DefaultHttpContext();
        var authService = new RecordingAuthenticationService();
        httpContext.RequestServices = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(authService)
            .BuildServiceProvider();
        var verifier = new TelegramLoginVerifier(Options.Create(new TelegramAuthOptions
        {
            BotToken = config["Telegram:BotToken"] ?? "",
            BotUsername = config["Telegram:BotUsername"] ?? ""
        }));
        var model = new LoginModel(
            authProvider, new NullStringLocalizer<SharedResource>(),
            NullLogger<LoginModel>.Instance, config, verifier)
        {
            PageContext = new PageContext { HttpContext = httpContext },
            TelegramInput = input
        };
        return (model, authService);
    }

    private static (SettingsModel Model, RecordingAuthenticationService AuthService) CreateSettingsModel(
        IConfiguration config, FakeAuthProvider authProvider, string role, TelegramLoginInput? input = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "admin-1"),
            new(ClaimTypes.Email, "admin@example.com"),
            new(ClaimTypes.Role, role)
        };
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
        };
        var authService = new RecordingAuthenticationService();
        httpContext.RequestServices = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(authService)
            .BuildServiceProvider();
        var verifier = new TelegramLoginVerifier(Options.Create(new TelegramAuthOptions
        {
            BotToken = config["Telegram:BotToken"] ?? "",
            BotUsername = config["Telegram:BotUsername"] ?? ""
        }));
        var model = new SettingsModel(
            authProvider, new NullStringLocalizer<SharedResource>(),
            NullLogger<SettingsModel>.Instance, config, verifier)
        {
            PageContext = new PageContext { HttpContext = httpContext },
            TelegramInput = input ?? new TelegramLoginInput()
        };
        return (model, authService);
    }

    private static TelegramLoginInput ToInput(TelegramLoginPayload payload) => new()
    {
        Id = payload.Id,
        FirstName = payload.FirstName,
        LastName = payload.LastName,
        Username = payload.Username,
        PhotoUrl = payload.PhotoUrl,
        AuthDate = payload.AuthDate,
        Hash = payload.Hash
    };

    private static TelegramLoginPayload Sign(string botToken, string id, DateTimeOffset authDate)
    {
        var authUnix = authDate.ToUnixTimeSeconds();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["auth_date"] = authUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["first_name"] = "Test",
            ["last_name"] = "User",
            ["username"] = "test_user"
        };
        var dataCheckString = string.Join("\n", fields.Select(pair => $"{pair.Key}={pair.Value}"));
        var secretKey = SHA256.HashData(Encoding.UTF8.GetBytes(botToken));
        var hash = Convert.ToHexString(HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString)))
            .ToLowerInvariant();
        return new TelegramLoginPayload(
            id, "Test", "User", "test_user", "", authUnix.ToString(System.Globalization.CultureInfo.InvariantCulture), hash);
    }

    private sealed class FakeAuthProvider : AuthProvider
    {
        public FakeAuthProvider() : base(null!) { }

        public UserInfo? User { get; set; } = new(
            "admin-1", "admin@example.com", "Admin", "Active", DateTimeOffset.UtcNow, "Admin", 10);
        public List<LinkedExternalProviderInfo> Links { get; } = [];
        public Func<string, string, Task<LoginResponse>>? OnLinkedLogin { get; set; }
        public Func<string, string, string, Task>? OnLink { get; set; }
        public Func<string, string, string, Task>? OnUnlink { get; set; }
        public int LoginCalls { get; private set; }
        public int ListCalls { get; private set; }
        public int LinkCalls { get; private set; }
        public int UnlinkCalls { get; private set; }
        public (string UserId, string Provider, string ProviderSub)? LastLink { get; private set; }
        public (string UserId, string Provider, string ProviderSub)? LastUnlink { get; private set; }

        public override Task<LoginResponse> LoginWithLinkedExternalProviderAsync(
            string provider, string providerSub, CancellationToken cancellationToken = default)
        {
            LoginCalls++;
            return OnLinkedLogin is null
                ? throw new InvalidOperationException("Unexpected linked login call.")
                : OnLinkedLogin(provider, providerSub);
        }

        public override Task<UserInfo?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(User);

        public override Task<IReadOnlyList<LinkedExternalProviderInfo>> ListExternalProvidersAsync(
            string userId, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<LinkedExternalProviderInfo>>(Links.ToList());
        }

        public override Task LinkExternalProviderAsync(
            string userId, string provider, string providerSub, CancellationToken cancellationToken = default)
        {
            LinkCalls++;
            LastLink = (userId, provider, providerSub);
            return OnLink is null ? Task.CompletedTask : OnLink(userId, provider, providerSub);
        }

        public override Task UnlinkExternalProviderAsync(
            string userId, string provider, string providerSub, CancellationToken cancellationToken = default)
        {
            UnlinkCalls++;
            LastUnlink = (userId, provider, providerSub);
            return OnUnlink is null ? Task.CompletedTask : OnUnlink(userId, provider, providerSub);
        }
    }

    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        public int SignInCount { get; private set; }
        public ClaimsPrincipal? LastPrincipal { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            => Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignInCount++;
            LastPrincipal = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;
    }
}
