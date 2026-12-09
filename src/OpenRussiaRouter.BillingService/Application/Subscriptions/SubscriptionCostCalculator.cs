using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BuildingBlocks.Money;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Стоимость расхода одной модели по двум наборам цен: нашим (billing.model_prices) и
/// справочным OpenRouter.
///
/// Почему не <c>UsageCostCalculator</c> из BuildingBlocks: у него инвариант
/// «<c>Input</c> включает <c>Cache</c>» (кэш — подмножество промпта), поэтому он биллит
/// <c>Input - Cache</c>. Данные ноды OmniRoute этому не подчиняются: на реальной подписке
/// MiniMax <c>cache_read</c> (86.1M) на порядок больше <c>input</c> (4.2M), то есть кэш
/// приходит отдельным счётчиком и в input не входит. Применение того калькулятора дало бы
/// <c>Math.Max(0, Input - Cache) = 0</c> и занизило стоимость до нуля.
///
/// Поэтому здесь каждая компонента считается по своей ставке независимо.
///
/// <c>reasoning</c> отдельной ставки не имеет: на данных ноды он всегда меньше
/// <c>output</c> (149.7K против 516.7K суммарно) — это подмножество output, как у OpenAI.
/// Считать его отдельно значило бы посчитать дважды.
///
/// <c>cache_creation</c> у MiniMax всегда 0, но у Anthropic-подобных провайдеров он
/// ненулевой и биллится по cache-ставке — она же используется для cache_read.
///
/// Возвращает <c>null</c> для набора цен, если в каталоге нет ни одной ставки: тогда UI
/// показывает «—», а не вводящий в заблуждение ноль.
/// </summary>
public static class SubscriptionCostCalculator
{
    private const decimal TokensPerMillion = 1_000_000m;

    public static SubscriptionCost Calculate(
        long input,
        long output,
        long cacheRead,
        long cacheCreation,
        decimal? inputPrice,
        decimal? outputPrice,
        decimal? cachePrice,
        decimal? openRouterInputPrice,
        decimal? openRouterOutputPrice,
        decimal? openRouterCachePrice) =>
        new(
            Cost(input, output, cacheRead, cacheCreation, inputPrice, outputPrice, cachePrice),
            Cost(input, output, cacheRead, cacheCreation,
                openRouterInputPrice, openRouterOutputPrice, openRouterCachePrice),
            inputPrice,
            outputPrice,
            cachePrice,
            openRouterInputPrice,
            openRouterOutputPrice,
            openRouterCachePrice);

    private static decimal? Cost(
        long input,
        long output,
        long cacheRead,
        long cacheCreation,
        decimal? inputPrice,
        decimal? outputPrice,
        decimal? cachePrice)
    {
        if (inputPrice is null && outputPrice is null && cachePrice is null)
            return null;

        var inputCost = input / TokensPerMillion * (inputPrice ?? 0m);
        var outputCost = output / TokensPerMillion * (outputPrice ?? 0m);
        var cacheCost = (cacheRead + cacheCreation) / TokensPerMillion * (cachePrice ?? 0m);

        return MoneyRounding.Round(inputCost + outputCost + cacheCost);
    }
}
