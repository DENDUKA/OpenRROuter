using FluentAssertions;
using Grpc.Core;
using OpenRussiaRouter.WebApp.Services.Billing;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using BillingProto = OpenRussiaRouter.Contracts.Grpc.Billing.V1;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramChannelBonusBillingProviderTests
{
    [Fact]
    public async Task Grant_MapsRequestAndResponse()
    {
        var client = new FakeBillingClient();
        var provider = new BillingProvider(client);

        var result = await provider.GrantTelegramChannelBonusAsync("user-1", 0.75m);

        result.Granted.Should().BeTrue();
        result.LedgerEntryId.Should().Be("ledger-1");
        result.ErrorCode.Should().BeNull();
        var request = client.GrantRequests.Should().ContainSingle().Subject;
        request.UserId.Should().Be("user-1");
        request.AmountUsd.Should().Be("0.75");
    }

    [Fact]
    public async Task Grant_ErrorResponse_IsMapped()
    {
        var client = new FakeBillingClient { GrantResponse = new BillingProto.GrantTelegramChannelBonusResponse { ErrorCode = "invalid_amount" } };
        var provider = new BillingProvider(client);

        var result = await provider.GrantTelegramChannelBonusAsync("user-1", 0m);

        result.Granted.Should().BeFalse();
        result.LedgerEntryId.Should().BeNull();
        result.ErrorCode.Should().Be("invalid_amount");
    }

    [Fact]
    public async Task Grant_RepeatResponse_IsMappedWithoutError()
    {
        var client = new FakeBillingClient
        {
            GrantResponse = new BillingProto.GrantTelegramChannelBonusResponse
            {
                Granted = false,
                LedgerEntryId = "existing-ledger",
                ErrorCode = ""
            }
        };
        var provider = new BillingProvider(client);

        var result = await provider.GrantTelegramChannelBonusAsync("user-1", 0.40m);

        result.Granted.Should().BeFalse();
        result.LedgerEntryId.Should().Be("existing-ledger");
        result.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Status_MapsAmountAndTimestamp()
    {
        var client = new FakeBillingClient
        {
            StatusResponse = new BillingProto.GetTelegramChannelBonusStatusResponse
            {
                HasBonus = true,
                AmountUsd = "0.40",
                GrantedAtUtc = "2026-12-22T10:00:00.0000000+00:00",
                LedgerEntryId = "ledger-1"
            }
        };
        var provider = new BillingProvider(client);

        var status = await provider.GetTelegramChannelBonusStatusAsync("user-1");

        status.HasBonus.Should().BeTrue();
        status.AmountUsd.Should().Be(0.40m);
        status.GrantedAtUtc.Should().Be(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        client.StatusRequests.Should().ContainSingle()
            .Which.UserId.Should().Be("user-1");
    }

    [Fact]
    public async Task Status_NoBonus_ReturnsEmptyDefaults()
    {
        var provider = new BillingProvider(new FakeBillingClient());

        var status = await provider.GetTelegramChannelBonusStatusAsync("user-1");

        status.HasBonus.Should().BeFalse();
        status.AmountUsd.Should().Be(0m);
        status.GrantedAtUtc.Should().BeNull();
    }

    private sealed class FakeBillingClient : BillingGrpc.BillingServiceClient
    {
        public BillingProto.GrantTelegramChannelBonusResponse GrantResponse { get; set; } = new()
        {
            Granted = true,
            LedgerEntryId = "ledger-1",
            ErrorCode = ""
        };

        public BillingProto.GetTelegramChannelBonusStatusResponse StatusResponse { get; set; } = new();

        public List<BillingProto.GrantTelegramChannelBonusRequest> GrantRequests { get; } = [];
        public List<BillingProto.GetTelegramChannelBonusStatusRequest> StatusRequests { get; } = [];

        public override AsyncUnaryCall<BillingProto.GrantTelegramChannelBonusResponse> GrantTelegramChannelBonusAsync(
            BillingProto.GrantTelegramChannelBonusRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            GrantRequests.Add(request);
            return UnaryCall(Task.FromResult(GrantResponse));
        }

        public override AsyncUnaryCall<BillingProto.GetTelegramChannelBonusStatusResponse> GetTelegramChannelBonusStatusAsync(
            BillingProto.GetTelegramChannelBonusStatusRequest request,
            Metadata? headers = null,
            DateTime? deadline = null,
            CancellationToken cancellationToken = default)
        {
            StatusRequests.Add(request);
            return UnaryCall(Task.FromResult(StatusResponse));
        }

        private static AsyncUnaryCall<T> UnaryCall<T>(Task<T> response) =>
            new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }
}
