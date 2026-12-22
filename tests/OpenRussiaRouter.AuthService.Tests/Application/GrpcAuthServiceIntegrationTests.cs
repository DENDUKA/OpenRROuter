using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using OpenRussiaRouter.Contracts.Grpc.Auth.V1;

namespace OpenRussiaRouter.AuthService.Tests.Application;

public sealed class GrpcAuthServiceIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    public GrpcAuthServiceIntegrationTests(WebApplicationFactory<Program> factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task AuthGrpcServer_InviteApiKeyWorkflow_ReturnsExpectedResponses()
    {
        var client = CreateClient();

        var invite = await client.CreateInviteAsync(new CreateInviteRequest
        {
            Email = "USER@example.com",
            Role = "User",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        });
        var user = await client.CompleteInviteAsync(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        });
        var apiKey = await client.CreateApiKeyAsync(new CreateApiKeyRequest
        {
            UserId = user.UserId,
            Name = "default"
        });
        var validation = await client.ValidateApiKeyAsync(new ValidateApiKeyRequest { RawKey = apiKey.RawKey });
        var disabled = await client.DisableApiKeyAsync(new DisableApiKeyRequest
        {
            UserId = user.UserId,
            ApiKeyId = apiKey.ApiKeyId
        });
        var revokedValidation = await client.ValidateApiKeyAsync(new ValidateApiKeyRequest { RawKey = apiKey.RawKey });

        Assert.True(invite.IsCreated);
        Assert.Equal("user@example.com", invite.Email);
        Assert.True(user.IsCompleted);
        Assert.Equal("user@example.com", user.Email);
        Assert.True(apiKey.IsCreated);
        Assert.True(validation.IsValid);
        Assert.Equal(user.UserId, validation.UserId);
        Assert.Equal(apiKey.ApiKeyId, validation.ApiKeyId);
        Assert.True(disabled.IsDisabled);
        Assert.False(revokedValidation.IsValid);
        Assert.Equal("invalid_api_key", revokedValidation.ErrorCode);
    }

    [Fact]
    public async Task AuthGrpcServer_CreateInviteInvalidRole_ReturnsValidationFailed()
    {
        var client = CreateClient();

        var response = await client.CreateInviteAsync(new CreateInviteRequest
        {
            Email = "user@example.com",
            Role = "Owner",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        });

        Assert.False(response.IsCreated);
        Assert.Equal("validation_failed", response.ErrorCode);
    }

    [Fact]
    public async Task AuthGrpcServer_TelegramAdminLinkLoginUnlink_WorksThroughGrpc()
    {
        var client = CreateClient();
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"tg-admin-{suffix}@example.com";
        var telegramSub = "8" + suffix[..9].Select(c => (char)('0' + (c % 10))).Aggregate("", (a, b) => a + b);

        var invite = await client.CreateInviteAsync(new CreateInviteRequest
        {
            Email = email,
            Role = "Admin",
            CreatedByAdminId = "admin-1",
            ExpiresAtUnixTimeSeconds = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        });
        var admin = await client.CompleteInviteAsync(new CompleteInviteRequest
        {
            RawToken = invite.RawToken,
            Password = "StrongPassword123!"
        });

        var link = await client.LinkExternalProviderAsync(new LinkExternalProviderRequest
        {
            UserId = admin.UserId,
            Provider = "telegram",
            ProviderSub = telegramSub
        });
        var list = await client.ListExternalProvidersAsync(new ListExternalProvidersRequest
        {
            UserId = admin.UserId
        });
        var login = await client.LoginWithLinkedExternalProviderAsync(new LoginWithLinkedExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = telegramSub
        });
        var unlink = await client.UnlinkExternalProviderAsync(new UnlinkExternalProviderRequest
        {
            UserId = admin.UserId,
            Provider = "telegram",
            ProviderSub = telegramSub
        });
        var loginAfter = await client.LoginWithLinkedExternalProviderAsync(new LoginWithLinkedExternalProviderRequest
        {
            Provider = "telegram",
            ProviderSub = telegramSub
        });

        Assert.True(link.Succeeded);
        Assert.Equal("", link.ErrorCode);
        Assert.Contains(list.Providers, p => p.Provider == "telegram" && p.ProviderSub == telegramSub);
        Assert.True(login.Succeeded);
        Assert.Equal(email, login.Email);
        Assert.Equal(admin.UserId, login.UserId);
        Assert.Equal("Admin", login.Role);
        Assert.StartsWith("orr_session_", login.SessionToken);
        Assert.False(login.IsNewUser);
        Assert.True(unlink.Succeeded);
        Assert.False(loginAfter.Succeeded);
        Assert.Equal("external_login_not_linked", loginAfter.ErrorCode);
    }

    private global::OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService.AuthServiceClient CreateClient()
    {
        var configuredFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SqlMigrations:Enabled"] = "false"
                })));
        var httpClient = configuredFactory.CreateDefaultClient();
        var channel = GrpcChannel.ForAddress(httpClient.BaseAddress!, new GrpcChannelOptions
        {
            HttpClient = httpClient
        });

        return new global::OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService.AuthServiceClient(channel);
    }
}
