using NSkyLabs.ProtonDrive.Core.Diagnostics;
using Proton.Drive.Sdk.Account;
using Proton.Drive.Sdk.Account.Authentication;
using Proton.Drive.Sdk.Account.Users;
using Proton.Sdk.Api;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>There is no saved login: the app should ask the user to log in.</summary>
public sealed class NotLoggedInException() : Exception("Not logged in.");

/// <summary>
/// A resumed, ready-to-use Proton session plus the account client bound to it.
/// </summary>
/// <summary>
/// A signed-in session, with the options it was opened with (see <see cref="ProtonDriveOptions"/>) and the state of
/// its token refreshes.
/// </summary>
internal sealed record AuthenticatedContext(
    ProtonApiSession Session,
    ProtonAccountClient AccountClient,
    StoredSession Stored,
    ProtonDriveOptions Options,
    TokenRefreshStatus TokenRefresh);

/// <summary>Asks the user for what a login needs. Implemented by the front end (the console app).</summary>
public interface ILoginPrompter
{
    string ReadUsername();

    /// <summary>Returns the secret as UTF-8 bytes; the caller clears the array.</summary>
    byte[] ReadPassword();

    string ReadSecondFactorCode();

    /// <summary>Returns the secret as UTF-8 bytes; the caller clears the array.</summary>
    byte[] ReadMailboxPassword();

    void ShowError(string message);
}

/// <summary>Signs in, resumes and ends the Proton session saved in <paramref name="store"/>.</summary>
internal sealed class AuthService(SessionStore store, ProtonDriveOptions driveOptions)
{
    public ProtonDriveOptions Options => driveOptions;

    private const int MaxSecondFactorAttempts = 3;

    public async Task<AuthenticatedContext> LoginAsync(ILoginPrompter prompter, string? username, CancellationToken cancellationToken)
    {
        username ??= prompter.ReadUsername();
        var password = prompter.ReadPassword();

        try
        {
            var cache = new PassphraseCapturingCacheRepository();
            var refreshStatus = new TokenRefreshStatus();
            var options = new ProtonSessionOptions
            {
                CacheRepository = cache,
                UserAgent = driveOptions.UserAgent,
                CustomHttpMessageHandlerFactory = () => new ProtonHttpHandler(store, refreshStatus, HttpTrace.For(driveOptions)),
            };

            var session = await ProtonApiSession.BeginAsync(username, password, driveOptions.AppVersion, options, cancellationToken)
                .ConfigureAwait(false);

            var neededSecondFactor = session.IsWaitingForSecondFactorCode;
            if (neededSecondFactor)
            {
                await ApplySecondFactorAsync(prompter, session, cancellationToken).ConfigureAwait(false);
            }

            // BeginAsync only derives key passphrases itself for single-password accounts without 2FA.
            if (session.PasswordMode == PasswordMode.Dual)
            {
                var mailboxPassword = prompter.ReadMailboxPassword();
                try
                {
                    await session.ApplyDataPasswordAsync(mailboxPassword, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Array.Clear(mailboxPassword);
                }
            }
            else if (neededSecondFactor || cache.CapturedPassphrases.Count == 0)
            {
                await session.ApplyDataPasswordAsync(password, cancellationToken).ConfigureAwait(false);
            }

            var accountClient = CreateAccountClient(session);

            // Unlocking the primary address key proves the derived passphrases are correct.
            await VerifyKeysAsync(accountClient, cancellationToken).ConfigureAwait(false);

            var (accessToken, refreshToken) = await session.TokenCredential.GetTokensAsync(cancellationToken).ConfigureAwait(false);

            var stored = new StoredSession
            {
                SessionId = session.SessionId.ToString(),
                Username = session.Username,
                UserId = session.UserId.ToString(),
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                Scopes = session.Scopes,
                PasswordMode = (int)session.PasswordMode,
                KeyPassphrases = cache.CapturedPassphrases.ToDictionary(x => x.Key, x => Convert.ToBase64String(x.Value)),
            };

            store.Save(stored);
            AttachPersistence(session, stored);

            return new AuthenticatedContext(session, accountClient, stored, driveOptions, refreshStatus);
        }
        finally
        {
            Array.Clear(password);
        }
    }

    public async Task<AuthenticatedContext> ResumeAsync(CancellationToken cancellationToken)
    {
        var stored = store.Load() ?? throw new NotLoggedInException();
        var refreshStatus = new TokenRefreshStatus();

        var options = new ProtonClientOptions
        {
            UserAgent = driveOptions.UserAgent,
            CustomHttpMessageHandlerFactory = () => new ProtonHttpHandler(store, refreshStatus, HttpTrace.For(driveOptions)),
        };

        var session = ProtonApiSession.Resume(
            (SessionId)stored.SessionId,
            stored.Username,
            (UserId)stored.UserId,
            stored.AccessToken,
            stored.RefreshToken,
            stored.Scopes,
            isWaitingForSecondFactorCode: false,
            (PasswordMode)stored.PasswordMode,
            accountBaseUrl: null,
            driveOptions.AppVersion,
            options);

        foreach (var (keyId, passphrase) in stored.KeyPassphrases)
        {
            await session.SetAccountKeyPassphraseAsync(keyId, Convert.FromBase64String(passphrase), cancellationToken).ConfigureAwait(false);
        }

        AttachPersistence(session, stored);

        return new AuthenticatedContext(session, CreateAccountClient(session), stored, driveOptions, refreshStatus);
    }

    /// <summary>
    /// Ends the session on the server and deletes the local session.
    /// Returns <see langword="false"/> if there was no session, and a warning if the server could not be reached.
    /// </summary>
    public async Task<(bool WasLoggedIn, string? Warning)> LogoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (store.Load() is null)
            {
                return (false, null);
            }
        }
        catch (SessionProtectionException ex)
        {
            // Logging out must still work when the encrypted session cannot be read (e.g. a replaced TPM).
            store.Delete();
            return (true, $"{ex.Message} Removed the local session without ending it on the server.");
        }

