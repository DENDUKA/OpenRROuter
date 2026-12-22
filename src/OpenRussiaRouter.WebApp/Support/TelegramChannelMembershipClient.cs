using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace OpenRussiaRouter.WebApp.Support;

/// <summary>Result of checking whether a Telegram user is a member of the channel.</summary>
public sealed record TelegramChannelMemberCheckResult(
    bool Succeeded,
    bool IsMember,
    string? ErrorCode)
{
    public static TelegramChannelMemberCheckResult Success(bool isMember) => new(true, isMember, null);

    public static TelegramChannelMemberCheckResult Failed(string errorCode) => new(false, false, errorCode);
}

public interface ITelegramChannelMembershipClient
{
    /// <summary>True when the tg_bot endpoint and shared bearer token are configured.</summary>
    bool IsConfigured { get; }

    Task<TelegramChannelMemberCheckResult> CheckAsync(
        string chatId,
        string userId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// WebApp client for the separate channel bot's membership endpoint
/// (<c>POST /v1/telegram/channel-member</c> on the origin of <see cref="SupportBotSettings.Endpoint"/>).
/// The bot owns the separate channel-bot token; WebApp only presents the shared bearer token.
/// Fail-closed: any transport/HTTP/schema problem reports a failure and never a member.
/// </summary>
public sealed class TelegramChannelMembershipClient : ITelegramChannelMembershipClient
{
    private const string PathAndQuery = "/v1/telegram/channel-member";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly HashSet<string> KnownStatuses = new(StringComparer.Ordinal)
    {
        "creator", "administrator", "member", "restricted", "left", "kicked"
    };

    private readonly SupportBotSettings _settings;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TelegramChannelMembershipClient> _logger;

    public TelegramChannelMembershipClient(
        IOptions<SupportBotSettings> settings,
        IHttpClientFactory httpClientFactory,
        ILogger<TelegramChannelMembershipClient> logger)
    {
        _settings = settings.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public bool IsConfigured => TryResolveEndpoint(out _);

    public async Task<TelegramChannelMemberCheckResult> CheckAsync(
        string chatId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveEndpoint(out var endpoint))
            return TelegramChannelMemberCheckResult.Failed("not_configured");

        var normalizedChatId = chatId?.Trim() ?? string.Empty;
        var normalizedUserId = userId?.Trim() ?? string.Empty;
        if (normalizedChatId.Length == 0 || normalizedUserId.Length == 0)
            return TelegramChannelMemberCheckResult.Failed("invalid_request");

        try
        {
            var client = _httpClientFactory.CreateClient(SupportBotEventWorker.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(
                        new ChannelMemberRequest(normalizedChatId, normalizedUserId), JsonOptions),
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AuthToken);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status != 200)
            {
                _logger.LogWarning(
                    "Telegram channel membership check failed. HttpStatus={Status}", status);
                return TelegramChannelMemberCheckResult.Failed(status >= 500 ? "unavailable" : "http_error");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!TryParseResponse(body, out var isMember))
            {
                _logger.LogWarning("Telegram channel membership check returned an invalid response.");
                return TelegramChannelMemberCheckResult.Failed("invalid_response");
            }

            return TelegramChannelMemberCheckResult.Success(isMember);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Telegram channel membership check timed out.");
            return TelegramChannelMemberCheckResult.Failed("network_error");
        }
        catch (HttpRequestException)
        {
            _logger.LogWarning("Telegram channel membership check failed due to a network error.");
            return TelegramChannelMemberCheckResult.Failed("network_error");
        }
        catch (JsonException)
        {
            _logger.LogWarning("Telegram channel membership check returned malformed JSON.");
            return TelegramChannelMemberCheckResult.Failed("invalid_response");
        }
    }

    private bool TryResolveEndpoint(out Uri endpoint)
    {
        endpoint = null!;
        if (string.IsNullOrWhiteSpace(_settings.AuthToken) ||
            string.IsNullOrWhiteSpace(_settings.Endpoint))
        {
            return false;
        }

        if (!Uri.TryCreate(_settings.Endpoint.Trim(), UriKind.Absolute, out var configured))
            return false;
        if (configured.Scheme != Uri.UriSchemeHttp && configured.Scheme != Uri.UriSchemeHttps)
            return false;
        if (!string.IsNullOrEmpty(configured.UserInfo))
            return false;

        endpoint = new Uri(configured.GetLeftPart(UriPartial.Authority) + PathAndQuery);
        return true;
    }

    private static bool TryParseResponse(string body, out bool isMember)
    {
        isMember = false;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "isMember", out var isMemberElement) ||
                isMemberElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return false;
            }

            if (!TryGetPropertyIgnoreCase(root, "status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var status = statusElement.GetString();
            if (string.IsNullOrWhiteSpace(status) || !KnownStatuses.Contains(status))
                return false;

            isMember = isMemberElement.GetBoolean();
            return status switch
            {
                "creator" or "administrator" or "member" => isMember,
                "left" or "kicked" => !isMember,
                _ => true
            };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private sealed record ChannelMemberRequest(string ChatId, string UserId);
}
