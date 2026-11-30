namespace NSkyLabs.ProtonDrive.Core;

/// <summary>
/// Where an app that uses these libraries keeps its data, and how it identifies itself to Proton. The libraries read
/// paths and identity only from here, never from <see cref="AppInfo"/>, so another app (a desktop app, tests) can
/// keep its data elsewhere and run side by side with the command-line client.
/// </summary>
internal sealed record ProtonDriveOptions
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

    /// <summary>The sync state databases and per-pair locks.</summary>
    public string SyncStateDirectory => Path.Combine(StateDirectory, "sync");

    /// <summary>"Needs attention" summaries, one file per sync pair.</summary>
    public string AttentionDirectory => Path.Combine(StateDirectory, "attention");

    /// <summary>
    /// The command-line client's options for the current user: the XDG folders (<c>~/.config/protondrive</c>,
    /// <c>~/.local/state/protondrive</c>) and its own app version.
    /// </summary>
    public static ProtonDriveOptions ForThisUser() => new()
    {
        ConfigDirectory = AppInfo.ConfigDirectory,
        StateDirectory = AppInfo.StateDirectory,
        AppVersion = AppInfo.ProtonAppVersion,
        UserAgent = AppInfo.UserAgent,
    };
}
