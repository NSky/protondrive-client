using System.Xml.Linq;
using NSkyLabs.ProtonDrive.Cli.Service;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>Background sync on Windows: the scheduled task, the restart rules and the log file.</summary>
public sealed class WindowsBackgroundSyncTests : IDisposable
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "protondrive-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void The_watch_task_starts_at_logon_headless_as_the_user_without_a_time_limit()
    {
        var xml = WindowsTask.BuildDefinition(useTimer: false, @"PC\me", @"C:\Windows\System32\conhost.exe", @"C:\Program Files\protondrive\protondrive.exe");
        var task = XDocument.Parse(xml).Root!;

        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", xml, StringComparison.Ordinal);
        var trigger = task.Element(Ns + "Triggers")!.Element(Ns + "LogonTrigger")!;
        Assert.Equal(@"PC\me", trigger.Element(Ns + "UserId")!.Value);
        Assert.Null(trigger.Element(Ns + "Repetition"));

        var principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;
        Assert.Equal("InteractiveToken", principal.Element(Ns + "LogonType")!.Value);
        Assert.Equal("LeastPrivilege", principal.Element(Ns + "RunLevel")!.Value);

        var settings = task.Element(Ns + "Settings")!;
        Assert.Equal("PT0S", settings.Element(Ns + "ExecutionTimeLimit")!.Value);
        Assert.Equal("IgnoreNew", settings.Element(Ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("false", settings.Element(Ns + "DisallowStartIfOnBatteries")!.Value);

        var exec = task.Element(Ns + "Actions")!.Element(Ns + "Exec")!;
        Assert.Equal(@"C:\Windows\System32\conhost.exe", exec.Element(Ns + "Command")!.Value);
        Assert.Equal(@"--headless ""C:\Program Files\protondrive\protondrive.exe"" service run", exec.Element(Ns + "Arguments")!.Value);
        Assert.Equal("continuous (watch)", WindowsTask.DescribeMode(xml));
    }

    [Fact]
    public void The_timer_task_repeats_every_15_minutes_and_runs_one_pass()
    {
        var xml = WindowsTask.BuildDefinition(useTimer: true, @"PC\me", "conhost.exe", @"C:\p\protondrive.exe");
        var trigger = XDocument.Parse(xml).Root!.Element(Ns + "Triggers")!.Element(Ns + "LogonTrigger")!;

        Assert.Equal("PT15M", trigger.Element(Ns + "Repetition")!.Element(Ns + "Interval")!.Value);
        Assert.EndsWith("service run --once", WindowsTask.Arguments(useTimer: true, @"C:\p\protondrive.exe"), StringComparison.Ordinal);
        Assert.Equal("every 15 minutes (timer)", WindowsTask.DescribeMode(xml));
    }

    [Fact]
    public void A_task_disabled_in_task_scheduler_says_so()
    {
        var xml = WindowsTask.BuildDefinition(useTimer: false, @"PC\me", "conhost.exe", "protondrive.exe");
        var doc = XDocument.Parse(xml);
        doc.Root!.Element(Ns + "Settings")!.Element(Ns + "Enabled")!.Value = "false";

        Assert.Equal("continuous (watch), but the task is disabled in Task Scheduler", WindowsTask.DescribeMode(doc.ToString()));
    }

    [Fact]
    public void An_ended_session_stops_the_background_sync_instead_of_restarting_it()
    {
        var (next, message) = BackgroundRunner.Decide(3, once: false);

        Assert.Equal(BackgroundRunner.Next.Stop, next);
        Assert.Contains("login", message, StringComparison.Ordinal);
        Assert.Contains("service enable", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "Stop")]
    [InlineData(130, "Stop")]
    [InlineData(75, "Restart")]
    [InlineData(1, "RestartLater")]
    [InlineData(-1073741819, "RestartLater")]
    public void Other_exit_codes_restart_as_the_systemd_unit_does(int exitCode, string expected)
    {
        Assert.Equal(expected, BackgroundRunner.Decide(exitCode, once: false).Next.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(75)]
    public void A_timer_pass_never_restarts(int exitCode)
    {
        Assert.Equal(BackgroundRunner.Next.Stop, BackgroundRunner.Decide(exitCode, once: true).Next);
    }

    [Fact]
    public void The_log_timestamps_lines_and_keeps_one_older_file()
    {
        var path = Path.Combine(_folder, "logs", "sync.log");
        var now = new DateTimeOffset(2026, 12, 2, 9, 5, 7, TimeSpan.Zero);
        using (var log = new BackgroundLog(path, maxBytes: 60, now: () => now))
        {
            log.WriteLine("first line of the log");
            log.WriteLine("second line of the log");
            log.WriteLine("third line, in a new file");
        }

        Assert.Equal(["2026-12-02 09:05:07 third line, in a new file"], BackgroundLog.Tail(path, 15));
        Assert.Equal(
            ["2026-12-02 09:05:07 first line of the log", "2026-12-02 09:05:07 second line of the log"],
            File.ReadAllLines(path + ".1"));
        Assert.Equal(["2026-12-02 09:05:07 second line of the log"], BackgroundLog.Tail(path + ".1", 1));
    }

    [Fact]
    public void A_missing_log_has_no_lines()
    {
        Assert.Empty(BackgroundLog.Tail(Path.Combine(_folder, "none.log"), 15));
    }
}
