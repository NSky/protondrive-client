using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive.Cli.Service;

/// <summary>
/// <c>service enable|disable|status</c> on Windows: a Task Scheduler task of the user's own, started when they log on
/// to Windows. It runs <c>protondrive service run</c> (<see cref="BackgroundRunner"/>) through
/// <c>conhost.exe --headless</c>, so no console window opens, and that keeps <c>sync --watch</c> going and writes its
/// output to a log file.
/// </summary>
/// <remarks>
/// The task runs as the user, only while they are logged on: that is what lets it read the session encrypted with
/// DPAPI. Creating it needs no administrator rights. Task names are shared by all users of the computer, so the
/// user's name is part of it.
/// </remarks>
internal static class WindowsTask
{
    private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>The task's name in Task Scheduler.</summary>
    public static string TaskName => $"protondrive sync ({Environment.UserName})";

    public static int Enable(bool useTimer, SessionStore sessionStore, SyncPairStore pairs)
    {
        if (sessionStore.Load() is null)
        {
            throw new ServiceException($"Not logged in. Run '{AppInfo.CommandName} login' first.");
        }

        var program = Environment.ProcessPath;
        if (program is null || Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            throw new ServiceException("Background sync needs the installed protondrive.exe, not 'dotnet run'.");
        }

        var conhost = Path.Combine(Environment.SystemDirectory, "conhost.exe");
        if (!File.Exists(conhost))
        {
            throw new ServiceException($"{conhost} was not found; background sync needs Windows 10 or later.");
        }

        if (pairs.Load().Count == 0)
        {
            Console.Error.WriteLine($"Note: no folders are synced yet. Add one with '{AppInfo.CommandName} sync add <local-folder> <drive-folder>'; background sync picks it up when it next starts.");
        }

        // Stop a running instance first, so the new one starts on this version and with the current folders.
        BackgroundRunner.RequestStop(pairs.Options, TimeSpan.FromSeconds(30));
        Schtasks("/end", "/tn", TaskName);

        var xmlFile = Path.Combine(Path.GetTempPath(), $"protondrive-task-{Guid.NewGuid():N}.xml");
        try
        {
            // Task Scheduler reads the definition as UTF-16, as it writes it.
            File.WriteAllText(xmlFile, BuildDefinition(useTimer, $"{Environment.UserDomainName}\\{Environment.UserName}", conhost, program), Encoding.Unicode);
            Check(Schtasks("/create", "/tn", TaskName, "/xml", xmlFile, "/f"), "create the scheduled task");
        }
        finally
        {
            File.Delete(xmlFile);
        }

        Check(Schtasks("/run", "/tn", TaskName), "start the scheduled task");

        Console.WriteLine(useTimer
            ? "Background sync enabled: every 15 minutes."
            : "Background sync enabled: continuously.");
        Console.WriteLine("It runs while you are logged on to Windows, and starts again when you log on.");
        Console.WriteLine($"Status: '{AppInfo.CommandName} service status'. Log: {BackgroundRunner.LogPath(pairs.Options)}");
        return 0;
    }

    public static int Disable(ProtonDriveOptions options)
    {
        var stopped = BackgroundRunner.RequestStop(options, TimeSpan.FromSeconds(30));
        Schtasks("/end", "/tn", TaskName);
        var deleted = Schtasks("/delete", "/tn", TaskName, "/f").ExitCode == 0;

        Console.WriteLine(deleted || stopped ? "Background sync disabled." : "Background sync was not enabled.");
        return 0;
    }

