using Proton.Sdk.Api;

namespace NSkyLabs.ProtonDrive;

/// <summary>What kind of error Proton's servers answered with.</summary>
public enum ProtonApiErrorKind
{
    /// <summary>Any other error; <see cref="ProtonDriveApiException.Code"/> and the message say which.</summary>
    Other,

    /// <summary>The session has ended (expired or signed out elsewhere): the user has to log in again.</summary>
    SessionEnded,

    /// <summary>Proton asked for human verification (a CAPTCHA), which these libraries cannot complete.</summary>
    HumanVerificationRequired,
}

/// <summary>
/// Proton's servers refused a request. The public API throws this instead of the Proton SDK's own exception, so an
/// app can tell the kinds apart without referencing the SDK.
/// </summary>
public sealed class ProtonDriveApiException : Exception
{
    internal ProtonDriveApiException(ProtonApiErrorKind kind, int code, string message, Exception? innerException)
        : base(message, innerException)
    {
        Kind = kind;
        Code = code;
    }

    public ProtonApiErrorKind Kind { get; }

    /// <summary>Proton's own error code, such as 10013 for an ended session.</summary>
    public int Code { get; }
}

/// <summary>Turns the SDK's API errors into <see cref="ProtonDriveApiException"/> at the public API's edge.</summary>
internal static class ApiErrors
{
    internal const int SessionEndedCode = 10013;
    internal const int HumanVerificationCode = 9001;

    internal static ProtonDriveApiException From(ProtonApiException ex) => new(
        ex.Code switch
        {
            SessionEndedCode => ProtonApiErrorKind.SessionEnded,
            HumanVerificationCode => ProtonApiErrorKind.HumanVerificationRequired,
            _ => ProtonApiErrorKind.Other,
        },
        ex.Code,
        ex.Message,
        ex);

    /// <summary>Whether <paramref name="ex"/>, from the public API or from the SDK underneath, says the session has ended.</summary>
    internal static bool IsSessionEnded(Exception ex) =>
        ex is ProtonDriveApiException { Kind: ProtonApiErrorKind.SessionEnded } or ProtonApiException { Code: SessionEndedCode };

    internal static async Task<T> Translate<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ProtonApiException ex)
        {
            throw From(ex);
        }
    }

    internal static async Task Translate(Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (ProtonApiException ex)
        {
            throw From(ex);
        }
    }
}
