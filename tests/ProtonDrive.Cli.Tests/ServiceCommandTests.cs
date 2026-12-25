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

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Status_explains_the_two_modes_and_marks_the_one_that_is_on(bool watch, bool timer)
    {
        var (title, details) = ServiceCommand.DescribeModes(watch, timer, bothOn: false);

        Assert.Equal("Background sync has two modes. Only one should run at a time.", title);
        Assert.Contains($"{(watch ? "[on] " : "[off]")} Continuous: watches for file changes in the background", details, StringComparison.Ordinal);
        Assert.Contains($"{(timer ? "[on] " : "[off]")} Every 15 minutes: one sync pass", details, StringComparison.Ordinal);
        Assert.All(details.Split('\n'), line => Assert.InRange(line.TrimEnd().Length, 0, 80));
        Assert.Contains("\"inactive (dead)\" below is normal", details, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_warns_when_both_modes_are_on()
    {
        var (title, details) = ServiceCommand.DescribeModes(watchEnabled: true, timerEnabled: true, bothOn: true);

        Assert.StartsWith("WARNING: both background sync modes are on.", title, StringComparison.Ordinal);
        Assert.Contains("protondrive service enable --timer", details, StringComparison.Ordinal);
        Assert.DoesNotContain("is normal", details, StringComparison.Ordinal);
    }
}
