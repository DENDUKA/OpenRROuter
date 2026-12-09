using FluentAssertions;
using OpenRussiaRouter.BillingService.Application.Subscriptions;

namespace OpenRussiaRouter.BillingService.Tests.Application.Subscriptions;

public sealed class SubscriptionQuotaAdapterRegistryTests
{
    [Fact]
    public void Resolve_PicksMiniMaxAdapterForMiniMaxProvider()
    {
        var registry = new SubscriptionQuotaAdapterRegistry(
            [new MiniMaxQuotaAdapter(), new UnknownQuotaAdapter()]);

        registry.Resolve("minimax").Key.Should().Be("minimax");
    }

    [Fact]
    public void Resolve_FallsBackToUnknownForUnsupportedProvider()
    {
        var registry = new SubscriptionQuotaAdapterRegistry(
            [new MiniMaxQuotaAdapter(), new UnknownQuotaAdapter()]);

        registry.Resolve("antigravity").Key.Should().Be("unknown");
    }
}
