using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive;

/// <summary>What logging out did: whether there was a login, and a warning when the server could not be told.</summary>
public sealed record LogoutResult(bool WasLoggedIn, string? Warning);

/// <summary>
/// The Proton account an app works with: signs in, resumes the saved login, and signs out. The login is kept in
/// <see cref="ProtonDriveOptions.ConfigDirectory"/>, shared with other processes that use the same folder (the
/// command-line client and its background sync, for <see cref="ProtonDriveOptions.ForUser"/> with <c>protondrive</c>).
/// </summary>
/// <example>
/// <code>
/// var account = new ProtonDriveAccount(options);
/// var session = account.HasSavedLogin
///     ? await account.ResumeAsync(ct)
///     : await account.LoginAsync(new MyLoginDialog(), username: null, ct);
/// var items = await session.Files.ListAsync("/Documents", ct);
/// </code>
/// </example>
public sealed class ProtonDriveAccount
{
    private readonly SessionStore _store;
    private readonly AuthService _auth;

    public ProtonDriveAccount(ProtonDriveOptions options)
    {
        Options = options;
        _store = new SessionStore(options.ConfigDirectory);
        _auth = new AuthService(_store, options);
    }

    public ProtonDriveOptions Options { get; }

    /// <summary>Whether a login is saved, so <see cref="ResumeAsync"/> can be tried without asking the user.</summary>
    public bool HasSavedLogin => _store.Load() is not null;

    /// <summary>Signs in, asking <paramref name="prompter"/> for the password, a 2FA code and the mailbox password as needed.</summary>
    /// <remarks>
    /// Without an <see cref="ILoginStorageConsent"/>, a login that cannot be saved encrypted as planned does not go
    /// ahead; the overload that takes one asks it instead.
    /// </remarks>
    public Task<ProtonDriveSession> LoginAsync(ILoginPrompter prompter, string? username, CancellationToken cancellationToken) =>
        LoginAsync(prompter, username, consent: null, cancellationToken);

    /// <summary>
    /// Signs in, asking <paramref name="prompter"/> for the password, a 2FA code and the mailbox password as needed,
    /// and, first, <paramref name="consent"/> how to save the login if it cannot be saved encrypted as planned.
    /// </summary>
    /// <exception cref="InvalidOperationException">The login cannot be saved as allowed. Checked before signing in; if
    /// saving still fails afterwards, the new session is ended on the server.</exception>
    public Task<ProtonDriveSession> LoginAsync(ILoginPrompter prompter, string? username, ILoginStorageConsent? consent, CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        return new ProtonDriveSession(await _auth.LoginAsync(prompter, username, consent, cancellationToken).ConfigureAwait(false));
    });

    /// <summary>
    /// Signs in through the browser, as Proton's own apps do: no password passes through this app.
    /// <paramref name="showSignInUrl"/> gets the address to open (on this or another device); the task then waits, up
    /// to 10 minutes, until the user has signed in there, and throws <see cref="TimeoutException"/> after that.
    /// </summary>
    public Task<ProtonDriveSession> LoginInBrowserAsync(Action<Uri> showSignInUrl, CancellationToken cancellationToken) =>
        LoginInBrowserAsync(showSignInUrl, consent: null, cancellationToken);

    /// <summary>
    /// Like <see cref="LoginInBrowserAsync(Action{Uri}, CancellationToken)"/>, asking <paramref name="consent"/> first
    /// how to save the login if it cannot be saved encrypted as planned.
    /// </summary>
    /// <exception cref="InvalidOperationException">The login cannot be saved as allowed. Checked before the sign-in
    /// address is shown; if saving still fails afterwards, the new session is ended on the server.</exception>
    public Task<ProtonDriveSession> LoginInBrowserAsync(Action<Uri> showSignInUrl, ILoginStorageConsent? consent, CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        return new ProtonDriveSession(await _auth.LoginInBrowserAsync(showSignInUrl, consent, cancellationToken).ConfigureAwait(false));
    });

    /// <summary>Opens the saved login. Throws <see cref="NotLoggedInException"/> when there is none.</summary>
    public Task<ProtonDriveSession> ResumeAsync(CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        return new ProtonDriveSession(await _auth.ResumeAsync(cancellationToken).ConfigureAwait(false));
    });

    /// <summary>Ends the session on the server and deletes the saved login.</summary>
    public Task<LogoutResult> LogoutAsync(CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        var (wasLoggedIn, warning) = await _auth.LogoutAsync(cancellationToken).ConfigureAwait(false);
        return new LogoutResult(wasLoggedIn, warning);
    });
}

/// <summary>A signed-in Proton session, and the user's files in it.</summary>
public sealed class ProtonDriveSession
{
    internal ProtonDriveSession(AuthenticatedContext context)
    {
        Context = context;
        Backend = new SdkDrive(DriveBrowser.Create(context));
        Files = new DriveFiles(Backend);
    }

    public string Username => Context.Session.Username;

    /// <summary>The files and folders in My files.</summary>
    public DriveFiles Files { get; }

    /// <summary>
    /// Why the last access-token refresh failed, if it did: a request that then fails with "401 (Unauthorized)" can say
    /// why. Null when the last refresh worked.
    /// </summary>
    public string? LastTokenRefreshFailure => Context.TokenRefresh.LastFailure;

    internal AuthenticatedContext Context { get; }

    /// <summary>Proton Drive as the services reach it; the sync library adds folders through it.</summary>
    internal IDriveBackend Backend { get; }
}
