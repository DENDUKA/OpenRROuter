using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace OpenRussiaRouter.WebApp.Services.Auth;

public sealed record TelegramLoginPayload(
    string Id,
    string FirstName,
    string LastName,
    string Username,
    string PhotoUrl,
    string AuthDate,
    string Hash);

public sealed record TelegramLoginVerificationResult(
    bool Succeeded,
    string? ErrorCode,
    string? TelegramUserId,
    DateTimeOffset? AuthDateUtc);

/// <summary>
/// Verifies a Telegram Login Widget payload: HMAC-SHA256 over the alphabetically sorted
/// key=value data-check-string (hash excluded), keyed with SHA256(bot_token), plus a 5-minute
/// auth_date freshness window. The bot token and received hash are never logged.
/// </summary>
public sealed class TelegramLoginVerifier(IOptions<TelegramAuthOptions> options)
{
    public const string ErrorNotConfigured = "not_configured";
    public const string ErrorInvalidPayload = "invalid_payload";
    public const string ErrorInvalidSignature = "invalid_signature";
    public const string ErrorExpired = "expired";

    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(1);

    public TelegramLoginVerificationResult Verify(TelegramLoginPayload payload, DateTimeOffset nowUtc)
    {
        if (payload is null)
            return Fail(ErrorInvalidPayload);

        var botToken = options.Value?.BotToken;
        if (string.IsNullOrWhiteSpace(botToken))
            return Fail(ErrorNotConfigured);

        if (!TryParsePositiveInt64(payload.Id, out var telegramUserId))
            return Fail(ErrorInvalidPayload);

        if (!long.TryParse(payload.AuthDate?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var authUnix)
            || authUnix < 0
            || authUnix > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return Fail(ErrorInvalidPayload);
        }

        var providedHash = payload.Hash?.Trim().ToLowerInvariant() ?? string.Empty;
        if (providedHash.Length != 64 || !providedHash.All(Uri.IsHexDigit))
            return Fail(ErrorInvalidSignature);

        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = telegramUserId.ToString(CultureInfo.InvariantCulture),
            ["auth_date"] = authUnix.ToString(CultureInfo.InvariantCulture)
        };
        AddIfPresent(fields, "first_name", payload.FirstName);
        AddIfPresent(fields, "last_name", payload.LastName);
        AddIfPresent(fields, "username", payload.Username);
        AddIfPresent(fields, "photo_url", payload.PhotoUrl);

        var dataCheckString = string.Join("\n", fields.Select(pair => $"{pair.Key}={pair.Value}"));
        var secretKey = SHA256.HashData(Encoding.UTF8.GetBytes(botToken));
        var computedHash = HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString));
        var expectedHash = Convert.ToHexString(computedHash).ToLowerInvariant();

        var expectedBytes = Encoding.ASCII.GetBytes(expectedHash);
        var providedBytes = Encoding.ASCII.GetBytes(providedHash);
        if (expectedBytes.Length != providedBytes.Length
            || !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            return Fail(ErrorInvalidSignature);
        }

        var authDateUtc = DateTimeOffset.FromUnixTimeSeconds(authUnix);
        var age = nowUtc - authDateUtc;
        if (age > MaxAge || age < -FutureSkew)
            return Fail(ErrorExpired);

        return new TelegramLoginVerificationResult(
            true,
            null,
            telegramUserId.ToString(CultureInfo.InvariantCulture),
            authDateUtc);
    }

    private static void AddIfPresent(IDictionary<string, string> fields, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            fields[key] = value;
    }

    private static bool TryParsePositiveInt64(string? value, out long parsed)
    {
        parsed = 0;
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0
            || !trimmed.All(char.IsAsciiDigit)
            || !long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
        {
            return false;
        }

        return parsed > 0 && trimmed.Equals(parsed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static TelegramLoginVerificationResult Fail(string errorCode) =>
        new(false, errorCode, null, null);
}
