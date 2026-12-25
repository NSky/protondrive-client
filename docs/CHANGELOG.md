# Changelog

All notable changes to protondrive-client are listed here, newest first. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.4.7] - 2026-12-25

### Changed

- **`service status` explains the background sync modes on Linux.** It lists the systemd units of both modes, though
  only one mode should be on. Now it says so, marks the one that is on, and warns when both are.
- **Proton Drive SDK 0.39.0.** A file whose stored modification date is invalid now gets its upload date, in listings,
  downloads and sync, instead of a date in the year 1.

## [0.4.6] - 2026-12-21

### Security

- **A login that cannot be encrypted is saved as a plain file only if you say so.** Before, a new login that the
  default encryption (systemd-creds, DPAPI or the macOS keychain) could not encrypt was saved as a plain file without a
  word. Now `login` checks that encrypting works before it signs in, says why if it does not, and asks. If you say no,
  or there is no terminal to ask on, it does not sign in.
- **`systemd-creds` runs only from the system folders.** protondrive used to start it by name through `PATH`, where a
  program of that name in an earlier folder would have seen your login. Now it runs it only from `/usr/bin`, `/bin` or
  `/run/current-system/sw/bin`. One found only elsewhere is not run until you accept it after a warning, at `login`
  or with `session encrypt`; a yes is remembered, and a no at login saves the login as a plain file.
- **`download` no longer writes through a folder link put in place after planning.** A folder download checked each
  file, but not the folders: a symbolic link put in place of a subfolder, or of the download folder, between listing
  the files and writing them was followed. Now the download stops before writing there. A download folder that is a
  link you chose, such as `/tmp` on macOS, still works, as long as it leads where it did when the download started.

All three were reported by George Nicoll.

### Changed

- **Proton Drive SDK 0.37.0 and Proton cryptography 0.41.1.** The SDK now reports the result of each item it reads,
  moves or trashes in one shape, and reports losing access to a volume's events as an event. protondrive reads both
  as before: an item it cannot read still stops a listing rather than being taken for deleted, and losing access to
  the volume of a synced folder stops its sync, now also during a full scan.
- **`service disable` no longer suggests turning off linger.** The note read as if background sync would start again
  after logging out; it only says that background sync is disabled now.

## [0.4.5] - 2026-12-11

### Changed

- **Proton Drive SDK 0.35.0 and Proton cryptography 0.41.0.** Proton now encrypts the keys a Drive client keeps in a
  cache on disk; protondrive keeps that cache in memory only, as before.

### Fixed

- **A folder created elsewhere at the same moment is reported as such.** When another device creates a folder of the
  same name between protondrive's check and its own creation, `mkdir` and `upload` now say the folder appeared
  meanwhile, instead of showing Proton's raw error: the SDK now reports a taken folder name the way it does a taken
  file name.

## [0.4.4] - 2026-12-06

### Changed

- **Proton Drive SDK 0.34.0 and Proton cryptography 0.40.2.** Proton moved the SDK's Drive cryptography behind one
  interface, made decoding a damaged address or user key a warning instead of a failure, frees download buffers when a
  download fails or is cancelled, and keeps the original stack traces of its errors. SQLite and the other .NET
  libraries move to version 11, as the SDK's do.

## [0.4.3] - 2026-12-05

### Added

