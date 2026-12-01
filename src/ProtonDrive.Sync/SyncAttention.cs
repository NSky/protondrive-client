using System.Globalization;
using System.Text;
using NSkyLabs.ProtonDrive.Core.Text;

namespace NSkyLabs.ProtonDrive.Sync;

internal enum AttentionKind
{
    /// <summary>Many local deletions wait for confirmation before being applied on Proton Drive.</summary>
    DeletionsHeld,

    /// <summary>The remote folder is suddenly empty: local files are kept and the folder is paused.</summary>
    RemoteFolderEmpty,

    /// <summary>The local folder is suddenly empty: nothing is synced.</summary>
    LocalFolderEmpty,

    /// <summary>The local or the remote folder cannot be used (missing, unreadable, trashed).</summary>
    FolderUnavailable,

    /// <summary>Sync has failed several times in a row.</summary>
    Failing,

    /// <summary>The Proton session has ended; the user must log in again.</summary>
    SessionEnded,
}

/// <summary>What a finished pass may do to a folder's notice.</summary>
internal enum AttentionUpdate
{
    /// <summary>Leave the notice as it is.</summary>
    Keep,

    /// <summary>Remove the notice.</summary>
    Clear,

    /// <summary>The folders were compared: raise the notice the result calls for, or clear it if there is none.</summary>
    Evaluate,
}

/// <summary>
/// A problem with a synced folder that the user has to act on, as data. The app turns it into text (see
/// <see cref="IAttentionText"/>): what to do depends on the app (a command to run, a button to press).
/// </summary>
internal sealed record AttentionNotice(AttentionKind Kind)
{
    /// <summary>Why, in the sync engine's words: the error message, or the reason a safety check gave.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The items involved: remote paths of local deletions held back (<see cref="AttentionKind.DeletionsHeld"/>), or
    /// local paths kept although they are gone from Proton Drive (<see cref="AttentionKind.RemoteFolderEmpty"/>).
    /// </summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>How many items or failures: held deletions, kept items, or failed passes in a row.</summary>
    public int Count { get; init; }

    /// <summary>For <see cref="AttentionKind.Failing"/>: when the failures began, such as "2026-11-30 14:05".</summary>
    public string? FailingSince { get; init; }
}

/// <summary>Turns notices into text for people: the app's own wording and instructions.</summary>
internal interface IAttentionText
{
    /// <summary>One line, without a final full stop: shown at login, in notifications and in the systemd status.</summary>
    string Summary(SyncPair pair, AttentionNotice notice);

    /// <summary>The full explanation and what to do, written to the notice file.</summary>
    string Details(SyncPair pair, AttentionNotice notice);

    /// <summary>The end of the notice file: where to see the current state, and who wrote the file.</summary>
    string Footer { get; }
}

/// <summary>
/// The libraries' own wording: what happened and what it means, with instructions that name no command or button.
/// Apps give their own <see cref="IAttentionText"/> to say exactly what to do; summaries can be shared.
/// </summary>
internal class AttentionText : IAttentionText
{
    /// <summary>How many items a notice lists before "... and N more".</summary>
    public const int MaxListedItems = 50;

    public static AttentionText Default { get; } = new();

    public virtual string Summary(SyncPair pair, AttentionNotice notice) => notice.Kind switch
    {
        AttentionKind.LocalFolderEmpty => "sync stopped: the local folder is empty, but items were synced before",
        AttentionKind.DeletionsHeld => $"{notice.Count} local deletion(s) wait for confirmation before being applied on Proton Drive",
        AttentionKind.RemoteFolderEmpty => $"sync paused: the remote folder is empty, {notice.Count} local item(s) kept",
        AttentionKind.FolderUnavailable => $"sync stopped: {notice.Reason?.TrimEnd('.')}",
        AttentionKind.Failing => $"sync is failing: {notice.Reason?.TrimEnd('.')}",
        AttentionKind.SessionEnded => "sync stopped: the Proton session has ended, log in again",
        _ => $"needs attention: {notice.Kind}",
    };

