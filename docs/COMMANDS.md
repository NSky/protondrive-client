# protondrive commands

Every command in detail. The [README](../README.md) has the short list, and the sections on
[sync](SYNC.md) and [AI assistants](MCP.md).

## All commands

| Command | Description |
| --- | --- |
| `login [-u <name>]`, `login --browser` | Sign in; password, 2FA code and mailbox password are prompted. With `--browser` (`-b`) you sign in on Proton's page in a browser instead, on this or another device, and no password passes through protondrive; it waits up to 10 minutes |
| `whoami` | Show the signed-in account and check that the keys unlock |
| `logout` | End the session on the server and delete the local session |
| `session status`, `session encrypt`, `session decrypt [-y]` | Show how the saved login is stored; encrypt it with systemd-creds (the default for new logins with systemd 256+), Windows DPAPI or a key in the macOS keychain (both the default for new logins), or store it as a plain file again. `decrypt` shows a warning in red and asks first (`-y`/`--yes` does not; without a terminal it is required). On Linux, `encrypt` also asks whether to use a `systemd-creds` found only outside the system folders, and remembers a yes |
| `ls [path]` | List one level of a folder in My files (default: the root) |
| `info <remote-path>...` | Show everything Proton Drive knows about a file or folder (also: `stat`) |
| `download <remote-path> <local-folder> [--no-progress]` | Download a file or a folder |
| `upload <local-path> [remote-folder] [--no-progress]` | Upload a file or a folder |
| `mkdir <remote-path>... [-p]` | Create folders; `-p` also creates missing parent folders |
| `move <source>... <destination>` | Move files or folders into a folder, or move or rename one item |
| `rename <remote-path> <new-name>` | Rename a file or folder, keeping it in its folder (also: `ren`) |
| `delete <remote-path>... [-r] [--permanent] [-y]` | Move files or folders to the Proton Drive trash, or delete them permanently |
| `sync add <local-folder> <drive-folder>` | Keep a folder on this computer and a folder in My files on Proton Drive in sync; either is created if missing. The Proton Drive folder always uses `/`: `sync add ~/Proton /Backup/Laptop` on Linux and macOS, `sync add C:\Users\you\Proton /Backup/Laptop` on Windows. A running `sync --watch` or background sync picks it up within seconds |
| `sync remove <local-folder\|id>` | Stop syncing a folder; no files are changed. A running `sync --watch` or background sync stops watching it within seconds |
| `sync list`, `sync status` | Show synced folders, their last sync and whether a sync is running |
| `sync [<local-folder\|id>] [--watch] [--dry-run] [--force] [--no-progress]` | Sync all folders (or one) once, or continuously |
| `mcp [--read-only] [--root <path>] [--local-dir <folder>] [--no-content] [--max-read <size>]` | Let an AI assistant use Proton Drive through the Model Context Protocol (see [MCP.md](MCP.md)) |
| `service enable [--timer]`, `service disable`, `service status` | Sync in the background: on Linux as your own systemd user service, also after logging out; on Windows as your own Task Scheduler task, while you are logged on, with its log in `%LOCALAPPDATA%\protondrive\state\logs\sync.log`; on macOS as your own launchd agent, while you are logged in, with its log in `~/Library/Application Support/protondrive/state/logs/sync.log`. `service run [--once]` is what the Windows task and the macOS agent run, not for use by hand |

Remote paths are relative to My files: `Docs/2024` and `/Docs/2024` are the same.

## Progress

Every command shows its current step while it works, so a long, silent step
(listing a large remote folder, scanning a big local folder, creating many folders) visibly progresses. On a
terminal this is one status line at the bottom with a spinner, the step, a counter, the elapsed time and the item
being worked on:

```text
⠹ Listing the remote folder on Proton Drive: 48,210 items (3:12) · Photos/2019/Summer
```

It appears only once a step takes longer than a moment, and disappears when the command prints something or a
transfer display takes over. `--no-progress` (or `-q`) turns it off. When stderr is not a terminal (scripts, the
systemd journal), a step that runs longer than 30 seconds prints a line every 30 seconds instead, e.g.
`Still listing the remote folder on Proton Drive: 48,210 items (3:00) · Photos/2019`.

## info

Also `stat`. Shows one block per path:

```text
Path:              /Documents/report.pdf
Name:              report.pdf
Type:              File (application/pdf)
Size:              1.2 MB (1,234,567 bytes)
Modified:          2026-11-20 14:03:11 +01:00
Uploaded:          2026-11-20 14:05:42 +01:00
Created:           2026-03-02 09:12:00 +01:00
Storage used:      1.2 MB (1,236,992 bytes) for this version, 3.6 MB (3,710,976 bytes) for all versions (encrypted)
SHA-1:             3f786850e387550fdab836ed7e6dc881de23001b (checked by Proton Drive)
Thumbnails:        thumbnail, preview
Owner:             you@proton.me
Sharing:           not shared
Your access:       inherited from the folder above (or yours, in your own files)
Name signed by:    you@proton.me (verified)
Keys signed by:    you@proton.me (verified)
Content signed by: you@proton.me (verified)
ID:                …
Parent ID:         …
Version ID:        …
```

- For a **file**: size, modification time, SHA-1 and any extra metadata (such as image dimensions or a camera
  model, indented below `Thumbnails`) are what the uploading app recorded inside the encrypted file metadata.
  Proton Drive keeps older versions, so storage for all versions can be larger than the file.
- For a **folder**: how many folders and files it holds directly, and their total size, not counting
  subfolders' contents (folders have no size or modification time of their own on Proton Drive).
