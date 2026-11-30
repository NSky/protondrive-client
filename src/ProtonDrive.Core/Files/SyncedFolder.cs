namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>
/// A folder on Proton Drive that is synced with a local folder, as far as the file services need to know: to say what
/// the next sync does after a move or deletion. The sync settings (<c>SyncPair</c> in the sync library) provide them.
/// </summary>
/// <param name="LocalPath">The local folder, for messages.</param>
/// <param name="RemoteRootUid">The node UID of the synced folder on Proton Drive.</param>
internal sealed record SyncedFolder(string LocalPath, string RemoteRootUid);
