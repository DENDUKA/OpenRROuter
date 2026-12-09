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
    DateTimeOffset? LastUsedAtUtc,
    IReadOnlyList<SubscriptionModelLine> Models,
    decimal? ConsumedCostUsd,
    decimal? OpenRouterCostUsd,
    SubscriptionForecast Forecast)
{
    /// <summary>Все токены, израсходованные из подписки нашими ключами (включая неуспешные запросы).</summary>
    public long ConsumedTotalTokens =>
        ConsumedInput + ConsumedOutput + ConsumedCacheRead + ConsumedCacheCreation + ConsumedReasoning;

    /// <summary>Токены, за которые клиентам реально выставлен счёт (только success).</summary>
    public long BilledTotalTokens =>
        BilledInput + BilledOutput + BilledCacheRead + BilledCacheCreation + BilledReasoning;

    /// <summary>Процент израсходованного окна; null — адаптер квоты не отдал остаток.</summary>
    public decimal? UsedPercent => RemainingPercent is { } remaining ? 100m - remaining : null;

    /// <summary>
    /// Насколько справочная цена OpenRouter дороже нашей при том же расходе.
    /// null — нет одной из сумм. Отрицательное значение означает, что наши цены выше.
    /// </summary>
    public decimal? OpenRouterPremiumUsd =>
        ConsumedCostUsd is { } ours && OpenRouterCostUsd is { } theirs ? theirs - ours : null;
}

/// <summary>
/// Прогноз «сколько подписка отдаст за оплаченный период, если использовать её полностью».
///
/// <para>
/// Главное отличие от прежней версии: <see cref="ProjectedTotalTokens"/> — это ёмкость
/// <b>оплаченного периода</b> (месяца), а не одного окна квоты (недели). Подписка месячная,
/// окно недельное, поэтому за месяц окон ~4.35 и прежний прогноз занижал результат
/// ровно во столько раз, давая ложный вердикт «подписка не окупается».
/// </para>
///
/// <see cref="WindowConsumedTokens"/> остаётся расходом за окно — это входные данные оценки,
/// их нельзя показывать как результат.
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
    string? Note,
    TimeSpan? WindowLength,
    TimeSpan? PeriodLength,
    decimal? WindowsPerPeriod,
    decimal? ProjectedWindowTokens,
    decimal? ProjectedWindowCostUsd,
    decimal? ProjectedWindowOpenRouterCostUsd)
{
    /// <summary>
    /// Сколько денег прогноз обещает сверх уже потраченного — «остаток ёмкости периода в деньгах».
    /// null, если прогноз или стоимость не построены.
    /// </summary>
    public decimal? RemainingValueUsd =>
        ProjectedTotalCostUsd is { } total && WindowConsumedCostUsd is { } spent
            ? total - spent
            : null;

    /// <summary>Прогноз окупает месячную цену подписки?</summary>
    public bool? PaysForSubscription(decimal monthlyPriceUsd) =>
        ProjectedTotalCostUsd is { } total && monthlyPriceUsd > 0
            ? total >= monthlyPriceUsd
            : null;

    /// <summary>
    /// Во сколько раз цена подписки больше, чем прогноз отдаёт денег.
    /// null, если прогноз не построен или подписка бесплатная.
    /// </summary>
    public decimal? RatioToPrice(decimal monthlyPriceUsd) =>
        ProjectedTotalCostUsd is { } total && monthlyPriceUsd > 0 && total > 0
            ? monthlyPriceUsd / total
            : null;
}

/// <summary>
/// Расход и стоимость одной модели внутри подписки.
/// Reasoning входит в output (подмножество), поэтому отдельной ставки у него нет.
/// </summary>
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
    decimal? InputPricePerMillionUsd,
    decimal? OutputPricePerMillionUsd,
    decimal? CachePricePerMillionUsd,
    decimal? CostUsd,
    decimal? OpenRouterCostUsd,
    decimal? OpenRouterInputPricePerMillionUsd = null,
    decimal? OpenRouterOutputPricePerMillionUsd = null,
    decimal? OpenRouterCachePricePerMillionUsd = null)
{
    public long ConsumedTotalTokens =>
        ConsumedInput + ConsumedOutput + ConsumedCacheRead + ConsumedCacheCreation + ConsumedReasoning;
}
