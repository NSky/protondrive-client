namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>The synced folders, for the notes moves and deletions print about the next sync.</summary>
internal static class SyncedFolderNotes
{
    /// <summary>None when the settings cannot be read: the move or deletion does not depend on them.</summary>
    public static IReadOnlyList<SyncedFolder> Load(ProtonDriveOptions options)
    {
        try
        {
            return new SyncFolders(options).AsSyncedFolders();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or TimeoutException)
        {
            return [];
        }
    }
}
