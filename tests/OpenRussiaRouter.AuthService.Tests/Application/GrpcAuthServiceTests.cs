using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenRussiaRouter.AuthService.Application.Services;
using OpenRussiaRouter.AuthService.Domain.Entities;
using OpenRussiaRouter.AuthService.Domain.Enums;
using OpenRussiaRouter.AuthService.Infrastructure.Grpc;
using OpenRussiaRouter.AuthService.Infrastructure.Repository;
using OpenRussiaRouter.AuthService.Infrastructure.Security;
using OpenRussiaRouter.Contracts.Auth;
using OpenRussiaRouter.Contracts.Grpc.Auth.V1;

namespace OpenRussiaRouter.AuthService.Tests.Application;

public sealed class GrpcAuthServiceTests
{
    [Fact]
    public async Task ValidateApiKey_ValidKey_ReturnsGrpcResponse()
    {
        var repo = new InMemoryAuthRepository();
        var service = new GrpcAuthService(
            new StubValidator(new ValidateApiKeyResult(true, "user-1", "key-1", "sk-or-abc123", null)),
            repo,
            CreateAccounts(),
            CreateLoginService(),
            new ExternalLoginService(repo, new SecretGenerator()),
            NullLogger<GrpcAuthService>.Instance);

        var response = await service.ValidateApiKey(new ValidateApiKeyRequest { RawKey = "orr_test" }, context: null!);

        response.IsValid.Should().BeTrue();
        response.UserId.Should().Be("user-1");
        response.ApiKeyId.Should().Be("key-1");
        response.ApiKeyPrefix.Should().Be("sk-or-abc123");
        response.ErrorCode.Should().Be(string.Empty);
    }

    [Fact]
    public async Task ValidateApiKey_InvalidKey_ReturnsErrorCode()
    {
        var repo2 = new InMemoryAuthRepository();
        var service = new GrpcAuthService(
            new StubValidator(new ValidateApiKeyResult(false, null, null, null, "invalid_api_key")),
            repo2,
            CreateAccounts(),
            CreateLoginService(),
            new ExternalLoginService(repo2, new SecretGenerator()),
            NullLogger<GrpcAuthService>.Instance);

        var response = await service.ValidateApiKey(new ValidateApiKeyRequest { RawKey = "orr_bad" }, context: null!);

        response.IsValid.Should().BeFalse();
        response.UserId.Should().Be(string.Empty);
        response.ApiKeyId.Should().Be(string.Empty);
        response.ApiKeyPrefix.Should().Be(string.Empty);
        response.ErrorCode.Should().Be("invalid_api_key");
    }

    [Fact]
    public async Task InviteAndApiKeyMethods_PersistWorkflow_ReturnSuccessResponses()
    {
        var accounts = CreateAccounts();
        var sharedRepo = new InMemoryAuthRepository();
        var service = new GrpcAuthService(new StubValidator(new ValidateApiKeyResult(false, null, null, null, "unused")), sharedRepo, accounts, CreateLoginService(), new ExternalLoginService(sharedRepo, new SecretGenerator()), NullLogger<GrpcAuthService>.Instance);

        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "USER@example.com",
            Role = "Admin",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        var user = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);
        var apiKey = await service.CreateApiKey(new CreateApiKeyRequest
        {
            UserId = user.UserId,
            Name = "default"
        }, context: null!);
        var disabled = await service.DisableApiKey(new DisableApiKeyRequest
        {
            UserId = user.UserId,
            ApiKeyId = apiKey.ApiKeyId
        }, context: null!);

