using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OpenRussiaRouter.WebApp.Services;
using OpenRussiaRouter.WebApp.Services.Billing;
using OpenRussiaRouter.WebApp.Services.Promotions;
using AdminIndexModel = OpenRussiaRouter.WebApp.Pages.Admin.IndexModel;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramChannelBonusSettingsTests
{
    [Theory]
    [InlineData("https://t.me/rawrter_channel", "https://t.me/rawrter_channel")]
    [InlineData("http://t.me/rawrter_channel", "")]
    [InlineData("t.me/rawrter_channel", "https://t.me/rawrter_channel")]
    [InlineData("https://telegram.me/rawrter_channel", "https://telegram.me/rawrter_channel")]
    [InlineData("https://t.me/rawrter_channel?utm=1", "https://t.me/rawrter_channel")]
    [InlineData("https://example.com/rawrter_channel", "")]
    [InlineData("https://t.me/", "")]
    [InlineData("javascript:alert(1)", "")]
    public void ChannelUrl_IsValidatedAndNormalized(string raw, string expected)
    {
        var ok = TelegramChannelBonusSettingsRules.TryNormalizeChannelUrl(raw, out var normalized);

        ok.Should().Be(expected.Length > 0);
        normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData("@rawrter_channel", "@rawrter_channel")]
    [InlineData("-1001234567890", "-1001234567890")]
    [InlineData("123456789", "123456789")]
    [InlineData("rawrter_channel", "")]
    [InlineData("@abc", "")]
    [InlineData("0", "")]
    [InlineData("-0", "")]
    [InlineData("+12345", "")]
    [InlineData("99999999999999999", "")]
    public void ChannelChatId_IsValidated(string raw, string expected)
    {
        var ok = TelegramChannelBonusSettingsRules.TryNormalizeChatId(raw, out var normalized);

        ok.Should().Be(expected.Length > 0);
        normalized.Should().Be(expected);
    }

    [Fact]
    public async Task AdminPromotions_LoadsTelegramChannelDefaults()
    {
        var billing = new FakeBillingProvider();
        var model = CreateAdminModel(billing);

        await model.OnGetAsync();

        model.TelegramChannelEnabled.Should().BeFalse();
        model.TelegramChannelAmountUsd.Should().Be(0.40m);
        model.TelegramChannelUrl.Should().BeEmpty();
        model.TelegramChannelChatId.Should().BeEmpty();
        model.TelegramChannelAdminOnly.Should().BeTrue();
        model.StartBalanceAmountUsd.Should().Be(1.00m);
        model.FirstTopUpPercent.Should().Be(20.00m);
    }

    [Fact]
    public async Task AdminPromotions_LoadsExistingTelegramChannelSettings()
    {
        var billing = new FakeBillingProvider();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled] = "True";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAmountUsd] = "0.75";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl] = "https://t.me/rawrter_channel";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId] = "@rawrter_channel";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAdminOnly] = "False";
        var model = CreateAdminModel(billing);

        await model.OnGetAsync();

        model.TelegramChannelEnabled.Should().BeTrue();
        model.TelegramChannelAmountUsd.Should().Be(0.75m);
        model.TelegramChannelUrl.Should().Be("https://t.me/rawrter_channel");
        model.TelegramChannelChatId.Should().Be("@rawrter_channel");
        model.TelegramChannelAdminOnly.Should().BeFalse();
    }

    [Fact]
    public async Task AdminPromotions_SaveStoresTelegramChannelKeysAndKeepsExistingPromos()
    {
        var billing = new FakeBillingProvider();
        var model = CreateAdminModel(billing);
        model.StartBalanceEnabled = true;
        model.StartBalanceAmountUsd = 2.50m;
        model.FirstTopUpEnabled = true;
        model.FirstTopUpPercent = 15.00m;
        model.TelegramChannelEnabled = true;
        model.TelegramChannelAmountUsd = 0.50m;
        model.TelegramChannelUrl = "t.me/rawrter_channel";
        model.TelegramChannelChatId = "@rawrter_channel";
        model.TelegramChannelAdminOnly = false;

        var result = await model.OnPostSavePromoAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().BeNull();
        model.SaveMessage.Should().Be("Promotion settings saved.");
        billing.Settings[PlatformSettingKeys.PromotionsStartBalanceEnabled].Should().Be("True");
        billing.Settings[PlatformSettingKeys.PromotionsStartBalanceAmountUsd].Should().Be("2.50");
        billing.Settings[PlatformSettingKeys.PromotionsFirstTopUpEnabled].Should().Be("True");
        billing.Settings[PlatformSettingKeys.PromotionsFirstTopUpPercent].Should().Be("15.00");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled].Should().Be("True");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAmountUsd].Should().Be("0.50");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl].Should().Be("https://t.me/rawrter_channel");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId].Should().Be("@rawrter_channel");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelAdminOnly].Should().Be("False");
        model.TelegramChannelUrl.Should().Be("https://t.me/rawrter_channel");
    }

    [Fact]
    public async Task AdminPromotions_TelegramChannelDisabled_AllowsEmptyChannelAndSaves()
    {
        var billing = new FakeBillingProvider();
        var model = CreateAdminModel(billing);
        model.StartBalanceAmountUsd = 1.00m;
        model.FirstTopUpPercent = 20.00m;
        model.TelegramChannelEnabled = false;
        model.TelegramChannelAmountUsd = 0.40m;
        model.TelegramChannelUrl = "";
        model.TelegramChannelChatId = "";
        model.TelegramChannelAdminOnly = true;

        var result = await model.OnPostSavePromoAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().BeNull();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled].Should().Be("False");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl].Should().BeEmpty();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId].Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "@rawrter_channel")]
    [InlineData("https://t.me/rawrter_channel", "")]
    public async Task AdminPromotions_EnabledWithoutChannelFields_IsRejectedAndStoredValuesStayIntact(
        string url, string chatId)
    {
        var billing = new FakeBillingProvider();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled] = "False";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl] = "https://t.me/old_channel";
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId] = "@old_channel";
        var model = CreateAdminModel(billing);
        model.StartBalanceAmountUsd = 1.00m;
        model.FirstTopUpPercent = 20.00m;
        model.TelegramChannelEnabled = true;
        model.TelegramChannelAmountUsd = 0.40m;
        model.TelegramChannelUrl = url;
        model.TelegramChannelChatId = chatId;
        model.TelegramChannelAdminOnly = true;

        var result = await model.OnPostSavePromoAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Contain("required");
        model.SaveMessage.Should().BeNull();
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelEnabled].Should().Be("False");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelUrl].Should().Be("https://t.me/old_channel");
        billing.Settings[PlatformSettingKeys.PromotionsTelegramChannelChatId].Should().Be("@old_channel");
        model.TelegramChannelUrl.Should().Be("https://t.me/old_channel");
        model.TelegramChannelChatId.Should().Be("@old_channel");
    }

    [Theory]
    [InlineData(true, 0.50, "https://example.com/channel", "@rawrter_channel", "URL")]
    [InlineData(true, 0.50, "https://t.me/rawrter_channel", "rawrter_channel", "ID")]
    [InlineData(false, 0.50, "https://example.com/channel", "@rawrter_channel", "URL")]
    [InlineData(true, 0.0, "https://t.me/rawrter_channel", "@rawrter_channel", "amount")]
    [InlineData(true, 100.01, "https://t.me/rawrter_channel", "@rawrter_channel", "amount")]
    public async Task AdminPromotions_InvalidTelegramChannelFields_AreRejected(
        bool enabled, double amount, string url, string chatId, string expectedErrorPart)
    {
        var billing = new FakeBillingProvider();
        var model = CreateAdminModel(billing);
        model.StartBalanceAmountUsd = 1.00m;
        model.FirstTopUpPercent = 20.00m;
        model.TelegramChannelEnabled = enabled;
        model.TelegramChannelAmountUsd = (decimal)amount;
        model.TelegramChannelUrl = url;
        model.TelegramChannelChatId = chatId;
        model.TelegramChannelAdminOnly = true;

        var result = await model.OnPostSavePromoAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Contain(expectedErrorPart);
        model.SaveMessage.Should().BeNull();
        billing.Settings.Should().NotContainKey(PlatformSettingKeys.PromotionsTelegramChannelEnabled);
    }

    [Fact]
    public async Task AdminPromotions_ExistingStartBalanceAndFirstTopUpValidation_StillWorks()
    {
        var billing = new FakeBillingProvider();
        var model = CreateAdminModel(billing);
        model.StartBalanceAmountUsd = 0m;
        model.FirstTopUpPercent = 20.00m;

        var result = await model.OnPostSavePromoAsync();

        result.Should().BeOfType<PageResult>();
        model.ErrorMessage.Should().Contain("Start balance amount");
        billing.Settings.Should().BeEmpty();
    }

    private static AdminIndexModel CreateAdminModel(FakeBillingProvider billing)
    {
        var configuration = new ConfigurationBuilder().Build();
        var resolver = new ApiBaseUrlResolver(
            configuration, billing, new MemoryCache(new MemoryCacheOptions()),
            NullLogger<ApiBaseUrlResolver>.Instance);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, "admin-1"),
                    new Claim(ClaimTypes.Role, "Admin")
                ], "Test"))
        };
        return new AdminIndexModel(billing, resolver, NullLogger<AdminIndexModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = httpContext }
        };
    }

    private sealed class FakeBillingProvider : BillingProvider
    {
        public FakeBillingProvider() : base(null!) { }

        public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);

        public override Task<string?> GetPlatformSettingAsync(
            string key, CancellationToken cancellationToken = default)
            => Task.FromResult(Settings.TryGetValue(key, out var value) ? value : null);

        public override Task SetPlatformSettingAsync(
            string key, string value, CancellationToken cancellationToken = default)
        {
            Settings[key] = value;
            return Task.CompletedTask;
        }
    }
}
