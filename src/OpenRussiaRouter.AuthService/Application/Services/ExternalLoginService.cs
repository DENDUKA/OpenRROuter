using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenRussiaRouter.AuthService.Domain.Entities;
using OpenRussiaRouter.AuthService.Domain.Enums;
using OpenRussiaRouter.AuthService.Infrastructure.Security;
using OpenRussiaRouter.BuildingBlocks.Analytics;
using OpenRussiaRouter.BuildingBlocks.Errors;

namespace OpenRussiaRouter.AuthService.Application.Services;

public sealed class ExternalLoginService(
    IAuthRepository repository,
    ISecretGenerator secretGenerator,
    IProductAnalytics? productAnalytics = null,
    ILogger<ExternalLoginService>? logger = null)
{
    public const string TelegramProvider = "telegram";

    private const string SessionPrefix = "orr_session";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);

    public async Task<LoginResult> LoginOrRegisterAsync(
        string provider,
        string providerSub,
        string email,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        provider = NormalizeProvider(provider);
        if (provider == TelegramProvider)
        {
            // Telegram is linked explicitly by an administrator and signs in only through
            // LoginWithLinkedExternalProviderAsync. The legacy auto-link/create path must
            // never create, link or sign in a Telegram account.
            return LoginResult.Failed(AuthErrorCodes.TelegramAdminOnly);
        }
        if (provider.Length == 0 || string.IsNullOrWhiteSpace(providerSub))
            return LoginResult.Failed(ErrorCodes.ValidationFailed);

        var externalLogin = await repository.GetExternalLoginAsync(provider, providerSub, ct);
        UserAccount user;
        string? newlyCreatedUserId = null;
        string? activatedUserId = null;

        if (externalLogin is not null)
        {
            var existing = await repository.GetUserAsync(externalLogin.UserId, ct);
            if (existing is null || existing.Status == UserStatus.Disabled)
                return LoginResult.Failed(AuthErrorCodes.UserDisabled);
            user = existing;
        }
        else
        {
            var byEmail = await repository.GetUserByEmailAsync(email, ct);
            if (byEmail is not null)
            {
                if (byEmail.Status == UserStatus.Disabled)
                    return LoginResult.Failed(AuthErrorCodes.UserDisabled);
                if (byEmail.Status == UserStatus.PendingVerification)
                {
                    await repository.ActivateUserAndDeleteVerificationAsync(byEmail.Id, ct).ConfigureAwait(false);
                    byEmail.Activate();
                    activatedUserId = byEmail.Id;
                }
                var link = new ExternalLogin(
                    Guid.NewGuid().ToString("N"),
                    byEmail.Id,
                    provider,
                    providerSub,
                    nowUtc);
                await repository.AddExternalLoginAsync(link, ct).ConfigureAwait(false);
                user = byEmail;
            }
            else
            {
                var newUser = UserAccount.CreateForExternalLogin(
                    Guid.NewGuid().ToString("N"),
                    email,
                    UserRole.User,
                    nowUtc);
                var newLogin = new ExternalLogin(
                    Guid.NewGuid().ToString("N"),
                    newUser.Id,
                    provider,
                    providerSub,
                    nowUtc);
                await repository.AddUserWithExternalLoginAsync(newUser, newLogin, ct);
                user = newUser;
                newlyCreatedUserId = newUser.Id;
            }
        }

        var token = secretGenerator.Generate(SessionPrefix, 32);
        var session = new UserSession(token, user.Id, user.Role, nowUtc, nowUtc.Add(SessionLifetime));

        if (newlyCreatedUserId is not null)
        {
            EmitAnalytics(
                AnalyticsEvents.UserVerified,
                () => productAnalytics!.UserVerified(newlyCreatedUserId, provider));
        }
        else if (activatedUserId is not null)
        {
            EmitAnalytics(
                AnalyticsEvents.UserVerified,
                () => productAnalytics!.UserVerified(activatedUserId, provider));
        }

        // Same condition as the analytics emission above: only the branch that actually created
        // an account counts as a signup. Linking a provider to an account that registered by
        // password earlier is a login, and reporting it would inflate the funnel.
        return LoginResult.Success(session, isNewUser: newlyCreatedUserId is not null);
    }

    /// <summary>
    /// Signs in through an already linked external provider only. Never creates an account and
    /// never links by email. Telegram is additionally restricted to existing Admin accounts.
    /// </summary>
    public async Task<LinkedExternalLoginResult> LoginWithLinkedExternalProviderAsync(
        string provider,
        string providerSub,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        provider = NormalizeProvider(provider);
        providerSub = providerSub?.Trim() ?? string.Empty;
        if (provider.Length == 0 || providerSub.Length == 0)
            return LinkedExternalLoginResult.Failed(ErrorCodes.ValidationFailed);

        var externalLogin = await repository.GetExternalLoginAsync(provider, providerSub, ct);
        if (externalLogin is null)
            return LinkedExternalLoginResult.Failed(AuthErrorCodes.ExternalLoginNotLinked);

        var user = await repository.GetUserAsync(externalLogin.UserId, ct);
        if (user is null || user.Status == UserStatus.Disabled)
            return LinkedExternalLoginResult.Failed(AuthErrorCodes.UserDisabled);

        if (provider == TelegramProvider && user.Role != UserRole.Admin)
            return LinkedExternalLoginResult.Failed(AuthErrorCodes.TelegramAdminOnly);

        var token = secretGenerator.Generate(SessionPrefix, 32);
        var session = new UserSession(token, user.Id, user.Role, nowUtc, nowUtc.Add(SessionLifetime));
        return LinkedExternalLoginResult.Success(session, user.Email);
    }

    /// <summary>
    /// Links an external provider identity to an existing Active account. Any Active user may
    /// link Telegram (needed for channel-bonus verification); only sign-in through Telegram is
    /// restricted to administrators. A unique <c>(provider, provider_sub)</c> conflict is
    /// reported, never silently reassigned to another account.
    /// </summary>
    public async Task<ExternalProviderLinkResult> LinkExternalProviderAsync(
        string userId,
        string provider,
        string providerSub,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        provider = NormalizeProvider(provider);
        providerSub = providerSub?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(userId) || provider.Length == 0 || providerSub.Length == 0)
            return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);
        if (provider == TelegramProvider && !IsCanonicalTelegramUserId(providerSub))
            return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);

        var user = await repository.GetUserAsync(userId, ct);
        if (user is null)
            return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);
        if (user.Status == UserStatus.Disabled)
            return ExternalProviderLinkResult.Failed(AuthErrorCodes.UserDisabled);
        if (user.Status != UserStatus.Active)
            return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);

        var existing = await repository.GetExternalLoginAsync(provider, providerSub, ct);
        if (existing is not null)
        {
            return ExternalProviderLinkResult.Failed(existing.UserId == userId
                ? AuthErrorCodes.ExternalLoginAlreadyLinked
                : AuthErrorCodes.ExternalLoginConflict);
        }

        var login = new ExternalLogin(
            Guid.NewGuid().ToString("N"),
            userId,
            provider,
            providerSub,
            nowUtc);
        if (!await repository.TryAddExternalLoginAsync(login, ct).ConfigureAwait(false))
        {
            // Lost a race against a concurrent insert on the unique (provider, provider_sub) key.
            var current = await repository.GetExternalLoginAsync(provider, providerSub, ct);
            return ExternalProviderLinkResult.Failed(current?.UserId == userId
                ? AuthErrorCodes.ExternalLoginAlreadyLinked
                : AuthErrorCodes.ExternalLoginConflict);
        }

        return ExternalProviderLinkResult.Success();
    }

    /// <summary>
    /// Removes an external provider link owned by <paramref name="userId"/>. Any Active owner may
    /// unlink Telegram; Telegram sign-in remains admin-only.
    /// </summary>
    public async Task<ExternalProviderLinkResult> UnlinkExternalProviderAsync(
        string userId,
        string provider,
        string providerSub,
        CancellationToken ct = default)
    {
        provider = NormalizeProvider(provider);
        providerSub = providerSub?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(userId) || provider.Length == 0 || providerSub.Length == 0)
            return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);
        if (provider == TelegramProvider)
        {
            if (!IsCanonicalTelegramUserId(providerSub))
                return ExternalProviderLinkResult.Failed(ErrorCodes.ValidationFailed);

            var user = await repository.GetUserAsync(userId, ct);
            if (user is null || user.Status != UserStatus.Active)
                return ExternalProviderLinkResult.Failed(user?.Status == UserStatus.Disabled
                    ? AuthErrorCodes.UserDisabled
                    : ErrorCodes.ValidationFailed);
        }

        var removed = await repository.RemoveExternalLoginAsync(userId, provider, providerSub, ct).ConfigureAwait(false);
        return removed
            ? ExternalProviderLinkResult.Success()
            : ExternalProviderLinkResult.Failed(AuthErrorCodes.ExternalLoginNotFound);
    }

    public Task<IReadOnlyCollection<ExternalLogin>> ListExternalProvidersAsync(string userId, CancellationToken ct = default)
        => repository.ListExternalLoginsByUserAsync(userId, ct);

    private static string NormalizeProvider(string? provider)
        => provider?.Trim().ToLowerInvariant() ?? string.Empty;

    private static bool IsCanonicalTelegramUserId(string value)
    {
        if (value.Length == 0 || !value.All(char.IsAsciiDigit)
            || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0)
        {
            return false;
        }

        return value.Equals(parsed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private void EmitAnalytics(string eventName, Action emit)
        => productAnalytics.EmitSafe(logger, eventName, emit);
}

public sealed record LinkedExternalLoginResult(
    bool Succeeded,
    UserSession? Session,
    string? Email,
    string? ErrorCode,
    bool IsNewUser = false)
{
    public static LinkedExternalLoginResult Success(UserSession session, string email) =>
        new(true, session, email, null, IsNewUser: false);

    public static LinkedExternalLoginResult Failed(string errorCode) =>
        new(false, null, null, errorCode);
}

public sealed record ExternalProviderLinkResult(bool Succeeded, string? ErrorCode)
{
    public static ExternalProviderLinkResult Success() => new(true, null);

    public static ExternalProviderLinkResult Failed(string errorCode) => new(false, errorCode);
}
