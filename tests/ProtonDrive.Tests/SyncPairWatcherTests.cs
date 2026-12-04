using NSkyLabs.ProtonDrive.Core;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Watch mode follows folders added or removed while it runs.</summary>
public sealed class SyncPairWatcherTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-pairs-").FullName;
    private readonly SyncPairStore _store;

    public SyncPairWatcherTests()
    {
        _store = new SyncPairStore(new ProtonDriveOptions
        {
            ConfigDirectory = _directory,
            StateDirectory = _directory,
            AppVersion = "test",
            UserAgent = "test",
        });
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Changes_list_added_removed_and_changed_folders()
    {
        var a = Pair("a");
        var b = Pair("b");
        var c = Pair("c");
        var movedB = b with { LocalPath = "/elsewhere" };

        var changes = SyncPairChanges.Between([a, b], [a, movedB, c]);

        Assert.Equal([movedB, c], changes.Added);
        Assert.Equal([b], changes.Removed);
        Assert.True(SyncPairChanges.Between([a], [a]).IsEmpty);
    }

    [Fact]
    public void A_folder_added_while_watching_is_picked_up()
    {
        var a = Add(Pair("a"));
        var watcher = new SyncPairWatcher(_store, _store.Load(), interval: TimeSpan.Zero);
        Assert.Null(watcher.Poll());

        var b = Add(Pair("b"));
        var changes = watcher.Poll();

        Assert.NotNull(changes);
        Assert.Equal([b], changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Equal([a, b], watcher.Current);
        Assert.Null(watcher.Poll());
    }

    [Fact]
    public void A_folder_removed_while_watching_stops_being_watched()
    {
        var a = Add(Pair("a"));
        var b = Add(Pair("b"));
        var watcher = new SyncPairWatcher(_store, _store.Load(), interval: TimeSpan.Zero);

        _store.Update(pairs => pairs.RemoveAll(p => p.Id == "a"));
        var changes = watcher.Poll();

        Assert.NotNull(changes);
        Assert.Equal([a], changes.Removed);
        Assert.Equal([b], watcher.Current);
    }

    [Fact]
    public void Watching_one_folder_ignores_the_others()
    {
        var a = Add(Pair("a"));
        var watcher = new SyncPairWatcher(_store, [a], all => [.. all.Where(p => p.Id == "a")], TimeSpan.Zero);

        Add(Pair("b"));

        Assert.Null(watcher.Poll());
        Assert.Equal([a], watcher.Current);
    }

    [Fact]
    public void A_file_that_cannot_be_read_keeps_the_current_folders_until_it_can()
    {
        var a = Add(Pair("a"));
        var watcher = new SyncPairWatcher(_store, _store.Load(), interval: TimeSpan.Zero);

        var saved = File.ReadAllBytes(_store.FilePath);
        File.WriteAllText(_store.FilePath, "{ half written");
        Assert.Null(watcher.Poll());
        Assert.Equal([a], watcher.Current);

        File.WriteAllBytes(_store.FilePath, saved);
        var b = Add(Pair("b"));
        var changes = watcher.Poll();

        Assert.NotNull(changes);
        Assert.Equal([b], changes.Added);
        Assert.Equal([a, b], watcher.Current);
    }

    [Fact]
    public void It_looks_at_the_file_only_every_interval()
    {
        Add(Pair("a"));
        var watcher = new SyncPairWatcher(_store, _store.Load(), interval: TimeSpan.FromHours(1));

        Add(Pair("b"));

        Assert.Null(watcher.Poll());
        Assert.Single(watcher.Current);
    }

    private SyncPair Add(SyncPair pair)
    {
        _store.Update(pairs =>
        {
            pairs.Add(pair);
            return pair;
        });
        return pair;
    }

    private SyncPair Pair(string id) => new()
    {
        Id = id,
        LocalPath = Path.Combine(_directory, id),
        RemotePath = "/" + id,
        RemoteRootUid = "vol~" + id,
        CreatedAt = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero),
    };
}
