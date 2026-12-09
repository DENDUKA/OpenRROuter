namespace OpenRussiaRouter.WebApp.Services.Billing;

/// <summary>
/// View-модель подписки для /admin/subscriptions: фактически израсходованные токены
/// (только ключи ORR), остаток окна квоты и оценка полной ёмкости в токенах.
/// </summary>
public sealed record SubscriptionInfo(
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
    DateTimeOffset? LastUsedAtUtc)
{
    /// <summary>Все токены, израсходованные из подписки нашими ключами (включая неуспешные запросы).</summary>
    public long ConsumedTotalTokens =>
        ConsumedInput + ConsumedOutput + ConsumedCacheRead + ConsumedCacheCreation + ConsumedReasoning;

    /// <summary>Токены, за которые клиентам реально выставлен счёт (только success).</summary>
    public long BilledTotalTokens =>
        BilledInput + BilledOutput + BilledCacheRead + BilledCacheCreation + BilledReasoning;

    /// <summary>Процент израсходованного окна; null — адаптер квоты не отдал остаток.</summary>
    public decimal? UsedPercent => RemainingPercent is { } remaining ? 100m - remaining : null;
}
