namespace NSkyLabs.ProtonDrive.Core.Files;

public enum TransferFailureKind
{
    /// <summary>Any other error (the network, the server, the disk); see the message.</summary>
    Failed,

    /// <summary>Upload: the name appeared on Proton Drive after the check. Nothing was overwritten.</summary>
    RemoteNameTaken,

    /// <summary>Download: a file with the name appeared locally during the download. Nothing was overwritten.</summary>
    LocalNameTaken,

    /// <summary>Upload: the local file was deleted after the check.</summary>
    LocalFileMissing,

    /// <summary>Upload: the local file became a named pipe, socket or device after the check, so it was not read.</summary>
    NotARegularFile,
}

/// <summary>Why one file of an upload or download failed. The other files are not affected.</summary>
public sealed record TransferFailure(TransferFailureKind Kind, string Message);

/// <summary>Why an upload was refused before anything was sent.</summary>
public enum UploadRefusal
{
    LocalPathEmpty,
    FileSystemRoot,
    LocalPathMissing,

    /// <summary>The local path is a named pipe, socket or device.</summary>
    NotARegularFileOrFolder,

    /// <summary>The remote path is not a folder.</summary>
    TargetNotAFolder,

    /// <summary>A local folder could not be read.</summary>
    LocalFolderUnreadable,
}

/// <summary>Why a download was refused before anything was written.</summary>
public enum DownloadRefusal
{
    LocalFolderEmpty,
    FileSystemRoot,

    /// <summary>The local folder is a file.</summary>
    LocalFolderIsAFile,

    /// <summary>A folder's contents only go into an empty or new local folder.</summary>
    LocalFolderNotEmpty,

    /// <summary>The remote item is neither a file nor a folder.</summary>
    UnsupportedItem,

    /// <summary>Proton Docs and Sheets have no file content.</summary>
    NoFileContent,

    NameNotDecryptable,

    /// <summary>The single file's local name is taken: nothing is ever overwritten.</summary>
    LocalNameTaken,

    /// <summary>
    /// The local folder, or a folder the download would create, changed between planning and writing: the folder now
    /// leads somewhere else (a symbolic link was put in its place), or something appeared where a new folder was to go.
    /// </summary>
    LocalFolderChanged,
}
