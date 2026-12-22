using FluentAssertions;
using OpenRussiaRouter.AuthService.Application.Services;
using OpenRussiaRouter.AuthService.Domain.Entities;
using OpenRussiaRouter.AuthService.Domain.Enums;
using OpenRussiaRouter.AuthService.Infrastructure.Repository;
using OpenRussiaRouter.AuthService.Infrastructure.Security;

namespace OpenRussiaRouter.AuthService.Tests.Application;

public sealed class ExternalProviderLoginTests
{
    private readonly InMemoryAuthRepository _repo = new();
    private readonly ExternalLoginService _sut;

    public ExternalProviderLoginTests()
    {
        _sut = new ExternalLoginService(_repo, new SecretGenerator());
    }

    [Fact]
    public async Task LinkTelegram_Admin_SucceedsAndLinkedLoginReturnsEmailWithoutNewUserFlag()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-1", "admin@example.com", UserRole.Admin, now);

        var link = await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "123456789", now);

        link.Succeeded.Should().BeTrue();
        link.ErrorCode.Should().BeNull();
        var links = await _sut.ListExternalProvidersAsync(admin.Id);
        links.Should().ContainSingle(l =>
            l.Provider == "telegram" && l.ProviderSub == "123456789" && l.UserId == admin.Id);

        var login = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "123456789", now.AddMinutes(1));

        login.Succeeded.Should().BeTrue();
        login.Email.Should().Be("admin@example.com");
        login.IsNewUser.Should().BeFalse();
        login.Session.Should().NotBeNull();
        login.Session!.UserId.Should().Be(admin.Id);
        login.Session.Role.Should().Be(UserRole.Admin);
        login.Session.Token.Should().StartWith("orr_session_");
    }

    [Fact]
    public async Task LinkTelegram_NonAdmin_Succeeds_ButDirectLinkedLoginRemainsAdminOnly()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await SeedUserAsync("user-1", "user@example.com", UserRole.User, now);

        var link = await _sut.LinkExternalProviderAsync(user.Id, "telegram", "222333444", now);

        link.Succeeded.Should().BeTrue();
        link.ErrorCode.Should().BeNull();
        (await _sut.ListExternalProvidersAsync(user.Id)).Should().ContainSingle(l =>
            l.Provider == "telegram" && l.ProviderSub == "222333444" && l.UserId == user.Id);

        // Telegram sign-in stays admin-only even when a regular account has a link.
        var login = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "222333444", now);
        login.Succeeded.Should().BeFalse();
        login.ErrorCode.Should().Be(AuthErrorCodes.TelegramAdminOnly);
        login.Session.Should().BeNull();

        // Defense in depth: a pre-existing legacy link must not sign a non-admin in either.
        await _repo.AddExternalLoginAsync(new ExternalLogin(
            "legacy-link", user.Id, "telegram", "555666777", now));

        var legacyLogin = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "555666777", now);

        legacyLogin.Succeeded.Should().BeFalse();
        legacyLogin.ErrorCode.Should().Be(AuthErrorCodes.TelegramAdminOnly);
        legacyLogin.Session.Should().BeNull();
    }

    [Fact]
    public async Task LinkTelegram_DisabledNonAdmin_Rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await SeedUserAsync("user-disabled-link", "user-disabled-link@example.com", UserRole.User, now);
        user.Disable();

        var link = await _sut.LinkExternalProviderAsync(user.Id, "telegram", "232333444", now);

        link.Succeeded.Should().BeFalse();
        link.ErrorCode.Should().Be(AuthErrorCodes.UserDisabled);
        (await _sut.ListExternalProvidersAsync(user.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task LinkedLogin_UnlinkedTelegram_DoesNotCreateOrLinkByEmail()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-unlinked", "admin-unlinked@example.com", UserRole.Admin, now);

        var login = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "987654321", now);

        login.Succeeded.Should().BeFalse();
        login.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginNotLinked);
        (await _sut.ListExternalProvidersAsync(admin.Id)).Should().BeEmpty();
        (await _repo.GetExternalLoginAsync("telegram", "987654321")).Should().BeNull();
    }

    [Fact]
    public async Task LegacyLoginOrRegister_Telegram_DoesNotCreateUserOrLinkExistingAdminByEmail()
    {
        var now = DateTimeOffset.UtcNow;
        _ = await SeedUserAsync("admin-legacy", "admin-legacy@example.com", UserRole.Admin, now);

        var newIdentity = await _sut.LoginOrRegisterAsync(
            "telegram", "111222333", "brand-new-telegram@example.com", now);
        var existingEmail = await _sut.LoginOrRegisterAsync(
            "Telegram", "444555666", "admin-legacy@example.com", now);

        newIdentity.Succeeded.Should().BeFalse();
        newIdentity.ErrorCode.Should().Be(AuthErrorCodes.TelegramAdminOnly);
        existingEmail.Succeeded.Should().BeFalse();
        existingEmail.ErrorCode.Should().Be(AuthErrorCodes.TelegramAdminOnly);
        (await _repo.GetUserByEmailAsync("brand-new-telegram@example.com")).Should().BeNull();
        (await _repo.GetExternalLoginAsync("telegram", "111222333")).Should().BeNull();
        (await _repo.GetExternalLoginAsync("telegram", "444555666")).Should().BeNull();
    }

    [Fact]
    public async Task LinkTelegram_ConflictWithAnotherAdmin_IsRejectedAndKeepsOriginalOwner()
    {
        var now = DateTimeOffset.UtcNow;
        var adminA = await SeedUserAsync("admin-a", "admin-a@example.com", UserRole.Admin, now);
        var adminB = await SeedUserAsync("admin-b", "admin-b@example.com", UserRole.Admin, now);

        (await _sut.LinkExternalProviderAsync(adminA.Id, "telegram", "777888999", now)).Succeeded.Should().BeTrue();
        var duplicateSameUser = await _sut.LinkExternalProviderAsync(adminA.Id, "telegram", "777888999", now);
        var duplicateOtherUser = await _sut.LinkExternalProviderAsync(adminB.Id, "telegram", "777888999", now);

        duplicateSameUser.Succeeded.Should().BeFalse();
        duplicateSameUser.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginAlreadyLinked);
        duplicateOtherUser.Succeeded.Should().BeFalse();
        duplicateOtherUser.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginConflict);

        var stored = await _repo.GetExternalLoginAsync("telegram", "777888999");
        stored.Should().NotBeNull();
        stored!.UserId.Should().Be(adminA.Id);
    }

    [Fact]
    public async Task UnlinkTelegram_OnlyOwnerCanRemove_ThenLinkedLoginFails()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-unlink", "admin-unlink@example.com", UserRole.Admin, now);
        var other = await SeedUserAsync("admin-other", "admin-other@example.com", UserRole.Admin, now);
        (await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "101010101", now)).Succeeded.Should().BeTrue();

        var foreign = await _sut.UnlinkExternalProviderAsync(other.Id, "telegram", "101010101");
        foreign.Succeeded.Should().BeFalse();
        foreign.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginNotFound);

        var removed = await _sut.UnlinkExternalProviderAsync(admin.Id, "telegram", "101010101");
        removed.Succeeded.Should().BeTrue();

        var login = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "101010101", now);
        login.Succeeded.Should().BeFalse();
        login.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginNotLinked);
        var again = await _sut.UnlinkExternalProviderAsync(admin.Id, "telegram", "101010101");
        again.ErrorCode.Should().Be(AuthErrorCodes.ExternalLoginNotFound);
    }

    [Fact]
    public async Task UnlinkTelegram_NonAdminOwner_SucceedsAndRemovesLink()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await SeedUserAsync("user-unlink", "user-unlink@example.com", UserRole.User, now);
        await _repo.AddExternalLoginAsync(new ExternalLogin(
            "legacy-telegram-link", user.Id, "telegram", "131313131", now));

        var result = await _sut.UnlinkExternalProviderAsync(user.Id, "telegram", "131313131");

        result.Succeeded.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
        (await _repo.GetExternalLoginAsync("telegram", "131313131")).Should().BeNull();
    }

    [Fact]
    public async Task UnlinkTelegram_PendingOrDisabledUser_IsRejected()
    {
        var now = DateTimeOffset.UtcNow;
        var pending = UserAccount.Restore(
            "pending-unlink", "pending-unlink@example.com", UserRole.User, null,
            UserStatus.PendingVerification, now);
        var invite = new Invite(
            "invite-pending-unlink", pending.Email, UserRole.User, "token-pending-unlink", now.AddDays(1), "admin-1", now);
        await _repo.AddInviteAsync(invite);
        invite.MarkUsed(now);
        await _repo.AddUserAndMarkInviteUsedAsync(pending, invite);
        await _repo.AddExternalLoginAsync(new ExternalLogin(
            "pending-telegram-link", pending.Id, "telegram", "151515151", now));

        var user = await SeedUserAsync("user-unlink-disabled", "user-unlink-disabled@example.com", UserRole.User, now);
        await _repo.AddExternalLoginAsync(new ExternalLogin(
            "disabled-telegram-link", user.Id, "telegram", "161616161", now));
        user.Disable();

        var pendingResult = await _sut.UnlinkExternalProviderAsync(pending.Id, "telegram", "151515151");
        var disabledResult = await _sut.UnlinkExternalProviderAsync(user.Id, "telegram", "161616161");

        pendingResult.Succeeded.Should().BeFalse();
        pendingResult.ErrorCode.Should().Be("validation_failed");
        disabledResult.Succeeded.Should().BeFalse();
        disabledResult.ErrorCode.Should().Be(AuthErrorCodes.UserDisabled);
        (await _repo.GetExternalLoginAsync("telegram", "151515151")).Should().NotBeNull();
        (await _repo.GetExternalLoginAsync("telegram", "161616161")).Should().NotBeNull();
    }

    [Fact]
    public async Task UnlinkTelegram_DisabledAdmin_ReturnsUserDisabled()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-unlink-disabled", "admin-unlink-disabled@example.com", UserRole.Admin, now);
        (await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "141414141", now)).Succeeded.Should().BeTrue();
        admin.Disable();

        var result = await _sut.UnlinkExternalProviderAsync(admin.Id, "telegram", "141414141");

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(AuthErrorCodes.UserDisabled);
        (await _repo.GetExternalLoginAsync("telegram", "141414141")).Should().NotBeNull();
    }

    [Fact]
    public async Task LinkedLogin_DisabledAdmin_ReturnsUserDisabled()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-disabled", "admin-disabled@example.com", UserRole.Admin, now);
        (await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "121212121", now)).Succeeded.Should().BeTrue();
        admin.Disable();

        var login = await _sut.LoginWithLinkedExternalProviderAsync("telegram", "121212121", now);

        login.Succeeded.Should().BeFalse();
        login.ErrorCode.Should().Be(AuthErrorCodes.UserDisabled);
    }

    [Fact]
    public async Task LinkTelegram_NonNumericOrNonCanonicalProviderSub_Rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var admin = await SeedUserAsync("admin-invalid-sub", "admin-invalid-sub@example.com", UserRole.Admin, now);

        var nonNumeric = await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "not-a-number", now);
        var leadingZero = await _sut.LinkExternalProviderAsync(admin.Id, "telegram", "00123", now);

        nonNumeric.Succeeded.Should().BeFalse();
        nonNumeric.ErrorCode.Should().Be("validation_failed");
        leadingZero.Succeeded.Should().BeFalse();
        leadingZero.ErrorCode.Should().Be("validation_failed");
        (await _sut.ListExternalProvidersAsync(admin.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task NonTelegramProviders_AreNotSubjectToAdminOnlyPolicy()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await SeedUserAsync("user-google", "user-google@example.com", UserRole.User, now);

        (await _sut.LinkExternalProviderAsync(user.Id, "google", "google-sub-1", now)).Succeeded.Should().BeTrue();
        var login = await _sut.LoginWithLinkedExternalProviderAsync("google", "google-sub-1", now);

        login.Succeeded.Should().BeTrue();
        login.Session!.UserId.Should().Be(user.Id);
    }

    private async Task<UserAccount> SeedUserAsync(
        string id, string email, UserRole role, DateTimeOffset createdAt)
    {
        var user = new UserAccount(id, email, role, null, createdAt);
        var invite = new Invite(
            $"invite-{id}", email, role, $"token-{id}", createdAt.AddDays(1), "admin-1", createdAt);
        await _repo.AddInviteAsync(invite);
        invite.MarkUsed(createdAt);
        await _repo.AddUserAndMarkInviteUsedAsync(user, invite);
        return user;
    }
}