- **Listed in the MCP Registry.** The MCP server is published to the
  [MCP Registry](https://registry.modelcontextprotocol.io) as `io.github.NSky/protondrive`, so AI clients that browse
  the registry can find it and set it up. Each release updates the listing.

### Changed

- **`protondrive mcp` takes `--option=value` too.** Every option with a value also accepts it joined with `=`
  (`--local-dir=/home/you/ProtonDrive-AI`), the form clients build from the registry's description of the server.

## [0.4.2] - 2026-12-03

### Added

- **Background sync on macOS.** `protondrive service enable [--timer]`, `disable` and `status` now work on macOS
  with launchd: a launch agent of your own (`~/Library/LaunchAgents/io.github.nsky.protondrive.sync.plist`) starts
  at login and syncs continuously (or every 15 minutes with `--timer`) while you are logged in, with no
  administrator rights. It restarts the sync the same way as on Linux and Windows, and stops for good when the
  Proton session has ended. Its log is `~/Library/Application Support/protondrive/state/logs/sync.log`. Problems that
  need attention show as macOS notifications. A synced folder in Documents, Desktop, Downloads or iCloud Drive needs
  Full Disk Access for protondrive, which `service enable` and `service status` point out.

### Changed

- **The saved login is encrypted on macOS by default.** A new login on macOS is saved as `session.cred`, encrypted
  with AES-256-GCM under a random key kept in your login keychain, so a copy of the file is useless without your
  keychain. A login saved as a plain file before stays plain until you run `protondrive session encrypt`; `session
  status` shows which it is. Over SSH, with no one logged in to the Mac, the keychain is usually locked: log in to
  the Mac first, or run `security unlock-keychain`.
- **Background sync picks up added and removed folders by itself.** `sync --watch`, and so background sync in watch
  mode, now checks the synced folders every 5 seconds: a folder added with `sync add` starts syncing at once, and one
  removed with `sync remove` stops, with no need to restart it or run `service enable` again. Background sync that
  starts with no folders yet waits for the first one instead of failing.

### Security

- **System programs are started from their full path.** On Windows, `service enable`, `disable` and `status` ran
  `schtasks.exe` by name, so a `schtasks.exe` in the current folder would have run instead; on macOS the browser
  sign-in found `open` through `PATH`. Both now come from the system folder. The security review
  ([docs/SECURITY-REVIEW.md](SECURITY-REVIEW.md)) is updated for 0.4.2: browser sign-in, Windows and macOS, npm.

## [0.4.1] - 2026-12-02

### Added

- **Sign in through the browser.** `protondrive login --browser` opens Proton's own sign-in page (or prints its
  address, to open on any device, also over SSH) and waits up to 10 minutes. Your password, 2FA code and mailbox
  password are typed only on Proton's page, never into protondrive; it receives the new session and the key
  password encrypted for it alone. The library offers the same as `ProtonDriveAccount.LoginInBrowserAsync`.

- **Background sync on Windows.** `protondrive service enable [--timer]`, `disable` and `status` now work on
  Windows with Task Scheduler: a task of your own starts at logon and syncs continuously (or every 15 minutes with
  `--timer`) while you are logged on, with no window and no administrator rights. Its output goes to
  `%LOCALAPPDATA%\protondrive\state\logs\sync.log`, kept to two files of 5 MB, and `service status` shows the
  last lines. As with systemd, a sync that fails is restarted after a minute, a newly installed version is started at
  once, and an ended Proton session stops it for good instead of restarting it in a loop: run `protondrive login`,
  then `service enable` again. `disable` asks the running sync to finish its current step before it stops.

### Changed

- **`session decrypt` warns and asks first.** It shows in red that a plain session file lets anyone with a copy use
  your account without your password or two-factor code, then asks `[y/N]`. `-y` or `--yes` skips the question,
  and is needed without a terminal. Nothing is asked when the session is not encrypted.

- **Clearer `sync add` help.** It now reads `sync add <local-folder> <drive-folder>`, says the Proton Drive folder
  always uses `/`, and gives an example for Linux and macOS (`~/Proton /Backup/Laptop`) and for Windows
  (`C:\Users\you\Proton /Backup/Laptop`).

### Fixed

- **Windows: output lines no longer end with `\x0D`.** The filter that keeps file names from controlling the
  terminal showed the carriage return of every Windows line break as a visible escape. It now keeps a line break
  (CR LF) as it is, and still shows a lone carriage return, which could overwrite the line, as `\x0D`.

