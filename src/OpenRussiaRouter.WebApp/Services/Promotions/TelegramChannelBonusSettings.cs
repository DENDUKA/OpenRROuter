using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenRussiaRouter.WebApp.Services.Promotions;

/// <summary>
/// Telegram channel bonus promotion settings stored in <c>billing.platform_settings</c>.
/// Defaults mirror the admin form: disabled, $0.40, administrator-only.
/// </summary>
public sealed record TelegramChannelBonusSettings(
    bool Enabled,
    decimal AmountUsd,
    string Url,
    string ChatId,
    bool AdminOnly)
{
    public const decimal DefaultAmountUsd = 0.40m;
    public const decimal MinAmountUsd = 0.01m;
    public const decimal MaxAmountUsd = 100m;

    public static TelegramChannelBonusSettings Disabled { get; } =
        new(false, DefaultAmountUsd, string.Empty, string.Empty, true);

    /// <summary>The channel is configured when both its public URL and chat id are present.</summary>
    public bool IsChannelConfigured =>
        !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(ChatId);
}

/// <summary>
/// Validation shared by the Admin → Promotions form and the settings page. Rules match the
/// tg_bot endpoint contract: channel URL is a t.me/telegram.me link, chat id is an @username
/// (5–32 chars) or a numeric Telegram chat id.
/// </summary>
public static partial class TelegramChannelBonusSettingsRules
{
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    public static bool TryNormalizeChannelUrl(string? raw, out string normalized)
    {
        normalized = string.Empty;
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0)
            return true;

        if (value.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("telegram.me/", StringComparison.OrdinalIgnoreCase))
        {
            value = "https://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host is not ("t.me" or "telegram.me" or "www.t.me" or "www.telegram.me"))
            return false;

        if (string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')))
            return false;

        normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    public static bool TryNormalizeChatId(string? raw, out string normalized)
    {
        normalized = string.Empty;
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0)
            return true;

        if (!ChatIdPattern().IsMatch(value))
            return false;

        if (!value.StartsWith('@'))
        {
            if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var numeric) ||
                numeric == 0 ||
                Math.Abs(numeric) > MaxSafeInteger)
            {
                return false;
            }
        }

        normalized = value;
        return true;
    }

    public static bool TryNormalize(
        bool enabled,
        decimal amountUsd,
        string? url,
        string? chatId,
        bool adminOnly,
        out TelegramChannelBonusSettings settings,
        out string? error)
    {
        settings = TelegramChannelBonusSettings.Disabled;
        error = null;

        if (amountUsd < TelegramChannelBonusSettings.MinAmountUsd ||
            amountUsd > TelegramChannelBonusSettings.MaxAmountUsd)
        {
            error = "Telegram channel bonus amount must be between $0.01 and $100.";
            return false;
        }

        if (!TryNormalizeChannelUrl(url, out var normalizedUrl))
        {
            error = "Telegram channel URL must be a t.me or telegram.me link.";
            return false;
        }

        if (!TryNormalizeChatId(chatId, out var normalizedChatId))
        {
            error = "Telegram channel ID must be an @username or a numeric id.";
            return false;
        }

        if (enabled && normalizedUrl.Length == 0)
        {
            error = "Telegram channel URL is required when the Telegram channel bonus is enabled.";
            return false;
        }

        if (enabled && normalizedChatId.Length == 0)
        {
            error = "Telegram channel ID is required when the Telegram channel bonus is enabled.";
            return false;
        }

        settings = new TelegramChannelBonusSettings(enabled, amountUsd, normalizedUrl, normalizedChatId, adminOnly);
        return true;
    }

    [GeneratedRegex(@"^(-?[1-9][0-9]{0,15}|@[A-Za-z][A-Za-z0-9_]{4,31})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ChatIdPattern();
}
