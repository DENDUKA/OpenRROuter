using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using OpenRussiaRouter.WebApp.Support;

namespace OpenRussiaRouter.WebApp.Api;

/// <summary>
/// Shared token gate for the internal Telegram-bot HTTP endpoints. Mirrors the contract of
/// <see cref="BotDailySummaryEndpoint"/>: missing configured token → 503, invalid/missing caller
/// token → 401, both as JSON. Comparison is constant-time and accepts either
/// <c>Authorization: Bearer &lt;token&gt;</c> or <c>X-Bot-Token: &lt;token&gt;</c>.
/// </summary>
internal static class BotEndpointAuth
{
    public static IResult? Authorize(HttpContext http, SupportBotSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.AuthToken))
        {
            return Results.Json(new { error = "service_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!IsAuthorized(http, settings.AuthToken))
        {
            return Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        return null;
    }

    private static bool IsAuthorized(HttpContext http, string expectedToken)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var expectedBearer = $"Bearer {expectedToken}";
        var altToken = http.Request.Headers["X-Bot-Token"].ToString();

        return (header.Length > 0 && CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(expectedBearer)))
               || (altToken.Length > 0 && CryptographicOperations.FixedTimeEquals(
                   Encoding.UTF8.GetBytes(altToken), Encoding.UTF8.GetBytes(expectedToken)));
    }
}