- Items shared with you show who shared them, when, and with which role.
- A signature that does not verify is shown as `NOT VERIFIED: claims to be <address> (<reason>)`: the item may
  have been changed by someone other than its claimed author. Lines starting with `Problem:` are other errors the
  SDK reported while decrypting the item.
- With several paths, a missing one is reported and the rest are still shown (exit code 1).

## download

Also `get`.

- A **file** is saved into `<local-folder>` (created if needed). An existing local file is never overwritten.
- A **folder's contents** are mirrored into `<local-folder>`, which must be empty or not exist yet.
- Progress is shown by default. On a terminal it is a live block with one line per file in progress and an
  overall line below (total, files done, speed, ETA). When stderr is redirected it prints one line per
  finished file instead. `--no-progress` (or `-q`) prints only errors and the summary.
- Files are written as `*.protondrive-part` and renamed when complete, so an interrupted download never
  leaves a truncated file. Modification times are preserved. Up to 4 files download in parallel, and a
  file that fails in a resumable way is retried up to 3 times.
- Proton Docs and Sheets are skipped: they have no file content to download.
- Names that are not valid on the local system get `_` in place of the invalid characters.
- `<local-folder>` may be a symbolic link. If it is replaced or changed to lead elsewhere while the download is
  being planned, or something appears where a new subfolder is to be created, the download stops before writing
  there.
- Exit code 1 if any file failed, 130 if cancelled with Ctrl+C.

## upload

Also `put`.

- A **file** goes into `[remote-folder]`. A **folder** is uploaded with everything in it as
  `[remote-folder]/<folder name>`. `[remote-folder]` must already exist; the default is the root of My files.
- **Nothing on the server is overwritten.** Before anything is sent, every name is checked against the server.
  If any file already exists there, or a local folder name is taken by a remote file, the conflicts are listed
  and nothing is uploaded. Items in the Proton Drive trash do not count: they do not block a name.
- A remote folder with the same name as a local folder is reused, so new files can be added to an existing
  folder tree, as long as none of the files are already there.
- If an item appears on the server after the check, the server rejects it and it is reported as failed.
  It is still not overwritten.
- Symbolic links are skipped, never followed. Named pipes (FIFOs), sockets and devices are skipped too, and each
  file is checked again just before it is read, so `upload` never hangs on one.
- Modification times are preserved. Up to 4 files upload in parallel, with the same progress display and retries
  as `download`.
- Exit code 1 if there were conflicts or any file failed, 130 if cancelled with Ctrl+C.

## mkdir

Works like `mkdir`:

- Creates each folder: `protondrive mkdir /Projects/2026 /Archive`.
- The parent folder must exist, and the folder must not, unless `--parents` (`-p`) is given: then missing parent
  folders are created too, and a folder that already exists is fine (`protondrive mkdir -p /Projects/2026/Q1`).
- A name taken by a file is reported, and the file is not replaced. Items in the trash do not block a name.
- Exit code 1 if any folder could not be created.

## move

Also `mv`. Works like `mv`:

- If `<destination>` is an existing folder, the sources are moved into it and keep their names:
  `protondrive move /Docs/a.pdf /Docs/b.pdf /Archive`.
- Otherwise there must be one source, and `<destination>` is its new path: its parent folder must exist, and the
  last part is the new name. In the same folder that is a rename: `protondrive move /Docs/old.txt /Docs/new.txt`.
- Folders are moved with everything in them; no flag is needed, and nothing is copied or uploaded again.
- **Nothing is overwritten.** Every path and target name is checked first. If a source is missing, a target name is
  taken, or a folder would move into itself, the problems are listed and nothing is moved.
- For items in synced folders, you are told what the next sync does: it moves the local copy along, moves it to the
  local trash if the item left the synced folder, or downloads it if the item moved in.
- Exit code 1 if anything could not be moved.

## rename

Also `ren`. Gives one file or folder a new name in the same folder:
`protondrive rename /Docs/old.txt new.txt`.

- `<new-name>` is a name, not a path: it cannot contain `/`. To move an item elsewhere, use `move`.
- It never moves the item: if a folder called `<new-name>` exists next to it, the rename is refused, where
  `move /Docs/old.txt /Docs/<name>` would move the item into that folder.
- **Nothing is overwritten**: if the name is taken, nothing is renamed. Names are case-sensitive, so `a.txt` can
  become `A.txt`.
- An item in a synced folder keeps its sync state, and the next sync renames the local copy too. Renaming the
  synced folder itself keeps it synced.
- Exit code 1 if the item could not be renamed, 2 if the new name is not valid.

## delete

Also `rm`.

- Moves each file or folder (with everything in it) to the **Proton Drive trash**, where it can be restored from
  the web or apps. With `--permanent` it is deleted for good, which cannot be undone.
- **Folders need `--recursive` (or `-r`)**, as with `rm -r`: without it, a folder is refused, so a mistyped path
  cannot remove a whole folder tree.
- Every path is checked first: if any of them does not exist, or is a folder without `--recursive`, nothing is
  deleted, and all of them are listed. The root of My files cannot be deleted, and a path inside another one given
  is refused (list only the outer one).
- `--permanent` moves the items to the trash first and then deletes them from there; an item that did not reach the
  trash is never deleted for good.
- The items are listed and you are asked to confirm. `--yes` (or `-y`) skips the question; without a terminal
  (scripts, pipes) `--yes` is required.
- If an item is inside a synced folder, the next sync moves the local copy to that folder's local trash. If it is
  a synced folder itself, syncing that folder stops until it is restored or the pair is removed. Both cases are
  pointed out before you confirm.
- Exit code 1 if any item could not be deleted, a path does not exist, or you answered no; 2 for the root, nested
  paths, a folder without `--recursive`, or no terminal without `--yes`.
