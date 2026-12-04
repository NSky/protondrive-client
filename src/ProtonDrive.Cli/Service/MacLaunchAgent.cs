using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive.Cli.Service;

/// <summary>
/// <c>service enable|disable|status</c> on macOS: a launchd agent of the user's own
/// (<c>~/Library/LaunchAgents/</c>), started when they log in. It runs <c>protondrive service run</c>
/// (<see cref="BackgroundRunner"/>), which keeps <c>sync --watch</c> going and writes its output to a log file.
/// </summary>
/// <remarks>
/// <para>launchd runs the supervisor rather than <c>sync --watch</c> itself because it cannot express the restart
/// rules: an ended session (exit 3) must stop for good instead of restarting in a loop. So the agent has no
/// <c>KeepAlive</c>; <see cref="BackgroundRunner"/> restarts the sync.</para>
/// <para>The agent lives in the user's GUI domain (<c>gui/&lt;uid&gt;</c>): it runs while they are logged in, like
/// the Windows task, and can show notifications. <c>launchctl bootout</c> stops it with SIGTERM, then SIGKILL after
/// <c>ExitTimeOut</c>, which leaves the sync time to finish its current step.</para>
/// <para>macOS keeps background programs out of Documents, Desktop, Downloads and iCloud Drive until the user gives
/// them Full Disk Access; <see cref="FullDiskAccessHint"/> says how.</para>
/// </remarks>
internal static class MacLaunchAgent
{
    /// <summary>The agent's label in launchd, and its file name.</summary>
    public const string Label = "io.github.nsky.protondrive.sync";

    /// <summary>How long launchd waits after SIGTERM before SIGKILL: longer than the runner's own grace period.</summary>
    private const int ExitTimeOutSeconds = 45;

    private static readonly string[] ProtectedFolders = ["Documents", "Desktop", "Downloads", Path.Combine("Library", "Mobile Documents")];

    public static string PlistPath => Path.Combine(Home, "Library", "LaunchAgents", Label + ".plist");

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string Target => $"gui/{GetUid()}/{Label}";

    /// <summary>What to do when macOS blocks the background sync from a protected folder.</summary>
    public static string FullDiskAccessHint =>
        "macOS keeps background programs out of Documents, Desktop, Downloads and iCloud Drive until you allow it. " +
        "Open System Settings → Privacy & Security → Full Disk Access, click +, press Cmd+Shift+G and enter " +
        $"{Environment.ProcessPath ?? AppInfo.CommandName}; then run '{AppInfo.CommandName} service enable' again.";

    public static int Enable(bool useTimer, SessionStore sessionStore, SyncPairStore pairs)
    {
        if (sessionStore.Load() is null)
        {
            throw new ServiceException($"Not logged in. Run '{AppInfo.CommandName} login' first.");
        }

        var program = Environment.ProcessPath;
        if (program is null || Path.GetFileNameWithoutExtension(program) == "dotnet")
        {
            throw new ServiceException($"Background sync needs the installed {AppInfo.CommandName}, not 'dotnet run'.");
        }

        var folders = pairs.Load();
        if (folders.Count == 0)
        {
            Console.Error.WriteLine($"Note: no folders are synced yet. Add one with '{AppInfo.CommandName} sync add <local-folder> <drive-folder>'; background sync picks it up when it next starts.");
        }

        var logs = Path.GetDirectoryName(BackgroundRunner.LogPath(pairs.Options))!;
        Directory.CreateDirectory(logs);
        Directory.CreateDirectory(Path.GetDirectoryName(PlistPath)!);

        // Stop a running instance first, so the new one starts on this version and with the current folders.
        Launchctl("bootout", Target);
        File.WriteAllText(PlistPath, BuildPlist(useTimer, program, Path.Combine(logs, "launchd.log")), new UTF8Encoding(false));
        Launchctl("enable", Target);

        Console.WriteLine(useTimer
            ? "Background sync enabled: every 15 minutes."
            : "Background sync enabled: continuously.");

        var started = Launchctl("bootstrap", $"gui/{GetUid()}", PlistPath);
        if (started.ExitCode == 0)
        {
            Console.WriteLine("It runs while you are logged in to your Mac, and starts again when you log in.");
        }
        else
        {
            // Over SSH there is no GUI session to start it in; launchd loads it at the next login.
            Console.Error.WriteLine($"Could not start it now ({started.Output.Trim()}); it starts the next time you log in to your Mac.");
        }

        Console.WriteLine($"Status: '{AppInfo.CommandName} service status'. Log: {BackgroundRunner.LogPath(pairs.Options)}");

        if (folders.Any(pair => IsProtected(pair.LocalPath)))
        {
            Console.WriteLine();
            Console.WriteLine(FullDiskAccessHint);
        }

        return 0;
    }

