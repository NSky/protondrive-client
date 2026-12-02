using System.Text;
using NSkyLabs.ProtonDrive.Sync;
using static NSkyLabs.ProtonDrive.Sync.SyncActionKind;

namespace NSkyLabs.ProtonDrive.Tests;

public sealed class LocalNameRulesTests : IDisposable
{
    private static readonly LocalNameRules IgnoresCase = new(IgnoresCase: true, IgnoresNormalization: false);
    private static readonly LocalNameRules IgnoresBoth = new(IgnoresCase: true, IgnoresNormalization: true);

    private static readonly string Composed = "café.txt";
    private static readonly string Decomposed = "café.txt";

    private readonly string _root = Directory.CreateTempSubdirectory("protondrive-names-").FullName;
    private readonly Dictionary<string, LocalItem> _local = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RemoteItem> _remote = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BaseItem> _base = new(StringComparer.Ordinal);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Keys_follow_the_rules()
    {
        Assert.NotEqual(LocalNameRules.Exact.Key("Docs/A.txt"), LocalNameRules.Exact.Key("docs/a.txt"));
        Assert.Equal(IgnoresCase.Key("Docs/A.txt"), IgnoresCase.Key("docs/a.txt"));
        Assert.NotEqual(IgnoresCase.Key(Composed), IgnoresCase.Key(Decomposed));
        Assert.Equal(IgnoresBoth.Key(Composed), IgnoresBoth.Key(Decomposed));
        Assert.Equal(IgnoresBoth.Key("\ud800"), IgnoresBoth.Key("\ud800"));
    }

    [Fact]
    public void Without_normalization_tables_two_spellings_still_get_one_key()
    {
        Assert.Equal(LocalNameRules.FoldWithoutNormalization(Composed), LocalNameRules.FoldWithoutNormalization(Decomposed));
        Assert.Equal(LocalNameRules.FoldWithoutNormalization("caf\u00e9/d\u00e9j\u00e0"), LocalNameRules.FoldWithoutNormalization("cafe\u0301/de\u0301ja\u0300"));
        Assert.NotEqual(LocalNameRules.FoldWithoutNormalization("a.txt"), LocalNameRules.FoldWithoutNormalization("b.txt"));
        Assert.Equal("Docs/a.txt", LocalNameRules.FoldWithoutNormalization("Docs/a.txt"));
    }

