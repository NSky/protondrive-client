using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive.Cli.Service;

/// <summary>
/// <c>service run [--once]</c>: what the Windows scheduled task (<see cref="WindowsTask"/>) and the macOS launchd agent
/// (<see cref="MacLaunchAgent"/>) run, in place of systemd. It runs <c>sync --watch</c> (or one <c>sync</c> pass with
/// <c>--once</c>) as a child process with its output going to <see cref="BackgroundLog"/>, and restarts it the way the
/// systemd unit does.
/// </summary>
/// <remarks>
/// <para>Exit codes of the child (<see cref="Decide"/>): 3, the session has ended, stops for good, since every
/// restart would fail the same way until the user logs in again. 75, a new version was installed, restarts at once.
/// 0 and 130 stop. Anything else restarts after a minute.</para>
/// <para>The child's output is redirected, so it writes plain lines as it does for the journal: no colors, no live
/// displays. On Windows it runs in a job object that ends it if this process ends, and stops cleanly when
/// <see cref="RequestStop"/> sets the stop event, whose name it gets in <see cref="StopEventVariable"/>. On macOS
/// launchd stops this process with SIGTERM, which it passes on to the child; when this process ends, launchd ends
/// the rest of its process group, the child included.</para>
/// <para>A lock file held while running keeps a second copy from starting and tells <c>service status</c> it runs.</para>
/// </remarks>
internal static class BackgroundRunner
{
    /// <summary>
    /// Set for the child: on Windows the name of the event that asks it to stop, like SIGTERM from systemd; on macOS
    /// only a marker, since the stop request is SIGTERM itself.
    /// </summary>
    public const string StopEventVariable = "PROTONDRIVE_STOP_EVENT";

    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(30);

    public enum Next
    {
        Stop,
        Restart,
        RestartLater,
    }