    public static int Disable()
    {
        var stopped = Launchctl("bootout", Target).ExitCode == 0;
        var existed = File.Exists(PlistPath);
        File.Delete(PlistPath);

        Console.WriteLine(stopped || existed ? "Background sync disabled." : "Background sync was not enabled.");
        return 0;
    }

    public static int Status(SyncPairStore pairs)
    {
        var mode = File.Exists(PlistPath) ? DescribeMode(File.ReadAllText(PlistPath)) : "disabled";
        if (File.Exists(PlistPath) && Launchctl("print", Target).ExitCode != 0)
        {
            mode += ", but not loaded: it starts at your next login, or run 'service enable' again";
        }

        Console.WriteLine($"Background sync: {mode}");
        BackgroundRunner.PrintRunState(pairs);
        return 0;
    }

    /// <summary>
    /// The agent's property list. Watch mode: started at login, runs until logout. Timer mode: started at login and
    /// every 15 minutes, one pass each time; launchd never starts it while a run is still going.
    /// </summary>
    internal static string BuildPlist(bool useTimer, string program, string launchdLog)
    {
        var arguments = new List<string> { program, "service", "run" };
        if (useTimer)
        {
            arguments.Add("--once");
        }

        var text = new StringBuilder();
        text.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        text.AppendLine("""<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">""");
        text.AppendLine("""<plist version="1.0">""");
        text.AppendLine("<dict>");
        text.AppendLine($"  <key>Label</key>\n  <string>{Label}</string>");
        text.AppendLine("  <key>ProgramArguments</key>\n  <array>");
        foreach (var argument in arguments)
        {
            text.AppendLine($"    <string>{SecurityElement.Escape(argument)}</string>");
        }

        text.AppendLine("  </array>");
        text.AppendLine("  <key>RunAtLoad</key>\n  <true/>");
        if (useTimer)
        {
            text.AppendLine("  <key>StartInterval</key>\n  <integer>900</integer>");
        }

        text.AppendLine("  <key>ProcessType</key>\n  <string>Background</string>");
        text.AppendLine($"  <key>ExitTimeOut</key>\n  <integer>{ExitTimeOutSeconds}</integer>");

        // The runner keeps its own log; this one only catches what happens before it starts.
        text.AppendLine($"  <key>StandardOutPath</key>\n  <string>{SecurityElement.Escape(launchdLog)}</string>");
        text.AppendLine($"  <key>StandardErrorPath</key>\n  <string>{SecurityElement.Escape(launchdLog)}</string>");
        text.AppendLine("</dict>");
        text.AppendLine("</plist>");
        return text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>"continuous (watch)" or "every 15 minutes (timer)", from the agent's property list.</summary>
    internal static string DescribeMode(string plist) =>
        plist.Contains("<string>--once</string>", StringComparison.Ordinal) ? "every 15 minutes (timer)" : "continuous (watch)";

    /// <summary>Whether macOS keeps background programs out of <paramref name="localPath"/> without Full Disk Access.</summary>
    internal static bool IsProtected(string localPath, string? home = null)
    {
        home ??= Home;
        var full = Path.GetFullPath(localPath);
        return ProtectedFolders.Any(folder =>
        {
            var root = Path.Combine(home, folder);
            return full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static (int ExitCode, string Output) Launchctl(params string[] args)
    {
        var startInfo = new ProcessStartInfo("/bin/launchctl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            return (process.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Win32Exception)
        {
            throw new ServiceException("launchctl was not found; background sync needs macOS.");
        }
    }

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();
}
