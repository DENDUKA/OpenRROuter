using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.Contracts.Billing;
using OpenRussiaRouter.WebApp.Pages.Workspace;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp.Services.Billing;
using OpenRussiaRouter.WebApp.Support;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramChannelBonusSettingsPageTests
{
    private const string BotToken = "123456:TEST-BOT-TOKEN";
    private const string BotUsername = "rawrtersupbot";
    private const string ChannelUrl = "https://t.me/rawrter_channel";
    private const string ChannelChatId = "@rawrter_channel";
    private const string TelegramId = "1234567890";

    [Fact]
    public async Task Settings_DisabledBonus_HidesBlockAndPostsReturnNotFound()
    {
        var billing = CreateBilling(enabled: false);
        var auth = new FakeAuthProvider();
        var membership = new FakeMembershipClient();
        var model = CreateSettingsModel(billing, auth, membership);

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeFalse();
        (await model.OnPostCheckTelegramChannelAsync()).Should().BeOfType<NotFoundResult>();
        (await model.OnPostLinkChannelTelegramAsync()).Should().BeOfType<NotFoundResult>();
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_ConfiguredWithoutChannelUrlOrChatId_HidesBlockAndPostsReturnNotFound()
    {
        foreach (var missing in new[] { "url", "chat" })
        {
            var billing = CreateBilling();
            if (missing == "url")
                billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl] = "";
            else
                billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId] = "";
            var model = CreateSettingsModel(billing, new FakeAuthProvider(), new FakeMembershipClient());

            await model.OnGetAsync();

            model.TelegramChannelBonusVisible.Should().BeFalse();
            (await model.OnPostCheckTelegramChannelAsync()).Should().BeOfType<NotFoundResult>();
            (await model.OnPostLinkChannelTelegramAsync()).Should().BeOfType<NotFoundResult>();
            billing.GrantCalls.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Settings_AdminOnly_NonAdminDoesNotSeeBlockAndPostsAreForbidden()
    {
        var billing = CreateBilling(adminOnly: true);
        var auth = NewAuth(role: "User", status: "Active");
        var model = CreateSettingsModel(billing, auth, new FakeMembershipClient());

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeFalse();
        (await model.OnPostCheckTelegramChannelAsync()).Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        (await model.OnPostLinkChannelTelegramAsync()).Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_AdminOnly_AdminSeesBlock()
    {
        var billing = CreateBilling(adminOnly: true);
        var auth = NewAuth(role: "Admin", status: "Active");
        var model = CreateSettingsModel(billing, auth, new FakeMembershipClient());

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeTrue();
        model.TelegramChannelBonusUrl.Should().Be(ChannelUrl);
        model.TelegramChannelBonusAmountDisplay.Should().Be("0.40");
        model.TelegramChannelCheckAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task Settings_NonAdmin_WhenAdminOnlyFalse_ActiveUserSeesBlock()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth(role: "User", status: "Active");
        var model = CreateSettingsModel(billing, auth, new FakeMembershipClient());

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeTrue();
        model.TelegramChannelTelegramLinked.Should().BeFalse();
    }

    [Theory]
    [InlineData("PendingVerification")]
    [InlineData("Disabled")]
    public async Task Settings_NotActiveUser_DoesNotSeeBlockAndPostsAreForbidden(string status)
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth(role: "User", status: status);
        var model = CreateSettingsModel(billing, auth, new FakeMembershipClient());

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeFalse();
        (await model.OnPostCheckTelegramChannelAsync()).Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        (await model.OnPostLinkChannelTelegramAsync()).Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_AlreadyGranted_LoadsGrantedStatus()
    {
        var billing = CreateBilling(adminOnly: false);
        billing.HasBonus = true;
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var model = CreateSettingsModel(billing, auth, new FakeMembershipClient());

        await model.OnGetAsync();

        model.TelegramChannelBonusVisible.Should().BeTrue();
        model.TelegramChannelBonusGranted.Should().BeTrue();
        model.TelegramChannelTelegramLinked.Should().BeTrue();
        model.TelegramChannelTelegramUserId.Should().Be(TelegramId);
    }

    [Fact]
    public async Task Settings_CheckWithoutLinkedTelegram_ShowsLinkRequiredWithoutGrant()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        var membership = new FakeMembershipClient();
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Settings_TelegramChannelLinkRequired");
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_Check_OnlyNonTelegramLink_RequiresTelegramLinkWithoutMembershipCall()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("google", "google-sub-1", DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(true)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Settings_TelegramChannelLinkRequired");
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_AdminOnly_NonAdminWithLinkedTelegramMember_IsForbiddenWithoutGrant()
    {
        var billing = CreateBilling(adminOnly: true);
        var auth = NewAuth(role: "User", status: "Active");
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(true)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var check = await model.OnPostCheckTelegramChannelAsync();
        var link = await model.OnPostLinkChannelTelegramAsync();

        check.Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        link.Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_Check_NotSubscribed_DoesNotGrant()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(false)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelMessage.Should().Be("Settings_TelegramChannelNotSubscribed");
        model.TelegramChannelErrorMessage.Should().BeNull();
        membership.Calls.Should().Be(1);
        membership.LastChatId.Should().Be(ChannelChatId);
        membership.LastUserId.Should().Be(TelegramId);
        billing.GrantCalls.Should().BeEmpty();
        model.TelegramChannelBonusGranted.Should().BeFalse();
    }

    [Theory]
    [InlineData("invalid_response", "Settings_TelegramChannelCheckFailed")]
    [InlineData("http_error", "Settings_TelegramChannelCheckFailed")]
    [InlineData("unavailable", "Settings_TelegramChannelCheckUnavailable")]
    [InlineData("network_error", "Settings_TelegramChannelCheckUnavailable")]
    public async Task Settings_Check_TgBotFailure_FailsClosedWithClearError(string errorCode, string expectedMessage)
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Failed(errorCode)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be(expectedMessage);
        model.TelegramChannelMessage.Should().BeNull();
        billing.GrantCalls.Should().BeEmpty();
        model.TelegramChannelBonusGranted.Should().BeFalse();
    }

    [Fact]
    public async Task Settings_Check_EndpointNotConfigured_NoGrantAndError()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient { IsConfigured = false };
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Settings_TelegramChannelCheckUnavailable");
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_Check_Member_GrantsOnceUsingServerAmount_AndSecondCheckDoesNotRepeat()
    {
        var billing = CreateBilling(adminOnly: false, amountUsd: 0.75m);
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(true)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var first = await model.OnPostCheckTelegramChannelAsync();

        first.Should().BeOfType<PageResult>();
        model.TelegramChannelMessage.Should().Be("Settings_TelegramChannelGranted");
        model.TelegramChannelErrorMessage.Should().BeNull();
        model.TelegramChannelBonusGranted.Should().BeTrue();
        membership.Calls.Should().Be(1);
        billing.GrantCalls.Should().ContainSingle()
            .Which.Should().Be(("user-1", 0.75m));

        var second = await model.OnPostCheckTelegramChannelAsync();

        second.Should().BeOfType<PageResult>();
        model.TelegramChannelMessage.Should().Be("Settings_TelegramChannelAlreadyGranted");
        model.TelegramChannelErrorMessage.Should().BeNull();
        membership.Calls.Should().Be(1);
        billing.GrantCalls.Should().ContainSingle();
        model.TelegramChannelBonusGranted.Should().BeTrue();
    }

    [Fact]
    public async Task Settings_Check_GrantFailure_ShowsError()
    {
        var billing = CreateBilling(adminOnly: false);
        billing.OnGrant = _ => new GrantTelegramChannelBonusResult(false, null, "invalid_amount");
        var auth = NewAuth();
        auth.Links.Add(new LinkedExternalProviderInfo("telegram", TelegramId, DateTimeOffset.UtcNow));
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(true)
        };
        var model = CreateSettingsModel(billing, auth, membership);

        var result = await model.OnPostCheckTelegramChannelAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Settings_TelegramChannelGrantFailed");
        model.TelegramChannelBonusGranted.Should().BeFalse();
    }

    [Fact]
    public async Task Settings_LinkValidTelegram_AutoChecksMembershipAndGrants()
    {
        var billing = CreateBilling(adminOnly: false, amountUsd: 0.40m);
        var auth = NewAuth();
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(true)
        };
        var payload = Sign(BotToken, TelegramId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var model = CreateSettingsModel(billing, auth, membership, ToInput(payload));

        var result = await model.OnPostLinkChannelTelegramAsync();

        result.Should().BeOfType<PageResult>();
        auth.LinkCalls.Should().Be(1);
        auth.LastLink.Should().Be(("user-1", "telegram", TelegramId));
        membership.Calls.Should().Be(1);
        membership.LastUserId.Should().Be(TelegramId);
        billing.GrantCalls.Should().ContainSingle()
            .Which.Should().Be(("user-1", 0.40m));
        model.TelegramChannelMessage.Should().Be("Settings_TelegramChannelGranted");
        model.TelegramChannelErrorMessage.Should().BeNull();
        model.TelegramChannelBonusGranted.Should().BeTrue();
        model.TelegramChannelTelegramLinked.Should().BeTrue();
    }

    [Fact]
    public async Task Settings_LinkValidTelegram_NotSubscribed_DoesNotGrant()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        var membership = new FakeMembershipClient
        {
            Handler = (_, _) => TelegramChannelMemberCheckResult.Success(false)
        };
        var payload = Sign(BotToken, TelegramId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var model = CreateSettingsModel(billing, auth, membership, ToInput(payload));

        var result = await model.OnPostLinkChannelTelegramAsync();

        result.Should().BeOfType<PageResult>();
        auth.LinkCalls.Should().Be(1);
        model.TelegramChannelMessage.Should().Be("Settings_TelegramChannelNotSubscribed");
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_LinkInvalidSignature_DoesNotLinkOrGrant()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        var membership = new FakeMembershipClient();
        var payload = Sign(BotToken, TelegramId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var model = CreateSettingsModel(billing, auth, membership, ToInput(payload with { Hash = new string('f', 64) }));

        var result = await model.OnPostLinkChannelTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Auth_TelegramFailed");
        auth.LinkCalls.Should().Be(0);
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_LinkConflict_ShowsErrorWithoutMembershipCheckOrGrant()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        auth.OnLink = (_, _, _) => throw new AuthException("external_login_conflict");
        var membership = new FakeMembershipClient();
        var payload = Sign(BotToken, TelegramId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var model = CreateSettingsModel(billing, auth, membership, ToInput(payload));

        var result = await model.OnPostLinkChannelTelegramAsync();

        result.Should().BeOfType<PageResult>();
        model.TelegramChannelErrorMessage.Should().Be("Settings_TelegramConflict");
        membership.Calls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Settings_Link_WhenTelegramWidgetDisabled_ReturnsNotFound()
    {
        var billing = CreateBilling(adminOnly: false);
        var auth = NewAuth();
        var membership = new FakeMembershipClient();
        var payload = Sign(BotToken, TelegramId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var model = CreateSettingsModel(
            billing, auth, membership, ToInput(payload), telegramEnabled: false);

        await model.OnGetAsync();
        model.TelegramChannelBonusVisible.Should().BeTrue();

        var result = await model.OnPostLinkChannelTelegramAsync();

        result.Should().BeOfType<NotFoundResult>();
        auth.LinkCalls.Should().Be(0);
        billing.GrantCalls.Should().BeEmpty();
    }

    private static FakeBillingProvider CreateBilling(
        bool enabled = true,
        bool adminOnly = false,
        decimal amountUsd = 0.40m)
    {
        var billing = new FakeBillingProvider();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled] = enabled.ToString();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAmountUsd] =
            amountUsd.ToString(System.Globalization.CultureInfo.InvariantCulture);
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl] = ChannelUrl;
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId] = ChannelChatId;
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAdminOnly] = adminOnly.ToString();
        return billing;
    }

    private static FakeAuthProvider NewAuth(string role = "User", string status = "Active")
    {
        return new FakeAuthProvider
        {
            User = new UserInfo(
                "user-1", "user@example.com", role, status,
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), "Test", 10)
        };
    }

    private static SettingsModel CreateSettingsModel(
        FakeBillingProvider billing,
        FakeAuthProvider auth,
        FakeMembershipClient membership,
        TelegramLoginInput? input = null,
        bool telegramEnabled = true)
    {
        var configValues = new Dictionary<string, string?>();
        if (telegramEnabled)
        {
            configValues["Telegram:BotToken"] = BotToken;
            configValues["Telegram:BotUsername"] = BotUsername;
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();
        var verifier = new TelegramLoginVerifier(Options.Create(new TelegramAuthOptions
        {
            BotToken = telegramEnabled ? BotToken : "",
            BotUsername = telegramEnabled ? BotUsername : ""
        }));
        var role = auth.User?.Role ?? "User";
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, "user-1"),
                    new Claim(ClaimTypes.Email, "user@example.com"),
                    new Claim(ClaimTypes.Role, role)
                ], "Test"))
        };
        return new SettingsModel(
            auth,
            NullStringLocalizer<SharedResource>.Instance,
            NullLogger<SettingsModel>.Instance,
            config,
            verifier,
            billing,
            membership)
        {
            PageContext = new PageContext { HttpContext = httpContext },
            TelegramInput = input ?? new TelegramLoginInput()
        };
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
            id, "Test", "User", "test_user", "",
            authUnix.ToString(System.Globalization.CultureInfo.InvariantCulture), hash);
    }

    private sealed class FakeAuthProvider : AuthProvider
    {
        public FakeAuthProvider() : base(null!) { }

        public UserInfo? User { get; set; }
        public List<LinkedExternalProviderInfo> Links { get; } = [];
        public Func<string, string, string, Task>? OnLink { get; set; }
        public int LinkCalls { get; private set; }
        public (string UserId, string Provider, string ProviderSub)? LastLink { get; private set; }

        public override Task<UserInfo?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(User);

        public override Task<IReadOnlyList<LinkedExternalProviderInfo>> ListExternalProvidersAsync(
            string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<LinkedExternalProviderInfo>>(Links.ToList());

        public override Task LinkExternalProviderAsync(
            string userId, string provider, string providerSub, CancellationToken cancellationToken = default)
        {
            LinkCalls++;
            LastLink = (userId, provider, providerSub);
            if (OnLink is not null)
                return OnLink(userId, provider, providerSub);
            Links.Add(new LinkedExternalProviderInfo(provider, providerSub, DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBillingProvider : BillingProvider
    {
        public FakeBillingProvider() : base(null!) { }

        public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);
        public bool HasBonus { get; set; }
        public List<(string UserId, decimal AmountUsd)> GrantCalls { get; } = [];
        public Func<(string UserId, decimal AmountUsd), GrantTelegramChannelBonusResult>? OnGrant { get; set; }

        public override Task<string?> GetPlatformSettingAsync(
            string key, CancellationToken cancellationToken = default)
            => Task.FromResult(Settings.TryGetValue(key, out var value) ? value : null);

        public override Task<TelegramChannelBonusStatusInfo> GetTelegramChannelBonusStatusAsync(
            string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(new TelegramChannelBonusStatusInfo(
                HasBonus,
                HasBonus ? 0.40m : 0m,
                HasBonus ? DateTimeOffset.UtcNow : null));

        public override Task<GrantTelegramChannelBonusResult> GrantTelegramChannelBonusAsync(
            string userId, decimal amountUsd, CancellationToken cancellationToken = default)
        {
            GrantCalls.Add((userId, amountUsd));
            if (OnGrant is not null)
                return Task.FromResult(OnGrant((userId, amountUsd)));

            if (HasBonus)
                return Task.FromResult(new GrantTelegramChannelBonusResult(false, "ledger-1", null));

            HasBonus = true;
            return Task.FromResult(new GrantTelegramChannelBonusResult(true, "ledger-1", null));
        }
    }

    private sealed class FakeMembershipClient : ITelegramChannelMembershipClient
    {
        public bool IsConfigured { get; set; } = true;
        public int Calls { get; private set; }
        public string? LastChatId { get; private set; }
        public string? LastUserId { get; private set; }
        public Func<string, string, TelegramChannelMemberCheckResult> Handler { get; set; } =
            (_, _) => TelegramChannelMemberCheckResult.Success(true);

        public Task<TelegramChannelMemberCheckResult> CheckAsync(
            string chatId, string userId, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastChatId = chatId;
            LastUserId = userId;
            return Task.FromResult(Handler(chatId, userId));
        }
    }
}
