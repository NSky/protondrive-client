using System.Security.Cryptography;
using System.Text.Json;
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

/// <summary>
/// Asks the user, before signing in, how to save the login when it cannot be saved encrypted as planned. Implemented
/// by the front end; without one, nothing is asked and such a login does not go ahead.
/// </summary>
public interface ILoginStorageConsent
{
    /// <summary>
    /// The program that encrypts the saved login (<c>systemd-creds</c> on Linux) was found only at
    /// <paramref name="path"/>, outside the system folders it is trusted in: a program there could read the login.
    /// True to use it, now and later (it is remembered); false to save the login as a plain file instead.
    /// Nothing is run from <paramref name="path"/> before a yes.
    /// </summary>
    bool AcceptEncryptionProgram(string path);

    /// <summary>
    /// Encrypting the login does not work, for <paramref name="reason"/> (test data was tried before signing in).
    /// True to save it as a plain file readable only by the user; false to not sign in.
    /// </summary>
    bool AllowUnencryptedLogin(string reason);
}

/// <summary>Signs in, resumes and ends the Proton session saved in <paramref name="store"/>.</summary>
internal sealed class AuthService(SessionStore store, ProtonDriveOptions driveOptions)
{
    public ProtonDriveOptions Options => driveOptions;

    private const int MaxSecondFactorAttempts = 3;

