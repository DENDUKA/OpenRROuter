namespace OpenRussiaRouter.WebApp.Services.Billing;

/// <summary>
/// Личная статистика пользователя для /workspace/stats. Токены идут по инварианту
/// TokenUsage: <see cref="TotalInputTokens"/> уже включает <see cref="TotalCacheTokens"/>,
/// а итог токенов = input + output (кэш повторно не прибавляется).
/// </summary>
public sealed record UserUsageStatsInfo(
    long TotalRequests,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalCacheTokens,
    decimal TotalCostUsd,
    IReadOnlyList<ActivityModelSummaryInfo> Models,
    IReadOnlyList<DailyTokenUsageBucketInfo> DailyBuckets);

public sealed record DailyTokenUsageBucketInfo(
    DateOnly Date,
    long Requests,
    long InputTokens,
    long OutputTokens,
    long CacheTokens,
    decimal CostUsd,
    IReadOnlyList<DailyModelUsageInfo> Models);

public sealed record DailyModelUsageInfo(
    string ModelId,
    long Requests,
    long InputTokens,
    long OutputTokens,
    long CacheTokens,
    decimal CostUsd);
