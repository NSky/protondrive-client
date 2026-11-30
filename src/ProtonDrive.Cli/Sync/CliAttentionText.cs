using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive.Cli.Sync;

/// <summary>
/// The command-line client's wording for sync notices: the library's summaries, and instructions that name the
/// commands to run.
/// </summary>
internal sealed class CliAttentionText : AttentionText
{
    public static new CliAttentionText Default { get; } = new();

    public override string Details(SyncPair pair, AttentionNotice notice)
    {
        var name = AppInfo.CommandName;
        return notice.Kind switch
        {
            AttentionKind.LocalFolderEmpty => $"""
                {notice.Reason}
                Nothing is synced for this folder until this is resolved.

                - If the folder is on a disk that is not mounted, mount it; syncing resumes by itself.
                - If you emptied the folder on purpose and want the items deleted on Proton Drive too (they go to its
                  trash), run: {name} sync --force {pair.LocalPath}
                """,
            AttentionKind.DeletionsHeld => $"""
                {notice.Reason}
                That many deletions could be an accident, so they were not applied on Proton Drive.
                Everything else keeps syncing.

                Deleted locally, still on Proton Drive:
                {ListItems(notice.Items)}

                - To delete them on Proton Drive too (they go to its trash), run:
                  {name} sync --force {pair.LocalPath}
                - To get them back locally instead, download them again, e.g.:
                  {name} download <remote-path> <local-folder>
                """,
            AttentionKind.RemoteFolderEmpty => $"""
                {notice.Reason}
                This could be an accident, so the local copies are kept, and nothing is synced for this folder
                until you resolve it.

                Kept locally, no longer on Proton Drive:
                {ListItems(notice.Items)}

                - If the items were deleted by mistake, restore them from the Proton Drive trash (in the web app);
                  syncing then resumes by itself.
                - If they were deleted on purpose, move the local copies to the local trash by running:
                  {name} sync --force {pair.LocalPath}
                """,
            AttentionKind.FolderUnavailable => $"""
                {notice.Reason}
                Nothing is synced for this folder until this is resolved; syncing resumes by itself afterwards.
                To stop syncing this folder instead, run: {name} sync remove {pair.LocalPath}
                """,
            AttentionKind.Failing => $"""
                Syncing this folder has failed {notice.Count} times in a row since {notice.FailingSince}.
                Last error: {notice.Reason}

                It keeps retrying. If the error is about the network, check the connection; otherwise see the log:
                  journalctl --user -u protondrive-sync-watch
                """,
            AttentionKind.SessionEnded => $"""
                The Proton session has ended (it was signed out, or it expired), so nothing is synced.

                Log in again and restart background sync:
                  {name} login
                  {name} service enable
                """,
            _ => base.Details(pair, notice),
        };
    }

    public override string Footer => $"""
        Current state: {AppInfo.CommandName} sync status

        This file was created by protondrive. It is not synced, and it is removed automatically once the
        problem is resolved.
        """;
}
