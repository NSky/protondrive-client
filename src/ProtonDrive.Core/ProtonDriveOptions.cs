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
    /// Options for an app that keeps its data in the current user's usual folders, named <paramref name="folderName"/>:
    /// <c>~/.config/{folderName}</c> and <c>$XDG_STATE_HOME/{folderName}</c> (by default
    /// <c>~/.local/state/{folderName}</c>) on Linux. With <c>protondrive</c>, the app shares the command-line client's
    /// login and synced folders.
    /// </summary>
    public static ProtonDriveOptions ForUser(string folderName, string appVersion, string userAgent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        return new()
        {
            ConfigDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
                folderName),
            StateDirectory = GetStateDirectory(folderName),
            AppVersion = appVersion,
            UserAgent = userAgent,
        };
    }

    private static string GetStateDirectory(string folderName)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            var root = !string.IsNullOrEmpty(xdgState) && Path.IsPathRooted(xdgState)
                ? xdgState
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");

            return Path.Combine(root, folderName);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            folderName,
            "state");
    }
}