    public static int Status(SyncPairStore pairs)
    {
        var query = Schtasks("/query", "/tn", TaskName, "/xml");
        var mode = query.ExitCode != 0
            ? "disabled"
            : DescribeMode(query.Output);

        Console.WriteLine($"Background sync: {mode}");
        Console.WriteLine($"Running now: {(BackgroundRunner.IsRunning(pairs.Options) ? "yes" : "no")}");

        var attention = new SyncAttention(pairs.Options);
        var problems = pairs.Load().Select(attention.GetSummary).OfType<string>().ToList();
        Console.WriteLine(problems.Count == 0 ? "Synced folders: no problems" : "Synced folders that need attention:");
        foreach (var problem in problems)
        {
            Console.WriteLine(problem);
        }

        var log = BackgroundRunner.LogPath(pairs.Options);
        var recent = BackgroundLog.Tail(log, 15);
        if (recent.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Recent log ({log}):");
            foreach (var line in recent)
            {
                Console.WriteLine(line);
            }
        }

        return 0;
    }

    /// <summary>
    /// The task definition. Watch mode: started at logon, runs until logoff. Timer mode: started at logon and every
    /// 15 minutes, one pass each time. A run still going when the next is due is left alone, never doubled.
    /// </summary>
    internal static string BuildDefinition(bool useTimer, string userId, string conhost, string program)
    {
        XNamespace ns = TaskNamespace;
        var trigger = new XElement(ns + "LogonTrigger",
            new XElement(ns + "Enabled", "true"),
            new XElement(ns + "UserId", userId),
            new XElement(ns + "Delay", useTimer ? "PT2M" : "PT30S"));

        if (useTimer)
        {
            trigger.AddFirst(new XElement(ns + "Repetition", new XElement(ns + "Interval", "PT15M")));
        }

        var task = new XElement(ns + "Task",
            new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo",
                new XElement(ns + "Description", useTimer
                    ? "Proton Drive sync every 15 minutes (protondrive service enable --timer)."
                    : "Proton Drive sync, continuously (protondrive service enable).")),
            new XElement(ns + "Triggers", trigger),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(ns + "UserId", userId),
                    new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(ns + "StopIfGoingOnBatteries", "false"),
                new XElement(ns + "StartWhenAvailable", "true"),
                new XElement(ns + "IdleSettings",
                    new XElement(ns + "StopOnIdleEnd", "false"),
                    new XElement(ns + "RestartOnIdle", "false")),
                new XElement(ns + "AllowStartOnDemand", "true"),
                new XElement(ns + "Enabled", "true"),
                // No time limit: watch mode runs until logoff (the default stops a task after 3 days).
                new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(ns + "Priority", "7")),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", conhost),
                    new XElement(ns + "Arguments", Arguments(useTimer, program)))));

        return new XDeclaration("1.0", "UTF-16", null) + Environment.NewLine + task;
    }

    /// <summary>conhost's arguments: headless, then the program and its own arguments.</summary>
    internal static string Arguments(bool useTimer, string program) =>
        $"--headless \"{program}\" service run{(useTimer ? " --once" : string.Empty)}";

    /// <summary>"continuous (watch)" or "every 15 minutes (timer)", from the task's definition.</summary>
    internal static string DescribeMode(string definition)
    {
        try
        {
            var task = XDocument.Parse(definition).Root;
            XNamespace ns = TaskNamespace;
            var arguments = task?.Descendants(ns + "Arguments").FirstOrDefault()?.Value ?? string.Empty;
            var enabled = task?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value != "false";
            var mode = arguments.Contains("--once", StringComparison.Ordinal) ? "every 15 minutes (timer)" : "continuous (watch)";
            return enabled ? mode : $"{mode}, but the task is disabled in Task Scheduler";
        }
        catch (System.Xml.XmlException)
        {
            return "enabled";
        }
    }

    private static void Check((int ExitCode, string Output) result, string what)
    {
        if (result.ExitCode != 0)
        {
            throw new ServiceException($"Could not {what}: {result.Output.Trim()}");
        }
    }

    private static (int ExitCode, string Output) Schtasks(params string[] args)
    {
        var startInfo = new ProcessStartInfo("schtasks.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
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
            throw new ServiceException("schtasks.exe was not found; background sync needs Task Scheduler.");
        }
    }
}
