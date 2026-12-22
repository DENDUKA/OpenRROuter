using OpenRussiaRouter.BuildingBlocks.Money;
using OpenRussiaRouter.BuildingBlocks.Usage;

namespace OpenRussiaRouter.Contracts.Billing;

public sealed record BalanceCheckResult(
    bool Allowed,
    string ModelId,
    string RouterModelId,
    string? PriceVersion,
    MoneyAmount CurrentBalance,
    string? ErrorCode,
    bool SupportsReasoning = false,
    IReadOnlyList<string>? AllowedReasoningEfforts = null,
    string? DefaultReasoningEffort = null,
    MoneyAmount? InputPricePerMillion = null,
    MoneyAmount? OutputPricePerMillion = null);

public sealed record PublicModel(
    string Id,
    string DisplayName,
    bool Enabled,
    bool SupportsReasoning = false,
    IReadOnlyList<string>? AllowedReasoningEfforts = null,
    string? DefaultReasoningEffort = null,
    bool IsFlagship = false);

public sealed record UsageEvent(
    string RequestId,
    string UserId,
    string ApiKeyId,
    string ApiKeyPrefix,
    string ModelId,
    string RouterNodeId,
    TokenUsage Usage,
    string Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string? ProviderName = null,
    string? ProviderAccount = null,
    string? Endpoint = null,
    bool? Stream = null);

public sealed record GrantStartBalanceResult(bool Granted, string? LedgerEntryId, string? ErrorCode);

public sealed record GrantTelegramChannelBonusResult(bool Granted, string? LedgerEntryId, string? ErrorCode);

public sealed record TelegramChannelBonusStatus(
    bool HasBonus,
    string? LedgerEntryId,
    decimal AmountUsd,
    DateTimeOffset? GrantedAtUtc);

public sealed record PromotionSettings(
    bool StartBalanceEnabled,
    decimal StartBalanceAmountUsd,
    bool FirstTopUpEnabled,
    decimal FirstTopUpPercent);

public sealed record GrantFirstTopUpBonusResult(bool Granted, string? LedgerEntryId, string? ErrorCode);

public sealed record DailyModelUsageStat(
    string ModelId,
    long TotalTokens,
    MoneyAmount Cost,
    long Requests);

public sealed record DailyUserUsageStat(
    string UserId,
    long TotalTokens,
    MoneyAmount Cost,
    IReadOnlyList<DailyModelUsageStat> ModelUsages,
    bool HasPaidTopup = false,
    MoneyAmount? Balance = null);

public sealed record DailyNewUserStat(
    string UserId,
    MoneyAmount Balance,
    bool HasPaidTopup);

public sealed record DailyStatsResult(
    int TopupsCount,
    decimal TotalRub,
    decimal TotalUsd,
    int ActiveApiUsers,
    IReadOnlyList<DailyUserUsageStat> UserUsages,
    IReadOnlyList<DailyNewUserStat>? NewUsers = null)
{
    public void Deconstruct(out int topupsCount, out decimal totalRub, out decimal totalUsd, out int activeApiUsers)
    {
        topupsCount = TopupsCount;
        totalRub = TotalRub;
        totalUsd = TotalUsd;
        activeApiUsers = ActiveApiUsers;
    }
}

