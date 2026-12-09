using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenRussiaRouter.WebApp.Services.Billing;

namespace OpenRussiaRouter.WebApp.Pages.Admin;

[Authorize(Roles = "Admin")]
public class SubscriptionsModel(BillingProvider billingProvider, ILogger<SubscriptionsModel> logger) : PageModelBase
{
    private readonly BillingProvider _billingClient = billingProvider;

    public IReadOnlyList<SubscriptionInfo> Subscriptions { get; set; } = [];

    public string? ErrorMessage { get; set; }

    public string? StatusMessage { get; set; }

    /// <summary>Id подписки, по которой последнее сохранение цены не удалось.</summary>
    public string? FailedSubscriptionId { get; set; }

    [BindProperty]
    public string? EditSubscriptionId { get; set; }

    [BindProperty]
    public decimal? EditMonthlyPriceUsd { get; set; }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostUpdatePriceAsync()
    {
        if (string.IsNullOrWhiteSpace(EditSubscriptionId))
        {
            ErrorMessage = "Subscription id is required.";
            await LoadAsync();
            return Page();
        }

        if (EditMonthlyPriceUsd is not { } price)
        {
            ErrorMessage = "Monthly price is required.";
            FailedSubscriptionId = EditSubscriptionId;
            await LoadAsync();
            return Page();
        }

        try
        {
            await _billingClient.UpdateSubscriptionPriceAsync(EditSubscriptionId, price);
            // Redirect-after-POST: F5 не повторяет сохранение, а страница показывает свежие данные.
            TempData["SubscriptionPriceSaved"] = price.ToString("0.##");
            return RedirectToPage();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update monthly price for subscription {SubscriptionId}", EditSubscriptionId);
            ErrorMessage = $"Failed to save price: {ex.Message}";
            FailedSubscriptionId = EditSubscriptionId;
            await LoadAsync();
            return Page();
        }
    }

    private async Task LoadAsync()
    {
        if (TempData["SubscriptionPriceSaved"] is string saved)
        {
            StatusMessage = $"Monthly price saved: ${saved}.";
        }

        try
        {
            Subscriptions = await _billingClient.ListSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load subscriptions.");
            ErrorMessage ??= "Failed to load subscriptions.";
        }
    }
}
