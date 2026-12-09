namespace OpenRussiaRouter.BillingService.Application.Services;

public sealed record SubscriptionUsageInput(
    long UsageHistoryId,
    string ConnectionId,
    string Provider,
    string Model,
    string? AccountLabel,
    string? ApiKeyId,
    string? ApiKeyName,
    long TokensInput,
    long TokensOutput,
    long TokensCacheRead,
    long TokensCacheCreation,
    long TokensReasoning,
    bool Success,
    string? Status,
    string UsageProvenance,
    DateTimeOffset TimestampUtc);

public sealed record QuotaSnapshotInput(
    string ConnectionId,
    string WindowKey,
    decimal RemainingPercent,
    DateTimeOffset? ResetAtUtc,
    DateTimeOffset CollectedAtUtc);

public sealed record IngestSubscriptionUsageResult(int Inserted, int Duplicates);

public sealed record UpsertSubscriptionInput(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds);

/// <summary>Сырые данные подписки; интерпретацию квоты делает фасад через адаптер.</summary>
public sealed record SubscriptionRawData(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds,
    string Provider,
    long ConsumedInput,
    long ConsumedOutput,
    long ConsumedCacheRead,
    long ConsumedCacheCreation,
    long ConsumedReasoning,
    long ConsumedRequests,
    long BilledInput,
    long BilledOutput,
    long BilledCacheRead,
    long BilledCacheCreation,
    long BilledReasoning,
    long BilledRequests,
    IReadOnlyList<QuotaSnapshotInput> Snapshots,
    DateTimeOffset? DataWatermarkUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record SubscriptionSummary(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds,
    string Provider,
    long ConsumedInput,
    long ConsumedOutput,
    long ConsumedCacheRead,
    long ConsumedCacheCreation,
    long ConsumedReasoning,
    long ConsumedRequests,
    long BilledInput,
    long BilledOutput,
    long BilledCacheRead,
    long BilledCacheCreation,
    long BilledReasoning,
    long BilledRequests,
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? CapacityNote,
    DateTimeOffset? DataWatermarkUtc,
    DateTimeOffset? LastUsedAtUtc);

public static class SubscriptionLimitKinds
{
    public const string Tokens = "tokens";
    public const string Credits = "credits";
    public const string UsdAllowance = "usd_allowance";
    public const string RateLimitWindow = "rate_limit_window";
    public const string Unmetered = "unmetered";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    { Tokens, Credits, UsdAllowance, RateLimitWindow, Unmetered };
}

public static class SubscriptionStatuses
{
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Disabled = "disabled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    { Active, Expired, Disabled };
}