    public virtual string Details(SyncPair pair, AttentionNotice notice) => notice.Kind switch
    {
        AttentionKind.LocalFolderEmpty => $"""
            {notice.Reason}
            Nothing is synced for this folder until this is resolved.

            - If the folder is on a disk that is not mounted, mount it; syncing resumes by itself.
            - If you emptied the folder on purpose, confirm that the items should be deleted on Proton Drive too (they
              go to its trash).
            """,
        AttentionKind.DeletionsHeld => $"""
            {notice.Reason}
            That many deletions could be an accident, so they were not applied on Proton Drive.
            Everything else keeps syncing.

            Deleted locally, still on Proton Drive:
            {ListItems(notice.Items)}

            - To delete them on Proton Drive too (they go to its trash), confirm the deletions.
            - To get them back locally instead, download them again.
            """,
        AttentionKind.RemoteFolderEmpty => $"""
            {notice.Reason}
            This could be an accident, so the local copies are kept, and nothing is synced for this folder
            until you resolve it.

            Kept locally, no longer on Proton Drive:
            {ListItems(notice.Items)}

            - If the items were deleted by mistake, restore them from the Proton Drive trash (in the web app);
              syncing then resumes by itself.
            - If they were deleted on purpose, confirm, and the local copies are moved to the local trash.
            """,
        AttentionKind.FolderUnavailable => $"""
            {notice.Reason}
            Nothing is synced for this folder until this is resolved; syncing resumes by itself afterwards.
            """,
        AttentionKind.Failing => $"""
            Syncing this folder has failed {notice.Count} times in a row since {notice.FailingSince}.
            Last error: {notice.Reason}

            It keeps retrying. If the error is about the network, check the connection.
            """,
        AttentionKind.SessionEnded => """
            The Proton session has ended (it was signed out, or it expired), so nothing is synced.

            Log in again to resume syncing.
            """,
        _ => notice.Reason ?? string.Empty,
    };

    public virtual string Footer => "This file is not synced, and it is removed automatically once the problem is resolved.";

    /// <summary>Paths one per line, indented, at most <see cref="MaxListedItems"/>.</summary>
    public static string ListItems(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var lines = list.Take(MaxListedItems).Select(p => "  " + p).ToList();
        if (list.Count > MaxListedItems)
        {
            lines.Add($"  ... and {list.Count - MaxListedItems} more");
        }

        return string.Join("\n", lines);
    }
}

/// <summary>
/// Makes problems visible without reading logs. For each synced folder that needs attention:
/// <list type="bullet">
/// <item>a notice file in the folder itself (<see cref="NoticeFileName"/>), never synced;</item>
/// <item>a one-line summary in <c>~/.local/state/protondrive/attention/</c>, printed at login by
/// <c>/etc/profile.d/protondrive.sh</c> and shown by <c>sync status</c>;</item>
/// <item>a callback to the front end, which shows a desktop notification and the systemd status line.</item>
/// </list>
/// Everything is removed as soon as the problem is resolved.
/// </summary>
/// <param name="text">How notices are worded; <see cref="AttentionText.Default"/> when not given.</param>
internal sealed class SyncAttention(ProtonDriveOptions options, Action<SyncPair, AttentionNotice?>? changed = null, IAttentionText? text = null)
{
    /// <summary>The notice file at the root of a synced folder. Upper case so it stands out; never synced.</summary>
    public const string NoticeFileName = "PROTONDRIVE-SYNC-NEEDS-ATTENTION.txt";

    public string SummaryDirectory => options.AttentionDirectory;

    private readonly IAttentionText _text = text ?? AttentionText.Default;

    public static AttentionNotice SessionEndedNotice { get; } = new(AttentionKind.SessionEnded);

    /// <summary>How notices are worded.</summary>
    public IAttentionText Text => _text;

    public string SummaryPath(SyncPair pair) => Path.Combine(SummaryDirectory, pair.Id);

    public static string NoticePath(SyncPair pair) => Path.Combine(pair.LocalPath, NoticeFileName);

