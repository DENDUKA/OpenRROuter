using OpenRussiaRouter.AuthService.Application.Services;
using OpenRussiaRouter.AuthService.Domain.Entities;
using OpenRussiaRouter.AuthService.Domain.Enums;

namespace OpenRussiaRouter.AuthService.Infrastructure.Repository;

public sealed class InMemoryAuthRepository : IAuthRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<string, UserAccount> _users = [];
    private readonly List<Invite> _invites = [];
    private readonly List<ApiKey> _apiKeys = [];
    private readonly List<ExternalLogin> _externalLogins = [];
    private readonly Dictionary<string, EmailVerification> _emailVerifications = [];
    private readonly Dictionary<string, EmailVerification> _passwordResets = [];

    public Task AddInviteAsync(Invite invite, CancellationToken ct = default)
    {
        lock (_gate) { _invites.Add(invite); }
        return Task.CompletedTask;
    }

    public Task<Invite?> GetInviteByTokenHashAsync(string tokenHash, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_invites.SingleOrDefault(i => i.TokenHash == tokenHash));
        }
    }

    public Task AddUserAndMarkInviteUsedAsync(UserAccount user, Invite invite, CancellationToken ct = default)
    {
        lock (_gate) { _users[user.Id] = user; }
        return Task.CompletedTask;
    }

    public Task<UserAccount?> GetUserAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate) { return Task.FromResult(_users.GetValueOrDefault(userId)); }
    }

    public Task<UserAccount?> GetUserByEmailAsync(string email, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_users.Values.SingleOrDefault(u => u.Email == email.ToLowerInvariant()));
        }
    }

    public Task<(IReadOnlyCollection<UserAccount> Items, bool HasMore)> ListUsersAsync(int limit, string? afterUserId = null, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var query = _users.Values.OrderByDescending(u => u.CreatedAtUtc).AsEnumerable();
            
            if (!string.IsNullOrEmpty(afterUserId))
            {
                var user = _users.GetValueOrDefault(afterUserId);
                if (user != null)
                {
                    query = query.Where(u => u.CreatedAtUtc < user.CreatedAtUtc || (u.CreatedAtUtc == user.CreatedAtUtc && string.Compare(u.Id, user.Id, StringComparison.Ordinal) < 0));
                }
            }

            var items = query.Take(limit + 1).ToList();
            var hasMore = items.Count > limit;
            if (hasMore) items = items.Take(limit).ToList();
            return Task.FromResult(((IReadOnlyCollection<UserAccount>)items, hasMore));
        }
    }

    public Task UpdateUserAsync(UserAccount user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            if (_users.ContainsKey(user.Id))
            {
                _users[user.Id] = user;
            }
        }
        return Task.CompletedTask;
    }

    public Task<int> CountApiKeysAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_apiKeys.Count(k => k.UserId == userId && !k.IsDeleted));
        }
    }

    public Task AddApiKeyAsync(ApiKey apiKey, CancellationToken ct = default)
    {
        lock (_gate) { _apiKeys.Add(apiKey); }
        return Task.CompletedTask;
    }

    public Task<bool> TryAddApiKeyAsync(ApiKey apiKey, int maxApiKeys, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var currentCount = _apiKeys.Count(k => k.UserId == apiKey.UserId && !k.IsDeleted);
            if (currentCount >= maxApiKeys)
                return Task.FromResult(false);
            _apiKeys.Add(apiKey);
            return Task.FromResult(true);
        }
    }

    public Task<ApiKey?> GetApiKeyAsync(string apiKeyId, CancellationToken ct = default)
    {
        lock (_gate) { return Task.FromResult(_apiKeys.SingleOrDefault(k => k.Id == apiKeyId)); }
    }

    public Task<(IReadOnlyCollection<ApiKey> Items, bool HasMore)> ListApiKeysAsync(string userId, int limit, string? afterApiKeyId = null, bool includeDeleted = false, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var query = _apiKeys
                .Where(k => k.UserId == userId && (includeDeleted || !k.IsDeleted))
                .OrderByDescending(k => k.CreatedAtUtc)
                .ThenByDescending(k => k.Id)
                .AsEnumerable();
            
            if (afterApiKeyId != null)
            {
                var key = _apiKeys.FirstOrDefault(k => k.Id == afterApiKeyId);
                if (key != null)
                {
                    query = query.Where(k => k.CreatedAtUtc < key.CreatedAtUtc || (k.CreatedAtUtc == key.CreatedAtUtc && string.Compare(k.Id, key.Id, StringComparison.Ordinal) < 0));
                }
            }
                
            var items = query.Take(limit + 1).ToList();
            var hasMore = items.Count > limit;
            if (hasMore) items = items.Take(limit).ToList();
            return Task.FromResult(((IReadOnlyCollection<ApiKey>)items, hasMore));
        }
    }

    public Task<bool> RenameApiKeyAsync(string userId, string apiKeyId, string name, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.SingleOrDefault(k => k.UserId == userId && k.Id == apiKeyId && k.IsActive);
            if (key is null) return Task.FromResult(false);
            key.Rename(name);
            return Task.FromResult(true);
        }
    }

    public Task<bool> DisableApiKeyAsync(string userId, string apiKeyId, DateTimeOffset disabledAtUtc, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.FirstOrDefault(k => k.UserId == userId && k.Id == apiKeyId);
            if (key is null || key.DisabledAtUtc.HasValue)
            {
                return Task.FromResult(false);
            }

            key.Disable(disabledAtUtc);
            return Task.FromResult(true);
        }
    }

    public Task<bool> EnableApiKeyAsync(string userId, string apiKeyId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.FirstOrDefault(k => k.UserId == userId && k.Id == apiKeyId);
            if (key is null || !key.DisabledAtUtc.HasValue)
            {
                return Task.FromResult(false);
            }

            key.Enable();
            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteApiKeyAsync(string userId, string apiKeyId, DateTimeOffset deletedAtUtc, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.SingleOrDefault(k => k.UserId == userId && k.Id == apiKeyId);
            if (key is null || key.IsActive || key.IsDeleted) return Task.FromResult(false);
            key.Delete(deletedAtUtc);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyCollection<(string Prefix, string SecretHash)>> ListActiveApiKeyHashesAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyCollection<(string, string)> result = _apiKeys
                .Where(k => k.DisabledAtUtc is null)
                .Select(k => (k.Prefix, k.SecretHash))
                .ToArray();
            return Task.FromResult(result);
        }
    }

    public Task<string?> GetFirstActiveApiKeyRawAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var raw = _apiKeys
                .Where(k => k.UserId == userId && k.DisabledAtUtc is null && k.RawKey is not null)
                .OrderByDescending(k => k.CreatedAtUtc)
                .Select(k => k.RawKey)
                .FirstOrDefault();
            return Task.FromResult(raw);
        }
    }

    public Task<IReadOnlyCollection<(string ApiKeyId, string RawKey, string UserId, string Name)>> ListAllActiveApiKeysRawAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyCollection<(string, string, string, string)> result = _apiKeys
                .Where(k => k.DisabledAtUtc is null && k.RawKey is not null && _users.TryGetValue(k.UserId, out var user) && user.Status == UserStatus.Active)
                .Select(k => (k.Id, k.RawKey!, k.UserId, k.Name))
                .ToArray();
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyCollection<(string ApiKeyId, string RawKey, string UserId, string Name, bool IsActive)>> ListAllNonDeletedApiKeysRawAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyCollection<(string, string, string, string, bool)> result = _apiKeys
                .Where(k => k.DeletedAtUtc is null && k.RawKey is not null)
                .Select(k =>
                {
                    var isUserActive = _users.TryGetValue(k.UserId, out var user) && user.Status == UserStatus.Active;
                    return (k.Id, k.RawKey!, k.UserId, k.Name, k.IsActive && isUserActive);
                })
                .ToArray();
            return Task.FromResult(result);
        }
    }

    public Task<ApiKey?> FindActiveApiKeyBySecretHashAsync(string secretHash, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.SingleOrDefault(k => k.SecretHash == secretHash && k.IsActive);
            if (key is not null && _users.TryGetValue(key.UserId, out var user) && user.Status != UserStatus.Active)
            {
                return Task.FromResult<ApiKey?>(null);
            }
            return Task.FromResult(key);
        }
    }



    public Task MarkApiKeyUsedAsync(string apiKeyId, DateTimeOffset lastUsedAtUtc, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var key = _apiKeys.SingleOrDefault(k => k.Id == apiKeyId);
            if (key is { IsActive: true }) key.MarkUsed(lastUsedAtUtc);
        }
        return Task.CompletedTask;
    }

    public Task<ExternalLogin?> GetExternalLoginAsync(string provider, string providerSub, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_externalLogins.SingleOrDefault(l => l.Provider == provider && l.ProviderSub == providerSub));
        }
    }

    public Task AddExternalLoginAsync(ExternalLogin login, CancellationToken ct = default)
    {
        lock (_gate) { _externalLogins.Add(login); }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<ExternalLogin>> ListExternalLoginsByUserAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyCollection<ExternalLogin> result = _externalLogins
                .Where(l => l.UserId == userId)
                .OrderBy(l => l.CreatedAtUtc)
                .ThenBy(l => l.Id, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(result);
        }
    }

    public Task<bool> TryAddExternalLoginAsync(ExternalLogin login, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(login);
        lock (_gate)
        {
            if (_externalLogins.Any(l => l.Provider == login.Provider && l.ProviderSub == login.ProviderSub))
                return Task.FromResult(false);
            _externalLogins.Add(login);
            return Task.FromResult(true);
        }
    }

    public Task<bool> RemoveExternalLoginAsync(string userId, string provider, string providerSub, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var index = _externalLogins.FindIndex(l =>
                l.UserId == userId && l.Provider == provider && l.ProviderSub == providerSub);
            if (index < 0) return Task.FromResult(false);
            _externalLogins.RemoveAt(index);
            return Task.FromResult(true);
        }
    }

    public Task AddUserWithExternalLoginAsync(UserAccount user, ExternalLogin login, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _users[user.Id] = user;
            _externalLogins.Add(login);
        }
        return Task.CompletedTask;
    }

    public Task AddUserWithEmailVerificationAsync(UserAccount user, EmailVerification verification, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _users[user.Id] = user;
            _emailVerifications[verification.UserId] = verification;
        }
        return Task.CompletedTask;
    }

    public Task<EmailVerification?> GetEmailVerificationAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate) { return Task.FromResult(_emailVerifications.GetValueOrDefault(userId)); }
    }

    public Task UpdateEmailVerificationAsync(EmailVerification verification, CancellationToken ct = default)
    {
        lock (_gate) { _emailVerifications[verification.UserId] = verification; }
        return Task.CompletedTask;
    }

    public Task ActivateUserAndDeleteVerificationAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_users.TryGetValue(userId, out var user)) user.Activate();
            _emailVerifications.Remove(userId);
        }
        return Task.CompletedTask;
    }

    public Task UpdateLoginThrottleAsync(string userId, int failedLoginCount, DateTimeOffset? lockedUntilUtc, CancellationToken ct = default)
    {
        // The in-memory store keeps live domain objects, so the mutated UserAccount
        // already carries the new counters; nothing to copy.
        return Task.CompletedTask;
    }

    public Task UpdatePasswordHashAsync(string userId, string passwordHash, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_users.TryGetValue(userId, out var user))
            {
                _users[userId] = WithPasswordHash(user, passwordHash);
            }
        }
        return Task.CompletedTask;
    }

    public Task UpsertPasswordResetAsync(EmailVerification reset, CancellationToken ct = default)
    {
        lock (_gate) { _passwordResets[reset.UserId] = reset; }
        return Task.CompletedTask;
    }

    public Task<EmailVerification?> GetPasswordResetAsync(string userId, CancellationToken ct = default)
    {
        lock (_gate) { return Task.FromResult(_passwordResets.GetValueOrDefault(userId)); }
    }

    public Task UpdatePasswordResetAsync(EmailVerification reset, CancellationToken ct = default)
    {
        lock (_gate) { _passwordResets[reset.UserId] = reset; }
        return Task.CompletedTask;
    }

    public Task UpdatePasswordAndDeleteResetAsync(string userId, string passwordHash, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_users.TryGetValue(userId, out var user))
            {
                _users[userId] = WithPasswordHash(user, passwordHash);
            }
            _passwordResets.Remove(userId);
        }
        return Task.CompletedTask;
    }

    private static UserAccount WithPasswordHash(UserAccount user, string passwordHash) =>
        UserAccount.Restore(
            user.Id,
            user.Email,
            user.Role,
            passwordHash,
            user.Status,
            user.CreatedAtUtc,
            user.DisplayName,
            user.MaxApiKeys,
            user.DisplayCurrency);
}
