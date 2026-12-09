using System.Globalization;
using FluentAssertions;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Application.Subscriptions;

namespace OpenRussiaRouter.BillingService.Tests.Application.Subscriptions;

public sealed class MiniMaxQuotaAdapterTests
{
    [Fact]
    public void CanHandle_AcceptsMiniMaxOnly()
    {
        var adapter = new MiniMaxQuotaAdapter();

        adapter.CanHandle("minimax").Should().BeTrue();
        adapter.CanHandle("MiniMax").Should().BeTrue();
        adapter.CanHandle("minimax-code").Should().BeFalse();
        adapter.CanHandle("antigravity").Should().BeFalse();
    }

    [Fact]
    public void Estimate_UsesTightestWindowAndReturnsCapacity()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var start = DateTimeOffset.Parse("2026-12-08T10:21:22Z", CultureInfo.InvariantCulture);

        var snapshots = new[]
        {
            new QuotaSnapshotInput("conn-1", "session (5h)", 99m, start.AddHours(3), start),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start),
            new QuotaSnapshotInput("conn-1", "session (5h)", 100m, start.AddHours(8), start.AddHours(5)),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 78m, start.AddDays(7), start.AddHours(12)),
        };

        // 32.44 млн токенов за 21% окна (интервал снапшотов weekly).
        var estimate = adapter.Estimate("conn-1", snapshots, (_, _) => 32_441_235);

        // weekly — самое узкое окно (78% против 100% у session).
        estimate.WindowKey.Should().Be("weekly (7d)");
        estimate.RemainingPercent.Should().Be(78m);
        estimate.CapacityIsReliable.Should().BeTrue();
        estimate.EstimatedCapacityTokens.Should().BeApproximately(32_441_235m / 0.21m, 1m);
    }

    [Fact]
    public void Estimate_QueriesConsumptionForSnapshotIntervalOnly()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);
        var last = start.AddDays(1);

        var snapshots = new[]
        {
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 78m, start.AddDays(7), last),
        };

        // Расход за 30 дней lookback — 32.44 млн, но за интервал снапшотов (1 день) — 7.5 млн.
        // Оценка обязана считаться по интервалу снапшотов, иначе ёмкость завышена в разы
        // и зависит от длины lookback-окна коллектора, а не от подписки.
        const long consumedOverLookback = 32_441_235;
        const long consumedOverSnapshotInterval = 7_500_000;

        DateTimeOffset? requestedFrom = null;
        DateTimeOffset? requestedTo = null;

        var estimate = adapter.Estimate("conn-1", snapshots, (fromUtc, toUtc) =>
        {
            requestedFrom = fromUtc;
            requestedTo = toUtc;
            return consumedOverSnapshotInterval;
        });

        requestedFrom.Should().Be(start);
        requestedTo.Should().Be(last);
        estimate.CapacityIsReliable.Should().BeTrue();
        estimate.EstimatedCapacityTokens.Should().BeApproximately(consumedOverSnapshotInterval / 0.21m, 1m);
        estimate.EstimatedCapacityTokens.Should().NotBeApproximately(consumedOverLookback / 0.21m, 1m);
    }

    [Fact]
    public void Estimate_ReturnsUnreliableWhenNoConsumptionInSnapshotInterval()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

        var snapshots = new[]
        {
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 78m, start.AddDays(7), start.AddDays(1)),
        };

        // Квота упала на 21%, но наших токенов в этом окне нет — ёмкость 0 с флагом
        // «надёжно» была бы ложью.
        var estimate = adapter.Estimate("conn-1", snapshots, (_, _) => 0);

        estimate.CapacityIsReliable.Should().BeFalse();
        estimate.EstimatedCapacityTokens.Should().BeNull();
        estimate.Note.Should().Contain("наших токенов");
    }

    [Fact]
    public void Estimate_ReturnsNullWhenWindowBarelyUsed()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

        var snapshots = new[]
        {
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 100m, start.AddDays(7), start),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start.AddHours(1)),
        };

        var estimate = adapter.Estimate("conn-1", snapshots, (_, _) => 1000);

        // 1% окна при целочисленном округлении — оценка бессмысленна.
        estimate.CapacityIsReliable.Should().BeFalse();
        estimate.EstimatedCapacityTokens.Should().BeNull();
        estimate.Note.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Estimate_ReturnsNullWhenWindowResetBetweenSnapshots()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

        var snapshots = new[]
        {
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 20m, start.AddHours(1), start),
            new QuotaSnapshotInput("conn-1", "weekly (7d)", 100m, start.AddDays(7), start.AddDays(7)),
        };

        var estimate = adapter.Estimate("conn-1", snapshots, (_, _) => 1_000_000);

        // Окно обнулилось: остаток вырос, дельту считать нельзя.
        estimate.CapacityIsReliable.Should().BeFalse();
        estimate.EstimatedCapacityTokens.Should().BeNull();
    }

    [Fact]
    public void Estimate_ReturnsNullWithoutSnapshots()
    {
        var adapter = new MiniMaxQuotaAdapter();

        var estimate = adapter.Estimate("conn-1", [], (_, _) => 1000);

        estimate.RemainingPercent.Should().BeNull();
        estimate.CapacityIsReliable.Should().BeFalse();
    }
}
