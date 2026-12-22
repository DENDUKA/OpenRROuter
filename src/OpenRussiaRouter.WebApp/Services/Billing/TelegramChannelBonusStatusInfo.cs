namespace OpenRussiaRouter.WebApp.Services.Billing;

public sealed record TelegramChannelBonusStatusInfo(
    bool HasBonus,
    decimal AmountUsd,
    DateTimeOffset? GrantedAtUtc);
