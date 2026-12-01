namespace NSkyLabs.ProtonDrive.Core;

/// <summary>
/// Where an app that uses these libraries keeps its data, and how it identifies itself to Proton. The libraries read
/// paths and identity only from here, so another app (a desktop app, tests) can keep its data elsewhere and run side
/// by side with the command-line client.
/// </summary>
public sealed record ProtonDriveOptions
{
    /// <summary>Settings and the saved login: <c>session.json</c> (or <c>session.cred</c>), <c>sync.json</c> and their locks.</summary>
    public required string ConfigDirectory { get; init; }

    /// <summary>Data that can be rebuilt: the sync state databases and "needs attention" summaries.</summary>
    public required string StateDirectory { get; init; }

    /// <summary>
    /// The app version sent to Proton (<c>x-pm-appversion</c>), such as <c>external-drive-nsky_protondrive@0.3.0-stable</c>.
    /// Proton uses it to tell clients apart.
    /// </summary>
    public required string AppVersion { get; init; }

    public required string UserAgent { get; init; }

    /// <summary>
    /// Receives one line per HTTP request to Proton (method, URL, status, duration), for debugging. Null, the
    /// default, traces nothing. Request and response bodies are never traced.
    /// </summary>
    public Action<string>? HttpLog { get; init; }

    /// <summary>Also sends each request's headers to <see cref="HttpLog"/>, with credentials and tokens redacted.</summary>
    public bool HttpLogHeaders { get; init; }

    /// <summary>The sync state databases and per-pair locks.</summary>
    public string SyncStateDirectory => Path.Combine(StateDirectory, "sync");

    /// <summary>"Needs attention" summaries, one file per sync pair.</summary>
    public string AttentionDirectory => Path.Combine(StateDirectory, "attention");

    /// <summary>
    /// Options for an app that keeps its data in the current user's usual folders, named <paramref name="folderName"/>.
    /// With <c>protondrive</c>, the app shares the command-line client's login and synced folders.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>Linux:</b> <c>$XDG_CONFIG_HOME/{folderName}</c> (by default <c>~/.config/{folderName}</c>) and
    /// <c>$XDG_STATE_HOME/{folderName}</c> (by default <c>~/.local/state/{folderName}</c>).</item>
    /// <item><b>Windows:</b> <c>%LOCALAPPDATA%\{folderName}</c> and <c>%LOCALAPPDATA%\{folderName}\state</c>. Not the
    /// roaming <c>%APPDATA%</c>: the login and the local paths of synced folders belong to this computer.</item>
    /// <item><b>macOS:</b> <c>~/Library/Application Support/{folderName}</c> and the <c>state</c> folder in it.</item>
    /// </list>
    /// </remarks>
    public static ProtonDriveOptions ForUser(string folderName, string appVersion, string userAgent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        var (config, state) = GetUserDirectories(folderName);
        return new()
        {
            ConfigDirectory = config,
            StateDirectory = state,
            AppVersion = appVersion,
            UserAgent = userAgent,
        };
    }

    private static (string Config, string State) GetUserDirectories(string folderName)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            // .NET's ApplicationData follows $XDG_CONFIG_HOME here.
            var config = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
                folderName);

            var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            var stateRoot = !string.IsNullOrEmpty(xdgState) && Path.IsPathRooted(xdgState)
                ? xdgState
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");

            return (config, Path.Combine(stateRoot, folderName));
        }

        // %LOCALAPPDATA% on Windows, ~/Library/Application Support on macOS.
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            folderName);

        return (root, Path.Combine(root, "state"));
    }
}
