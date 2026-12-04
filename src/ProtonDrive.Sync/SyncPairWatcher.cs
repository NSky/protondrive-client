using System.Text.Json;

namespace NSkyLabs.ProtonDrive.Sync;

/// <summary>How a list of synced folders changed: folders to start, and folders to stop.</summary>
/// <remarks>A folder whose settings changed (same ID) is in both lists: stopped, then started again.</remarks>
internal sealed record SyncPairChanges(IReadOnlyList<SyncPair> Added, IReadOnlyList<SyncPair> Removed)
{
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0;

    public static SyncPairChanges Between(IReadOnlyList<SyncPair> before, IReadOnlyList<SyncPair> after)
    {
        var old = before.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var now = after.ToDictionary(p => p.Id, StringComparer.Ordinal);
        return new(
            [.. after.Where(p => !old.TryGetValue(p.Id, out var was) || was != p)],
            [.. before.Where(p => !now.TryGetValue(p.Id, out var still) || still != p)]);
    }
}

/// <summary>
/// Notices when the synced folders (<c>sync.json</c>) change while <c>sync --watch</c> runs, so folders added with
/// <c>sync add</c> start syncing, and removed ones stop, without a restart.
/// </summary>
/// <remarks>
/// It looks at the file's size and modification time at most every <see cref="CheckInterval"/>, and reads it only when
/// they changed. A file that cannot be read for the moment (being replaced, say) keeps the current list.
/// </remarks>
internal sealed class SyncPairWatcher
{
    /// <summary>How often the file is looked at.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    private readonly SyncPairStore _store;
    private readonly Func<IReadOnlyList<SyncPair>, IReadOnlyList<SyncPair>> _select;
    private readonly TimeSpan _interval;
    private (long Length, DateTime Modified)? _stamp;
    private DateTime _nextCheck;

    /// <param name="store">Where the folders are kept.</param>
    /// <param name="current">The folders being watched now.</param>
    /// <param name="select">Which of the configured folders to watch; all of them when null.</param>
    /// <param name="interval">How often to look; <see cref="CheckInterval"/> when null.</param>
    public SyncPairWatcher(
        SyncPairStore store,
        IReadOnlyList<SyncPair> current,
        Func<IReadOnlyList<SyncPair>, IReadOnlyList<SyncPair>>? select = null,
        TimeSpan? interval = null)
    {
        _store = store;
        _select = select ?? (pairs => pairs);
        _interval = interval ?? CheckInterval;
        Current = current;
        _stamp = Stamp();
        _nextCheck = DateTime.UtcNow + _interval;
    }

    /// <summary>The folders as last read.</summary>
    public IReadOnlyList<SyncPair> Current { get; private set; }

    /// <summary>Cheap to call often. Returns what changed since the last call, or null when nothing did.</summary>
    public SyncPairChanges? Poll()
    {
        var now = DateTime.UtcNow;
        if (now < _nextCheck)
        {
            return null;
        }

        _nextCheck = now + _interval;
        var stamp = Stamp();
        if (stamp == _stamp)
        {
            return null;
        }

        IReadOnlyList<SyncPair> pairs;
        try
        {
            pairs = _select(_store.Load());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or TimeoutException)
        {
            return null; // Try again at the next check.
        }

        _stamp = stamp;
        var changes = SyncPairChanges.Between(Current, pairs);
        Current = pairs;
        return changes.IsEmpty ? null : changes;
    }

    private (long, DateTime)? Stamp()
    {
        try
        {
            var file = new FileInfo(_store.FilePath);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return _stamp;
        }
    }
}