        invite.IsCreated.Should().BeTrue();
        invite.RawToken.Should().NotBeNullOrEmpty();
        invite.Email.Should().Be("user@example.com");
        invite.Role.Should().Be("Admin");
        user.IsCompleted.Should().BeTrue();
        user.Email.Should().Be("user@example.com");
        user.Role.Should().Be("Admin");
        apiKey.IsCreated.Should().BeTrue();
        apiKey.RawKey.Should().StartWith("sk-or-");
        apiKey.Prefix.Should().NotBeNullOrEmpty();
        disabled.IsDisabled.Should().BeTrue();
    }

    [Fact]
    public async Task CreateInvite_InvalidRole_ReturnsValidationError()
    {
        var accounts = CreateAccounts();
        var invalidRoleRepo = new InMemoryAuthRepository();
        var service = new GrpcAuthService(new StubValidator(new ValidateApiKeyResult(false, null, null, null, "unused")), invalidRoleRepo, accounts, CreateLoginService(), new ExternalLoginService(invalidRoleRepo, new SecretGenerator()), NullLogger<GrpcAuthService>.Instance);

        var response = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "user@example.com",
            Role = "Owner",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);

        response.IsCreated.Should().BeFalse();
        response.ErrorCode.Should().Be("validation_failed");
    }

    [Fact]
    public async Task Login_ValidCredentials_ReturnsSuccessWithSessionToken()
    {
        var (service, _) = CreateServiceWithSharedRepo();
        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "login@example.com",
            Role = "User",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        _ = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);

        var response = await service.Login(new LoginRequest
        {
            Email = "login@example.com",
            Password = "StrongPassword123!"
        }, context: null!);

        response.Succeeded.Should().BeTrue();
        response.SessionToken.Should().StartWith("orr_session");
        response.ErrorCode.Should().Be(string.Empty);
    }

    [Fact]
    public async Task Login_UnknownEmail_ReturnsInvalidCredentials()
    {
        var (service, _) = CreateServiceWithSharedRepo();

        var response = await service.Login(new LoginRequest
        {
            Email = "nobody@example.com",
            Password = "AnyPassword123!"
        }, context: null!);

        response.Succeeded.Should().BeFalse();
        response.ErrorCode.Should().Be("invalid_credentials");
    }

    [Fact]
    public async Task CompleteInvite_InvalidToken_ReturnsValidationFailed()
    {
        var (service, _) = CreateServiceWithSharedRepo();

        var response = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = "totally-bogus-token",
            Password = "StrongPassword123!"
        }, context: null!);

        response.IsCompleted.Should().BeFalse();
        response.ErrorCode.Should().Be("validation_failed");
    }

    [Fact]
    public async Task DisableApiKey_NonExistentKey_ReturnsValidationFailed()
    {
        var (service, _) = CreateServiceWithSharedRepo();

        var response = await service.DisableApiKey(new DisableApiKeyRequest
        {
            UserId = "user-1",
            ApiKeyId = "key-does-not-exist"
        }, context: null!);

        response.IsDisabled.Should().BeFalse();
        response.ErrorCode.Should().Be("validation_failed");
    }

    [Fact]
    public async Task RenameApiKey_Success_ReturnsIsRenamed()
    {
        var (service, _) = CreateServiceWithSharedRepo();
        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "rename@example.com",
            Role = "User",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        var user = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);
        var apiKey = await service.CreateApiKey(new CreateApiKeyRequest
        {
            UserId = user.UserId,
            Name = "original"
        }, context: null!);

        var response = await service.RenameApiKey(new RenameApiKeyRequest
        {
            UserId = user.UserId,
            ApiKeyId = apiKey.ApiKeyId,
            Name = "renamed"
        }, context: null!);

        response.IsRenamed.Should().BeTrue();
        response.ErrorCode.Should().Be(string.Empty);
    }

    [Fact]
    public async Task RenameApiKey_NonExistentKey_ReturnsValidationFailed()
    {
        var (service, _) = CreateServiceWithSharedRepo();

        var response = await service.RenameApiKey(new RenameApiKeyRequest
        {
            UserId = "user-1",
            ApiKeyId = "key-does-not-exist",
            Name = "new-name"
        }, context: null!);

        response.IsRenamed.Should().BeFalse();
        response.ErrorCode.Should().Be("validation_failed");
    }

    [Fact]
    public async Task ListApiKeys_BeforeAnyKeysCreated_ReturnsEmptyList()
    {
        var (service, _) = CreateServiceWithSharedRepo();

        var response = await service.ListApiKeys(
            new ListApiKeysRequest { UserId = "user-without-keys" },
            context: null!);

        response.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task ListApiKeys_WithKeys_ReturnsRawKey()
    {
        var (service, repo) = CreateServiceWithSharedRepo();
        var key = new OpenRussiaRouter.AuthService.Domain.Entities.ApiKey(
            "k-1", "u-1", "Test Key", "sk-or-123456", "hash", DateTimeOffset.UtcNow, "sk-or-1234567890abcdef");
        await repo.AddApiKeyAsync(key);

        var response = await service.ListApiKeys(
            new ListApiKeysRequest { UserId = "u-1" },
            context: null!);

        response.Keys.Should().HaveCount(1);
        response.Keys[0].RawKey.Should().Be("sk-or-1234567890abcdef");
    }

    [Fact]
    public async Task ListUsers_EmptyCursorWithPageSize_ReturnsFirstPageAndLegacyRequestStillWorks()
    {
        var (service, repo) = CreateServiceWithSharedRepo();
        var baseTime = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        await SeedUserAsync(repo, "u-oldest", baseTime);
        await SeedUserAsync(repo, "u-middle", baseTime.AddMinutes(1));
        await SeedUserAsync(repo, "u-newest", baseTime.AddMinutes(2));

        // WebApp first page: ListUsersRequest { AfterUserId = "", PageSize = 100 }.
        var webAppFirstPage = await service.ListUsers(
            new ListUsersRequest { AfterUserId = "", PageSize = 2 },
            context: null!);
        var pageSizeOnly = await service.ListUsers(
            new ListUsersRequest { PageSize = 2 },
            context: null!);
        var legacy = await service.ListUsers(new ListUsersRequest(), context: null!);

        webAppFirstPage.Users.Select(u => u.Id).Should().Equal("u-newest", "u-middle");
        webAppFirstPage.HasMore.Should().BeTrue();
        pageSizeOnly.Users.Select(u => u.Id).Should().Equal(webAppFirstPage.Users.Select(u => u.Id));
        pageSizeOnly.HasMore.Should().Be(webAppFirstPage.HasMore);
        legacy.Users.Select(u => u.Id).Should().Equal("u-newest", "u-middle", "u-oldest");
        legacy.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task ListUsers_NonEmptyCursor_ReturnsNextPagesWithoutGapsOrDuplicates()
    {
        var (service, repo) = CreateServiceWithSharedRepo();
        var baseTime = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 5; i++)
        {
            await SeedUserAsync(repo, $"u-{i}", $"u-{i}@example.com", baseTime.AddMinutes(i));
        }

        var first = await service.ListUsers(
            new ListUsersRequest { AfterUserId = "", PageSize = 2 },
            context: null!);
        var second = await service.ListUsers(
            new ListUsersRequest { AfterUserId = first.Users[first.Users.Count - 1].Id, PageSize = 2 },
            context: null!);
        var third = await service.ListUsers(
            new ListUsersRequest { AfterUserId = second.Users[second.Users.Count - 1].Id, PageSize = 2 },
            context: null!);

        first.Users.Select(u => u.Id).Should().Equal("u-4", "u-3");
        first.HasMore.Should().BeTrue();
        second.Users.Select(u => u.Id).Should().Equal("u-2", "u-1");
        second.HasMore.Should().BeTrue();
        third.Users.Select(u => u.Id).Should().Equal("u-0");
        third.HasMore.Should().BeFalse();
        first.Users.Concat(second.Users).Concat(third.Users).Select(u => u.Id)
            .Should().OnlyHaveUniqueItems().And.Equal("u-4", "u-3", "u-2", "u-1", "u-0");
    }

    [Fact]
    public async Task ExternalProviderGrpc_AdminTelegramLinkListLoginUnlinkWorkflow()
    {
        var (service, _) = CreateServiceWithSharedRepo();
        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "telegram-admin@example.com",
            Role = "Admin",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        var admin = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);

        var link = await service.LinkExternalProvider(new LinkExternalProviderRequest
        {
            UserId = admin.UserId,
            Provider = "telegram",
            ProviderSub = "900001"
        }, context: null!);
        var list = await service.ListExternalProviders(new ListExternalProvidersRequest
        {
            UserId = admin.UserId
        }, context: null!);
        var login = await service.LoginWithLinkedExternalProvider(new LoginWithLinkedExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = "900001"
        }, context: null!);
        var unlink = await service.UnlinkExternalProvider(new UnlinkExternalProviderRequest
        {
            UserId = admin.UserId,
            Provider = "telegram",
            ProviderSub = "900001"
        }, context: null!);
        var loginAfterUnlink = await service.LoginWithLinkedExternalProvider(new LoginWithLinkedExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = "900001"
        }, context: null!);

        link.Succeeded.Should().BeTrue();
        link.ErrorCode.Should().Be(string.Empty);
        list.Providers.Should().ContainSingle(p =>
            p.Provider == "telegram" && p.ProviderSub == "900001" && p.CreatedAtUnixTimeSeconds > 0);
        login.Succeeded.Should().BeTrue();
        login.Email.Should().Be("telegram-admin@example.com");
        login.Role.Should().Be("Admin");
        login.SessionToken.Should().StartWith("orr_session_");
        login.IsNewUser.Should().BeFalse();
        unlink.Succeeded.Should().BeTrue();
        loginAfterUnlink.Succeeded.Should().BeFalse();
        loginAfterUnlink.ErrorCode.Should().Be("external_login_not_linked");
    }

    [Fact]
    public async Task ExternalProviderGrpc_NonAdminTelegramLinkSucceeds_ButLinkedLoginRemainsAdminOnly()
    {
        var (service, repo) = CreateServiceWithSharedRepo();
        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = "telegram-user@example.com",
            Role = "User",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        var user = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);

        var link = await service.LinkExternalProvider(new LinkExternalProviderRequest
        {
            UserId = user.UserId,
            Provider = "telegram",
            ProviderSub = "900002"
        }, context: null!);

        link.Succeeded.Should().BeTrue();
        link.ErrorCode.Should().Be(string.Empty);
        (await repo.GetExternalLoginAsync("telegram", "900002"))!.UserId.Should().Be(user.UserId);

        var login = await service.LoginWithLinkedExternalProvider(new LoginWithLinkedExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = "900002"
        }, context: null!);

        login.Succeeded.Should().BeFalse();
        login.ErrorCode.Should().Be("telegram_admin_only");
        login.SessionToken.Should().BeEmpty();

        var unlink = await service.UnlinkExternalProvider(new UnlinkExternalProviderRequest
        {
            UserId = user.UserId,
            Provider = "telegram",
            ProviderSub = "900002"
        }, context: null!);
        unlink.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ExternalProviderGrpc_ConflictAndLegacyTelegramCreate_HandleSafely()
    {
        var (service, repo) = CreateServiceWithSharedRepo();
        var admin1 = await CreateAdminAsync(service, "tg-conflict-1@example.com");
        var admin2 = await CreateAdminAsync(service, "tg-conflict-2@example.com");

        (await service.LinkExternalProvider(new LinkExternalProviderRequest
        {
            UserId = admin1, Provider = "telegram", ProviderSub = "910001"
        }, context: null!)).Succeeded.Should().BeTrue();
        var conflict = await service.LinkExternalProvider(new LinkExternalProviderRequest
        {
            UserId = admin2, Provider = "telegram", ProviderSub = "910001"
        }, context: null!);

        conflict.Succeeded.Should().BeFalse();
        conflict.ErrorCode.Should().Be("external_login_conflict");

        var legacy = await service.LoginOrRegisterWithExternalProvider(new LoginWithExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = "910002",
            Email = "new-telegram-user@example.com"
        }, context: null!);

        legacy.Succeeded.Should().BeFalse();
        legacy.ErrorCode.Should().Be("telegram_admin_only");
        legacy.SessionToken.Should().BeEmpty();
        (await repo.GetUserByEmailAsync("new-telegram-user@example.com")).Should().BeNull();
        (await repo.GetExternalLoginAsync("telegram", "910002")).Should().BeNull();
    }

    private static async Task<string> CreateAdminAsync(GrpcAuthService service, string email)
    {
        var invite = await service.CreateInvite(new CreateInviteRequest
        {
            Email = email,
            Role = "Admin",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        }, context: null!);
        var admin = await service.CompleteInvite(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        }, context: null!);
        return admin.UserId;
    }

    private static async Task SeedUserAsync(
        InMemoryAuthRepository repository,
        string id,
        DateTimeOffset createdAt) =>
        await SeedUserAsync(repository, id, $"{id}@example.com", createdAt);

    private static async Task SeedUserAsync(
        InMemoryAuthRepository repository,
        string id,
        string email,
        DateTimeOffset createdAt)
    {
        var user = new UserAccount(id, email, UserRole.User, null, createdAt);
        var invite = new Invite(
            $"invite-{id}",
            email,
            UserRole.User,
            $"token-{id}",
            createdAt.AddDays(1),
            "admin-1",
            createdAt);
        invite.MarkUsed(createdAt);
        await repository.AddUserAndMarkInviteUsedAsync(user, invite);
    }

    private sealed class StubValidator(ValidateApiKeyResult result) : IAuthApiKeyValidator
    {
        public Task<ValidateApiKeyResult> ValidateAsync(string rawKey, CancellationToken ct = default) =>
            Task.FromResult(result);
    }

    private static AuthAccountApplicationService CreateAccounts()
    {
        var secretHasher = new Sha256SecretHasher();
        var secretGenerator = new SecretGenerator();
        return new AuthAccountApplicationService(
            new InMemoryAuthRepository(),
            new InviteRegistrationService(secretHasher, new Pbkdf2PasswordHasher(), secretGenerator),
            new EmailVerificationService(HmacSecretHasher.CreateDev()),
            new Pbkdf2PasswordHasher(),
            new ApiKeyFactory(secretHasher, secretGenerator),
            secretHasher);
    }

    private static IAuthRepository CreateInMemoryAuthRepository() => new InMemoryAuthRepository();

    private static LoginService CreateLoginService()
    {
        return new LoginService(new Pbkdf2PasswordHasher(), new SecretGenerator());
    }

    private static (GrpcAuthService Service, InMemoryAuthRepository Repo) CreateServiceWithSharedRepo()
    {
        var repo = new InMemoryAuthRepository();
        var secretHasher = new Sha256SecretHasher();
        var secretGenerator = new SecretGenerator();
        var accounts = new AuthAccountApplicationService(
            repo,
            new InviteRegistrationService(secretHasher, new Pbkdf2PasswordHasher(), secretGenerator),
            new EmailVerificationService(HmacSecretHasher.CreateDev()),
            new Pbkdf2PasswordHasher(),
            new ApiKeyFactory(secretHasher, secretGenerator),
            secretHasher);
        var service = new GrpcAuthService(
            new StubValidator(new ValidateApiKeyResult(false, null, null, null, "unused")),
            repo,
            accounts,
            new LoginService(new Pbkdf2PasswordHasher(), secretGenerator),
            new ExternalLoginService(repo, secretGenerator),
            NullLogger<GrpcAuthService>.Instance);
        return (service, repo);
    }
}
