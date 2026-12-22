namespace OpenRussiaRouter.WebApp.Services.Auth;

/// <summary>
/// Telegram Login Widget configuration. Both values are required to enable the widget and its
/// endpoints; when either is empty the feature stays completely off.
/// </summary>
public sealed class TelegramAuthOptions
{
    public const string SectionName = "Telegram";

    public string BotToken { get; set; } = "";

    public string BotUsername { get; set; } = "";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BotToken) && !string.IsNullOrWhiteSpace(BotUsername);
}
