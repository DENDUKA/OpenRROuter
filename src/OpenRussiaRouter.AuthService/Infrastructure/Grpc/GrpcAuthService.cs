using Grpc.Core;
using Microsoft.Extensions.Logging;
using OpenRussiaRouter.AuthService.Application.Services;
using OpenRussiaRouter.AuthService.Domain.Enums;
using OpenRussiaRouter.BuildingBlocks.Errors;
using OpenRussiaRouter.Contracts.Grpc.Auth.V1;
using AuthGrpc = OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService;

namespace OpenRussiaRouter.AuthService.Infrastructure.Grpc;

public sealed class GrpcAuthService(
    IAuthApiKeyValidator apiKeyValidator,
    IAuthRepository repository,
    AuthAccountApplicationService accounts,
    LoginService loginService,
    ExternalLoginService externalLoginService,
    ILogger<GrpcAuthService> logger) : AuthGrpc.AuthServiceBase
{
    private const int DefaultUsersPageSize = 100;

    public override async Task<ValidateApiKeyResponse> ValidateApiKey(
        ValidateApiKeyRequest request,
        ServerCallContext context)
    {
        var result = await apiKeyValidator.ValidateAsync(request.RawKey, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        return new ValidateApiKeyResponse
        {
            IsValid = result.IsValid,
            UserId = result.UserId ?? string.Empty,
            ApiKeyId = result.ApiKeyId ?? string.Empty,
            ApiKeyPrefix = result.ApiKeyPrefix ?? string.Empty,
            ErrorCode = result.ErrorCode ?? string.Empty,
            Role = result.Role ?? string.Empty
        };
    }

    public override async Task<LoginResponse> Login(
        LoginRequest request,
        ServerCallContext context)
    {
        var ct = context?.CancellationToken ?? CancellationToken.None;
        var user = await repository.GetUserByEmailAsync(request.Email, ct).ConfigureAwait(false);
        var throttleBefore = (user?.FailedLoginCount, user?.LockedUntilUtc);
        var result = loginService.Login(user, request.Password, DateTimeOffset.UtcNow, TimeSpan.FromDays(7));

        // LoginService mutates the failed-attempt counter / lockout on the entity;
        // persist only when this attempt actually changed it.
        if (user is not null && throttleBefore != (user.FailedLoginCount, user.LockedUntilUtc))
        {
            await repository.UpdateLoginThrottleAsync(user.Id, user.FailedLoginCount, user.LockedUntilUtc, ct).ConfigureAwait(false);
        }

        if (!result.Succeeded)
            return new LoginResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.AuthenticationRequired };

        return new LoginResponse
        {
            Succeeded = true,
            SessionToken = result.Session!.Token,
            UserId = result.Session.UserId,
            Role = result.Session.Role.ToString()
            // IsNewUser stays false: signing in never creates an account.
        };
    }

    public override async Task<RegisterUserResponse> RegisterUser(
        RegisterUserRequest request,
        ServerCallContext context)
    {
        var result = await accounts.RegisterUserAsync(
            request.Email,
            request.Password,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            logger.LogInformation("RegisterUser rejected. ErrorCode={ErrorCode}", result.ErrorCode);
            return new RegisterUserResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };
        }

        return new RegisterUserResponse
        {
            Succeeded = true,
            UserId = result.UserId,
            Email = result.Email,
            VerificationCode = result.RawCode
        };
    }

    public override async Task<LoginResponse> VerifyEmail(
        VerifyEmailRequest request,
        ServerCallContext context)
    {
        var result = await accounts.VerifyEmailAsync(
            request.Email,
            request.Code,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
            return new LoginResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };

        var session = loginService.IssueSession(result.User!, DateTimeOffset.UtcNow, TimeSpan.FromDays(7));
        return new LoginResponse
        {
            Succeeded = true,
            SessionToken = session.Token,
            UserId = session.UserId,
            Role = session.Role.ToString()
        };
    }

    public override async Task<ResendVerificationResponse> ResendVerification(
        ResendVerificationRequest request,
        ServerCallContext context)
    {
        var result = await accounts.ResendVerificationAsync(
            request.Email,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
            return new ResendVerificationResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };

        return new ResendVerificationResponse
        {
            Succeeded = true,
            Email = result.Email,
            VerificationCode = result.RawCode
        };
    }

    public override async Task<LoginResponse> LoginOrRegisterWithGoogle(
        LoginWithGoogleRequest request,
        ServerCallContext context)
    {
        var result = await externalLoginService.LoginOrRegisterAsync(
            "google",
            request.GoogleSub,
            request.Email,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
            return new LoginResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.AuthenticationRequired };

        return new LoginResponse
        {
            Succeeded = true,
            SessionToken = result.Session!.Token,
            UserId = result.Session.UserId,
            Role = result.Session.Role.ToString(),
            IsNewUser = result.IsNewUser
        };
    }

    public override async Task<LoginResponse> LoginOrRegisterWithExternalProvider(
        LoginWithExternalProviderRequest request,
        ServerCallContext context)
    {
        var result = await externalLoginService.LoginOrRegisterAsync(
            request.Provider,
            request.ProviderSub,
            request.Email,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
            return new LoginResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.AuthenticationRequired };

        return new LoginResponse
        {
            Succeeded = true,
            SessionToken = result.Session!.Token,
            UserId = result.Session.UserId,
            Role = result.Session.Role.ToString(),
            IsNewUser = result.IsNewUser
        };
    }

    public override async Task<LoginWithLinkedExternalProviderResponse> LoginWithLinkedExternalProvider(
        LoginWithLinkedExternalProviderRequest request,
        ServerCallContext context)
    {
        var result = await externalLoginService.LoginWithLinkedExternalProviderAsync(
            request.Provider,
            request.ProviderSub,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return new LoginWithLinkedExternalProviderResponse
            {
                Succeeded = false,
                ErrorCode = result.ErrorCode ?? ErrorCodes.AuthenticationRequired
            };
        }

        return new LoginWithLinkedExternalProviderResponse
        {
            Succeeded = true,
            SessionToken = result.Session!.Token,
            UserId = result.Session.UserId,
            Role = result.Session.Role.ToString(),
            Email = result.Email ?? string.Empty,
            // Linked-provider sign-in never creates an account.
            IsNewUser = false
        };
    }

    public override async Task<LinkExternalProviderResponse> LinkExternalProvider(
        LinkExternalProviderRequest request,
        ServerCallContext context)
    {
        var result = await externalLoginService.LinkExternalProviderAsync(
            request.UserId,
            request.Provider,
            request.ProviderSub,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        return new LinkExternalProviderResponse
        {
            Succeeded = result.Succeeded,
            ErrorCode = result.ErrorCode ?? string.Empty
        };
    }

    public override async Task<UnlinkExternalProviderResponse> UnlinkExternalProvider(
        UnlinkExternalProviderRequest request,
        ServerCallContext context)
    {
        var result = await externalLoginService.UnlinkExternalProviderAsync(
            request.UserId,
            request.Provider,
            request.ProviderSub,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        return new UnlinkExternalProviderResponse
        {
            Succeeded = result.Succeeded,
            ErrorCode = result.ErrorCode ?? string.Empty
        };
    }

    public override async Task<ListExternalProvidersResponse> ListExternalProviders(
        ListExternalProvidersRequest request,
        ServerCallContext context)
    {
        var logins = await externalLoginService.ListExternalProvidersAsync(
            request.UserId,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        var response = new ListExternalProvidersResponse();
        response.Providers.AddRange(logins.Select(login => new ExternalProviderInfo
        {
            Provider = login.Provider,
            ProviderSub = login.ProviderSub,
            CreatedAtUnixTimeSeconds = login.CreatedAtUtc.ToUnixTimeSeconds()
        }));
        return response;
    }

    public override async Task<CreateInviteResponse> CreateInvite(
        CreateInviteRequest request,
        ServerCallContext context)
    {
        try
        {
            var expiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(request.ExpiresAtUnixTimeSeconds);
            var created = await accounts.CreateInviteAsync(
                request.Email,
                ParseRole(request.Role),
                request.CreatedByAdminId,
                expiresAtUtc,
                DateTimeOffset.UtcNow,
                context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

            return new CreateInviteResponse
            {
                IsCreated = true,
                InviteId = created.Invite.Id,
                RawToken = created.RawToken,
                Email = created.Invite.Email,
                Role = created.Invite.Role.ToString(),
                ExpiresAtUnixTimeSeconds = created.Invite.ExpiresAtUtc.ToUnixTimeSeconds()
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "CreateInvite failed. Email: {Email}; Role: {Role}", request.Email, request.Role);
            return new CreateInviteResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<CompleteInviteResponse> CompleteInvite(
        CompleteInviteRequest request,
        ServerCallContext context)
    {
        try
        {
            var user = await accounts.CompleteInviteAsync(
                request.RawToken,
                request.Password,
                DateTimeOffset.UtcNow,
                context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

            return new CompleteInviteResponse
            {
                IsCompleted = true,
                UserId = user.Id,
                Email = user.Email,
                Role = user.Role.ToString()
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "CompleteInvite failed.");
            return new CompleteInviteResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<CreateApiKeyResponse> CreateApiKey(
        CreateApiKeyRequest request,
        ServerCallContext context)
    {
        var result = await accounts.CreateApiKeyAsync(
            request.UserId,
            request.Name,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            logger.LogWarning("CreateApiKey failed. UserId: {UserId}; Name: {Name}; Error: {Error}", request.UserId, request.Name, result.ErrorCode);
            return new CreateApiKeyResponse { ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };
        }

        return new CreateApiKeyResponse
        {
            IsCreated = true,
            ApiKeyId = result.Created!.ApiKey.Id,
            RawKey = result.Created.RawKey,
            Prefix = result.Created.ApiKey.Prefix,
            Name = result.Created.ApiKey.Name,
            CreatedAtUnixTimeSeconds = result.Created.ApiKey.CreatedAtUtc.ToUnixTimeSeconds()
        };
    }

    public override async Task<DisableApiKeyResponse> DisableApiKey(
        DisableApiKeyRequest request,
        ServerCallContext context)
    {
        try
        {
            await accounts.DisableApiKeyAsync(request.UserId, request.ApiKeyId, DateTimeOffset.UtcNow, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
            return new DisableApiKeyResponse { IsDisabled = true };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            logger.LogWarning(ex, "DisableApiKey failed. UserId: {UserId}; ApiKeyId: {ApiKeyId}", request.UserId, request.ApiKeyId);
            return new DisableApiKeyResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<EnableApiKeyResponse> EnableApiKey(
        EnableApiKeyRequest request,
        ServerCallContext context)
    {
        try
        {
            await accounts.EnableApiKeyAsync(request.UserId, request.ApiKeyId, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
            return new EnableApiKeyResponse { IsEnabled = true };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            logger.LogWarning(ex, "EnableApiKey failed. UserId: {UserId}; ApiKeyId: {ApiKeyId}", request.UserId, request.ApiKeyId);
            return new EnableApiKeyResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }


    public override async Task<DeleteApiKeyResponse> DeleteApiKey(
        DeleteApiKeyRequest request,
        ServerCallContext context)
    {
        try
        {
            await accounts.DeleteApiKeyAsync(request.UserId, request.ApiKeyId, DateTimeOffset.UtcNow, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
            return new DeleteApiKeyResponse { IsDeleted = true };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            logger.LogWarning(ex, "DeleteApiKey failed. UserId: {UserId}; ApiKeyId: {ApiKeyId}", request.UserId, request.ApiKeyId);
            return new DeleteApiKeyResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<ListApiKeysResponse> ListApiKeys(
        ListApiKeysRequest request,
        ServerCallContext context)
    {
        var keys = await accounts.ListApiKeysAsync(request.UserId, request.IncludeDeleted, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        return new ListApiKeysResponse
        {
            Keys =
            {
                keys.Select(k => new ApiKeyInfo
                {
                    Id = k.Id,
                    Name = k.Name,
                    Prefix = k.Prefix,
                    CreatedAtUnixTimeSeconds = k.CreatedAtUtc.ToUnixTimeSeconds(),
                    LastUsedAtUnixTimeSeconds = k.LastUsedAtUtc?.ToUnixTimeSeconds() ?? 0,
                    DisabledAtUnixTimeSeconds = k.DisabledAtUtc?.ToUnixTimeSeconds() ?? 0,
                    IsActive = k.IsActive,
                    IsDeleted = k.IsDeleted,
                    RawKey = k.RawKey ?? ""
                })
            }
        };
    }

    public override async Task<RenameApiKeyResponse> RenameApiKey(
        RenameApiKeyRequest request,
        ServerCallContext context)
    {
        try
        {
            await accounts.RenameApiKeyAsync(request.UserId, request.ApiKeyId, request.Name, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
            return new RenameApiKeyResponse { IsRenamed = true };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
        {
            logger.LogWarning(ex, "RenameApiKey failed. UserId: {UserId}; ApiKeyId: {ApiKeyId}; Name: {Name}", request.UserId, request.ApiKeyId, request.Name);
            return new RenameApiKeyResponse { ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<ListUsersResponse> ListUsers(
        ListUsersRequest request,
        ServerCallContext context)
    {
        var ct = context?.CancellationToken ?? CancellationToken.None;
        // Paged path only when the caller explicitly asks for it; a bare request keeps
        // the legacy single-page behavior for existing consumers (broadcast, summaries).
        var paged = request.PageSize > 0 || !string.IsNullOrEmpty(request.AfterUserId);
        var (users, hasMore) = paged
            ? await accounts.ListUsersPageAsync(request.PageSize > 0 ? request.PageSize : DefaultUsersPageSize, request.AfterUserId, ct).ConfigureAwait(false)
            : (await accounts.ListUsersAsync(ct).ConfigureAwait(false), false);
        return new ListUsersResponse
        {
            HasMore = hasMore,
            Users =
            {
                users.Select(u => new UserInfo
                {
                    Id = u.Id,
                    Email = u.Email,
                    Role = u.Role.ToString(),
                    Status = u.Status.ToString(),
                    CreatedAtUnixTimeSeconds = u.CreatedAtUtc.ToUnixTimeSeconds(),
                    DisplayName = u.DisplayName ?? "",
                    MaxApiKeys = u.MaxApiKeys,
                    DisplayCurrency = u.DisplayCurrency
                })
            }
        };
    }

    public override async Task<ListActiveApiKeyHashesResponse> ListActiveApiKeyHashes(
        ListActiveApiKeyHashesRequest request,
        ServerCallContext context)
    {
        var hashes = await repository.ListActiveApiKeyHashesAsync(context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        var response = new ListActiveApiKeyHashesResponse();
        response.Keys.AddRange(hashes.Select(h => new ApiKeyHashEntry
        {
            Prefix = h.Prefix,
            SecretHash = h.SecretHash
        }));
        return response;
    }

    public override async Task<GetFirstActiveApiKeyRawResponse> GetFirstActiveApiKeyRaw(
        GetFirstActiveApiKeyRawRequest request,
        ServerCallContext context)
    {
        var rawKey = await repository.GetFirstActiveApiKeyRawAsync(request.UserId, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        return new GetFirstActiveApiKeyRawResponse { RawKey = rawKey ?? string.Empty };
    }

    public override async Task<ListAllActiveApiKeysRawResponse> ListAllActiveApiKeysRaw(
        ListAllActiveApiKeysRawRequest request,
        ServerCallContext context)
    {
        var keys = await repository.ListAllActiveApiKeysRawAsync(context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        var response = new ListAllActiveApiKeysRawResponse();
        response.Keys.AddRange(keys.Select(k => new ActiveApiKeyRaw { ApiKeyId = k.ApiKeyId, RawKey = k.RawKey, UserId = k.UserId, Name = k.Name }));
        return response;
    }

    public override async Task<ListAllNonDeletedApiKeysRawResponse> ListAllNonDeletedApiKeysRaw(
        ListAllNonDeletedApiKeysRawRequest request,
        ServerCallContext context)
    {
        var keys = await repository.ListAllNonDeletedApiKeysRawAsync(context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        var response = new ListAllNonDeletedApiKeysRawResponse();
        response.Keys.AddRange(keys.Select(k => new NonDeletedApiKeyRaw
        {
            ApiKeyId = k.ApiKeyId,
            RawKey = k.RawKey,
            UserId = k.UserId,
            Name = k.Name,
            IsActive = k.IsActive
        }));
        return response;
    }

    public override async Task<GetUserResponse> GetUser(GetUserRequest request, ServerCallContext context)
    {
        var user = await repository.GetUserAsync(request.UserId, context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);
        if (user == null) return new GetUserResponse();

        return new GetUserResponse
        {
            User = new UserInfo
            {
                Id = user.Id,
                Email = user.Email,
                Role = user.Role.ToString(),
                Status = user.Status.ToString(),
                CreatedAtUnixTimeSeconds = user.CreatedAtUtc.ToUnixTimeSeconds(),
                DisplayName = user.DisplayName ?? "",
                MaxApiKeys = user.MaxApiKeys,
                DisplayCurrency = user.DisplayCurrency
            }
        };
    }

    public override async Task<UpdateUserResponse> UpdateUser(UpdateUserRequest request, ServerCallContext context)
    {
        var ct = context?.CancellationToken ?? CancellationToken.None;
        try
        {
            var currentUser = await repository.GetUserAsync(request.UserId, ct).ConfigureAwait(false);
            if (currentUser == null)
                return new UpdateUserResponse { Succeeded = false, ErrorCode = ErrorCodes.ValidationFailed };

            var displayName = request.HasDisplayName ? request.DisplayName : currentUser.DisplayName;
            var maxApiKeys = request.HasMaxApiKeys ? request.MaxApiKeys : currentUser.MaxApiKeys;
            var displayCurrency = request.HasDisplayCurrency ? request.DisplayCurrency : currentUser.DisplayCurrency;
            var status = request.HasStatus ? request.Status : null;

            await accounts.UpdateUserAsync(request.UserId, displayName, maxApiKeys, displayCurrency, status, ct).ConfigureAwait(false);

            return new UpdateUserResponse { Succeeded = true };
        }
        catch (InvalidOperationException)
        {
            return new UpdateUserResponse { Succeeded = false, ErrorCode = ErrorCodes.ValidationFailed };
        }
        catch (ArgumentException)
        {
            return new UpdateUserResponse { Succeeded = false, ErrorCode = ErrorCodes.ValidationFailed };
        }
    }

    public override async Task<ChangePasswordResponse> ChangePassword(
        ChangePasswordRequest request,
        ServerCallContext context)
    {
        var result = await accounts.ChangePasswordAsync(
            request.UserId,
            request.CurrentPassword,
            request.NewPassword,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        return result.Succeeded
            ? new ChangePasswordResponse { Succeeded = true }
            : new ChangePasswordResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };
    }

    public override async Task<RequestPasswordResetResponse> RequestPasswordReset(
        RequestPasswordResetRequest request,
        ServerCallContext context)
    {
        var result = await accounts.RequestPasswordResetAsync(
            request.Email,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        if (!result.Succeeded)
            return new RequestPasswordResetResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };

        return new RequestPasswordResetResponse
        {
            Succeeded = true,
            Email = result.Email,
            ResetCode = result.RawCode
        };
    }

    public override async Task<ResetPasswordResponse> ResetPassword(
        ResetPasswordRequest request,
        ServerCallContext context)
    {
        var result = await accounts.ResetPasswordAsync(
            request.Email,
            request.Code,
            request.NewPassword,
            DateTimeOffset.UtcNow,
            context?.CancellationToken ?? CancellationToken.None).ConfigureAwait(false);

        return result.Succeeded
            ? new ResetPasswordResponse { Succeeded = true }
            : new ResetPasswordResponse { Succeeded = false, ErrorCode = result.ErrorCode ?? ErrorCodes.ValidationFailed };
    }

    private static UserRole ParseRole(string role)
    {
        return Enum.TryParse<UserRole>(role, ignoreCase: true, out var parsed)
            ? parsed
            : throw new ArgumentException("Unknown role.", nameof(role));
    }
}