- **Windows: colors, symbols and the live status line in cmd, PowerShell and Windows Terminal.** protondrive now
  turns on the console's color codes itself and writes UTF-8, so `⇄` no longer shows as `?`, and puts the console
  back as it was when it exits. A classic console window (cmd or PowerShell in their own window), whose fonts lack
  some symbols, gets ASCII: `<->` for `⇄`, `...` for `…`, and a `|/-\` spinner. Dim text there is gray, since it
  has no faint text.

- **Help headings are bold blue** instead of only bold, which looked like plain text on Windows.

## [0.4.0] - 2026-12-02

### Added

- **Windows and macOS builds (preview).** Each release also has `protondrive-<version>-win-x64.zip`,
  `-win-arm64.zip`, `-osx-x64.tar.gz` and `-osx-arm64.tar.gz`: unpack and run, no installer. The commands and the MCP
  server work; there is no background service yet. On Windows the saved login is encrypted with DPAPI by default.
  The files are not signed by a publisher, so SmartScreen and Gatekeeper warn about them.

- **Install with npm on Linux, Windows and macOS:** `npm install -g @nskylabs/protondrive-cli`, or
  `npx -y @nskylabs/protondrive-cli mcp` in an MCP client's settings. npm installs only the program for your platform, the
  same self-contained build as the archives; Node.js only starts it. It has no background service: on Linux,
  `protondrive service enable` says to install from the archive or a package for that.

### Fixed

- **Sync no longer mixes up names that differ only in letter case.** On a local folder that ignores case (a FAT,
  exFAT or NTFS drive), `Notes.txt` and `notes.txt` on Proton Drive could end up as one local file. Every pass now
  checks how the local file system compares names, leaves such items unchanged on both sides with a warning, and
  syncs a rename that only changes case as a rename.

- **`session status` says when no login is saved,** and where the next one goes, instead of describing a file that
  does not exist.

### Changed

- **New logins are encrypted with systemd-creds by default on Linux** with systemd 256 or newer, as they are with
  DPAPI on Windows. Each command then takes about 1.5 seconds longer to start. A login saved as a plain file
  before stays plain until `protondrive session encrypt`; `protondrive session decrypt` turns it off for later logins
  too. If encrypting a new login fails, it is saved as a plain file.
- **The `User-Agent` names the OS and architecture,** such as `protondrive/0.4.0 (linux; x64)`, instead of
  `(Unix)`.

## [0.3.0] - 2026-11-30

### Added

- **MCP server for AI assistants.** `protondrive mcp` lets AI clients such as Claude Code, Claude Desktop or Cursor
  use Proton Drive through the Model Context Protocol. It runs over stdin and stdout only and never listens on the
  network. Its tools list folders, show details, read small text files, download and upload (only within the folder
  given with `--local-dir`), create folders, move, rename and move items to the trash, with the same rules as the
  commands: nothing is overwritten and nothing is deleted permanently. `--read-only`, `--root <path>` and
  `--no-content` limit what it can see and do. Contents that a tool returns reach the AI client, and with a cloud
  model its provider; see the README.

### Changed

- **`download` creates no local folders until it has listed everything.** Before, the folders were created while
  listing Proton Drive, so a listing that failed partway left empty folders behind.
- **`delete` reports every missing path at once.** Like `move`, it lists all the paths that do not exist, then
  `Nothing deleted.`, instead of stopping at the first one.
- **`move` and `rename` report every missing source at once.** Before, the first missing path stopped the command
  with only that error; now all of them are listed, followed by `Nothing was moved.`, like the other problems that
  are checked before anything moves. The rules themselves are unchanged: nothing is overwritten, and nothing moves
  unless every item can.
- **`move` and `rename` print the sync notes after the moved items.** The notes about synced folders now follow the
  `Moved ...` lines instead of coming first.
- **`download` no longer prints `Scanning <folder> ...`.** The status line shows the listing while it runs.

### Fixed

- **"Needs attention" messages can no longer control your terminal.** The summary printed when you open a terminal,
  and the `PROTONDRIVE-SYNC-NEEDS-ATTENTION.txt` notice in a synced folder, now show control characters as visible
  escapes (such as `\x1B`), like the rest of protondrive's output. Before, an error message containing them was
  printed as is. Found in the security review; not judged exploitable.
- **`upload` and sync no longer hang on a named pipe (FIFO), socket or device.** .NET shows these as ordinary
  files, so they were treated as files to upload, and reading a FIFO blocks forever: `upload` would hang, and
  `sync --watch` would stop syncing. Now the kernel is asked for the real file type. `upload` skips them (and refuses
  one given as the path to upload), the sync leaves them alone on both sides, and both check again just before
  reading a file.
- **`delete` no longer counts an item as done when Proton Drive gives no answer for it.** Such an item is now
  reported as failed, and with `--permanent` it is not deleted from the trash.
- **`sync remove` no longer fails for a folder that was never synced.** Removing a folder before its first sync
  stopped with "Could not find a part of the path" after it had already been removed from the settings.
- **`sync add` checks for overlapping folders again while saving.** Two `sync add` commands run at the same time could
  both add folders that overlap. It also no longer treats a folder whose name starts with `..` (such as `..data`) as
  outside its parent.

## [0.2.13] - 2026-11-29

### Added

- **`rename` gives a file or folder a new name.** `protondrive rename /Docs/old.txt new.txt` (also `ren`) renames
  the item in its folder. Like `move`, it never overwrites anything, and the next sync renames the local copy of a
  synced item too. Unlike `move`, a new name that matches an existing folder is refused instead of moving the item
  into that folder.

### Fixed

- **Restarting on a new version no longer logs a failure.** After an update, the watch service restarted on the new
  version as it should, but systemd logged `Failed with result 'exit-code'` with status 75: the stop that the
  restart sends could arrive before protondrive exited cleanly. The service now treats exit code 75 as a clean
  restart, and protondrive exits with 0 when systemd is already stopping it. The unit file changes with this
  release, and the next update reloads it on its own.

## [0.2.12] - 2026-11-29

### Added

- **.deb and .rpm packages.** Each release now also has `nsky-protondrive-client` packages for Debian, Ubuntu and
  derivatives (`.deb`) and for Fedora, openSUSE, RHEL and derivatives (`.rpm`), for x86-64 and ARM64. Open one with
  your software installer, or use `apt install ./…` or `dnf install ./…`. They install the same files as
  `install.sh --prefix /usr`, and are checked against `SHA256SUMS` like the archives.
- **`info` shows everything about a file or folder.** `protondrive info <path>...` (also `stat`) prints the size,
  modification, upload and creation times, the storage used by this and all versions, the SHA-1, thumbnails, extra
  metadata, the owner and sharing, who signed the name, keys and content (and whether the signatures verify), and
  the IDs. For a folder it counts the folders and files directly inside.

## [0.2.11] - 2026-11-29

### Fixed

- **No more stray "401 (Unauthorized)" warnings in watch mode.** When the access token expired and refreshing it
  failed once (a network blip, or the network not back yet after a resume), Proton's SDK retried with the expired
  token, and the pass failed with a bare 401. The session was fine, and the next pass a minute later worked. Now
  `sync --watch` retries such a pass after 5 seconds without a warning. If it fails again, the warning says why the
  token could not be refreshed, for example `the server answered 503 (Service Unavailable)`.
- **The log says when sync works again.** After a failed pass was reported with a warning, the next successful
  pass in `sync --watch` adds a line such as `… ⇄ /: signed in to Proton Drive again (the access token was
  refreshed); sync is working.`, so the log no longer ends on an error while everything works. If the same problem
  comes back later, it is reported again.

## [0.2.10] - 2026-11-27

### Added

- **A security review.** [SECURITY-REVIEW.md](SECURITY-REVIEW.md) shows, with references to the code, how your
  password, session and files are handled. The README links to it.

### Security

- **File names can no longer control the terminal.** A name on Proton Drive (for example one chosen by someone you
  share a folder with) could contain escape sequences that change the window title, move the cursor and rewrite
  earlier lines, such as the list of held deletions. On a terminal, control characters and invisible text-direction
  characters in names and messages are now shown as visible escapes (`\x1B`, `\u202E`). Output to pipes, files and
  the journal is unchanged.
- **`download` no longer writes through a link at its partial file.** The `.protondrive-part` file is now always
  created new. Before, a symbolic link placed at that name could make a download overwrite the file it pointed to,
  in a download folder that other users can write to. Sync downloads, which use random names in a private folder,
  get the same protection.
- **The HTTP debug trace hides storage tokens.** With `PROTONDRIVE_DEBUG_HTTP=2`, any header with "token" in its name
  is now shown as `<redacted>`, like `Authorization` already was. That includes `pm-storage-token` on block uploads and
  downloads.

## [0.2.9] - 2026-11-27

### Changed

- **Proton's libraries are now built straight from Proton's repositories.** The Drive SDK packages
  (`Proton.Drive.Sdk`, `Proton.Drive.Sdk.Account`) are Proton's C# release 0.33.1, and `Proton.Cryptography` 0.40.1
  is built from Proton's `dotnet-crypto`. Both are built by this repository's workflows instead of from forks. The
  code is the same as in 0.2.8; only the version numbers now match Proton's.

## [0.2.8] - 2026-11-27

### Changed

- **Stable release.** protondrive is no longer marked as a beta: the help text, README and release notes drop
  the word, and requests now identify the app as `…@<version>-stable` to Proton. The notice that it is unofficial,
  not affiliated with Proton AG and provided "as is", without warranty, stays.

### Added

- **The saved login can be encrypted.** `protondrive session encrypt` stores the session (tokens and key
  passphrases) encrypted with `systemd-creds`, tied to this computer and user, so a copied file is useless
  elsewhere. Background sync keeps working after logout and reboot. It is off by default because each command then
  starts about 1.5 seconds later; `session decrypt` turns it off again and `session status` shows which is on.
  `whoami` shows it too.

### Fixed

- **The session file is always written readable only by you.** A temporary file left over from an interrupted
  save could keep wider permissions and pass them on to the session file.

## [0.2.7] - 2026-11-26

### Added

- **`mkdir` command** to create folders on Proton Drive, like `mkdir`:
  - `-p` (`--parents`) also creates missing parent folders, and accepts folders that already exist;
  - a name taken by a file is reported, and the file is never replaced.

### Changed

- **The background sync restarts on a new version by itself.** After an install or upgrade, the watch service
  notices within a minute that its program was replaced, waits until no sync pass is running, checks that the new
  version starts, and has systemd restart it on that version. Nothing is interrupted, and there is nothing to do per
  user. (Services started by an older version need one `protondrive service enable` to pick this up.)
- **Easier-to-read help.** `protondrive help` groups the commands (account, files, sync, background sync), lists
  each command's options under it, shows aliases as "also: …", and puts the notice at the end.
- **Release notes on GitHub list the changes.** Each release now shows its section of this changelog, with a link to
  the full list of changes since the previous release.
- **`-q` / `--no-progress` work with every command.** `ls`, `mkdir`, `move` and `delete` used to reject them.

### Fixed

- **`move` and `upload` no longer say a name is blocked by an item in the trash.** A trashed item does not hold its
  name on Proton Drive, so the help text and the checks no longer mention it.
- **Local moves and renames are moved on Proton Drive.** Before, a file or folder moved or renamed in a synced folder
  was trashed on Proton Drive and uploaded again under the new path. Now sync moves it on the server, so nothing is
  uploaded again and its version history and shares stay with it:
  - a file is recognized by its size and modification time, when no other missing or new file has the same ones;
  - a folder is recognized when at least half of its files are found unchanged in one new folder; anything that
    differs inside is synced as usual;
  - anything not recognized is synced as before.

## [0.2.6] - 2026-11-26

### Added

- **`move` command** (also `mv`) to move or rename files and folders on Proton Drive, like `mv`:
  - several sources go into an existing folder and keep their names;
  - a single source can be given a new path or a new name;
  - nothing is ever overwritten: every path and target name is checked first (items in the trash count), and if
    anything is wrong, nothing is moved;
  - for items in synced folders, it says what the next sync will do with the local copy.
- **Colour-coded sync output.** On a terminal, `sync` and `sync --dry-run` color each line by what it means, so
  conflicts stand out:
  - real conflicts in bold yellow, starting with `CONFLICT`;
  - warnings and held deletions in yellow;
  - moves to a trash in red, and failures in bold red;
  - uploads and new remote folders in green;
  - downloads, new local folders and moves in cyan;
  - bookkeeping in dim text.

  The plan summary colors its counts the same way. After a sync, the summary line says how many conflicts there were.
  Colors are off when the output is not a terminal, when `NO_COLOR` is set, or with `TERM=dumb`.

### Changed

- **Quieter commands.** The beta and "provided as is" notice is now shown only in the help text
  (`protondrive help`). `login`, `sync add`, `version` and `sync --watch` no longer print it.
- **Social preview image:** the beta badge and the word "Unofficial" are gone; "Not affiliated with Proton AG"
  stays.
- **Clearer dry runs for files on both sides.** A dry run no longer lists every file present on both sides as
  "changed on both sides". It now tells them apart without reading file contents:
  - a different size is reported as a certain conflict, with both sizes;
  - a matching size is reported as "compared by checksum when syncing";
  - with no checksum on the server, a matching size and modification time is reported as identical.

  This matters most on a first sync of a folder that already holds a copy of the files.

## [0.2.5] - 2026-11-26

### Added

- **Live status line.** Every command shows what it is doing during long steps:
  - the step, with a counter, the elapsed time and the item being worked on, e.g.
    `⠹ Listing the remote folder on Proton Drive: 48,210 items (3:12) · Photos/2019`;
  - steps covered: sync (checking for changes, listing the remote folder, scanning the local folder, comparing), and
    `download`, `upload`, `delete` and `ls`;
  - it appears only for steps that take longer than a moment, and gives way to the transfer display;
  - `--no-progress` or `-q` turns it off.
- **Progress lines in logs.** When the output is not a terminal (scripts, the systemd journal), a step that runs longer
  than 30 seconds prints a line every 30 seconds, e.g. `Still listing the remote folder on Proton Drive: …`.

### Changed

- **Faster full listing of a remote folder tree**, used by a first sync and by `download`:
  - the tree is listed one folder level at a time;
  - the contents of up to 8 folders are fetched at once;
  - the details of a whole level are fetched together, up to 50 items per request instead of one request per
    folder.

  On a test tree, the number of detail requests dropped from 42 to 6.
- **Faster folder creation** in `upload` and when a sync creates remote folders: folders are created one level at a
  time, with up to 8 created at once, about four times faster in testing.

[0.4.7]: https://github.com/NSky/protondrive-client/compare/v0.4.6...v0.4.7
[0.4.6]: https://github.com/NSky/protondrive-client/compare/v0.4.5...v0.4.6
[0.4.5]: https://github.com/NSky/protondrive-client/compare/v0.4.4...v0.4.5
[0.4.0]: https://github.com/NSky/protondrive-client/compare/v0.3.0...v0.4.0
[0.2.13]: https://github.com/NSky/protondrive-client/compare/v0.2.12...v0.2.13
[0.2.12]: https://github.com/NSky/protondrive-client/compare/v0.2.11...v0.2.12
[0.2.7]: https://github.com/NSky/protondrive-client/compare/v0.2.6...HEAD
[0.2.6]: https://github.com/NSky/protondrive-client/compare/v0.2.5...v0.2.6
[0.2.5]: https://github.com/NSky/protondrive-client/compare/v0.2.4...v0.2.5