    public async Task<AuthenticatedContext> LoginAsync(ILoginPrompter prompter, string? username, ILoginStorageConsent? consent, CancellationToken cancellationToken)
    {
        // Before anything is asked or signed in: a login that cannot be saved as the user wants does not start.
        var storage = store.PrepareNewLogin(consent);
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

            await SaveNewLoginAsync(session, stored, storage).ConfigureAwait(false);
            AttachPersistence(session, stored);

            return new AuthenticatedContext(session, accountClient, stored, driveOptions, refreshStatus);
        }
        finally
        {
            Array.Clear(password);
        }
    }

    /// <summary>
    /// Signs in through the browser: asks Proton for a sign-in address, hands it to <paramref name="showSignInUrl"/>,
    /// then waits (up to <see cref="BrowserLogin.MaxWait"/>) until the user has signed in there. No password passes
    /// through this process.
    /// </summary>
    public async Task<AuthenticatedContext> LoginInBrowserAsync(Action<Uri> showSignInUrl, ILoginStorageConsent? consent, CancellationToken cancellationToken)
    {
        // Before the sign-in address is shown: a login that cannot be saved as the user wants does not start.
        var storage = store.PrepareNewLogin(consent);

        var trace = HttpTrace.For(driveOptions);
        using var http = new HttpClient(new TracingHandler(trace) { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = ApiBaseUrl,
            Timeout = TimeSpan.FromSeconds(60),
        };
        http.DefaultRequestHeaders.Add("x-pm-appversion", driveOptions.AppVersion);
        if (!string.IsNullOrEmpty(driveOptions.UserAgent))
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", driveOptions.UserAgent);
        }

        string selector, userCode;
        using (var init = await GetJsonAsync(http, "auth/v4/sessions/forks", cancellationToken).ConfigureAwait(false))
        {
            selector = RequiredString(init.RootElement, "Selector");
            userCode = RequiredString(init.RootElement, "UserCode");
        }

        var key = RandomNumberGenerator.GetBytes(32);
        byte[]? keyPassword = null;
        var signedIn = false;
        try
        {
            showSignInUrl(BrowserLogin.SignInUrl(BrowserLogin.ClientIdFor(driveOptions.AppVersion), userCode, key));

            var deadline = DateTimeOffset.UtcNow + BrowserLogin.MaxWait;
            JsonDocument fork;
            while (true)
            {
                await Task.Delay(BrowserLogin.PollInterval, cancellationToken).ConfigureAwait(false);
                using var response = await http.GetAsync($"auth/v4/sessions/forks/{Uri.EscapeDataString(selector)}", cancellationToken)
                    .ConfigureAwait(false);

                // 422: the user has not signed in yet.
                if ((int)response.StatusCode == 422)
                {
                    if (DateTimeOffset.UtcNow > deadline)
                    {
                        throw new TimeoutException(
                            $"The sign-in in the browser did not finish within {BrowserLogin.MaxWait.TotalMinutes:0} minutes.");
                    }

                    continue;
                }

                fork = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
                break;
            }

            string sessionId, accessToken, refreshToken, userId;
            IReadOnlyList<string>? scopes;
            using (fork)
            {
                var root = fork.RootElement;
                sessionId = RequiredString(root, "UID");
                accessToken = RequiredString(root, "AccessToken");
                refreshToken = RequiredString(root, "RefreshToken");
                userId = RequiredString(root, "UserID");
                scopes = root.TryGetProperty("Scopes", out var s) && s.ValueKind == JsonValueKind.Array
                    ? [.. s.EnumerateArray().Select(x => x.GetString() ?? string.Empty)]
                    : null;
                keyPassword = BrowserLogin.DecryptKeyPassword(key, RequiredString(root, "Payload"));
            }

            signedIn = true;
            return await OpenForkedSessionAsync(sessionId, userId, accessToken, refreshToken, scopes, keyPassword, storage, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (keyPassword is not null)
            {
                CryptographicOperations.ZeroMemory(keyPassword);
            }

            if (!signedIn)
            {
                // Best effort: the sign-in address stops working at once instead of when the selector expires.
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var _ = await http.DeleteAsync($"auth/v4/sessions/forks/{Uri.EscapeDataString(selector)}", cleanup.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                }
            }
        }
    }

    private async Task<AuthenticatedContext> OpenForkedSessionAsync(
        string sessionId,
        string userId,
        string accessToken,
        string refreshToken,
        IReadOnlyList<string>? scopes,
        byte[] keyPassword,
        NewLoginStorage storage,
        CancellationToken cancellationToken)
    {
        var refreshStatus = new TokenRefreshStatus();
        var options = new ProtonClientOptions
        {
            UserAgent = driveOptions.UserAgent,
            CustomHttpMessageHandlerFactory = () => new ProtonHttpHandler(store, refreshStatus, HttpTrace.For(driveOptions)),
        };

        // The fork does not give the user's name, so the session is opened once to ask, then again under that name.
        var probe = ProtonApiSession.Resume(
            (ProtonSessionId)sessionId, "-", (UserId)userId, accessToken, refreshToken, scopes ?? [],
            isWaitingForSecondFactorCode: false, PasswordMode.Single, accountBaseUrl: null, driveOptions.AppVersion, options);
        if (scopes is null)
        {
            await probe.RefreshScopesAsync(cancellationToken).ConfigureAwait(false);
        }

        var http = probe.CreateHttpClientFactory(ApiBaseUrl).CreateClient();
        string username;
        List<string> userKeyIds;
        using (var users = await GetJsonAsync(http, "core/v4/users", cancellationToken).ConfigureAwait(false))
        {
            var user = users.RootElement.GetProperty("User");
            var name = user.TryGetProperty("Name", out var n) ? n.GetString() : null;
            username = !string.IsNullOrEmpty(name) ? name : RequiredString(user, "Email");
            userKeyIds = user.TryGetProperty("Keys", out var keys) && keys.ValueKind == JsonValueKind.Array
                ? [.. keys.EnumerateArray().Select(k => RequiredString(k, "ID"))]
                : [];
        }

        var passwordMode = PasswordMode.Single;
        try
        {
            using var settings = await GetJsonAsync(http, "core/v4/settings", cancellationToken).ConfigureAwait(false);
            if (settings.RootElement.TryGetProperty("UserSettings", out var userSettings)
                && userSettings.TryGetProperty("Password", out var password)
                && password.TryGetProperty("Mode", out var mode)
                && mode.TryGetInt32(out var value)
                && Enum.IsDefined((PasswordMode)value))
            {
                passwordMode = (PasswordMode)value;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            // Only shown by whoami; a single password is what a browser sign-in amounts to here.
        }

        var (currentAccess, currentRefresh) = await probe.TokenCredential.GetTokensAsync(cancellationToken).ConfigureAwait(false);
        var session = ProtonApiSession.Resume(
            (ProtonSessionId)sessionId, username, (UserId)userId, currentAccess, currentRefresh, probe.Scopes,
            isWaitingForSecondFactorCode: false, passwordMode, accountBaseUrl: null, driveOptions.AppVersion, options);

        // Proton encrypts all user keys with the one key password, the same secret a password login derives per key.
        var passphrases = new Dictionary<string, string>();
        foreach (var keyId in userKeyIds)
        {
            await session.SetAccountKeyPassphraseAsync(keyId, keyPassword, cancellationToken).ConfigureAwait(false);
            passphrases[keyId] = Convert.ToBase64String(keyPassword);
        }

        var accountClient = CreateAccountClient(session);
        await VerifyKeysAsync(accountClient, cancellationToken).ConfigureAwait(false);

        var stored = new StoredSession
        {
            SessionId = sessionId,
            Username = username,
            UserId = userId,
            AccessToken = currentAccess,
            RefreshToken = currentRefresh,
            Scopes = session.Scopes,
            PasswordMode = (int)passwordMode,
            KeyPassphrases = passphrases,
        };

        await SaveNewLoginAsync(session, stored, storage).ConfigureAwait(false);
        AttachPersistence(session, stored);

        return new AuthenticatedContext(session, accountClient, stored, driveOptions, refreshStatus);
    }

    /// <summary>
    /// Saves a login that just succeeded, as decided before signing in (see <see cref="SessionStore.PrepareNewLogin"/>).
    /// If encrypting fails after all, its new session is ended on the server: nothing could resume it, so it would
    /// only stay signed in there.
    /// </summary>
    private async Task SaveNewLoginAsync(ProtonApiSession session, StoredSession stored, NewLoginStorage storage)
    {
        try
        {
            store.SaveNewLogin(stored, storage);
        }
        catch (SessionProtectionException)
        {
            try
            {
                await session.EndAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ProtonApiException or HttpRequestException)
            {
                // The login fails either way; the server ends an unused session itself in time.
            }

            throw;
        }
    }

    private static readonly Uri ApiBaseUrl = new("https://drive-api.proton.me/");

    private static async Task<JsonDocument> GetJsonAsync(HttpClient http, string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken).ConfigureAwait(false);
        return await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        JsonDocument? json = null;
        try
        {
            json = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
        }

        if (response.IsSuccessStatusCode && json is not null)
        {
            return json;
        }

        var error = json?.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("Error", out var e)
            ? e.GetString()
            : null;
        json?.Dispose();
        throw new InvalidOperationException(
            $"Proton refused the browser sign-in ({(int)response.StatusCode} {response.ReasonPhrase}{(error is null ? "" : ": " + error)}).");
    }

    private static string RequiredString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"Proton's answer to the browser sign-in has no {name}.");

    /// <summary>Traces the browser sign-in's own requests, like the SDK's (see <see cref="ProtonDriveOptions.HttpLog"/>).</summary>
    private sealed class TracingHandler(HttpTrace trace) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            trace.SendAsync(request, base.SendAsync, cancellationToken);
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
            (ProtonSessionId)stored.SessionId,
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
