using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenRussiaRouter.CollectorService.Application.Billing;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using BillingProto = OpenRussiaRouter.Contracts.Grpc.Billing.V1;

namespace OpenRussiaRouter.CollectorService.Tests.Usage;

/// <summary>
/// Регрессии на proto3-сеттеры: поле <c>string</c> в proto3 отвергает <c>null</c>
/// (ArgumentNullException из сеттера), а нода законно отдаёт null в необязательных полях.
/// Такой баг прошёл unit-тесты, но уронил коллектор на проде.
/// </summary>
public class GrpcBillingUsageSinkTests
{
    private static NodeSubscriptionUsageRow CreateRow(
        string? usageProvenance = "reported",
        string? accountLabel = "acct",
        string? apiKeyId = "key-1",
        string? apiKeyName = "key-name",
        string? status = "200")
        => new(
            UsageHistoryId: 42,
            ConnectionId: "conn-1",
            Provider: "minimax",
            Model: "MiniMax-M4",
            AccountLabel: accountLabel,
            ApiKeyId: apiKeyId,
            ApiKeyName: apiKeyName,
            TokensInput: 10,
            TokensOutput: 20,
            TokensCacheRead: 30,
            TokensCacheCreation: 40,
            TokensReasoning: 50,
            Success: true,
            Status: status,
            UsageProvenance: usageProvenance,
            TimestampUtc: DateTimeOffset.Parse("2026-12-08T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public async Task IngestUsageAsync_NullUsageProvenance_SendsEmptyStringInsteadOfThrowing()
    {
        var client = new CapturingBillingClient();
        var sink = new GrpcBillingUsageSink(client, NullLogger<GrpcBillingUsageSink>.Instance);

        var act = () => sink.IngestUsageAsync("node-1", [CreateRow(usageProvenance: null)], CancellationToken.None);

        await act.Should().NotThrowAsync();
        client.Captured.Should().NotBeNull();
        client.Captured!.Rows.Should().ContainSingle();
        client.Captured.Rows[0].UsageProvenance.Should().BeEmpty();
    }

    [Fact]
    public async Task IngestUsageAsync_AllOptionalTextFieldsNull_SendsEmptyStrings()
    {
        var client = new CapturingBillingClient();
        var sink = new GrpcBillingUsageSink(client, NullLogger<GrpcBillingUsageSink>.Instance);

        var row = CreateRow(
            usageProvenance: null,
            accountLabel: null,
            apiKeyId: null,
            apiKeyName: null,
            status: null);

        var act = () => sink.IngestUsageAsync("node-1", [row], CancellationToken.None);

        await act.Should().NotThrowAsync();
        var sent = client.Captured!.Rows[0];
        sent.UsageProvenance.Should().BeEmpty();
        sent.AccountLabel.Should().BeEmpty();
        sent.ApiKeyId.Should().BeEmpty();
        sent.ApiKeyName.Should().BeEmpty();
        sent.Status.Should().BeEmpty();
    }

    [Fact]
    public async Task IngestUsageAsync_RejectedByBilling_Throws()
    {
        var client = new CapturingBillingClient
        {
            Response = new BillingProto.IngestSubscriptionUsageResponse
            {
                Succeeded = false,
                ErrorCode = "invalid_argument"
            }
        };
        var sink = new GrpcBillingUsageSink(client, NullLogger<GrpcBillingUsageSink>.Instance);

        var act = () => sink.IngestUsageAsync("node-1", [CreateRow()], CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*invalid_argument*");
    }

    private sealed class CapturingBillingClient : BillingGrpc.BillingServiceClient
    {
        public BillingProto.IngestSubscriptionUsageRequest? Captured { get; private set; }

        public BillingProto.IngestSubscriptionUsageResponse? Response { get; init; }

        public override AsyncUnaryCall<BillingProto.IngestSubscriptionUsageResponse> IngestSubscriptionUsageAsync(
            BillingProto.IngestSubscriptionUsageRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            Captured = request;
            var response = Response ?? new BillingProto.IngestSubscriptionUsageResponse
            {
                Succeeded = true,
                Inserted = request.Rows.Count
            };

            return new AsyncUnaryCall<BillingProto.IngestSubscriptionUsageResponse>(
                Task.FromResult(response),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }
}