        string? warning = null;
        try
        {
            var context = await ResumeAsync(cancellationToken).ConfigureAwait(false);
            await context.Session.EndAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ProtonApiException or HttpRequestException)
        {
            warning = $"Could not end the session on the server ({ex.Message}). Removed the local session anyway.";
        }

        store.Delete();
        return (true, warning);
    }

    private static ProtonAccountClient CreateAccountClient(ProtonApiSession session)
    {
        return new ProtonAccountClient(
            session.CreateHttpClientFactory(),
            session.ClientConfiguration.CacheRepository,
            session.SessionSecretCache,
            session.ClientConfiguration.Telemetry);
    }

    private static async Task ApplySecondFactorAsync(ILoginPrompter prompter, ProtonApiSession session, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var code = prompter.ReadSecondFactorCode();
            try
            {
                await session.ApplySecondFactorCodeAsync(code, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ProtonApiException ex) when (attempt < MaxSecondFactorAttempts)
            {
                prompter.ShowError($"Two-factor code rejected: {ex.Message}");
            }
        }
    }

    private static async Task VerifyKeysAsync(ProtonAccountClient accountClient, CancellationToken cancellationToken)
    {
        try
        {
            var address = await accountClient.GetCurrentUserDefaultAddressAsync(cancellationToken).ConfigureAwait(false);
            await accountClient.GetAddressPrimaryPrivateKeyAsync(address.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not HttpRequestException)
        {
            throw new InvalidOperationException(
                "Authenticated, but the account keys could not be unlocked. Check the (mailbox) password.",
                ex);
        }
    }

    private void AttachPersistence(ProtonApiSession session, StoredSession stored)
    {
        session.TokenCredential.TokensRefreshed += (accessToken, refreshToken) =>
        {
            stored.AccessToken = accessToken;
            stored.RefreshToken = refreshToken;

            // Usually already saved by ProtonHttpHandler while it held the session lock; this is a no-op then.
            store.UpdateTokens(stored.SessionId, accessToken, refreshToken);
        };

        session.Ended += () => store.Delete();
    }
}