    /// <summary>
    /// Decides what a pass that ended with <paramref name="outcome"/> may do to the current notice.
    /// </summary>
    /// <remarks>
    /// Only a pass that compared both sides can tell whether held deletions, a paused folder or an empty local folder
    /// are still there. A quick check that skipped the comparison only proves that the folders are reachable, the
    /// session works and the server answers, so it may clear only the problems that this disproves.
    /// </remarks>
    public static AttentionUpdate DecideUpdate(SyncPassOutcome outcome, AttentionKind? current) => outcome switch
    {
        SyncPassOutcome.Busy or SyncPassOutcome.DryRun => AttentionUpdate.Keep,
        SyncPassOutcome.NotChecked => current is AttentionKind.Failing or AttentionKind.SessionEnded or AttentionKind.FolderUnavailable
            ? AttentionUpdate.Clear
            : AttentionUpdate.Keep,
        _ => AttentionUpdate.Evaluate,
    };

    /// <summary>The current summary line of a folder, or <see langword="null"/> if it is fine.</summary>
    public string? GetSummary(SyncPair pair)
    {
        try
        {
            return File.Exists(SummaryPath(pair)) ? File.ReadAllText(SummaryPath(pair)).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Raise(SyncPair pair, AttentionNotice notice)
    {
        var summaryLine = FormatSummary(pair, notice);
        var previous = GetSummary(pair);

        PrivateDirectory.Ensure(SummaryDirectory);
        WriteIfChanged(SummaryPath(pair), summaryLine + "\n");

        // The folder may be missing (an unmounted disk); never create it just to put the notice there.
        if (Directory.Exists(pair.LocalPath))
        {
            TryWriteIfChanged(NoticePath(pair), FormatNotice(pair, notice));
        }

        if (previous != summaryLine)
        {
            changed?.Invoke(pair, notice);
        }
    }

    public void Clear(SyncPair pair)
    {
        var hadNotice = File.Exists(SummaryPath(pair));
        TryDelete(SummaryPath(pair));
        TryDelete(NoticePath(pair));

        if (hadNotice)
        {
            changed?.Invoke(pair, null);
        }
    }

    private string FormatSummary(SyncPair pair, AttentionNotice notice)
    {
        // Printed at login with cat (/etc/profile.d), past the app's terminal filter: one line, nothing that can
        // control the terminal, whatever an error message or name contains.
        var where = Directory.Exists(pair.LocalPath) ? $" See {NoticePath(pair)}" : string.Empty;
        return VisibleText.Escape($"  {pair.LocalPath}: {_text.Summary(pair, notice)}.{where}", keepLayout: false);
    }

    private string FormatNotice(SyncPair pair, AttentionNotice notice)
    {
        // "\n" on every OS, like the details and footer the texts give (Notepad shows them fine).
        var text = new StringBuilder();
        text.Append("PROTONDRIVE SYNC NEEDS YOUR ATTENTION\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Folder:  {pair.LocalPath}  <->  Proton Drive {pair.RemotePath}\n");
        text.Append(CultureInfo.InvariantCulture, $"Problem: {_text.Summary(pair, notice)}\n");
        text.Append(CultureInfo.InvariantCulture, $"Updated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}\n\n");
        text.Append(_text.Details(pair, notice).TrimEnd()).Append("\n\n");
        text.Append(_text.Footer.TrimEnd()).Append('\n');

        // It lists item names, and may be printed with cat: keep its lines, escape anything else.
        return VisibleText.Escape(text.ToString(), keepLayout: true);
    }

    /// <summary>Writes only when the content changes (ignoring the "Updated" line), so file events do not loop.</summary>
    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && WithoutTimestamp(File.ReadAllText(path)) == WithoutTimestamp(content))
        {
            return;
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    private static void TryWriteIfChanged(string path, string content)
    {
        try
        {
            WriteIfChanged(path, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the summary and the notification still report the problem.
        }
    }

    private static string WithoutTimestamp(string text) =>
        string.Join('\n', text.Split('\n').Where(line => !line.StartsWith("Updated: ", StringComparison.Ordinal)));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}
