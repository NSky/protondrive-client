using System.Text.Json;
using System.Text.Json.Serialization;
using NSkyLabs.ProtonDrive.Core.Files;
using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Sync;

/// <summary>A local folder kept in sync with a remote folder.</summary>
internal sealed record SyncPair
{
    /// <summary>Short random ID; names the pair's state database and lock file (see <see cref="SyncPairStore.DatabasePath"/>).</summary>
    public required string Id { get; init; }

    public required string LocalPath { get; init; }

    /// <summary>The remote folder's path when the pair was added (for display; the node UID is authoritative).</summary>
    public required string RemotePath { get; init; }

    public required string RemoteRootUid { get; init; }

    /// <summary>What the file services need to know about this pair (see <see cref="SyncedFolder"/>).</summary>
    public SyncedFolder ToSyncedFolder() => new(LocalPath, RemoteRootUid);

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Reads and writes the configured sync pairs (<c>sync.json</c> in the config folder), and knows where each pair's
/// state is kept. Several processes can use it at once: changes happen under <c>sync.lock</c>.
/// </summary>
internal sealed class SyncPairStore(ProtonDriveOptions options)
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);

    public ProtonDriveOptions Options => options;

    public string FilePath => Path.Combine(options.ConfigDirectory, "sync.json");

    /// <summary>Held while <c>sync.json</c> is read or changed.</summary>
    private string FileLockPath => Path.Combine(options.ConfigDirectory, "sync.lock");

    /// <summary>The pair's sync state database.</summary>
    public string DatabasePath(SyncPair pair) => Path.Combine(options.SyncStateDirectory, $"{pair.Id}.db");

    /// <summary>The lock that keeps two sync passes of the same pair from running at once.</summary>
    public string LockPath(SyncPair pair) => Path.Combine(options.SyncStateDirectory, $"{pair.Id}.lock");

    public IReadOnlyList<SyncPair> Load()
    {
        using (FileLock.Acquire(FileLockPath, LockTimeout))
        {
            return LoadCore();
        }
    }

    /// <summary>Loads, changes and saves the pair list under the lock.</summary>
    public T Update<T>(Func<List<SyncPair>, T> change)
    {
        using (FileLock.Acquire(FileLockPath, LockTimeout))
        {
            var pairs = LoadCore();
            var result = change(pairs);
            Save(pairs);
            return result;
        }
    }

    /// <summary>Finds a pair by ID or by local folder.</summary>
    public static SyncPair? Find(IEnumerable<SyncPair> pairs, string idOrPath)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(idOrPath));
        return pairs.FirstOrDefault(p => p.Id == idOrPath || p.LocalPath == fullPath);
    }

    private List<SyncPair> LoadCore()
    {
        if (!File.Exists(FilePath))
        {
            return [];
        }

        using var stream = File.OpenRead(FilePath);
        var file = JsonSerializer.Deserialize(stream, SyncPairJsonContext.Default.SyncPairFile);
        return file?.Pairs ?? [];
    }

    private void Save(List<SyncPair> pairs)
    {
        PrivateDirectory.Ensure(options.ConfigDirectory);

        var tempPath = FilePath + ".tmp";
        using (var stream = File.Create(tempPath))
        {
            JsonSerializer.Serialize(stream, new SyncPairFile { Pairs = pairs }, SyncPairJsonContext.Default.SyncPairFile);
        }

        File.Move(tempPath, FilePath, overwrite: true);
    }
}

internal sealed class SyncPairFile
{
    public List<SyncPair> Pairs { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SyncPairFile))]
internal sealed partial class SyncPairJsonContext : JsonSerializerContext;
