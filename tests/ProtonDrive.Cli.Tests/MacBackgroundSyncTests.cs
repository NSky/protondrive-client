using System.Xml;
using System.Xml.Linq;
using NSkyLabs.ProtonDrive.Cli.Notifications;
using NSkyLabs.ProtonDrive.Cli.Service;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>Background sync on macOS: the launchd agent, protected folders and notifications.</summary>
public sealed class MacBackgroundSyncTests
{
    private const string Program = "/opt/homebrew/lib/node_modules/@nskylabs/protondrive-cli-osx-arm64/protondrive";

    [Fact]
    public void The_watch_agent_runs_the_supervisor_at_login_without_keeping_it_alive()
    {
        var plist = Parse(MacLaunchAgent.BuildPlist(useTimer: false, Program, "/Users/me/.local/state/protondrive/logs/launchd.log"));

        Assert.Equal(MacLaunchAgent.Label, Value(plist, "Label"));
        Assert.Equal([Program, "service", "run"], Arguments(plist));
        Assert.Equal("true", Element(plist, "RunAtLoad").Name.LocalName);
        Assert.Equal("Background", Value(plist, "ProcessType"));
        Assert.True(int.Parse(Value(plist, "ExitTimeOut")) > 30, "longer than the runner's own grace period");
        Assert.Equal("/Users/me/.local/state/protondrive/logs/launchd.log", Value(plist, "StandardErrorPath"));

        // The runner restarts the sync; launchd restarting it would loop after an ended session (exit 3).
        Assert.Null(TryElement(plist, "KeepAlive"));
        Assert.Null(TryElement(plist, "StartInterval"));
        Assert.Equal("continuous (watch)", MacLaunchAgent.DescribeMode(MacLaunchAgent.BuildPlist(false, Program, "/l")));
    }

    [Fact]
    public void The_timer_agent_runs_one_pass_every_15_minutes()
    {
        var text = MacLaunchAgent.BuildPlist(useTimer: true, Program, "/l");
        var plist = Parse(text);

        Assert.Equal([Program, "service", "run", "--once"], Arguments(plist));
        Assert.Equal("900", Value(plist, "StartInterval"));
        Assert.Equal("every 15 minutes (timer)", MacLaunchAgent.DescribeMode(text));
    }

    [Fact]
    public void Paths_with_special_characters_are_escaped()
    {
        const string odd = "/Users/me/Apps & <Tools>/protondrive";
        var plist = Parse(MacLaunchAgent.BuildPlist(useTimer: false, odd, "/Users/me/logs & stuff/launchd.log"));

        Assert.Equal(odd, Arguments(plist)[0]);
        Assert.Equal("/Users/me/logs & stuff/launchd.log", Value(plist, "StandardOutPath"));
    }

    [Theory]
    [InlineData("/Users/me/Documents", true)]
    [InlineData("/Users/me/Documents/Taxes", true)]
    [InlineData("/Users/me/documents/Taxes", true)]
    [InlineData("/Users/me/Desktop", true)]
    [InlineData("/Users/me/Downloads/x", true)]
    [InlineData("/Users/me/Library/Mobile Documents/com~apple~CloudDocs", true)]
    [InlineData("/Users/me/Proton", false)]
    [InlineData("/Users/me/DocumentsArchive", false)]
    [InlineData("/Volumes/Data/Documents", false)]
    public void Folders_macOS_keeps_from_background_programs_are_recognised(string path, bool expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Unix paths.
        }

        Assert.Equal(expected, MacLaunchAgent.IsProtected(path, home: "/Users/me"));
    }

    [Fact]
    public void Notification_text_is_quoted_for_AppleScript()
    {
        Assert.Equal("\"say \\\"hi\\\" C:\\\\x a b\"", DesktopNotifier.AppleScriptString("say \"hi\" C:\\x a\nb"));

        var script = DesktopNotifier.AppleScript("Title", "Body", urgent: true);
        Assert.Equal("display notification \"Body\" with title \"Title\" sound name \"Basso\"", script);
        Assert.DoesNotContain("sound", DesktopNotifier.AppleScript("Title", "Body", urgent: false), StringComparison.Ordinal);
    }

    private static XElement Parse(string plist)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
        using var reader = XmlReader.Create(new StringReader(plist), settings);
        var root = XDocument.Load(reader).Root!;
        Assert.Equal("plist", root.Name.LocalName);
        return root.Element("dict")!;
    }

    private static XElement? TryElement(XElement dict, string key) =>
        dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().First();

    private static XElement Element(XElement dict, string key) =>
        TryElement(dict, key) ?? throw new Xunit.Sdk.XunitException($"No key {key}.");

    private static string Value(XElement dict, string key) => Element(dict, key).Value;

    private static string[] Arguments(XElement dict) => [.. Element(dict, "ProgramArguments").Elements("string").Select(e => e.Value)];
}
