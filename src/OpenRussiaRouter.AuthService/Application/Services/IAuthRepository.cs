using OpenRussiaRouter.AuthService.Domain.Entities;

namespace OpenRussiaRouter.AuthService.Application.Services;

public interface IAuthRepository
{
    Task AddInviteAsync(Invite invite, CancellationToken ct = default);

    Task<Invite?> GetInviteByTokenHashAsync(string tokenHash, CancellationToken ct = default);

    Task AddUserAndMarkInviteUsedAsync(UserAccount user, Invite invite, CancellationToken ct = default);

    Task<UserAccount?> GetUserAsync(string userId, CancellationToken ct = default);

    Task<UserAccount?> GetUserByEmailAsync(string email, CancellationToken ct = default);

    Task<(IReadOnlyCollection<UserAccount> Items, bool HasMore)> ListUsersAsync(int limit, string? afterUserId = null, CancellationToken ct = default);

    Task UpdateUserAsync(UserAccount user, CancellationToken ct = default);

    Task<int> CountApiKeysAsync(string userId, CancellationToken ct = default);

    Task AddApiKeyAsync(ApiKey apiKey, CancellationToken ct = default);

    /// <summary>
    /// Atomically checks the API key count against <paramref name="maxApiKeys"/> and inserts
    /// the key only if the limit has not been reached. Returns true if the key was inserted,
    /// false if the limit would be exceeded.
    /// </summary>
    Task<bool> TryAddApiKeyAsync(ApiKey apiKey, int maxApiKeys, CancellationToken ct = default);

    Task<ApiKey?> GetApiKeyAsync(string apiKeyId, CancellationToken ct = default);

    Task<(IReadOnlyCollection<ApiKey> Items, bool HasMore)> ListApiKeysAsync(string userId, int limit, string? afterApiKeyId = null, bool includeDeleted = false, CancellationToken ct = default);

    Task<bool> RenameApiKeyAsync(string userId, string apiKeyId, string name, CancellationToken ct = default);

    Task<bool> DisableApiKeyAsync(string userId, string apiKeyId, DateTimeOffset disabledAtUtc, CancellationToken ct = default);

    Task<bool> EnableApiKeyAsync(string userId, string apiKeyId, CancellationToken ct = default);

    Task<bool> DeleteApiKeyAsync(string userId, string apiKeyId, DateTimeOffset deletedAtUtc, CancellationToken ct = default);

    Task<IReadOnlyCollection<(string Prefix, string SecretHash)>> ListActiveApiKeyHashesAsync(CancellationToken ct = default);

    Task<string?> GetFirstActiveApiKeyRawAsync(string userId, CancellationToken ct = default);

    Task<IReadOnlyCollection<(string ApiKeyId, string RawKey, string UserId, string Name)>> ListAllActiveApiKeysRawAsync(CancellationToken ct = default);

    Task<IReadOnlyCollection<(string ApiKeyId, string RawKey, string UserId, string Name, bool IsActive)>> ListAllNonDeletedApiKeysRawAsync(CancellationToken ct = default);

    Task<ApiKey?> FindActiveApiKeyBySecretHashAsync(string secretHash, CancellationToken ct = default);

    Task MarkApiKeyUsedAsync(string apiKeyId, DateTimeOffset lastUsedAtUtc, CancellationToken ct = default);

    Task<ExternalLogin?> GetExternalLoginAsync(string provider, string providerSub, CancellationToken ct = default);

    Task AddExternalLoginAsync(ExternalLogin login, CancellationToken ct = default);

    Task AddUserWithExternalLoginAsync(UserAccount user, ExternalLogin login, CancellationToken ct = default);

    Task<IReadOnlyCollection<ExternalLogin>> ListExternalLoginsByUserAsync(string userId, CancellationToken ct = default);

    /// <summary>
    /// Inserts a link unless the unique <c>(provider, provider_sub)</c> pair already exists.
    /// Returns false on conflict instead of throwing so callers can report a stable error code.
    /// </summary>
    Task<bool> TryAddExternalLoginAsync(ExternalLogin login, CancellationToken ct = default);

    /// <summary>Removes a link only when it belongs to <paramref name="userId"/>.</summary>
    Task<bool> RemoveExternalLoginAsync(string userId, string provider, string providerSub, CancellationToken ct = default);

    Task AddUserWithEmailVerificationAsync(UserAccount user, EmailVerification verification, CancellationToken ct = default);

    Task<EmailVerification?> GetEmailVerificationAsync(string userId, CancellationToken ct = default);

    Task UpdateEmailVerificationAsync(EmailVerification verification, CancellationToken ct = default);

    Task ActivateUserAndDeleteVerificationAsync(string userId, CancellationToken ct = default);

    Task UpdateLoginThrottleAsync(string userId, int failedLoginCount, DateTimeOffset? lockedUntilUtc, CancellationToken ct = default);

    /// <summary>Sets a new password hash and clears the login throttle.</summary>
    Task UpdatePasswordHashAsync(string userId, string passwordHash, CancellationToken ct = default);

    Task UpsertPasswordResetAsync(EmailVerification reset, CancellationToken ct = default);

    Task<EmailVerification?> GetPasswordResetAsync(string userId, CancellationToken ct = default);

    Task UpdatePasswordResetAsync(EmailVerification reset, CancellationToken ct = default);

    /// <summary>Sets the new password hash, clears the login throttle and removes the pending reset, atomically.</summary>
    Task UpdatePasswordAndDeleteResetAsync(string userId, string passwordHash, CancellationToken ct = default);
}
