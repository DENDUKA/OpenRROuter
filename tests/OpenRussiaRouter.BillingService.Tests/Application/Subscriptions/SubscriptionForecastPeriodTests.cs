using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Application.Subscriptions;
using OpenRussiaRouter.BillingService.Infrastructure.Repository;
using OpenRussiaRouter.BuildingBlocks.Usage;

namespace OpenRussiaRouter.BillingService.Tests.Application.Subscriptions;

/// <summary>
/// Прогноз обязан считаться на ОПЛАЧЕННЫЙ ПЕРИОД, а не на одно окно квоты.
///
/// Регрессия, которую эти тесты закрывают: подписка MiniMax стоит $22/мес, окно квоты
/// недельное. Прежний прогноз умножал расход недели до 100% недели и сравнивал результат
/// с месячной ценой — это сравнение разных периодов, оно занижало ёмкость в ~4.35 раза
/// и выдавало ложный вердикт «подписка не окупается».
/// </summary>
public class SubscriptionForecastPeriodTests
{
    private const string ConnectionId = "conn-1";
    private static readonly DateTimeOffset WindowStart = DateTimeOffset.Parse(
        "2026-12-08T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);

    private static BillingApplicationService CreateService(IBillingRepository repository) =>
        new(repository,
            new UsageCostCalculator(),
            Options.Create(new BillingPaginationOptions { DefaultPageSize = 1000, MaxPageSize = 5000 }),
            NullLogger<BillingApplicationService>.Instance,
            quotaAdapters: new SubscriptionQuotaAdapterRegistry(
                [new MiniMaxQuotaAdapter(), new UnknownQuotaAdapter()]));

    /// <summary>
    /// Готовит подписку MiniMax с окном «weekly (7d)», израсходованным на <paramref name="usedPercent"/>,
    /// и расходом <paramref name="consumedTokens"/> токенов с начала окна.
    /// </summary>
    private static async Task<SubscriptionSummary> BuildAsync(
        decimal usedPercent, long consumedTokens)
    {
        var service = CreateService(new InMemoryBillingRepository());
        var resetAt = WindowStart.AddDays(7);

        await service.UpsertSubscriptionAsync(new UpsertSubscriptionInput(
            "minimax-coding-plan", "MiniMax", "Coding Plan", 22m, SubscriptionLimitKinds.RateLimitWindow,
            "percent", null, "weekly (7d)", null, null, SubscriptionStatuses.Active, [ConnectionId]),
            CancellationToken.None);

        // Два замера, чтобы адаптер ёмкости тоже мог отработать: 100% → остаток.
        await service.RecordQuotaSnapshotsAsync("node-1",
        [
            new QuotaSnapshotInput(ConnectionId, "weekly (7d)", 100m, resetAt, WindowStart),
            new QuotaSnapshotInput(ConnectionId, "weekly (7d)", 100m - usedPercent, resetAt, WindowStart.AddDays(1))
        ], CancellationToken.None);

        await service.IngestSubscriptionUsageAsync("node-1",
        [
            new SubscriptionUsageInput(1, ConnectionId, "minimax", "MiniMax-M4", "a", "k", "n",
                consumedTokens, 0, 0, 0, 0, Success: true, "200", "reported", WindowStart.AddDays(2))
        ], CancellationToken.None);

        return (await service.ListSubscriptionsAsync(CancellationToken.None)).Single();
    }

    [Fact]
    public async Task Forecast_ScalesOneWindowToThePaidMonth()
    {
        // Окно недельное, израсходовано 93% → остаток 7%. Расход за окно 91M токенов.
        var sub = await BuildAsync(usedPercent: 93m, consumedTokens: 91_000_000);

        sub.Forecast.IsReliable.Should().BeTrue();
        sub.Forecast.WindowsPerPeriod.Should().BeApproximately(4.3482m, 0.001m,
            "месяц = 365.25/12 суток, окно = 7 суток");
        sub.Forecast.WindowLength.Should().Be(TimeSpan.FromDays(7));

        // Ёмкость одного окна: 91M / 0.93 = 97.85M
        sub.Forecast.ProjectedWindowTokens.Should().BeApproximately(97_849_462m, 1m);

        // Ёмкость месяца: 97.85M × 4.3482 ≈ 425.5M, а не 97.85M.
        sub.Forecast.ProjectedTotalTokens.Should().BeApproximately(425_470_000m, 10_000m,
            "прогноз обязан покрывать оплаченный месяц, иначе он занижен в ~4.35 раза");

        sub.Forecast.ProjectedTotalTokens.Should().BeGreaterThan(sub.Forecast.ProjectedWindowTokens!.Value * 4m,
            "одно недельное окно не может быть ответом на вопрос «сколько даст месячная подписка»");
    }

    [Fact]
    public async Task Forecast_PeriodIsThePaidMonthNotTheQuotaWindow()
    {
        // Именно этот вердикт был ложным: ёмкость одного недельного окна сравнивалась
        // с месячной ценой, хотя за месяц подписка отдаёт примерно в 4.35 раза больше.
        var sub = await BuildAsync(usedPercent: 93m, consumedTokens: 91_000_000);

        sub.Forecast.ProjectedTotalTokens.Should().NotBeNull();
        sub.Forecast.ProjectedWindowTokens.Should().NotBeNull();

        // Цена относится к периоду, а не к окну — на странице не должно быть
        // сравнения «недельная ёмкость vs месячная цена».
        sub.Forecast.PeriodLength.Should().NotBeNull();
        sub.Forecast.PeriodLength!.Value.TotalDays.Should().BeApproximately(30.44, 0.01);

        // Ключевой инвариант: период в 4.35 раза длиннее окна, и прогноз это учитывает.
        (sub.Forecast.ProjectedTotalTokens!.Value / sub.Forecast.ProjectedWindowTokens!.Value)
            .Should().BeApproximately(sub.Forecast.WindowsPerPeriod!.Value, 0.0001m);
    }

    [Fact]
    public async Task Forecast_WithoutWindowLength_DoesNotClaimPeriodReliability()
    {
        var service = CreateService(new InMemoryBillingRepository());
        var resetAt = WindowStart.AddDays(7);

        await service.UpsertSubscriptionAsync(new UpsertSubscriptionInput(
            "sub-credits", "MiniMax", "Credits", 22m, SubscriptionLimitKinds.Credits,
            "credits", null, "Credits", null, null, SubscriptionStatuses.Active, [ConnectionId]),
            CancellationToken.None);

        await service.RecordQuotaSnapshotsAsync("node-1",
        [
            new QuotaSnapshotInput(ConnectionId, "Credits", 100m, resetAt, WindowStart),
            new QuotaSnapshotInput(ConnectionId, "Credits", 7m, resetAt, WindowStart.AddDays(1))
        ], CancellationToken.None);

        await service.IngestSubscriptionUsageAsync("node-1",
        [
            new SubscriptionUsageInput(1, ConnectionId, "minimax", "MiniMax-M4", "a", "k", "n",
                91_000_000, 0, 0, 0, 0, true, "200", "reported", WindowStart.AddDays(2))
        ], CancellationToken.None);

        var sub = (await service.ListSubscriptionsAsync(CancellationToken.None)).Single();

        // Без длины окна неизвестно и его начало, поэтому посчитать расход «за окно» нельзя
        // в принципе — ни месячный прогноз, ни ёмкость одного окна. Показываем причину,
        // а не подставляем расход за всё время под процент текущего окна.
        sub.Forecast.IsReliable.Should().BeFalse();
        sub.Forecast.ProjectedTotalTokens.Should().BeNull();
        sub.Forecast.ProjectedWindowTokens.Should().BeNull();
        sub.Forecast.WindowsPerPeriod.Should().BeNull();
        sub.Forecast.Note.Should().NotBeNullOrWhiteSpace(
            "пользователь должен понимать, почему прогноза нет");
    }
}
