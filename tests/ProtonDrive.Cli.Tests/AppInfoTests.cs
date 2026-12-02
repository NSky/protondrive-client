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

        Assert.Matches($@"^protondrive/\d+\.\d+\.\d+(-[0-9A-Za-z.]+)? \({os}; (x64|arm64)\)$", AppInfo.UserAgent);
    }

    [Theory]
    [InlineData("0.4.0", "0.4.0")]
    [InlineData("0.4.0+3f2a9c1d", "0.4.0")]
    [InlineData("0.4.0-rc.1+3f2a9c1d", "0.4.0-rc.1")]
    [InlineData(null, "1.2.3")]
    [InlineData("", "1.2.3")]
    public void The_version_shown_leaves_out_build_metadata(string? informational, string expected) =>
        Assert.Equal(expected, AppInfo.DisplayVersion(informational, new Version(1, 2, 3, 0)));

    [Theory]
    [InlineData("0.4.0", "external-drive-nsky_protondrive@0.4.0-stable")]
    [InlineData("0.4.0-rc.1", "external-drive-nsky_protondrive@0.4.0-beta")]
    public void Proton_is_told_a_pre_release_is_beta(string version, string expected) =>
        Assert.Equal(expected, AppInfo.ProtonVersion(version));
}
