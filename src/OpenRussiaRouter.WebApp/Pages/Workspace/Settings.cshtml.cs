using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.Globalization;
using OpenRussiaRouter.WebApp.Controllers;
using OpenRussiaRouter.WebApp;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp.Services.Billing;
using OpenRussiaRouter.WebApp.Services.Localization;
using OpenRussiaRouter.WebApp.Services.Promotions;
using OpenRussiaRouter.WebApp.Services.State;
using OpenRussiaRouter.WebApp.Support;

namespace OpenRussiaRouter.WebApp.Pages.Workspace;

[Authorize]
public class SettingsModel(
    AuthProvider authProvider,
    IStringLocalizer<SharedResource> localizer,
    ILogger<SettingsModel> logger,
    IConfiguration configuration,
    TelegramLoginVerifier? telegramVerifier = null,
    BillingProvider? billingProvider = null,
    ITelegramChannelMembershipClient? telegramChannelMembershipClient = null) : PageModelBase
{
    private readonly IStringLocalizer<SharedResource> _localizer = localizer;
    private readonly TelegramLoginVerifier? _telegramVerifier = telegramVerifier;
    private readonly BillingProvider? _billingProvider = billingProvider;
    private readonly ITelegramChannelMembershipClient? _telegramChannelMembershipClient = telegramChannelMembershipClient;

    [BindProperty]
    public string SelectedCurrency { get; set; } = "RUB";

    [BindProperty]
    public string SelectedLanguage { get; set; } = SupportedCultures.DefaultCulture;

    [BindProperty]
    public PasswordInputModel PasswordInput { get; set; } = new();

    [BindProperty]
    public TelegramLoginInput TelegramInput { get; set; } = new();

    public string? SaveMessage { get; set; }
    public string? ErrorMessage { get; set; }
    public string? PasswordMessage { get; set; }
    public string? PasswordErrorMessage { get; set; }
    public string? TelegramMessage { get; set; }
    public string? TelegramErrorMessage { get; set; }
    public string? TelegramChannelMessage { get; set; }
    public string? TelegramChannelErrorMessage { get; set; }

    public bool TelegramChannelBonusVisible { get; private set; }
    public string TelegramChannelBonusUrl { get; private set; } = "";
    public string TelegramChannelBonusAmountDisplay { get; private set; } = "";
    public bool TelegramChannelBonusGranted { get; private set; }
    public bool TelegramChannelTelegramLinked { get; private set; }
    public string? TelegramChannelTelegramUserId { get; private set; }
    public bool TelegramChannelCheckAvailable { get; private set; }

    public bool TelegramEnabled { get; } =
        !string.IsNullOrWhiteSpace(configuration["Telegram:BotToken"])
        && !string.IsNullOrWhiteSpace(configuration["Telegram:BotUsername"]);
    public string TelegramBotUsername { get; } = configuration["Telegram:BotUsername"] ?? "";
    public IReadOnlyList<LinkedExternalProviderInfo> TelegramLinks { get; private set; } = [];
    public bool IsAdmin => User.IsInRole("Admin");

    public async Task OnGetAsync()
    {
        await LoadPageDataAsync();
    }

    public async Task<IActionResult> OnPostSaveCurrencyAsync()
    {
        if (SelectedCurrency is not ("RUB" or "USD" or "EUR"))
        {
            ErrorMessage = _localizer["Settings_InvalidCurrency"];
            return Page();
        }

        try
        {
            var userId = User.GetUserId();
            var user = await authProvider.GetUserAsync(userId);
            if (user == null)
            {
                ErrorMessage = _localizer["Settings_UserNotFound"];
                return Page();
            }

            await authProvider.UpdateUserAsync(
                userId,
                displayName: user.DisplayName,
                maxApiKeys: user.MaxApiKeys,
                displayCurrency: SelectedCurrency,
                cancellationToken: HttpContext.RequestAborted);

            PreferencesController.SetCurrencyCookie(Response, SelectedCurrency);
            SaveMessage = _localizer["Settings_Saved"];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to save settings. UserId={UserId}", User.GetUserId());
            ErrorMessage = _localizer["Settings_SaveFailed"];
        }

        return Page();
    }

    public IActionResult OnPostSaveLanguageAsync()
    {
        if (!SupportedCultures.IsSupported(SelectedLanguage))
        {
            ErrorMessage = _localizer["Settings_InvalidLanguage"];
            return Page();
        }

        Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(SelectedLanguage)),
            new CookieOptions
            {
                Path = "/",
                MaxAge = TimeSpan.FromDays(365),
                IsEssential = true,
                SameSite = SameSiteMode.Lax
            });

        SaveMessage = _localizer["Settings_Saved"];
        return Page();
    }

    public async Task<IActionResult> OnPostChangePasswordAsync()
    {
        await LoadPageDataAsync();

        // The currency form is not posted by this handler; only validate the password fields.
        ModelState.Clear();
        if (!TryValidateModel(PasswordInput, nameof(PasswordInput)))
        {
            return Page();
        }

        try
        {
            await authProvider.ChangePasswordAsync(
                User.GetUserId(),
                PasswordInput.CurrentPassword,
                PasswordInput.NewPassword,
                HttpContext.RequestAborted);

            PasswordInput = new PasswordInputModel();
            ModelState.Clear();
            PasswordMessage = _localizer["Password_Changed"];
        }
        catch (AuthException ex)
        {
            PasswordErrorMessage = ex.ErrorCode switch
            {
                "invalid_credentials" => _localizer["Password_CurrentIncorrect"],
                "weak_password" => _localizer["Auth_WeakPassword"],
                "user_disabled" => _localizer["Auth_UserDisabled"],
                _ => _localizer["Password_ChangeFailed"]
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to change password. UserId={UserId}", User.GetUserId());
            PasswordErrorMessage = _localizer["Password_ChangeFailed"];
        }

        return Page();
    }

    public async Task<IActionResult> OnPostLinkTelegramAsync()
    {
        if (!TelegramEnabled)
            return NotFound();
        if (!IsAdmin)
            return new StatusCodeResult(StatusCodes.Status403Forbidden);
        if (_telegramVerifier is null)
        {
            TelegramErrorMessage = _localizer["Settings_TelegramLinkFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        var verification = _telegramVerifier.Verify(new TelegramLoginPayload(
            TelegramInput.Id,
            TelegramInput.FirstName,
            TelegramInput.LastName,
            TelegramInput.Username,
            TelegramInput.PhotoUrl,
            TelegramInput.AuthDate,
            TelegramInput.Hash), DateTimeOffset.UtcNow);

        if (!verification.Succeeded)
        {
            logger.LogWarning("Telegram link rejected. ErrorCode={ErrorCode}", verification.ErrorCode);
            TelegramErrorMessage = verification.ErrorCode == TelegramLoginVerifier.ErrorExpired
                ? _localizer["Auth_TelegramExpired"]
                : _localizer["Auth_TelegramFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        try
        {
            await authProvider.LinkExternalProviderAsync(
                User.GetUserId(),
                "telegram",
                verification.TelegramUserId!,
                HttpContext.RequestAborted);
            TelegramMessage = _localizer["Settings_TelegramLinked"];
        }
        catch (AuthException ex)
        {
            logger.LogWarning("Telegram link failed. ErrorCode={ErrorCode}", ex.ErrorCode);
            TelegramErrorMessage = ex.ErrorCode switch
            {
                "external_login_conflict" => _localizer["Settings_TelegramConflict"],
                "external_login_already_linked" => _localizer["Settings_TelegramAlreadyLinked"],
                "telegram_admin_only" => _localizer["Auth_TelegramAdminOnly"],
                "user_disabled" => _localizer["Auth_UserDisabled"],
                _ => _localizer["Settings_TelegramLinkFailed"]
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to link Telegram. UserId={UserId}", User.GetUserId());
            TelegramErrorMessage = _localizer["Settings_TelegramLinkFailed"];
        }

        await LoadPageDataAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostUnlinkTelegramAsync(string providerSub)
    {
        if (!TelegramEnabled)
            return NotFound();
        if (!IsAdmin)
            return new StatusCodeResult(StatusCodes.Status403Forbidden);

        if (string.IsNullOrWhiteSpace(providerSub))
        {
            TelegramErrorMessage = _localizer["Settings_TelegramUnlinkFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        try
        {
            await authProvider.UnlinkExternalProviderAsync(
                User.GetUserId(),
                "telegram",
                providerSub.Trim(),
                HttpContext.RequestAborted);
            TelegramMessage = _localizer["Settings_TelegramUnlinked"];
        }
        catch (AuthException ex)
        {
            logger.LogWarning("Telegram unlink failed. ErrorCode={ErrorCode}", ex.ErrorCode);
            TelegramErrorMessage = ex.ErrorCode switch
            {
                "external_login_not_found" => _localizer["Settings_TelegramUnlinkNotFound"],
                _ => _localizer["Settings_TelegramUnlinkFailed"]
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to unlink Telegram. UserId={UserId}", User.GetUserId());
            TelegramErrorMessage = _localizer["Settings_TelegramUnlinkFailed"];
        }

        await LoadPageDataAsync();
        return Page();
    }

    /// <summary>Links Telegram to the current account and immediately checks channel membership.</summary>
    public async Task<IActionResult> OnPostLinkChannelTelegramAsync()
    {
        TelegramChannelMessage = null;
        TelegramChannelErrorMessage = null;
        var access = await LoadChannelBonusAccessAsync();
        if (access.Failure is not null)
            return access.Failure;

        if (!TelegramEnabled || _telegramVerifier is null)
            return NotFound();

        var verification = _telegramVerifier.Verify(new TelegramLoginPayload(
            TelegramInput.Id,
            TelegramInput.FirstName,
            TelegramInput.LastName,
            TelegramInput.Username,
            TelegramInput.PhotoUrl,
            TelegramInput.AuthDate,
            TelegramInput.Hash), DateTimeOffset.UtcNow);

        if (!verification.Succeeded)
        {
            logger.LogWarning("Telegram channel link rejected. ErrorCode={ErrorCode}", verification.ErrorCode);
            TelegramChannelErrorMessage = verification.ErrorCode == TelegramLoginVerifier.ErrorExpired
                ? _localizer["Auth_TelegramExpired"]
                : _localizer["Auth_TelegramFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        var userId = User.GetUserId();
        try
        {
            await authProvider.LinkExternalProviderAsync(
                userId,
                "telegram",
                verification.TelegramUserId!,
                HttpContext.RequestAborted);
        }
        catch (AuthException ex) when (ex.ErrorCode == "external_login_already_linked")
        {
            // The same Telegram identity is already linked to this account; proceed to the check.
        }
        catch (AuthException ex)
        {
            logger.LogWarning("Telegram channel link failed. ErrorCode={ErrorCode}", ex.ErrorCode);
            TelegramChannelErrorMessage = ex.ErrorCode switch
            {
                "external_login_conflict" => _localizer["Settings_TelegramConflict"],
                "external_login_already_linked" => _localizer["Settings_TelegramAlreadyLinked"],
                "telegram_admin_only" => _localizer["Auth_TelegramAdminOnly"],
                "user_disabled" => _localizer["Auth_UserDisabled"],
                _ => _localizer["Settings_TelegramLinkFailed"]
            };
            await LoadPageDataAsync();
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to link Telegram for the channel bonus. UserId={UserId}", userId);
            TelegramChannelErrorMessage = _localizer["Settings_TelegramLinkFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        return await CheckChannelMembershipAndGrantAsync(access.Settings, verification.TelegramUserId!);
    }

    /// <summary>Checks subscription for the linked Telegram account and grants the bonus once.</summary>
    public async Task<IActionResult> OnPostCheckTelegramChannelAsync()
    {
        TelegramChannelMessage = null;
        TelegramChannelErrorMessage = null;
        var access = await LoadChannelBonusAccessAsync();
        if (access.Failure is not null)
            return access.Failure;

        IReadOnlyList<LinkedExternalProviderInfo> links;
        try
        {
            links = await authProvider.ListExternalProvidersAsync(
                User.GetUserId(), HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to load linked providers for the channel bonus. UserId={UserId}", User.GetUserId());
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelCheckFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        var telegramLink = links.FirstOrDefault(link =>
            string.Equals(link.Provider, "telegram", StringComparison.OrdinalIgnoreCase));
        if (telegramLink is null)
        {
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelLinkRequired"];
            await LoadPageDataAsync();
            return Page();
        }

        return await CheckChannelMembershipAndGrantAsync(access.Settings, telegramLink.ProviderSub);
    }

    private async Task<IActionResult> CheckChannelMembershipAndGrantAsync(
        TelegramChannelBonusSettings settings,
        string telegramUserId)
    {
        var userId = User.GetUserId();
        var ct = HttpContext.RequestAborted;

        if (_billingProvider is null || _telegramChannelMembershipClient is null ||
            !_telegramChannelMembershipClient.IsConfigured)
        {
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelCheckUnavailable"];
            await LoadPageDataAsync();
            return Page();
        }

        try
        {
            var existing = await _billingProvider.GetTelegramChannelBonusStatusAsync(userId, ct);
            if (existing.HasBonus)
            {
                TelegramChannelMessage = _localizer["Settings_TelegramChannelAlreadyGranted"];
                await LoadPageDataAsync();
                return Page();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to read Telegram channel bonus status. UserId={UserId}", userId);
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelCheckFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        TelegramChannelMemberCheckResult check;
        try
        {
            check = await _telegramChannelMembershipClient.CheckAsync(settings.ChatId, telegramUserId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Telegram channel membership check failed unexpectedly. UserId={UserId}", userId);
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelCheckFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        if (!check.Succeeded)
        {
            logger.LogWarning("Telegram channel membership check failed. ErrorCode={ErrorCode}", check.ErrorCode);
            TelegramChannelErrorMessage = check.ErrorCode is "not_configured" or "unavailable" or "network_error"
                ? _localizer["Settings_TelegramChannelCheckUnavailable"]
                : _localizer["Settings_TelegramChannelCheckFailed"];
            await LoadPageDataAsync();
            return Page();
        }

        if (!check.IsMember)
        {
            TelegramChannelMessage = _localizer["Settings_TelegramChannelNotSubscribed"];
            await LoadPageDataAsync();
            return Page();
        }

        var granted = false;
        try
        {
            var grant = await _billingProvider.GrantTelegramChannelBonusAsync(userId, settings.AmountUsd, ct);
            if (!string.IsNullOrEmpty(grant.ErrorCode))
            {
                logger.LogWarning("Telegram channel bonus grant failed. ErrorCode={ErrorCode}", grant.ErrorCode);
                TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelGrantFailed"];
            }
            else if (grant.Granted)
            {
                granted = true;
                TelegramChannelMessage = _localizer["Settings_TelegramChannelGranted",
                    settings.AmountUsd.ToString("0.00", CultureInfo.InvariantCulture)];
            }
            else
            {
                granted = true;
                TelegramChannelMessage = _localizer["Settings_TelegramChannelAlreadyGranted"];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Telegram channel bonus grant failed. UserId={UserId}", userId);
            TelegramChannelErrorMessage = _localizer["Settings_TelegramChannelGrantFailed"];
        }

        await LoadPageDataAsync();
        if (granted)
            TelegramChannelBonusGranted = true;
        return Page();
    }

    private async Task<(TelegramChannelBonusSettings Settings, UserInfo? User, IActionResult? Failure)> LoadChannelBonusAccessAsync()
    {
        var settings = await LoadTelegramChannelPromoSettingsAsync();
        if (!settings.Enabled || !settings.IsChannelConfigured)
            return (settings, null, NotFound());

        var user = await LoadCurrentUserAsync();
        if (user is null)
            return (settings, null, new StatusCodeResult(StatusCodes.Status403Forbidden));
        if (!string.Equals(user.Status, "Active", StringComparison.OrdinalIgnoreCase))
            return (settings, user, new StatusCodeResult(StatusCodes.Status403Forbidden));

        var isAdmin = string.Equals(user.Role, "Admin", StringComparison.OrdinalIgnoreCase);
        if (settings.AdminOnly && !isAdmin)
            return (settings, user, new StatusCodeResult(StatusCodes.Status403Forbidden));

        return (settings, user, null);
    }

    private async Task<UserInfo?> LoadCurrentUserAsync()
    {
        try
        {
            return await authProvider.GetUserAsync(User.GetUserId(), HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to load user profile. UserId={UserId}", User.GetUserId());
            return null;
        }
    }

    private async Task<TelegramChannelBonusSettings> LoadTelegramChannelPromoSettingsAsync()
    {
        if (_billingProvider is null)
            return TelegramChannelBonusSettings.Disabled;

        try
        {
            var ct = HttpContext.RequestAborted;
            var enabledRaw = await _billingProvider.GetPlatformSettingAsync(
                PlatformSettingKeys.PromotionsTelegramChannelEnabled, ct);
            var amountRaw = await _billingProvider.GetPlatformSettingAsync(
                PlatformSettingKeys.PromotionsTelegramChannelAmountUsd, ct);
            var urlRaw = await _billingProvider.GetPlatformSettingAsync(
                PlatformSettingKeys.PromotionsTelegramChannelUrl, ct);
            var chatIdRaw = await _billingProvider.GetPlatformSettingAsync(
                PlatformSettingKeys.PromotionsTelegramChannelChatId, ct);
            var adminOnlyRaw = await _billingProvider.GetPlatformSettingAsync(
                PlatformSettingKeys.PromotionsTelegramChannelAdminOnly, ct);

            var enabled = bool.TryParse(enabledRaw, out var enabledValue) && enabledValue;
            var amount = decimal.TryParse(amountRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var amountValue)
                ? amountValue
                : TelegramChannelBonusSettings.DefaultAmountUsd;
            var adminOnly = adminOnlyRaw is null
                ? true
                : !bool.TryParse(adminOnlyRaw, out var adminOnlyValue) || adminOnlyValue;

            if (!TelegramChannelBonusSettingsRules.TryNormalize(
                    enabled, amount, urlRaw, chatIdRaw, adminOnly, out var settings, out _))
            {
                return TelegramChannelBonusSettings.Disabled;
            }

            return settings;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to load Telegram channel bonus settings.");
            return TelegramChannelBonusSettings.Disabled;
        }
    }

    private static bool IsChannelBonusEligible(TelegramChannelBonusSettings settings, UserInfo? user)
    {
        if (!settings.Enabled || !settings.IsChannelConfigured || user is null)
            return false;
        if (!string.Equals(user.Status, "Active", StringComparison.OrdinalIgnoreCase))
            return false;

        var isAdmin = string.Equals(user.Role, "Admin", StringComparison.OrdinalIgnoreCase);
        return isAdmin || !settings.AdminOnly;
    }

    private async Task LoadPageDataAsync()
    {
        var requestCulture = HttpContext.Features.Get<IRequestCultureFeature>()?.RequestCulture?.Culture?.TwoLetterISOLanguageName;
        if (SupportedCultures.IsSupported(requestCulture))
            SelectedLanguage = requestCulture!;

        var user = await LoadCurrentUserAsync();
        if (user != null)
            SelectedCurrency = user.DisplayCurrency;

        var channelSettings = await LoadTelegramChannelPromoSettingsAsync();
        var eligible = IsChannelBonusEligible(channelSettings, user);
        TelegramChannelBonusVisible = eligible;

        TelegramLinks = [];
        if (eligible)
        {
            TelegramChannelBonusUrl = channelSettings.Url;
            TelegramChannelBonusAmountDisplay = channelSettings.AmountUsd.ToString("0.00", CultureInfo.InvariantCulture);
            TelegramChannelCheckAvailable = _telegramChannelMembershipClient?.IsConfigured == true;
        }

        if (!(TelegramEnabled && IsAdmin) && !eligible)
            return;

        try
        {
            var links = await authProvider.ListExternalProvidersAsync(User.GetUserId(), HttpContext.RequestAborted);
            TelegramLinks = links
                .Where(link => string.Equals(link.Provider, "telegram", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to load linked external providers. UserId={UserId}", User.GetUserId());
        }

        if (!eligible)
            return;

        TelegramChannelTelegramLinked = TelegramLinks.Count > 0;
        TelegramChannelTelegramUserId = TelegramLinks.FirstOrDefault()?.ProviderSub;
        if (_billingProvider is null)
            return;

        try
        {
            var status = await _billingProvider.GetTelegramChannelBonusStatusAsync(
                User.GetUserId(), HttpContext.RequestAborted);
            TelegramChannelBonusGranted = status.HasBonus;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to load Telegram channel bonus status. UserId={UserId}", User.GetUserId());
        }
    }

    public class PasswordInputModel
    {
        [Required(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Required")]
        public string CurrentPassword { get; set; } = "";

        [Required(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Required")]
        [MinLength(12, ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_PasswordMin12")]
        public string NewPassword { get; set; } = "";

        [Required(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Required")]
        [Compare(nameof(NewPassword), ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_PasswordsMismatch")]
        public string ConfirmNewPassword { get; set; } = "";
    }
}