    /// <summary>Running as the child of <c>service run</c>.</summary>
    public static bool IsSupervised => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(StopEventVariable));

    public static string LogPath(ProtonDriveOptions options) => Path.Combine(options.StateDirectory, "logs", "sync.log");

    private static string LockPath(ProtonDriveOptions options) => Path.Combine(options.StateDirectory, "background.lock");

    // "Local\" is this logon session's namespace: the task runs in the user's session, as do their commands.
    private static string StopEventName => $@"Local\protondrive-background-stop-{Environment.UserName}";

    /// <summary>What to do after the child exited with <paramref name="exitCode"/>, and what to log.</summary>
    internal static (Next Next, string Message) Decide(int exitCode, bool once) => exitCode switch
    {
        _ when once => (Next.Stop, $"Sync pass finished (exit code {exitCode})."),
        0 or 130 => (Next.Stop, "Background sync stopped."),
        3 => (Next.Stop, $"The Proton session has ended, so background sync stopped and is not restarted. Run '{AppInfo.CommandName} login', then '{AppInfo.CommandName} service enable'."),
        75 => (Next.Restart, "Restarting on the newly installed version."),
        _ => (Next.RestartLater, $"Sync stopped with exit code {exitCode}; starting it again in {RestartDelay.TotalSeconds:0} seconds."),
    };

    /// <summary>The <c>service run</c> command.</summary>
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    public static async Task<int> RunAsync(bool once, ProtonDriveOptions options, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(options.StateDirectory);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(LockPath(options), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Another copy runs (a timer run still going, or a second start): leave it be.
            return 0;
        }

        using var heldLock = lockFile;
        using var log = new BackgroundLog(LogPath(options));
        // macOS: launchd's SIGTERM reaches this process as cancellationToken (see Program.cs).
        using var stopEvent = OperatingSystem.IsWindows() ? new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName) : null;
        stopEvent?.Reset();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stopWait = stopEvent is null
            ? null
            : ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => stop.Cancel(), null, Timeout.Infinite, executeOnlyOnce: true);
        using var job = OperatingSystem.IsWindows() ? KillOnCloseJob.Create() : null;

        try
        {
            log.WriteLine($"{AppInfo.CommandName} {AppInfo.Version}: background sync {(once ? "pass" : "started")}.");
            while (true)
            {
                var exitCode = await RunChildAsync(once, log, job, stop.Token).ConfigureAwait(false);
                if (stop.IsCancellationRequested)
                {
                    log.WriteLine("Background sync stopped.");
                    return 0;
                }

                var (next, message) = Decide(exitCode, once);
                log.WriteLine(message);
                switch (next)
                {
                    case Next.Stop:
                        return exitCode;
                    case Next.RestartLater:
                        try
                        {
                            await Task.Delay(RestartDelay, stop.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            log.WriteLine("Background sync stopped.");
                            return 0;
                        }

                        break;
                }
            }
        }
        finally
        {
            stopWait?.Unregister(null);
        }
    }

    /// <summary>
    /// Asks a running <c>service run</c> to stop, and waits up to <paramref name="timeout"/> for it. True if one was
    /// running.
    /// </summary>
    public static bool RequestStop(ProtonDriveOptions options, TimeSpan timeout)
    {
        if (!OperatingSystem.IsWindows() || !IsRunning(options))
        {
            return false;
        }

        if (EventWaitHandle.TryOpenExisting(StopEventName, out var stopEvent))
        {
            using (stopEvent)
            {
                stopEvent.Set();
            }
        }

        var deadline = DateTime.UtcNow + timeout;
        while (IsRunning(options) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
        }

        return true;
    }

    /// <summary>
    /// The part of <c>service status</c> Windows and macOS share: whether <c>service run</c> is running, the synced
    /// folders that need attention, and the log's last lines.
    /// </summary>
    public static void PrintRunState(SyncPairStore pairs)
    {
        Console.WriteLine($"Running now: {(IsRunning(pairs.Options) ? "yes" : "no")}");

        var attention = new SyncAttention(pairs.Options);
        var problems = pairs.Load().Select(attention.GetSummary).OfType<string>().ToList();
        Console.WriteLine(problems.Count == 0 ? "Synced folders: no problems" : "Synced folders that need attention:");
        foreach (var problem in problems)
        {
            Console.WriteLine(problem);
        }

        var log = LogPath(pairs.Options);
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

        // macOS keeps background programs out of Documents, Desktop, Downloads and iCloud Drive until the user allows
        // it; the sync then only sees "Operation not permitted".
        if (OperatingSystem.IsMacOS() && recent.Any(line => line.Contains("Operation not permitted", StringComparison.Ordinal)))
        {
            Console.WriteLine();
            Console.WriteLine(MacLaunchAgent.FullDiskAccessHint);
        }
    }

    /// <summary>A <c>service run</c> holds its lock file.</summary>
    public static bool IsRunning(ProtonDriveOptions options)
    {
        try
        {
            using var probe = new FileStream(LockPath(options), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    private static async Task<int> RunChildAsync(bool once, BackgroundLog log, KillOnCloseJob? job, CancellationToken stop)
    {
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("sync");
        if (!once)
        {
            startInfo.ArgumentList.Add("--watch");
        }

        startInfo.ArgumentList.Add("--no-progress");
        startInfo.Environment[StopEventVariable] = OperatingSystem.IsWindows() ? StopEventName : "SIGTERM";

        using var child = new Process { StartInfo = startInfo };
        child.OutputDataReceived += (_, e) => { if (e.Data is not null) { log.WriteLine(e.Data); } };
        child.ErrorDataReceived += (_, e) => { if (e.Data is not null) { log.WriteLine(e.Data); } };
        child.Start();
        if (OperatingSystem.IsWindows())
        {
            job?.Add(child);
        }

        child.StandardInput.Close();
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        try
        {
            await child.WaitForExitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // On Windows the child saw the same stop event; elsewhere it is told with SIGTERM, as systemd does. Either
            // way, give it time to finish the current step.
            if (!OperatingSystem.IsWindows())
            {
                _ = Kill(child.Id, SigTerm);
            }

            using var grace = new CancellationTokenSource(StopGrace);
            try
            {
                await child.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                log.WriteLine($"Sync did not stop within {StopGrace.TotalSeconds:0} seconds; ending it.");
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        // Let the last output lines reach the log.
        child.WaitForExit();
        return child.ExitCode;
    }

    private const int SigTerm = 15;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    /// <summary>For the child (<c>sync</c>): cancels <paramref name="cts"/> when <c>service run</c> asks it to stop.</summary>
    public static IDisposable? WatchForStopRequest(CancellationTokenSource cts)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable(StopEventVariable) is not { Length: > 0 } name)
        {
            return null;
        }

        if (!EventWaitHandle.TryOpenExisting(name, out var stopEvent))
        {
            return null;
        }

        var registration = ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => cts.Cancel(), null, Timeout.Infinite, executeOnlyOnce: true);
        return new StopWatch(stopEvent, registration);
    }

    private sealed class StopWatch(EventWaitHandle stopEvent, RegisteredWaitHandle registration) : IDisposable
    {
        public void Dispose()
        {
            registration.Unregister(null);
            stopEvent.Dispose();
        }
    }

    /// <summary>
    /// A job object that ends its processes when this process ends, however it ends: Task Scheduler's "End" and
    /// <c>schtasks /end</c> terminate the task's process, which would otherwise leave the sync running.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class KillOnCloseJob : IDisposable
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x2000;

        private readonly IntPtr _handle;

        private KillOnCloseJob(IntPtr handle) => _handle = handle;

        public static KillOnCloseJob? Create()
        {
            var handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            var info = new JobObjectExtendedLimit { BasicLimitInformation = { LimitFlags = JobObjectLimitKillOnJobClose } };
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JobObjectExtendedLimit>()))
            {
                CloseHandle(handle);
                return null;
            }

            return new KillOnCloseJob(handle);
        }

        public void Add(Process process) => AssignProcessToJobObject(_handle, process.Handle);

        public void Dispose() => CloseHandle(_handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimit
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimit
        {
            public JobObjectBasicLimit BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JobObjectExtendedLimit info, uint length);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
