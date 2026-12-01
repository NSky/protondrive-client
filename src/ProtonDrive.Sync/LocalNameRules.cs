using System.Text;

namespace NSkyLabs.ProtonDrive.Sync;

/// <summary>
/// How the local file system compares names. Proton Drive tells apart names that differ only in letter case or in
/// Unicode normalization ("é" as one code point or as "e" plus an accent), but many local file systems do not:
/// Windows (NTFS) ignores case, macOS (APFS) ignores both, and so can FAT, exFAT or NTFS drives mounted on Linux.
/// </summary>
/// <param name="IgnoresCase">"a.txt" and "A.txt" name the same entry.</param>
/// <param name="IgnoresNormalization">Names that differ only in Unicode normalization name the same entry.</param>
internal sealed record LocalNameRules(bool IgnoresCase, bool IgnoresNormalization)
{
    /// <summary>Every different name is a different entry (the usual Linux file systems).</summary>
    public static LocalNameRules Exact { get; } = new(IgnoresCase: false, IgnoresNormalization: false);

    public bool IsExact => !IgnoresCase && !IgnoresNormalization;

    /// <summary>The same key for every path that names the same local entry under these rules.</summary>
    public string Key(string path)
    {
        var key = path;
        if (IgnoresNormalization)
        {
            key = NormalizationWorks ? Normalize(key) : FoldWithoutNormalization(key);
        }

        return IgnoresCase ? key.ToUpperInvariant() : key;
    }

    /// <summary>"é" as one code point, and as "e" plus a combining accent.</summary>
    private const string Composed = "\u00e9";

    private const string Decomposed = "e\u0301";

    /// <summary>
    /// False in .NET's globalization-invariant mode (the command-line client on Linux), where
    /// <see cref="string.Normalize(NormalizationForm)"/> returns the string unchanged.
    /// </summary>
    internal static bool NormalizationWorks { get; } = Decomposed.Normalize(NormalizationForm.FormC) == Composed;

    /// <summary>
    /// Without normalization tables, a key that errs on the side of a clash: every character outside ASCII, and every
    /// character followed by combining marks, becomes the same placeholder. Two spellings of one name always get the
    /// same key; different names sometimes do too, and are then left out of sync with a warning, never mixed up.
    /// </summary>
    internal static string FoldWithoutNormalization(string path)
    {
        var builder = new StringBuilder(path.Length);
        for (var i = 0; i < path.Length; i++)
        {
            var c = path[i];
            if (c > 0x7F || (i + 1 < path.Length && IsCombiningMark(path[i + 1])))
            {
                builder.Append('\uFFFD');
                while (i + 1 < path.Length && (IsCombiningMark(path[i + 1]) || char.IsLowSurrogate(path[i + 1])))
                {
                    i++;
                }
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string Normalize(string path)
    {
        try
        {
            return path.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode (a lone surrogate): it has no normalized form, so it is compared as it is.
            return path;
        }
    }

    private static bool IsCombiningMark(char c) => char.GetUnicodeCategory(c)
        is System.Globalization.UnicodeCategory.NonSpacingMark
        or System.Globalization.UnicodeCategory.SpacingCombiningMark
        or System.Globalization.UnicodeCategory.EnclosingMark;

    /// <summary>
    /// Finds out how the file system holding <paramref name="root"/> compares names, by creating a file in the
    /// engine folder and looking it up under other spellings. If that fails, assumes the usual rules of the OS.
    /// </summary>
    public static LocalNameRules Probe(string root)
    {
        var folder = Path.Combine(root, SyncPaths.EngineFolderName);
        var createdFolder = !Directory.Exists(folder);

        try
        {
            Directory.CreateDirectory(folder);

            // Lowercase letters (and "é" as one code point), so both other spellings differ from it. The decomposed
            // spelling is written out: string.Normalize does nothing in globalization-invariant mode.
            var name = $"name-probe-{Composed}-{Guid.NewGuid():N}";
            var path = Path.Combine(folder, name);
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
            }

            try
            {
                return new LocalNameRules(
                    IgnoresCase: File.Exists(Path.Combine(folder, name.ToUpperInvariant())),
                    IgnoresNormalization: File.Exists(Path.Combine(folder, name.Replace(Composed, Decomposed, StringComparison.Ordinal))));
            }
            finally
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ForThisOS();
        }
        finally
        {
            if (createdFolder)
            {
                TryDeleteEmptyFolder(folder);
            }
        }
    }

    /// <summary>The default rules of this OS's usual file system.</summary>
    public static LocalNameRules ForThisOS() =>
        OperatingSystem.IsWindows() ? new LocalNameRules(IgnoresCase: true, IgnoresNormalization: false)
        : OperatingSystem.IsMacOS() ? new LocalNameRules(IgnoresCase: true, IgnoresNormalization: true)
        : Exact;

    /// <summary>
    /// True if <paramref name="toFullPath"/> exists only because the file system takes it for
    /// <paramref name="fromFullPath"/>: the same folder, and an entry spelled exactly as the source but none spelled
    /// exactly as the target. Renaming one into the other then only changes the spelling.
    /// </summary>
    public static bool IsOtherSpellingOf(string toFullPath, string fromFullPath)
    {
        var folder = Path.GetDirectoryName(fromFullPath);
        if (folder is null || !string.Equals(folder, Path.GetDirectoryName(toFullPath), StringComparison.Ordinal))
        {
            return false;
        }

        var fromName = Path.GetFileName(fromFullPath);
        var toName = Path.GetFileName(toFullPath);
        var names = new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        return fromName != toName && names.Contains(fromName) && !names.Contains(toName);
    }

    private static void TryDeleteEmptyFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: an empty engine folder does no harm.
        }
    }
}

