using NSkyLabs.ProtonDrive.Cli.Service;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

public sealed class ServiceCommandTests
{
    [Theory]
    [InlineData("/usr/lib/node_modules/@nskylabs/protondrive-cli-linux-x64/protondrive")]
    [InlineData(@"C:\Users\me\AppData\Roaming\npm\node_modules\@nskylabs\protondrive-cli-win-x64\protondrive.exe")]
    public void A_missing_unit_under_npm_says_the_package_has_no_service(string programPath)
    {
        var message = ServiceCommand.UnitMissingMessage("protondrive-sync-watch.service", programPath);

        Assert.StartsWith("The systemd unit protondrive-sync-watch.service is not installed: the npm package", message, StringComparison.Ordinal);
        Assert.Contains("install.sh, .deb or .rpm, or the AUR", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/usr/bin/protondrive")]
    [InlineData(null)]
    public void A_missing_unit_elsewhere_says_how_to_install_it(string? programPath)
    {
        var message = ServiceCommand.UnitMissingMessage("protondrive-sync.timer", programPath);

        Assert.Equal("The systemd unit protondrive-sync.timer is not installed. Install protondrive with 'sudo make install' or the release's install.sh.", message);
    }
}
