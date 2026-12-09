using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using OpenRussiaRouter.CollectorService.Application.Billing;
using OpenRussiaRouter.CollectorService.Application.Collection;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using OpenRussiaRouter.CollectorService.Application.Quota;
using OpenRussiaRouter.CollectorService.Application.Usage;
using OpenRussiaRouter.CollectorService.Tests.Collection;

namespace OpenRussiaRouter.CollectorService.Tests.Usage;

public class SubscriptionUsagePollingWorkerTests
{
    private static readonly CollectorNode Node =
        new("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true);

    private static SubscriptionUsagePollingWorker CreateWorker(
        Mock<INodeAdminClient> admin,
        Mock<IBillingUsageSink> sink)
    {
        var nodes = new Mock<INodeListProvider>();
        nodes.Setup(provider => provider.GetNodesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([Node]);

        admin.Setup(client => client.GetProviderQuotaAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                false,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NodeProviderQuotaResponse());

        return new SubscriptionUsagePollingWorker(
            nodes.Object,
            new SubscriptionUsageCollector(admin.Object, NullLogger<SubscriptionUsageCollector>.Instance),
            new NodeQuotaCollector(
                admin.Object,
                Options.Create(new CollectorOptions()).ToMonitor(),
                NullLogger<NodeQuotaCollector>.Instance),
            sink.Object,
            Options.Create(new UsageCollectorOptions()).ToMonitor(),
            TimeProvider.System,
            NullLogger<SubscriptionUsagePollingWorker>.Instance);
    }

    [Fact]
    public async Task RunOnceAsync_AdvancesWatermarkMinusOverlap()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(client => client.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NodeSubscriptionUsageResponse(
                [
                    new NodeSubscriptionUsageRow(
                        1,
                        "conn-1",
                        "minimax",
                        "M",
                        "a",
                        "k",
                        "n",
                        1,
                        2,
                        3,
                        0,
                        0,
                        true,
                        "200",
                        "reported",
                        DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture))
                ],
                NextSince: "2026-12-08T22:25:55.874Z",
                FullPage: false));

        var sink = new Mock<IBillingUsageSink>();
        sink.Setup(s => s.GetWatermarkAsync("node-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(DateTimeOffset.Parse("2026-12-08T20:00:00Z", CultureInfo.InvariantCulture));

        var worker = CreateWorker(admin, sink);

        await worker.RunOnceAsync(CancellationToken.None);

        sink.Verify(
            s => s.IngestUsageAsync(
                "node-1",
                It.Is<IReadOnlyList<NodeSubscriptionUsageRow>>(rows => rows.Count == 1),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // Watermark = max(timestamp) − 2 минуты, а не «сейчас».
        sink.Verify(
            s => s.SaveWatermarkAsync(
                "node-1",
                DateTimeOffset.Parse("2026-12-08T22:23:55.874Z", CultureInfo.InvariantCulture),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RunOnceAsync_AdvancesPastFullPageOnFollowingCycle()
    {
        var firstTimestamp = DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture);
        var secondTimestamp = firstTimestamp.AddMinutes(5);
        var requestedSince = new List<DateTimeOffset>();
        var responseNumber = 0;

        var admin = new Mock<INodeAdminClient>();
        admin.Setup(client => client.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns<Uri, string, DateTimeOffset, DateTimeOffset, int, CancellationToken>(
                (_, _, since, _, _, _) =>
                {
                    requestedSince.Add(since);
                    var timestamp = responseNumber++ == 0 ? firstTimestamp : secondTimestamp;
                    return Task.FromResult(new NodeSubscriptionUsageResponse(
                        [
                            new NodeSubscriptionUsageRow(
                                responseNumber,
                                "conn-1",
                                "minimax",
                                "M",
                                "a",
                                "k",
                                "n",
                                1,
                                2,
                                3,
                                0,
                                0,
                                true,
                                "200",
                                "reported",
                                timestamp)
                        ],
                        NextSince: timestamp.ToString("O", CultureInfo.InvariantCulture),
                        FullPage: true));
                });

        var watermark = DateTimeOffset.Parse("2026-12-08T20:00:00Z", CultureInfo.InvariantCulture);
        var sink = new Mock<IBillingUsageSink>();
        sink.Setup(s => s.GetWatermarkAsync("node-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => watermark);
        sink.Setup(s => s.SaveWatermarkAsync("node-1", It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback<string, DateTimeOffset, CancellationToken>((_, value, _) => watermark = value)
            .Returns(Task.CompletedTask);

        var worker = CreateWorker(admin, sink);

        await worker.RunOnceAsync(CancellationToken.None);
        await worker.RunOnceAsync(CancellationToken.None);

        // Второй цикл начинается за первой страницей, а не повторяет то же окно.
        requestedSince.Should().HaveCount(2);
        (requestedSince[1] > requestedSince[0]).Should().BeTrue();
        requestedSince[0].Should().Be(
            DateTimeOffset.Parse("2026-12-08T19:58:00Z", CultureInfo.InvariantCulture));
        requestedSince[1].Should().Be(firstTimestamp.AddMinutes(-4));
        watermark.Should().Be(secondTimestamp.AddMinutes(-2));
        sink.Verify(
            s => s.SaveWatermarkAsync(
                "node-1",
                It.IsAny<DateTimeOffset>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task RunOnceAsync_UsesInitialLookbackAndUpperLag()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(client => client.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NodeSubscriptionUsageResponse([], NextSince: null, FullPage: false));

        var sink = new Mock<IBillingUsageSink>();
        sink.Setup(s => s.GetWatermarkAsync("node-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTimeOffset?)null);

        var worker = CreateWorker(admin, sink);
        var before = DateTimeOffset.UtcNow;

        await worker.RunOnceAsync(CancellationToken.None);

        admin.Verify(
            client => client.GetSubscriptionUsageAsync(
                Node.EndpointUrl,
                Node.ControlToken,
                It.Is<DateTimeOffset>(since =>
                    since >= before.AddDays(-30).AddMinutes(-3) &&
                    since <= before.AddDays(-30).AddMinutes(-1)),
                It.Is<DateTimeOffset>(until =>
                    until >= before.AddMinutes(-1).AddSeconds(-5) &&
                    until <= before.AddMinutes(-1).AddSeconds(5)),
                1000,
                It.IsAny<CancellationToken>()),
            Times.Once);
        sink.Verify(
            s => s.SaveWatermarkAsync(
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
