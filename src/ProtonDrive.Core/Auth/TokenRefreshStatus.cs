namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>
/// Why the last access-token refresh in this process failed, if it did.
/// </summary>
/// <remarks>
/// When a refresh fails for any reason other than an invalid refresh token (a network error, a timeout, a server
/// error), the SDK swallows the error and retries the request with the expired token, which then fails with a bare
/// "401 (Unauthorized)". <see cref="ProtonHttpHandler"/> sees every refresh request, so it records the real reason
/// here, and the error message can name it.
/// </remarks>
internal static class TokenRefreshStatus
{
    private static string? s_lastFailure;

    /// <summary>The reason the most recent refresh failed, or null when it succeeded (or none has run).</summary>
    public static string? LastFailure => Volatile.Read(ref s_lastFailure);

    public static void RecordFailure(string reason) => Volatile.Write(ref s_lastFailure, reason);

    public static void RecordSuccess() => Volatile.Write(ref s_lastFailure, null);
}
