namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>
/// Why the last access-token refresh of one session failed, if it did.
/// </summary>
/// <remarks>
/// When a refresh fails for any reason other than an invalid refresh token (a network error, a timeout, a server
/// error), the SDK swallows the error and retries the request with the expired token, which then fails with a bare
/// "401 (Unauthorized)". <see cref="ProtonHttpHandler"/> sees every refresh request, so it records the real reason
/// here, and the error message can name it. Each session has its own (see <see cref="AuthenticatedContext.TokenRefresh"/>),
/// so two sessions in one process do not mix up their reasons.
/// </remarks>
internal sealed class TokenRefreshStatus
{
    private string? _lastFailure;

    /// <summary>The reason the most recent refresh failed, or null when it succeeded (or none has run).</summary>
    public string? LastFailure => Volatile.Read(ref _lastFailure);

    public void RecordFailure(string reason) => Volatile.Write(ref _lastFailure, reason);

    public void RecordSuccess() => Volatile.Write(ref _lastFailure, null);
}
