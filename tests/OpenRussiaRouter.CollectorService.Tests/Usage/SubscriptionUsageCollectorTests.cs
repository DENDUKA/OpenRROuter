using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenRussiaRouter.CollectorService.Application.Collection;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using OpenRussiaRouter.CollectorService.Application.Usage;

namespace OpenRussiaRouter.CollectorService.Tests.Usage;

public class SubscriptionUsageCollectorTests
{
    private static readonly CollectorNode Node =
        new("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true);

    [Fact]
    public async Task CollectAsync_SkipsNodesWithoutUsageEndpoint()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(a => a.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NodeAdminException(HttpStatusCode.NotFound, "no usage endpoint"));

        var collector = new SubscriptionUsageCollector(
            admin.Object,
            NullLogger<SubscriptionUsageCollector>.Instance);

        var result = await collector.CollectAsync(
            Node,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow,
            1000,
            CancellationToken.None);

        result.Supported.Should().BeFalse();
        result.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task CollectAsync_ReturnsRowsAndNextSince()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(a => a.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NodeSubscriptionUsageResponse(
                [
                    new NodeSubscriptionUsageRow(
                        6742,
                        "conn-1",
                        "minimax",
                        "M",
                        "acc",
                        "k",
                        "n",
                        10,
                        20,
                        30,
                        0,
                        0,
                        true,
                        "200",
                        "reported",
                        DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture))
                ],
                NextSince: "2026-12-08T22:25:55.874Z",
                FullPage: false));

        var collector = new SubscriptionUsageCollector(
            admin.Object,
            NullLogger<SubscriptionUsageCollector>.Instance);

        var result = await collector.CollectAsync(
            Node,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow,
            1000,
            CancellationToken.None);

        result.Supported.Should().BeTrue();
        result.FullPage.Should().BeFalse();
        result.Rows.Should().ContainSingle(row => row.UsageHistoryId == 6742);
        result.NextSince.Should().Be(
            DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task CollectAsync_ReportsFullPageSoWatermarkStays()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(a => a.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NodeSubscriptionUsageResponse([], NextSince: null, FullPage: true));

        var collector = new SubscriptionUsageCollector(
            admin.Object,
            NullLogger<SubscriptionUsageCollector>.Instance);

        var result = await collector.CollectAsync(
            Node,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow,
            1000,
            CancellationToken.None);

        // Неполная страница: watermark двигать нельзя, иначе хвост потеряется.
        result.FullPage.Should().BeTrue();
    }

    [Fact]
    public async Task CollectAsync_TransientFailureKeepsEndpointSupported()
    {
        var admin = new Mock<INodeAdminClient>();
        admin.Setup(a => a.GetSubscriptionUsageAsync(
                It.IsAny<Uri>(),
                It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("connection refused"));

        var collector = new SubscriptionUsageCollector(
            admin.Object,
            NullLogger<SubscriptionUsageCollector>.Instance);

        var result = await collector.CollectAsync(
            Node,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow,
            1000,
            CancellationToken.None);

        result.Supported.Should().BeTrue();
        result.Rows.Should().BeEmpty();
        result.NextSince.Should().BeNull();
    }
}
