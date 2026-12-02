namespace NSkyLabs.ProtonDrive.Cli;

/// <summary>The command-line client's name, version and identity, and the options it runs the libraries with.</summary>
internal static class AppInfo
{
    public const string CommandName = "protondrive";

    /// <summary>Shown in the help text (<c>protondrive help</c>) only.</summary>
    public const string Disclaimer = """
        This is unofficial, third-party software. It is not affiliated with, endorsed by or
        supported by Proton AG. It is provided "as is", without warranty of any kind, and the authors accept no
        responsibility or liability for any loss of data, damage to your account or other harm resulting from its
        use. Keep independent backups of anything important.
        """;

    /// <summary>Semantic version of this build (major.minor.patch).</summary>
    public static string Version { get; } = GetVersion();

    /// <summary>
    /// Value of the <c>x-pm-appversion</c> header. Proton requires third-party clients to identify themselves
    /// honestly using the shape <c>external-drive-{name}@{semver}-{channel}</c>.
    /// </summary>
    public static string ProtonAppVersion { get; } = $"external-drive-nsky_protondrive@{Version}-stable";

    /// <summary>
    /// Names the OS and architecture, such as <c>protondrive/0.4.0 (linux; x64)</c>, so each platform's client can be
    /// told apart (<see cref="Environment.OSVersion"/> says "Unix" for both Linux and macOS).
    /// </summary>
    public static string UserAgent { get; } =
        $"{CommandName}/{Version} ({OSName}; {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()})";

    private static string OSName =>
        OperatingSystem.IsLinux() ? "linux"
        : OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : OperatingSystem.IsFreeBSD() ? "freebsd"
        : "unknown";

    /// <summary>
    /// The options for the current user: <c>~/.config/protondrive</c>, <c>~/.local/state/protondrive</c> and this
    /// client's identity. <c>PROTONDRIVE_DEBUG_HTTP=1</c> traces each HTTP request to stderr; <c>=2</c> also its
    /// headers, with credentials redacted.
    /// </summary>
    public static ProtonDriveOptions ForThisUser()
    {
        var debugHttp = Environment.GetEnvironmentVariable("PROTONDRIVE_DEBUG_HTTP");
        return ProtonDriveOptions.ForUser(CommandName, ProtonAppVersion, UserAgent) with
        {
            HttpLog = debugHttp is "1" or "2" or "true" ? line => Console.Error.WriteLine($"[http] {line}") : null,
            HttpLogHeaders = debugHttp is "2",
        };
    }

    private static string GetVersion()
    {
        var version = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }
}
