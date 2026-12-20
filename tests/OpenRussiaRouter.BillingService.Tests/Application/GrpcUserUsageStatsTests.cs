using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Domain.Entities;
using OpenRussiaRouter.BillingService.Infrastructure.Grpc;
using OpenRussiaRouter.BillingService.Infrastructure.Repository;
using OpenRussiaRouter.BuildingBlocks.Money;
using OpenRussiaRouter.BuildingBlocks.Usage;
using OpenRussiaRouter.Contracts.Billing;
using OpenRussiaRouter.Contracts.Grpc.Billing.V1;
using TokenUsage = OpenRussiaRouter.BuildingBlocks.Usage.TokenUsage;

namespace OpenRussiaRouter.BillingService.Tests.Application;

public sealed class GrpcUserUsageStatsTests
{
    [Fact]
    public async Task GetUserUsageStats_MapsSummaryModelsAndDailyBuckets()
    {
        var billing = CreateBilling();
        await billing.UpsertModelAsync(new ModelPrice(
            "router/model-a", "Model A", "router/model-a", "v1",
            new ModelTokenPrice(MoneyAmount.Usd(10), MoneyAmount.Usd(20), MoneyAmount.Usd(1)),
            Enabled: true));
        var createdAt = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var recorded = await billing.RecordUsageAsync(new UsageEvent(
            "req-1", "user-1", "key-1", "sk-or-test", "router/model-a", "node-1",
            new TokenUsage(1_000, 100, 200), "succeeded",
            createdAt.AddSeconds(-1), createdAt), createdAt);

        var grpc = new GrpcBillingService(billing, NullLogger<GrpcBillingService>.Instance);
        var response = await grpc.GetUserUsageStats(new GetUserUsageStatsRequest
        {
            UserId = "user-1",
            SummaryFromUtc = "2026-12-20T00:00:00.0000000Z",
            SummaryToUtc = "2026-12-20T23:59:59.0000000Z",
            HeatmapFromUtc = "2026-12-20T00:00:00.0000000Z",
            HeatmapToUtc = "2026-12-20T23:59:59.0000000Z"
        }, context: null!);

        response.TotalRequests.Should().Be(1);
        response.TotalInputTokens.Should().Be(1_000);
        response.TotalOutputTokens.Should().Be(100);
        response.TotalCacheTokens.Should().Be(200);
        response.TotalCostUsd.Should().Be(recorded.Cost.Amount.ToString(CultureInfo.InvariantCulture));

        var model = response.Models.Should().ContainSingle().Which;
        model.ModelId.Should().Be("router/model-a");
        model.Requests.Should().Be(1);
        model.InputTokens.Should().Be(1_000);
        model.OutputTokens.Should().Be(100);
        model.CacheTokens.Should().Be(200);
        model.CostUsd.Should().Be(recorded.Cost.Amount.ToString(CultureInfo.InvariantCulture));

        var bucket = response.DailyBuckets.Should().ContainSingle().Which;
        bucket.Date.Should().Be("2026-12-20");
        bucket.Requests.Should().Be(1);
        bucket.InputTokens.Should().Be(1_000);
        bucket.OutputTokens.Should().Be(100);
        bucket.CacheTokens.Should().Be(200);
        bucket.CostUsd.Should().Be(recorded.Cost.Amount.ToString(CultureInfo.InvariantCulture));
        var bucketModel = bucket.Models.Should().ContainSingle().Which;
        bucketModel.ModelId.Should().Be("router/model-a");
        bucketModel.Requests.Should().Be(1);
        bucketModel.CostUsd.Should().Be(recorded.Cost.Amount.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task GetUserUsageStats_EmptyUserId_ReturnsEmptyResponse()
    {
        var grpc = new GrpcBillingService(CreateBilling(), NullLogger<GrpcBillingService>.Instance);

        var response = await grpc.GetUserUsageStats(new GetUserUsageStatsRequest(), context: null!);

        response.TotalRequests.Should().Be(0);
        response.TotalCostUsd.Should().BeEmpty();
        response.Models.Should().BeEmpty();
        response.DailyBuckets.Should().BeEmpty();
    }

    private static BillingApplicationService CreateBilling() => new(
        new InMemoryBillingRepository(),
        new UsageCostCalculator(),
        Options.Create(new BillingPaginationOptions { DefaultPageSize = 1000, MaxPageSize = 5000 }),
        NullLogger<BillingApplicationService>.Instance);
}
