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

/// <summary>Стоимость одной модели в двух системах цен: нашей и справочной OpenRouter.</summary>
public sealed record SubscriptionCost(
    decimal? CostUsd,
    decimal? OpenRouterCostUsd,
    decimal? InputPricePerMillionUsd,
    decimal? OutputPricePerMillionUsd,
    decimal? CachePricePerMillionUsd,
    decimal? OpenRouterInputPricePerMillionUsd = null,
    decimal? OpenRouterOutputPricePerMillionUsd = null,
    decimal? OpenRouterCachePricePerMillionUsd = null);

/// <summary>Расход и стоимость одной модели внутри подписки.</summary>
public sealed record SubscriptionModelLine(
    string Provider,
    string Model,
    long ConsumedInput,
    long ConsumedOutput,
    long ConsumedCacheRead,
    long ConsumedCacheCreation,
    long ConsumedReasoning,
    long ConsumedRequests,
    long BilledRequests,
    SubscriptionCost Cost);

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
    DateTimeOffset? LastUsedAtUtc,
    IReadOnlyList<SubscriptionModelLine> Models);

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
    DateTimeOffset? LastUsedAtUtc,
    IReadOnlyList<SubscriptionModelLine> Models,
    SubscriptionForecast Forecast)
{
    /// <summary>Сумма наших цен по моделям; null, если ни у одной модели цены нет.</summary>
    public decimal? ConsumedCostUsd => SumOrNull(m => m.Cost.CostUsd);

    /// <summary>Сумма справочных цен OpenRouter; null, если цен OpenRouter нет ни у одной модели.</summary>
    public decimal? OpenRouterCostUsd => SumOrNull(m => m.Cost.OpenRouterCostUsd);

    private decimal? SumOrNull(Func<SubscriptionModelLine, decimal?> selector)
    {
        decimal total = 0;
        var any = false;
        foreach (var model in Models)
        {
            if (selector(model) is not { } value) continue;
            total += value;
            any = true;
        }

        return any ? OpenRussiaRouter.BuildingBlocks.Money.MoneyRounding.Round(total) : null;
    }
}

/// <summary>
/// Прогноз на полное использование окна: сколько токенов и денег подписка отдаст,
/// если израсходовать её целиком.
///
/// Считается по <b>текущему окну</b>, а не по всему накопленному расходу: процент
/// остатка относится именно к окну, и смешивать его с расходом за всё время нельзя —
/// после сброса окна такой прогноз завышался бы каждый раз.
///
/// <see cref="WindowConsumedTokens"/> — расход с начала окна, то есть тот же период,
/// к которому относится <see cref="RemainingPercent"/>.
/// </summary>
public sealed record SubscriptionForecast(
    DateTimeOffset? WindowStartUtc,
    DateTimeOffset? WindowEndUtc,
    long WindowConsumedTokens,
    decimal? WindowConsumedCostUsd,
    decimal? WindowConsumedOpenRouterCostUsd,
    decimal? RemainingPercent,
    decimal? ProjectedTotalTokens,
    decimal? ProjectedTotalCostUsd,
    decimal? ProjectedTotalOpenRouterCostUsd,
    bool IsReliable,
    string? Note)
{
    /// <summary>Прогноз не строится: нет окна или слишком мало израсходовано.</summary>
    public static SubscriptionForecast Unavailable(string note) =>
        new(null, null, 0, null, null, null, null, null, null, false, note);
}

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
