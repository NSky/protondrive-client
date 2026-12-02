using System.Reflection;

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

    /// <summary>Semantic version of this build: <c>0.4.0</c>, or a pre-release such as <c>0.4.0-rc.1</c>.</summary>
    public static string Version { get; } = DisplayVersion(
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(AppInfo).Assembly.GetName().Version);

    /// <summary>
    /// Value of the <c>x-pm-appversion</c> header. Proton requires third-party clients to identify themselves
    /// honestly using the shape <c>external-drive-{name}@{major.minor.patch}-{channel}</c>: <c>stable</c> for a
    /// release, <c>beta</c> for a pre-release.
    /// </summary>
    public static string ProtonAppVersion { get; } = ProtonVersion(Version);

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

    /// <summary>
    /// The informational version without its build metadata (<c>0.4.0-rc.1+3f2a…</c> gives <c>0.4.0-rc.1</c>), or
    /// major.minor.patch of the assembly version when there is none.
    /// </summary>
    internal static string DisplayVersion(string? informationalVersion, Version? assemblyVersion)
    {
        var informational = informationalVersion?.Split('+')[0];
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        var version = assemblyVersion ?? new Version(0, 0, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }

    /// <summary><c>0.4.0</c> gives <c>…@0.4.0-stable</c>, <c>0.4.0-rc.1</c> gives <c>…@0.4.0-beta</c>.</summary>
    internal static string ProtonVersion(string version)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        return dash < 0
            ? $"external-drive-nsky_protondrive@{version}-stable"
            : $"external-drive-nsky_protondrive@{version[..dash]}-beta";
    }
}
