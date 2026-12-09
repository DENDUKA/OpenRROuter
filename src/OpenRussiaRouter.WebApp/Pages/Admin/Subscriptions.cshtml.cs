using Microsoft.AspNetCore.Authorization;
using OpenRussiaRouter.WebApp.Services.Billing;

namespace OpenRussiaRouter.WebApp.Pages.Admin;

[Authorize(Roles = "Admin")]
public class SubscriptionsModel(BillingProvider billingProvider, ILogger<SubscriptionsModel> logger) : PageModelBase
{
    private readonly BillingProvider _billingClient = billingProvider;

    public IReadOnlyList<SubscriptionInfo> Subscriptions { get; set; } = [];
    public string? ErrorMessage { get; set; }

    public async Task OnGetAsync()
    {
        try { Subscriptions = await _billingClient.ListSubscriptionsAsync(); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load subscriptions.");
            ErrorMessage = "Failed to load subscriptions.";
        }
    }
}
