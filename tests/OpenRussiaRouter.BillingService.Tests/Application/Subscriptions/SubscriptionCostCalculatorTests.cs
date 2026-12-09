using FluentAssertions;
using OpenRussiaRouter.BillingService.Application.Subscriptions;

namespace OpenRussiaRouter.BillingService.Tests.Application.Subscriptions;

/// <summary>
/// Формула стоимости — деньги, поэтому проверяется по краям: отдельные ставки,
/// независимость от инварианта «input включает cache» у UsageCostCalculator
/// и различие «нет цены» / «цена ноль».
/// </summary>
public class SubscriptionCostCalculatorTests
{
    [Fact]
    public void Calculate_ChargesEachComponentAtItsOwnRate()
    {
        // 2M input по $0.5, 1M output по $2, 3M cache по $0.1 → 1 + 2 + 0.3 = 3.3
        var cost = SubscriptionCostCalculator.Calculate(
            input: 2_000_000,
            output: 1_000_000,
            cacheRead: 3_000_000,
            cacheCreation: 0,
            inputPrice: 0.5m,
            outputPrice: 2m,
            cachePrice: 0.1m,
            openRouterInputPrice: null,
            openRouterOutputPrice: null,
            openRouterCachePrice: null);

        cost.CostUsd.Should().Be(3.3m);
        cost.OpenRouterCostUsd.Should().BeNull("OpenRouter prices were not supplied");
    }

    [Fact]
    public void Calculate_DoesNotSubtractCacheFromInput()
    {
        // Ключевой случай: cache_read больше input. UsageCostCalculator из BuildingBlocks
        // считает billableInput = Input - Cache и дал бы 0. Здесь cache — отдельный счётчик.
        var cost = SubscriptionCostCalculator.Calculate(
            input: 1_000_000,
            output: 0,
            cacheRead: 50_000_000,
            cacheCreation: 0,
            inputPrice: 1m,
            outputPrice: 1m,
            cachePrice: 0.01m,
            openRouterInputPrice: null,
            openRouterOutputPrice: null,
            openRouterCachePrice: null);

        // 1M * $1 + 50M * $0.01 = 1 + 0.5 = 1.5, а не max(0, 1M - 50M) * $1 = 0
        cost.CostUsd.Should().Be(1.5m);
    }

    [Fact]
    public void Calculate_NullWhenCatalogHasNoPriceAtAll()
    {
        var cost = SubscriptionCostCalculator.Calculate(
            1000, 1000, 0, 0, null, null, null, null, null, null);

        cost.CostUsd.Should().BeNull("no price in the catalog is not the same as a zero price");
        cost.OpenRouterCostUsd.Should().BeNull();
    }

    [Fact]
    public void Calculate_ZeroPriceIsACostOfZeroNotNull()
    {
        var cost = SubscriptionCostCalculator.Calculate(
            1_000_000, 1_000_000, 0, 0, 0m, 0m, 0m, null, null, null);

        cost.CostUsd.Should().Be(0m, "an explicit zero price is a known cost");
        cost.OpenRouterCostUsd.Should().BeNull();
    }

    [Fact]
    public void Calculate_CountsCacheCreationAtCacheRate()
    {
        var cost = SubscriptionCostCalculator.Calculate(
            input: 0, output: 0, cacheRead: 0, cacheCreation: 2_000_000,
            inputPrice: 1m, outputPrice: 1m, cachePrice: 0.5m,
            openRouterInputPrice: null, openRouterOutputPrice: null, openRouterCachePrice: null);

        cost.CostUsd.Should().Be(1m, "cache_creation is billed at the cache rate");
    }

    [Fact]
    public void Calculate_ComputesBothPriceSetsIndependently()
    {
        var cost = SubscriptionCostCalculator.Calculate(
            input: 1_000_000, output: 0, cacheRead: 0, cacheCreation: 0,
            inputPrice: 0.48m, outputPrice: 1.86m, cachePrice: 0.03m,
            openRouterInputPrice: 0.80m, openRouterOutputPrice: 3.10m, openRouterCachePrice: 0.05m);

        cost.CostUsd.Should().Be(0.48m);
        cost.OpenRouterCostUsd.Should().Be(0.80m);
        cost.InputPricePerMillionUsd.Should().Be(0.48m);
        cost.OpenRouterInputPricePerMillionUsd.Should().Be(0.80m);
    }

    [Fact]
    public void Calculate_RoundsToSixDecimals()
    {
        // 1 токен по $1/1M = 0.000001 — на границе точности numeric(18,6)
        var cost = SubscriptionCostCalculator.Calculate(
            1, 0, 0, 0, 1m, null, null, null, null, null);

        cost.CostUsd.Should().Be(0.000001m);
    }

    [Fact]
    public void Calculate_TreatsMissingRateAsZeroWithinAnExistingPriceSet()
    {
        // input-ставка есть, cache-ставки нет: набор цен существует, отсутствующая часть = 0.
        var cost = SubscriptionCostCalculator.Calculate(
            input: 1_000_000, output: 0, cacheRead: 1_000_000, cacheCreation: 0,
            inputPrice: 2m, outputPrice: null, cachePrice: null,
            openRouterInputPrice: null, openRouterOutputPrice: null, openRouterCachePrice: null);

        cost.CostUsd.Should().Be(2m);
    }
}
