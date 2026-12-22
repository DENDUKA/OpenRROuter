using System.Globalization;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using AspNet.Security.OAuth.Yandex;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp;

namespace OpenRussiaRouter.WebApp.Pages;

public class LoginModel : PageModelBase
{
    private readonly AuthProvider _authClient;
    private readonly IStringLocalizer<SharedResource> _localizer;
    private readonly ILogger<LoginModel> _logger;
    private readonly TelegramLoginVerifier? _telegramVerifier;

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty]
    public TelegramLoginInput TelegramInput { get; set; } = new();

    [TempData]
    public string? ErrorMessage { get; set; }

    public string? ReturnUrl { get; set; }

    public bool GoogleEnabled { get; }
    public bool YandexEnabled { get; }
    public bool TelegramEnabled { get; }
    public string TelegramBotUsername { get; }

    public LoginModel(AuthProvider AuthProvider, IStringLocalizer<SharedResource> localizer, ILogger<LoginModel> logger, IConfiguration configuration, TelegramLoginVerifier? telegramVerifier = null)
    {
        _authClient = AuthProvider;
        _localizer = localizer;
        _logger = logger;
        _telegramVerifier = telegramVerifier;
        GoogleEnabled = !string.IsNullOrWhiteSpace(configuration["Google:ClientId"])
                     && !string.IsNullOrWhiteSpace(configuration["Google:ClientSecret"]);
        YandexEnabled = !string.IsNullOrWhiteSpace(configuration["Yandex:ClientId"])
                     && !string.IsNullOrWhiteSpace(configuration["Yandex:ClientSecret"]);
        TelegramBotUsername = configuration["Telegram:BotUsername"] ?? "";
        TelegramEnabled = !string.IsNullOrWhiteSpace(configuration["Telegram:BotToken"])
                       && !string.IsNullOrWhiteSpace(TelegramBotUsername);
    }

    public IActionResult OnGet(string? returnUrl = null, string? error = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            var role = User.FindFirstValue(ClaimTypes.Role);
            return RedirectTo(string.IsNullOrEmpty(role) ? "/Workspace" : $"/{role}");
        }

        if (error == "oauth_failed")
        {
            ErrorMessage = _localizer["Auth_LoginFailed"];
        }
        else if (error == "telegram_failed")
        {
            ErrorMessage = _localizer["Auth_TelegramFailed"];
        }

        ReturnUrl = returnUrl;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (!ModelState.IsValid) return Page();

        try
        {
            var response = await _authClient.LoginAsync(Input.Email, Input.Password);
            await IssueCookieAsync(response);

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            return RedirectTo(response.Role);
        }
        catch (AuthException ex)
        {
            if (ex.ErrorCode == "email_not_verified")
            {
                // Account exists but the email was never confirmed — send them to the
                // verify page (where they can enter or resend the code).
                TempData["StatusMessage"] = _localizer["Auth_EmailNotVerified"].Value;
                return RedirectToPage("/VerifyEmail", new { email = Input.Email });
            }

            ErrorMessage = ex.ErrorCode switch
            {
                "invalid_credentials" => _localizer["Auth_InvalidCredentials"],
                "user_disabled" => _localizer["Auth_UserDisabled"],
                "account_locked" => _localizer["Auth_AccountLocked"],
                _ => _localizer["Auth_LoginFailed"]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during login. Email={Email}", Input.Email);
            ErrorMessage = _localizer["Auth_LoginError"];
        }

        return Page();
    }

    public IActionResult OnPostGoogle()
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectTo(User.FindFirstValue(ClaimTypes.Role));

        var props = new AuthenticationProperties
        {
            RedirectUri = "/Login/ExternalCallback",
            Items =
            {
                ["provider"] = "google",
                ["culture"] = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            }
        };
        return Challenge(props, GoogleDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Telegram Login Widget callback form. The widget payload is verified server-side
    /// (signature + freshness); the RPC signs in only an already linked Telegram account of an
    /// existing administrator and never creates or links accounts itself.
    /// </summary>
    public async Task<IActionResult> OnPostTelegramAsync(string? returnUrl = null)
    {
        if (!TelegramEnabled || _telegramVerifier is null)
            return NotFound();

        if (User.Identity?.IsAuthenticated == true)
            return RedirectTo(User.FindFirstValue(ClaimTypes.Role));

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
            _logger.LogWarning("Telegram login rejected. ErrorCode={ErrorCode}", verification.ErrorCode);
            ErrorMessage = verification.ErrorCode == TelegramLoginVerifier.ErrorExpired
                ? _localizer["Auth_TelegramExpired"]
                : _localizer["Auth_TelegramFailed"];
            ReturnUrl = returnUrl;
            return Page();
        }

        try
        {
            var response = await _authClient.LoginWithLinkedExternalProviderAsync(
                "telegram",
                verification.TelegramUserId!,
                HttpContext.RequestAborted);
            await IssueCookieAsync(response);

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            return RedirectTo(response.Role);
        }
        catch (AuthException ex)
        {
            _logger.LogWarning("Telegram login failed. ErrorCode={ErrorCode}", ex.ErrorCode);
            ErrorMessage = ex.ErrorCode switch
            {
                "external_login_not_linked" => _localizer["Auth_TelegramNotLinked"],
                "telegram_admin_only" => _localizer["Auth_TelegramAdminOnly"],
                "user_disabled" => _localizer["Auth_UserDisabled"],
                _ => _localizer["Auth_TelegramFailed"]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during Telegram login.");
            ErrorMessage = _localizer["Auth_LoginError"];
        }

        ReturnUrl = returnUrl;
        return Page();
    }

    public IActionResult OnPostYandex()
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectTo(User.FindFirstValue(ClaimTypes.Role));

        var props = new AuthenticationProperties
        {
            RedirectUri = "/Login/ExternalCallback",
            Items =
            {
                ["provider"] = "yandex",
                ["culture"] = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            }
        };
        return Challenge(props, YandexAuthenticationDefaults.AuthenticationScheme);
    }

    private IActionResult RedirectTo(string? role) =>
        role == "Admin" ? RedirectToPage("/Admin/Index") : RedirectToPage("/Workspace/ApiKeys");

    private async Task IssueCookieAsync(LoginResponse response)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, response.UserId),
            new Claim(ClaimTypes.Email, response.Email),
            new Claim(ClaimTypes.Role, response.Role),
            new Claim("session_token", response.SessionToken)
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30) });
    }

    public class InputModel
    {
        [Required(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Required")]
        [EmailAddress(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Email")]
        public string Email { get; set; } = "";

        [Required(ErrorMessageResourceType = typeof(SharedResource), ErrorMessageResourceName = "Validation_Required")]
        public string Password { get; set; } = "";
    }
}
