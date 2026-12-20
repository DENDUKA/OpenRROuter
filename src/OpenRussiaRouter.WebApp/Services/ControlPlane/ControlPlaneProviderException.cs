namespace OpenRussiaRouter.WebApp.Services.ControlPlane;

/// <summary>
/// ControlPlane returned a business error (<c>error_code</c>) instead of a gRPC failure.
/// Derives from <see cref="InvalidOperationException"/> so existing admin callers that catch
/// the generic exception keep working, while new callers can branch on <see cref="ErrorCode"/>.
/// </summary>
public sealed class ControlPlaneProviderException : InvalidOperationException
{
    public ControlPlaneProviderException(string operation, string errorCode)
        : base($"{operation} failed: {errorCode}")
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
