using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Domain.Entities;
using OpenRussiaRouter.BillingService.Infrastructure.Repository;
using OpenRussiaRouter.BuildingBlocks.Money;
using OpenRussiaRouter.BuildingBlocks.Usage;
using OpenRussiaRouter.Contracts.Billing;

namespace OpenRussiaRouter.BillingService.Tests.Application;

public sealed class UserUsageStatsTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = new(2026, 12, 19, 23, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day3 = new(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetUserUsageStats_SummaryAndHeatmapUseIndependentWindows()
    {
        var service = CreateService();
        await AddModelAsync(service, "router/model-a", new ModelTokenPrice(
            MoneyAmount.Usd(10), MoneyAmount.Usd(20), MoneyAmount.Usd(1)));
        await AddModelAsync(service, "router/model-b", new ModelTokenPrice(
            MoneyAmount.Usd(2), MoneyAmount.Usd(4), MoneyAmount.Usd(0.5m)));

        // user-1: Day1 (вне heatmap-окна), Day2 (model-a + model-b), Day3 (model-a).
        await RecordAsync(service, "req-1", "user-1", "router/model-a",
            new TokenUsage(1_000, 100, 200), Day1);
        await RecordAsync(service, "req-2a", "user-1", "router/model-a",
            new TokenUsage(1_000, 100, 200), Day2);
        await RecordAsync(service, "req-2b", "user-1", "router/model-b",
            new TokenUsage(500, 50, 100), Day2);
        await RecordAsync(service, "req-3", "user-1", "router/model-a",
            new TokenUsage(2_000, 200, 400), Day3);
        // Чужой пользователь не попадает в статистику user-1.
        await RecordAsync(service, "req-other", "user-2", "router/model-a",
            new TokenUsage(9_000, 900, 0), Day2);

        var summaryFrom = Day1.AddHours(-1);
        var summaryTo = Day3.AddHours(1);
        var heatmapFrom = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        var heatmapTo = Day3.AddHours(1);

        var stats = await service.GetUserUsageStatsAsync(
            "user-1", summaryFrom, summaryTo, heatmapFrom, heatmapTo);

        stats.TotalRequests.Should().Be(4);
        stats.TotalInputTokens.Should().Be(4_500);
        stats.TotalOutputTokens.Should().Be(450);
        stats.TotalCacheTokens.Should().Be(900);
        // Инвариант TokenUsage: input уже включает cache; «всего токенов» = input + output.
        (stats.TotalInputTokens + stats.TotalOutputTokens).Should().Be(4_950);
        stats.TotalCost.Amount.Should().BeGreaterThan(0);

        stats.Models.Should().HaveCount(2);
        stats.Models[0].ModelId.Should().Be("router/model-a");
        stats.Models[0].Requests.Should().Be(3);
        stats.Models[1].ModelId.Should().Be("router/model-b");
        stats.Models[1].Requests.Should().Be(1);
        stats.Models[0].Cost.Amount.Should().BeGreaterThan(stats.Models[1].Cost.Amount);
        stats.Models.Sum(m => m.Cost.Amount).Should().Be(stats.TotalCost.Amount);
        stats.Models.Sum(m => m.Requests).Should().Be(stats.TotalRequests);
        stats.Models.Sum(m => m.InputTokens).Should().Be(stats.TotalInputTokens);
        stats.Models.Sum(m => m.OutputTokens).Should().Be(stats.TotalOutputTokens);
        stats.Models.Sum(m => m.CacheTokens).Should().Be(stats.TotalCacheTokens);

        // Heatmap-окно не зависит от окна сводки: Day1 вне его.
        stats.DailyBuckets.Select(b => b.Date).Should().Equal(
            new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 20));

        var day2 = stats.DailyBuckets[0];
        day2.Requests.Should().Be(2);
        day2.InputTokens.Should().Be(1_500);
        day2.OutputTokens.Should().Be(150);
        day2.CacheTokens.Should().Be(300);
        day2.Models.Should().HaveCount(2);
        day2.Models[0].ModelId.Should().Be("router/model-a"); // сортировка по убыванию стоимости
        day2.Models[1].ModelId.Should().Be("router/model-b");
        day2.Models.Sum(m => m.Cost.Amount).Should().Be(day2.Cost.Amount);
        day2.Models.Sum(m => m.Requests).Should().Be(day2.Requests);
        day2.Models.Sum(m => m.InputTokens).Should().Be(day2.InputTokens);
        day2.Models.Sum(m => m.OutputTokens).Should().Be(day2.OutputTokens);
        day2.Models.Sum(m => m.CacheTokens).Should().Be(day2.CacheTokens);

        var day3 = stats.DailyBuckets[1];
        day3.Requests.Should().Be(1);
        day3.Models.Should().ContainSingle(m => m.ModelId == "router/model-a");

        // Суммы дневных бакетов сходятся с heatmap-частью сводки (Day2 + Day3).
        stats.DailyBuckets.Sum(b => b.Requests).Should().Be(3);
        stats.DailyBuckets.Sum(b => b.InputTokens).Should().Be(3_500);
    }

    [Fact]
    public async Task GetUserUsageStats_NoRecords_ReturnsZerosAndEmptyCollections()
    {
        var service = CreateService();
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

        var stats = await service.GetUserUsageStatsAsync("user-1", from, to, from, to);

        stats.TotalRequests.Should().Be(0);
        stats.TotalInputTokens.Should().Be(0);
        stats.TotalOutputTokens.Should().Be(0);
        stats.TotalCacheTokens.Should().Be(0);
        stats.TotalCost.Amount.Should().Be(0);
        stats.Models.Should().BeEmpty();
        stats.DailyBuckets.Should().BeEmpty();
    }

    private static BillingApplicationService CreateService() => new(
        new InMemoryBillingRepository(),
        new UsageCostCalculator(),
        Options.Create(new BillingPaginationOptions { DefaultPageSize = 1000, MaxPageSize = 5000 }),
        NullLogger<BillingApplicationService>.Instance);

    private static Task AddModelAsync(BillingApplicationService service, string routerModelId, ModelTokenPrice price) =>
        service.UpsertModelAsync(new ModelPrice(
            routerModelId, routerModelId, routerModelId, "price-v1", price, Enabled: true));

    private static Task<RecordUsageResult> RecordAsync(
        BillingApplicationService service,
        string requestId,
        string userId,
        string routerModelId,
        TokenUsage usage,
        DateTimeOffset createdAtUtc) =>
        service.RecordUsageAsync(new UsageEvent(
            requestId,
            userId,
            "key-1",
            "sk-or-test",
            routerModelId,
            "node-1",
            usage,
            "succeeded",
            createdAtUtc.AddSeconds(-1),
            createdAtUtc), createdAtUtc);
}
