namespace OpenRussiaRouter.WebApp.Services.Billing;

/// <summary>Well-known keys for the admin-editable <c>billing.platform_settings</c> store.</summary>
public static class PlatformSettingKeys
{
    /// <summary>User-facing API base URL (no trailing slash, e.g. https://api.example.com) shown in the Setup guide.</summary>
    public const string PublicApiBaseUrl = "public_api_base_url";

    /// <summary>Whether the start balance promotion ($1 after email verification) is enabled.</summary>
    public const string PromotionsStartBalanceEnabled = "promotions.start_balance.enabled";

    /// <summary>Amount in USD for the start balance promotion.</summary>
    public const string PromotionsStartBalanceAmountUsd = "promotions.start_balance.amount_usd";

    /// <summary>Whether the first top-up bonus promotion is enabled.</summary>
    public const string PromotionsFirstTopUpEnabled = "promotions.first_top_up.enabled";

    /// <summary>Percentage bonus for the first top-up promotion.</summary>
    public const string PromotionsFirstTopUpPercent = "promotions.first_top_up.percent";

    /// <summary>Whether the Telegram channel subscription bonus is enabled.</summary>
    public const string PromotionsTelegramChannelEnabled = "promotions.telegram_channel.enabled";

    /// <summary>Amount in USD for the Telegram channel subscription bonus.</summary>
    public const string PromotionsTelegramChannelAmountUsd = "promotions.telegram_channel.amount_usd";

    /// <summary>Public t.me/telegram.me link to the Telegram channel.</summary>
    public const string PromotionsTelegramChannelUrl = "promotions.telegram_channel.url";

    /// <summary>Telegram channel chat id (@username or numeric id) checked by the bot.</summary>
    public const string PromotionsTelegramChannelChatId = "promotions.telegram_channel.chat_id";

    /// <summary>Whether the Telegram channel bonus block is shown to administrators only.</summary>
    public const string PromotionsTelegramChannelAdminOnly = "promotions.telegram_channel.admin_only";
}
