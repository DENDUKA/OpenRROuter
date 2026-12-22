using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.WebApp.Services.Auth;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class TelegramLoginVerifierTests
{
    private const string BotToken = "123456:TEST-BOT-TOKEN";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Verify_ValidSignatureAndFreshAuthDate_Succeeds()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(-1), firstName: "Ivan");
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeTrue();
        result.ErrorCode.Should().BeNull();
        result.TelegramUserId.Should().Be("1234567890");
        result.AuthDateUtc.Should().BeCloseTo(Now.AddMinutes(-1), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Verify_OptionalFieldsExcludedWhenEmpty_AreAccepted()
    {
        var payload = Sign(BotToken, "42", Now, firstName: "Anna", lastName: "", username: "", photoUrl: "");
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeTrue();
        result.TelegramUserId.Should().Be("42");
    }

    [Fact]
    public void Verify_TamperedHash_ReturnsInvalidSignature()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(-1));
        var tampered = payload with { Hash = (payload.Hash[0] == 'a' ? "b" : "a") + payload.Hash[1..] };
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(tampered, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidSignature);
    }

    [Fact]
    public void Verify_TamperedPayloadField_ReturnsInvalidSignature()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(-1), firstName: "Ivan");
        var tampered = payload with { FirstName = "Petr" };
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(tampered, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidSignature);
    }

    [Fact]
    public void Verify_WrongBotToken_ReturnsInvalidSignature()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(-1));
        var sut = CreateVerifier("999999:ANOTHER-TOKEN");

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidSignature);
    }

    [Fact]
    public void Verify_AuthDateOlderThanFiveMinutes_ReturnsExpired()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(-5).AddSeconds(-1));
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorExpired);
    }

    [Fact]
    public void Verify_AuthDateInTheFuture_ReturnsExpired()
    {
        var payload = Sign(BotToken, "1234567890", Now.AddMinutes(2));
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorExpired);
    }

    [Fact]
    public void Verify_MissingBotToken_ReturnsNotConfigured()
    {
        var payload = Sign(BotToken, "1234567890", Now);
        var sut = CreateVerifier("");

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorNotConfigured);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("12ab")]
    [InlineData("0012")]
    public void Verify_NonCanonicalOrNonNumericTelegramId_ReturnsInvalidPayload(string id)
    {
        var payload = Sign(BotToken, "1234567890", Now) with { Id = id };
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidPayload);
    }

    [Fact]
    public void Verify_NonHexHash_ReturnsInvalidSignature()
    {
        var payload = Sign(BotToken, "1234567890", Now);
        var badHash = payload with { Hash = new string('z', 64) };
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(badHash, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidSignature);
    }

    [Fact]
    public void Verify_OutOfRangeAuthDate_ReturnsInvalidPayloadWithoutThrowing()
    {
        var payload = SignRaw(BotToken, "1234567890", "999999999999999999");
        var sut = CreateVerifier(BotToken);

        var result = sut.Verify(payload, Now);

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(TelegramLoginVerifier.ErrorInvalidPayload);
    }

    private static TelegramLoginVerifier CreateVerifier(string botToken) =>
        new(Options.Create(new TelegramAuthOptions
        {
            BotToken = botToken,
            BotUsername = "rawrtersupbot"
        }));

    private static TelegramLoginPayload SignRaw(string botToken, string id, string rawAuthDate)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["auth_date"] = rawAuthDate,
            ["first_name"] = "Test",
            ["last_name"] = "User",
            ["username"] = "test_user"
        };
        var dataCheckString = string.Join("\n", fields.Select(pair => $"{pair.Key}={pair.Value}"));
        var secretKey = SHA256.HashData(Encoding.UTF8.GetBytes(botToken));
        var hash = Convert.ToHexString(HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString)))
            .ToLowerInvariant();
        return new TelegramLoginPayload(
            id, "Test", "User", "test_user", "", rawAuthDate, hash);
    }

    private static TelegramLoginPayload Sign(
        string botToken,
        string id,
        DateTimeOffset authDate,
        string firstName = "Test",
        string lastName = "User",
        string username = "test_user",
        string photoUrl = "https://t.me/i/userpic/320/test.jpg")
    {
        var authUnix = authDate.ToUnixTimeSeconds();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["auth_date"] = authUnix.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrEmpty(firstName)) fields["first_name"] = firstName;
        if (!string.IsNullOrEmpty(lastName)) fields["last_name"] = lastName;
        if (!string.IsNullOrEmpty(username)) fields["username"] = username;
        if (!string.IsNullOrEmpty(photoUrl)) fields["photo_url"] = photoUrl;

        var dataCheckString = string.Join("\n", fields.Select(pair => $"{pair.Key}={pair.Value}"));
        var secretKey = SHA256.HashData(Encoding.UTF8.GetBytes(botToken));
        var hash = Convert.ToHexString(HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString)))
            .ToLowerInvariant();
        return new TelegramLoginPayload(
            id,
            firstName,
            lastName,
            username,
            photoUrl,
            authUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
            hash);
    }
}
