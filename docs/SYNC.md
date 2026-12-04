# How protondrive syncs

The rules `protondrive sync` follows: how it decides what to do, what it never does, the safety checks, and what
it leaves alone. The [README](../README.md#sync) has the quick start and how to run it as a service, and
[COMMANDS.md](COMMANDS.md) the `sync` options.

## How it decides

Each synced folder has a state database recording, for every item, what both sides agreed
on after the last sync. A pass compares the local folder, the remote folder and that record, so it knows which
side changed:

- A change on one side is applied to the other: new files and folders, edits (uploaded as a new revision, so
  Proton keeps the old version in the file's history), and deletions.
- An edit wins over a deletion: a file edited on one side and deleted on the other is restored.
- A file changed on both sides is compared by content (SHA-1). If it differs, both are kept: the local copy is
  renamed to `name (conflict <host> <date time>).ext` and uploaded, and the remote version is downloaded.
  If the server has no SHA-1 for the file (some uploaders don't store one), a matching size and modification
  time (within a second) counts as the same file.
- Adding a folder that already holds a copy of the remote files (made with another tool) is safe: the first
  pass matches identical files as above without transferring them, and copies files that exist on only one side
  to the other. Files deleted on one side since that copy was made come back, so tidy up first, and check
  with `sync --dry-run`.
- A folder deleted on one side is deleted on the other only if nothing in it changed there; otherwise it is
  re-created and only the unchanged items in it are deleted.
- A file or folder moved or renamed on the server is moved locally, not downloaded again.
- A file or folder moved or renamed locally is moved on Proton Drive, not trashed there and uploaded again. The
  local file system gives no lasting ID to compare, so a local move is recognized by what disappeared and what
  appeared since the last sync:
  - a file, by the same size and modification time (moving or renaming keeps both), when no other missing or new
    file has the same size and time;
  - a folder, when at least half of the files it held are found unchanged inside one new folder. Anything that
    differs inside is then synced as usual.

  Anything not recognized (for example, several identical copies moved at once) is synced the old way: uploaded at
  the new place and trashed at the old one.

## Reading the output

On a terminal, `sync` and `sync --dry-run` color each line by what it means, so
conflicts stand out:

| Color | Meaning |
| --- | --- |
| **Bold yellow**, `CONFLICT …` | Two different versions of the same item. Both are kept; the local one is renamed to `name (conflict …)` |
| Yellow | Needs a look: warnings, held deletions, and (dry run) same-size files that are compared by checksum when syncing |
| Red | Moves to a trash (local or Proton Drive); bold red for failures |
| Green | Changes sent to Proton Drive (uploads, new remote folders, moves on Proton Drive) |
| Cyan | Changes made locally (downloads, new local folders, local moves) |
| Dim | Bookkeeping that changes no files, such as identical files recorded as in sync |

A dry run cannot read the server's copy of a file, so for files on both sides it reports what it can tell without
reading contents: a different size is a certain conflict, a matching size is checked by checksum when syncing, and
with no checksum on the server a matching size and time counts as identical. After a real sync, the summary line
says how many conflicts there were. Colors are off when the output is not a terminal or `NO_COLOR` is set.

## Nothing is deleted permanently

Remote deletions go to the Proton Drive trash; local ones to
`<synced folder>/.protondrive/trash/<date>/`. A local file is replaced by a download only if it is still
unchanged since the scan; if it changed meanwhile, it is left alone and synced on the next pass.

## Safety checks

Proton Drive is the reference copy: the local folder follows it, but local accidents must not
spread to it.

- **Deletions on Proton Drive** are applied locally without confirmation, however many there are, unless they
  leave the remote folder empty (see below). The local copies go to the local trash folder.
- **Deletions in the local folder** are applied on Proton Drive unless they look like an accident: more than 10
  items and more than half of everything synced. Those deletions are then *held back* and everything else keeps
  syncing. The held items are listed in the output and the journal, and `protondrive sync status` shows how many
  are waiting. Confirm them with `protondrive sync --force <folder>` (they go to the Proton Drive trash). To get
  them back locally instead, download them again with `protondrive download`. While deletions are held, a
  one-shot `protondrive sync` exits with code 1, so cron and the timer unit report it.
- **The remote folder suddenly empty** although items were synced before (emptied by mistake, a failed scan):
  the local files are kept and the folder is paused. Nothing is uploaded either, because a new upload would make
  the remote folder look non-empty and the next pass would then delete the local files without asking. A warning
  lists the kept items, and `protondrive sync status` shows the pause. Syncing resumes by itself once you restore
  the items from the Proton Drive trash; if they were deleted on purpose, run `protondrive sync --force <folder>`
  to move the local copies to the local trash.
- **The local folder suddenly empty** although items were synced before (an unmounted disk, a failed scan):
  nothing is synced at all until `--force`.
- A missing local folder is never re-created.

## When something needs your attention

Held deletions, a paused folder, a missing folder, an ended session,
or a sync that keeps failing (3 times in a row) are reported in several places, so you notice without reading
the log:

- **A notice file in the synced folder**: `PROTONDRIVE-SYNC-NEEDS-ATTENTION.txt`, explaining the problem, listing
  the affected items and giving the command that resolves it. It is never synced, and it is not written into a
  missing folder.
- **A message when you open a terminal** (also over SSH): `/etc/profile.d/protondrive.sh` prints one line per
  affected folder, and nothing when all is well.
- **A desktop notification**, when sync runs in the background and you are logged into a desktop session; also
  when the problem is resolved. On a headless system this is skipped.
- **The systemd status line**: `systemctl --user status protondrive-sync-watch` (and `protondrive service
  status`) shows "Needs attention: ..." or "N folder(s) in sync".
- `protondrive sync status` shows `NEEDS ATTENTION` for the folder.

All of them disappear by themselves once the problem is resolved.

## Finding changes

Remote changes come from the Drive events feed: the first pass lists the whole remote
folder, later passes fetch only the events since the last one. The full listing (also used by `download`) goes
one folder level at a time: the contents of up to 8 folders are listed at once, and the details of a whole level
are fetched together, up to 50 items per request. New remote folders are likewise created a level at a time, up
to 8 at once. Local changes are found by a scan of names,
sizes and modification times (no file content is read). With `--watch`, file system events trigger a pass a few
seconds after changes settle, the events feed is polled every 30 seconds, and a full scan runs every 15 minutes.
`sync.json` is checked every 5 seconds: a folder added with `sync add` gets its first pass at once, and a removed
one stops being watched, without a restart. Started in the background with no folders yet, it waits for the first.
A pass that fails is retried a minute later, with a warning. A pass that fails with "401 (Unauthorized)" is first
retried after 5 seconds without one: that is usually a single failed refresh of the access token (a network blip,
or the network not back yet after a resume), and the next try refreshes again. If it fails again, the warning says
why the refresh failed, when that is known. Once a pass succeeds after a warning, a line says so (for a 401:
"signed in to Proton Drive again"), so the log does not end on an error while sync works.

## Not synced

symbolic links, special files (named pipes, sockets, devices: left alone on both sides), names that are not valid on your system, Proton Docs and Sheets
(they have no file content), and editor lock and swap files (`.~lock.*#`, `~$*`, `.*.swp`), `.DS_Store`,
`Thumbs.db`, `desktop.ini`. A folder that cannot be read is left unchanged on both sides.

Names that the local folder cannot tell apart are not synced either. Proton Drive can hold `Notes.txt` and
`notes.txt` side by side, and two spellings of `café` (`é` as one character, or as `e` plus an accent), but some file
systems take them for the same name: FAT, exFAT and NTFS drives ignore letter case, and so do Windows and macOS,
which also ignores the difference between the two spellings. Every pass checks how the local folder's file system
compares names (by creating and removing a file in `.protondrive/`). Where it would turn two items into one, both
are left unchanged on both sides, with a warning, until one of them is renamed. A rename that only changes the case
of a name, on either side, is synced as a rename.

## Known limitations

- A local move is recognized from file sizes and times, not from an ID (see above). A move that is not
  recognized is uploaded again at the new place and trashed at the old one.
- Two folders on the same computer cannot be synced to overlapping remote folders.
- A rename that changes only the case of an empty file is uploaded again and trashed at the old name, like any move
  that is not recognized.
