using FluentAssertions;
using OpenRussiaRouter.AuthService.Domain.Entities;
using OpenRussiaRouter.AuthService.Domain.Enums;
using OpenRussiaRouter.AuthService.Infrastructure.Repository;

namespace OpenRussiaRouter.AuthService.Tests.Infrastructure.Persistence;

public sealed class InMemoryAuthRepositoryListUsersTests
{
    [Fact]
    public async Task ListUsersAsync_EmptyCursor_ReturnsFirstPageLikeNull()
    {
        var repository = new InMemoryAuthRepository();
        var createdAt = DateTimeOffset.UtcNow;
        await AddUserAsync(repository, "cursor-user-1", "cursor-user-1@example.com", createdAt);
        await AddUserAsync(repository, "cursor-user-2", "cursor-user-2@example.com", createdAt.AddMinutes(1));

        var withoutCursor = await repository.ListUsersAsync(limit: 1);
        var withEmptyCursor = await repository.ListUsersAsync(limit: 1, afterUserId: "");

        withEmptyCursor.Items.Select(user => user.Id).Should().Equal("cursor-user-2");
        withEmptyCursor.Items.Select(user => user.Id).Should().Equal(withoutCursor.Items.Select(user => user.Id));
        withEmptyCursor.HasMore.Should().Be(withoutCursor.HasMore);
    }

    [Fact]
    public async Task ListUsersAsync_NonEmptyCursor_ReturnsFollowingPagesWithoutGapsOrDuplicates()
    {
        var repository = new InMemoryAuthRepository();
        var createdAt = DateTimeOffset.UtcNow;
        await AddUserAsync(repository, "z-user", "z-user@example.com", createdAt);
        await AddUserAsync(repository, "a-user", "a-user@example.com", createdAt.AddMinutes(1));
        await AddUserAsync(repository, "m-user", "m-user@example.com", createdAt.AddMinutes(2));

        var firstPage = await repository.ListUsersAsync(limit: 2);
        var secondPage = await repository.ListUsersAsync(limit: 2, afterUserId: firstPage.Items.Last().Id);

        firstPage.Items.Select(user => user.Id).Should().Equal("m-user", "a-user");
        firstPage.HasMore.Should().BeTrue();
        secondPage.Items.Select(user => user.Id).Should().Equal("z-user");
        secondPage.HasMore.Should().BeFalse();
        firstPage.Items.Concat(secondPage.Items).Select(user => user.Id)
            .Should().OnlyHaveUniqueItems().And.Equal("m-user", "a-user", "z-user");
    }

    private static async Task AddUserAsync(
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
}
