using NSkyLabs.ProtonDrive.Cli;
using NSkyLabs.ProtonDrive.Core;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>The command-line client's own identity and folders, which the libraries no longer know about.</summary>
public sealed class AppInfoTests
{
    [Fact]
    public void The_client_uses_its_own_folders_and_identity()
    {
        var options = AppInfo.ForThisUser();
        var defaults = ProtonDriveOptions.ForUser(AppInfo.CommandName, AppInfo.ProtonAppVersion, AppInfo.UserAgent);

        Assert.Equal(defaults.ConfigDirectory, options.ConfigDirectory);
        Assert.Equal(defaults.StateDirectory, options.StateDirectory);
        Assert.Equal("protondrive", Path.GetFileName(options.ConfigDirectory));
        Assert.StartsWith("external-drive-nsky_protondrive@", AppInfo.ProtonAppVersion, StringComparison.Ordinal);
        Assert.Equal(AppInfo.ProtonAppVersion, options.AppVersion);
        Assert.Equal(AppInfo.UserAgent, options.UserAgent);
    }

    [Fact]
    public void The_user_agent_names_the_OS_and_architecture()
    {
        var os = OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsWindows() ? "windows" : "macos";

        Assert.Matches($@"^protondrive/\d+\.\d+\.\d+ \({os}; (x64|arm64)\)$", AppInfo.UserAgent);
    }
}
