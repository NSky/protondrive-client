using System.Net;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Sync;

internal sealed record SyncWatchOptions
{
    /// <summary>
    /// The session's token refresh status (<see cref="AuthenticatedContext.TokenRefresh"/>): a 401 warning names why the
    /// refresh failed. Null when unknown.
    /// </summary>
    public TokenRefreshStatus? TokenRefresh { get; init; }

    /// <summary>How often the server's events feed is polled (the SDK has no push).</summary>
    public TimeSpan RemotePollInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long local changes must settle before a pass starts (editors save in several steps).</summary>
    public TimeSpan LocalQuietPeriod { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>A full local scan runs at least this often, in case file events were missed.</summary>
    public TimeSpan FullScanInterval { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Wait after a failed pass before trying that pair again.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Wait before retrying a pass that failed with "401 (Unauthorized)". That usually means one access-token refresh
    /// failed (a network blip, the network not back yet after a resume); the next attempt refreshes again. Only a
    /// second failure in a row is reported.
    /// </summary>
    public TimeSpan UnauthorizedRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Checked while no pass is running; returning true stops the watch (e.g. a new version was installed and the
    /// service should restart on it). A pass in progress is never interrupted for it.
    /// </summary>
    public Func<bool>? StopWhenIdle { get; init; }

    /// <summary>
    /// Follows changes to the synced folders while watching: added folders start syncing, removed ones stop. Checked
    /// between passes. Null watches the folders it was started with.
    /// </summary>
    public SyncPairWatcher? Folders { get; init; }

    /// <summary>Called after the watched folders changed (see <see cref="Folders"/>), with what changed.</summary>
    public Action<SyncPairChanges>? FoldersChanged { get; init; }
}

/// <summary>
/// Watch mode: keeps every pair in sync until cancelled. A pass runs when local files change (after a quiet period),
/// when the server reports changes, and on a regular full-scan interval. Each run is an ordinary sync pass.
/// </summary>
internal sealed class SyncWatchService(SyncEngine engine, IReadOnlyList<SyncPair> pairs, SyncWatchOptions options, ISyncObserver observer)
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    /// <summary>Stops watching removed folders and starts on added ones; a new folder's first pass runs at once.</summary>
    private static void Apply(List<PairState> states, SyncPairChanges changes)
    {
        foreach (var removed in changes.Removed)
        {
            var index = states.FindIndex(s => s.Pair == removed);
            if (index >= 0)
            {
                states[index].Dispose();
                states.RemoveAt(index);
            }
        }

        foreach (var added in changes.Added)
        {
            var state = new PairState(added);
            states.Add(state);
            state.StartWatching();
        }
    }

    /// <summary>Runs until cancelled or <see cref="SyncWatchOptions.StopWhenIdle"/> says so. Throws only for errors that retrying cannot fix (e.g. the session ended).</summary>
    public async Task RunAsync(Func<Exception, bool> isFatal, CancellationToken cancellationToken)
    {
        var states = pairs.Select(p => new PairState(p)).ToList();

        try
        {
            foreach (var state in states)
            {
                state.StartWatching();
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                if (options.StopWhenIdle?.Invoke() == true)
                {
                    return;
                }

                if (options.Folders?.Poll() is { } changes)
                {
                    Apply(states, changes);
                    options.FoldersChanged?.Invoke(changes);
                }

                var now = DateTime.UtcNow;

                foreach (var state in states)
                {
                    if (now < state.NotBefore)
                    {
                        continue;
                    }

                    var localDue = state.IsLocalDirty && now - state.LastLocalChange >= options.LocalQuietPeriod;
                    var fullDue = now >= state.NextFullScan;
                    var remoteDue = now >= state.NextRemotePoll;

                    if (!localDue && !fullDue && !remoteDue)
                    {
                        continue;
                    }

                    // Events that arrive during the pass (including from its own downloads) mark the pair dirty again;
                    // the next pass then finds nothing to do.
                    state.ClearLocalDirty();

                    try
                    {
                        var result = await engine.RunAsync(
                                state.Pair,
                                new SyncPassOptions { LocalMayHaveChanged = localDue || fullDue || state.WatcherFailed },
                                cancellationToken)
                            .ConfigureAwait(false);

                        state.NextRemotePoll = DateTime.UtcNow + options.RemotePollInterval;
                        if (fullDue || state.WatcherFailed)
                        {
                            state.NextFullScan = DateTime.UtcNow + options.FullScanInterval;
                        }

                        state.UnauthorizedRetried = false;
                        // A pass skipped because another process is syncing proves nothing yet.
                        if (state.ReportedFailure is { } reported && result.Outcome != SyncPassOutcome.Busy)
                        {
                            state.ReportedFailure = null;
                            observer.Recovered(state.Pair, RecoveryMessage(reported));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        if (isFatal(ex))
                        {
                            throw;
                        }

                        var unauthorized = IsUnauthorized(ex);
                        if (unauthorized && !state.UnauthorizedRetried)
                        {
                            // Most likely one failed token refresh: try again soon, without a warning.
                            state.UnauthorizedRetried = true;
                            state.NotBefore = DateTime.UtcNow + options.UnauthorizedRetryDelay;
                        }
                        else
                        {
                            observer.Warning(
                                state.Pair,
                                $"Sync failed, retrying in {options.RetryDelay.TotalSeconds:0}s: {DescribeFailure(ex, unauthorized ? options.TokenRefresh?.LastFailure : null)}");
                            state.NotBefore = DateTime.UtcNow + options.RetryDelay;
                            state.ReportedFailure = unauthorized ? ReportedFailure.Unauthorized : ReportedFailure.Other;
                        }

                        state.MarkLocalDirty();
                    }
                }

                await Task.Delay(Tick, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped.
        }
        finally
        {
            foreach (var state in states)
            {
                state.Dispose();
            }
        }
    }

    /// <summary>Whether the failure is an HTTP 401, which the SDK raises when a token refresh did not work out.</summary>
    internal static bool IsUnauthorized(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsUnauthorized))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The line shown when a pass succeeds after a reported failure.</summary>
    internal static string RecoveryMessage(ReportedFailure failure) =>
        failure == ReportedFailure.Unauthorized
            ? "signed in to Proton Drive again (the access token was refreshed); sync is working."
            : "sync is working again.";

    internal enum ReportedFailure
    {
        Unauthorized,
        Other,
    }

    /// <summary>The error message, plus why the token refresh failed when that is known.</summary>
    internal static string DescribeFailure(Exception ex, string? refreshFailure) =>
        refreshFailure is { Length: > 0 }
            ? $"{ex.Message} The access token could not be refreshed: {refreshFailure}."
            : ex.Message;

    private sealed class PairState(SyncPair pair) : IDisposable
    {
        private FileSystemWatcher? _watcher;
        private int _dirty = 1;
        private long _lastChangeTicks;

        public SyncPair Pair => pair;

        public bool IsLocalDirty => Volatile.Read(ref _dirty) != 0;

        public DateTime LastLocalChange => new(Interlocked.Read(ref _lastChangeTicks), DateTimeKind.Utc);

        public DateTime NextRemotePoll { get; set; }

        public DateTime NextFullScan { get; set; }

        public DateTime NotBefore { get; set; }

        /// <summary>The last pass failed with a 401 and was retried soon without a warning.</summary>
        public bool UnauthorizedRetried { get; set; }

        /// <summary>A failure was reported with a warning and no pass has succeeded since.</summary>
        public ReportedFailure? ReportedFailure { get; set; }

        /// <summary>File events cannot be trusted (watch limit reached or buffer overflow): rescan on every pass.</summary>
        public bool WatcherFailed { get; private set; }

        public void StartWatching()
        {
            try
            {
                _watcher = new FileSystemWatcher(pair.LocalPath)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };

                _watcher.Changed += OnChanged;
                _watcher.Created += OnChanged;
                _watcher.Deleted += OnChanged;
                _watcher.Renamed += OnChanged;
                _watcher.Error += (_, _) =>
                {
                    WatcherFailed = true;
                    MarkLocalDirty();
                };
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
            {
                WatcherFailed = true;
            }
        }

        public void MarkLocalDirty()
        {
            Interlocked.Exchange(ref _lastChangeTicks, DateTime.UtcNow.Ticks);
            Volatile.Write(ref _dirty, 1);
        }

        public void ClearLocalDirty() => Volatile.Write(ref _dirty, 0);

        public void Dispose() => _watcher?.Dispose();

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            // The engine's own files (temporary downloads, local trash, the notice file) are not synced.
            var relative = Path.GetRelativePath(pair.LocalPath, e.FullPath);
            var top = relative.Split(Path.DirectorySeparatorChar)[0];
            if (SyncPaths.IsEngineEntry(top) || top.StartsWith(SyncAttention.NoticeFileName, StringComparison.Ordinal))
            {
                return;
            }

            MarkLocalDirty();
        }
    }
}