/// <summary>
/// Paths that are different on Proton Drive but would be the same entry in the local folder.
/// </summary>
/// <param name="Paths">The spellings, as found locally, on the server or in the sync state.</param>
/// <param name="EngineName">The local folder would take the path for the engine's own folder or notice file.</param>
internal sealed record NameClash(IReadOnlyList<string> Paths, bool EngineName = false)
{
    public string Describe() => EngineName
        ? $"Skipping {Paths[0]}: the local folder cannot tell its name from {SyncPaths.EngineFolderName} or {SyncAttention.NoticeFileName}, which the sync engine uses"
        : $"Skipping {string.Join(" and ", Paths)}: the local folder cannot hold both, because it does not tell their names apart. Rename one of them.";
}

/// <summary>Finds the paths that a local folder with <see cref="LocalNameRules"/> other than exact cannot sync.</summary>
internal static class NameClashes
{
    /// <summary>
    /// Returns the groups of paths that would become one local entry once <paramref name="plan"/> is carried out.
    /// Spellings of one item that a planned move brings together are not a clash: that is a rename that changes only
    /// the case (or the normalization) of a name. Every path in a clash, and everything inside it, should be left
    /// alone on both sides, as for any path whose state cannot be trusted.
    /// </summary>
    public static IReadOnlyList<NameClash> Find(
        IEnumerable<string> localPaths,
        IEnumerable<string> remotePaths,
        SyncPlan plan,
        LocalNameRules rules)
    {
        if (rules.IsExact)
        {
            return [];
        }

        var moves = plan.Actions.Where(a => a.IsMove).ToList();
        var paths = localPaths.Concat(remotePaths).ToHashSet(StringComparer.Ordinal);
        var clashes = new List<NameClash>();
        var engineKeys = new[] { SyncPaths.EngineFolderName, SyncAttention.NoticeFileName }.Select(rules.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var path in paths.Where(p => p.IndexOf('/') < 0 && !SyncPaths.IsEngineEntry(p) && engineKeys.Contains(rules.Key(p))).Order(StringComparer.Ordinal))
        {
            clashes.Add(new NameClash([path], EngineName: true));
        }

        // Where each path ends up after the planned moves, grouped by the local entry it would be.
        var groups = paths
            .Select(p => (Path: p, After: AfterMoves(p, moves)))
            .GroupBy(x => rules.Key(x.After), StringComparer.Ordinal)
            .Where(g => g.Select(x => x.After).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Select(x => x.Path).Order(StringComparer.Ordinal).ToList())
            .OrderBy(g => SyncPaths.Depth(g[0]))
            .ThenBy(g => g[0], StringComparer.Ordinal);

        foreach (var group in groups)
        {
            // Inside a folder that already clashes: leaving the folder alone leaves these alone too.
            if (clashes.Any(c => group.Any(p => c.Paths.Any(clash => SyncPaths.IsUnder(p, clash)))))
            {
                continue;
            }

            clashes.Add(new NameClash(group));
        }

        return clashes;
    }

    private static string AfterMoves(string path, List<SyncAction> moves)
    {
        // Each move's paths assume the earlier moves are done (see SyncPlanner), so they apply in order.
        foreach (var move in moves)
        {
            if (SyncPaths.IsSameOrUnder(path, move.Path))
            {
                path = SyncPaths.Rebase(path, move.Path, move.TargetPath!);
            }
        }

        return path;
    }
}

/// <summary>Renames local entries, including renames that change only how a name is spelled.</summary>
internal static class LocalMove
{
    /// <summary>
    /// Moves <paramref name="from"/> to <paramref name="to"/>, never over an existing entry. If the file system takes
    /// the two names for the same entry and refuses the rename, it goes through a temporary name in the same folder.
    /// </summary>
    public static void Rename(string from, string to, bool isFolder)
    {
        try
        {
            Move(from, to, isFolder);
        }
        catch (IOException) when (LocalNameRules.IsOtherSpellingOf(to, from))
        {
            // Not a hidden or ignored name: if the process stops between the two steps, the next pass sees an item
            // renamed locally and renames it on the server too, instead of taking it for deleted.
            var temporary = Path.Combine(Path.GetDirectoryName(from)!, $"{Path.GetFileName(from)} (renaming {Guid.NewGuid():N})");
            Move(from, temporary, isFolder);
            Move(temporary, to, isFolder);
        }
    }

    private static void Move(string from, string to, bool isFolder)
    {
        if (isFolder)
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, overwrite: false);
        }
    }
}
