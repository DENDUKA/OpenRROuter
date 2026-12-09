namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

public sealed class SubscriptionQuotaAdapterRegistry
{
    private readonly IReadOnlyList<ISubscriptionQuotaAdapter> adapters;
    private readonly UnknownQuotaAdapter fallback = new();

    public SubscriptionQuotaAdapterRegistry(IEnumerable<ISubscriptionQuotaAdapter> adapters) =>
        this.adapters = adapters.ToList();

    public ISubscriptionQuotaAdapter Resolve(string provider) =>
        adapters.FirstOrDefault(a => a.CanHandle(provider)) ?? fallback;
}