    [Fact]
    public void Probe_finds_the_usual_rules_of_each_OS_and_leaves_nothing_behind()
    {
        var rules = LocalNameRules.Probe(_root);

        // The temporary folder is on the system drive: NTFS on Windows, APFS on macOS, and on Linux a file system
        // that tells all names apart (ext4, btrfs, tmpfs).
        Assert.Equal(LocalNameRules.ForThisOS(), rules);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void Probe_keeps_an_existing_engine_folder()
    {
        Directory.CreateDirectory(Path.Combine(_root, SyncPaths.EngineFolderName));

        LocalNameRules.Probe(_root);

        Assert.True(Directory.Exists(Path.Combine(_root, SyncPaths.EngineFolderName)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, SyncPaths.EngineFolderName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rename_that_changes_only_case_works_on_every_OS(bool isFolder)
    {
        var from = Path.Combine(_root, "report");
        var to = Path.Combine(_root, "Report");
        Create(from, isFolder);

        LocalMove.Rename(from, to, isFolder);

        Assert.Equal(["Report"], Names());
    }

    [Fact]
    public void A_rename_that_changes_only_normalization_works_on_every_OS()
    {
        var from = Path.Combine(_root, Composed);
        var to = Path.Combine(_root, Decomposed);
        Create(from, isFolder: false);

        LocalMove.Rename(from, to, isFolder: false);

        Assert.Equal([Decomposed], Names());
    }

    [Fact]
    public void A_rename_never_replaces_another_item()
    {
        var from = Path.Combine(_root, "a.txt");
        var to = Path.Combine(_root, "b.txt");
        Create(from, isFolder: false);
        Create(to, isFolder: false);

        Assert.ThrowsAny<IOException>(() => LocalMove.Rename(from, to, isFolder: false));
        Assert.Equal(["a.txt", "b.txt"], Names());
    }

    [Fact]
    public void Another_spelling_is_recognized_only_in_the_same_folder()
    {
        Create(Path.Combine(_root, "a.txt"), isFolder: false);

        Assert.True(LocalNameRules.IsOtherSpellingOf(Path.Combine(_root, "A.txt"), Path.Combine(_root, "a.txt")));
        Assert.False(LocalNameRules.IsOtherSpellingOf(Path.Combine(_root, "sub", "a.txt"), Path.Combine(_root, "a.txt")));
        Assert.False(LocalNameRules.IsOtherSpellingOf(Path.Combine(_root, "a.txt"), Path.Combine(_root, "a.txt")));
    }

    [Fact]
    public void Remote_names_that_differ_only_in_case_clash_where_case_is_ignored()
    {
        RemoteFile("Notes.txt", "n1");
        RemoteFile("notes.txt", "n2");

        Assert.Empty(Clashes(LocalNameRules.Exact));
        var clash = Assert.Single(Clashes(IgnoresCase));
        Assert.Equal(["Notes.txt", "notes.txt"], clash.Paths);
        Assert.Contains("Notes.txt and notes.txt", clash.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_local_item_clashes_with_a_new_remote_item_spelled_differently()
    {
        LocalFile("Plan.txt", size: 10);
        RemoteFile("plan.txt", "n1");

        Assert.Equal(["Plan.txt", "plan.txt"], Assert.Single(Clashes(IgnoresCase)).Paths);
    }

    [Fact]
    public void A_remote_rename_that_changes_only_case_is_a_local_move()
    {
        Synced("notes.txt", "n1");
        _remote.Remove("notes.txt");
        RemoteFile("Notes.txt", "n1");

        var plan = Plan();
        Assert.Equal([(MoveLocal, "notes.txt")], plan.Actions.Select(a => (a.Kind, a.Path)));
        Assert.Empty(NameClashes.Find(_local.Keys, _remote.Keys, plan, IgnoresCase));
    }

    [Fact]
    public void A_local_folder_rename_that_changes_only_case_is_a_remote_move()
    {
        SyncedFolder("Docs", "n1");
        Synced("Docs/a.txt", "n2");
        Synced("Docs/b.txt", "n3", size: 20);
        Rename(_local, "Docs", "docs");

        var plan = Plan();
        Assert.Equal([(MoveRemote, "Docs")], plan.Actions.Select(a => (a.Kind, a.Path)));
        Assert.Empty(NameClashes.Find(_local.Keys, _remote.Keys, plan, IgnoresCase));
    }

    [Fact]
    public void Items_inside_a_clashing_folder_are_not_reported_again()
    {
        LocalFolder("Docs");
        LocalFile("Docs/a.txt", size: 10);
        RemoteFolder("docs", "n1");
        RemoteFile("docs/a.txt", "n2");

        Assert.Equal(["Docs", "docs"], Assert.Single(Clashes(IgnoresCase)).Paths);
    }

    [Fact]
    public void Names_that_differ_only_in_normalization_clash_only_where_normalization_is_ignored()
    {
        LocalFile(Decomposed, size: 10);
        RemoteFile(Composed, "n1");

        Assert.Empty(Clashes(IgnoresCase));
        Assert.Equal(2, Assert.Single(Clashes(IgnoresBoth)).Paths.Count);
    }

    [Fact]
    public void A_remote_item_the_local_folder_takes_for_the_engine_folder_is_skipped()
    {
        RemoteFolder(".ProtonDrive", "n1");
        RemoteFile(".ProtonDrive/a.txt", "n2");

        Assert.Empty(Clashes(LocalNameRules.Exact));
        var clash = Assert.Single(Clashes(IgnoresCase));
        Assert.True(clash.EngineName);
        Assert.Equal([".ProtonDrive"], clash.Paths);
    }

    private IReadOnlyList<NameClash> Clashes(LocalNameRules rules) => NameClashes.Find(_local.Keys, _remote.Keys, Plan(), rules);

    private SyncPlan Plan() => SyncPlanner.Plan(_local, _remote, _base);

    private void LocalFile(string path, long size) => _local[path] = new LocalItem(path, IsFolder: false, size, ModifiedTicks: 1000 + size);

    private void LocalFolder(string path) => _local[path] = new LocalItem(path, IsFolder: true, Size: 0, ModifiedTicks: 0);

    private void RemoteFile(string path, string uid, long size = 10) =>
        _remote[path] = new RemoteItem(path, IsFolder: false, uid, "r-" + uid, size, Sha1: null, Modified: null);

    private void RemoteFolder(string path, string uid) =>
        _remote[path] = new RemoteItem(path, IsFolder: true, uid, RevisionUid: null, Size: 0, Sha1: null, Modified: null);

    private void Synced(string path, string uid, long size = 10)
    {
        LocalFile(path, size);
        RemoteFile(path, uid, size);
        _base[path] = new BaseItem(path, IsFolder: false, uid, "r-" + uid, size, 1000 + size);
    }

    private void SyncedFolder(string path, string uid)
    {
        LocalFolder(path);
        RemoteFolder(path, uid);
        _base[path] = new BaseItem(path, IsFolder: true, uid, RevisionUid: null, Size: 0, ModifiedTicks: 0);
    }

    private static void Rename<T>(Dictionary<string, T> map, string from, string to)
        where T : class
    {
        foreach (var path in map.Keys.Where(p => SyncPaths.IsSameOrUnder(p, from)).ToList())
        {
            var item = map[path];
            map.Remove(path);
            var newPath = SyncPaths.Rebase(path, from, to);
            map[newPath] = item switch
            {
                LocalItem l => (T)(object)(l with { Path = newPath }),
                _ => item,
            };
        }
    }

    private static void Create(string path, bool isFolder)
    {
        if (isFolder)
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            File.WriteAllText(path, "content");
        }
    }

    private List<string> Names() => Directory.EnumerateFileSystemEntries(_root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToList();
}
