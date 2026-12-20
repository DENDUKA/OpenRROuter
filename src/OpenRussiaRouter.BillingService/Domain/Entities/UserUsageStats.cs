using OpenRussiaRouter.BuildingBlocks.Money;

namespace OpenRussiaRouter.BillingService.Domain.Entities;

/// <summary>
/// Личная статистика пользователя, агрегированная по <c>billing.usage_records</c>:
/// сводка и разбивка по моделям за выбранный период + дневные бакеты heatmap
/// (UTC) с разбивкой по моделям внутри каждого дня. Инвариант токенов — как в
/// <see cref="OpenRussiaRouter.BuildingBlocks.Usage.TokenUsage"/>: input уже включает
/// cache, поэтому total = input + output, кэш повторно не прибавляется.
/// </summary>
public sealed record UserUsageStats(
    long TotalRequests,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalCacheTokens,
    MoneyAmount TotalCost,
    IReadOnlyList<ActivityModelSummary> Models,
    IReadOnlyList<DailyTokenUsageBucket> DailyBuckets);

public sealed record DailyTokenUsageBucket(
    DateOnly Date,
    long Requests,
    long InputTokens,
    long OutputTokens,
    long CacheTokens,
    MoneyAmount Cost,
    IReadOnlyList<DailyModelUsage> Models);

public sealed record DailyModelUsage(
    string ModelId,
    long Requests,
    long InputTokens,
    long OutputTokens,
    long CacheTokens,
    MoneyAmount Cost);
