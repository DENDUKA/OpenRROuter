namespace OpenRussiaRouter.WebApp.Services.Auth;

public sealed record LinkedExternalProviderInfo(
    string Provider,
    string ProviderSub,
    DateTimeOffset CreatedAtUtc);
