<p align="center">
  <img src="docs/images/social-preview.png" width="800"
       alt="protondrive: command-line client for Proton Drive, with two-way folder sync">
</p>

# protondrive-client

Unofficial command-line client for Proton Drive, written in C# on top of the
[Proton Drive SDK](https://github.com/ProtonDriveApps/sdk), with bidirectional synchronization of local
folders.

> [!NOTE]
> This is unofficial, third-party software. It is not affiliated with, endorsed by or
> supported by Proton AG; "Proton" and "Proton Drive" are trademarks of Proton AG. It is provided "as is",
> without warranty of any kind, and the authors accept no responsibility or liability for any loss of data,
> damage to your account or other harm resulting from its use. The sync feature changes and deletes files on
> both sides: keep independent backups of anything important. See [Disclaimer](#disclaimer).

## What it is, and what it isn't

- **Not an rclone wrapper, and not a reverse-engineered client.** It does not re-implement Proton's API or
  encryption.
- **Built on Proton's own open-source libraries:** the [Proton Drive SDK](https://github.com/ProtonDriveApps/sdk)
  and Proton's [cryptography library](https://github.com/ProtonDriveApps/dotnet-crypto). Login, keys,
  encryption and API calls all go through Proton's code; this project adds the command line and the sync
  engine. Proton does not publish these libraries on nuget.org, so this repository builds the packages from Proton's
  repositories, unchanged (see [Proton packages](#proton-packages)).
- **Your password stays with Proton's code.** It is never stored, logged or accepted on the command line, and
  the login itself is Proton's (SRP: the password is not sent to the server). The
  [security review](SECURITY-REVIEW.md) shows, with references to the code, how your password, session and files
  are handled.
- **Sync follows the Drive events feed.** After the first sync, it asks Drive what changed since the last pass
  instead of walking the whole remote folder tree each time. That keeps it fast, and light on the API, with
  large folders. See [Finding changes](#sync).

## Compared with Proton's official CLI

Since June 2026, Proton has its own [Proton Drive CLI](https://proton.me/support/drive-cli) (`proton-drive`). If
it does what you need, prefer it: it is Proton's, and Proton supports it. This client is for what it does not
do, mainly two-way folder sync on Linux. As Proton's
[announcement](https://proton.me/blog/proton-drive-cli) puts it, only Proton's apps "include a full synchronization
engine". Details of the official CLI are from Proton's pages as of November 2026; it is at version 0.x and changing.

| | Proton Drive CLI (official) | protondrive (this project) |
| --- | --- | --- |
| Made by | Proton AG, supported by Proton | An independent developer, not affiliated with Proton |
| Built on | Proton Drive SDK (TypeScript, packaged with Bun) | Proton Drive SDK (C#, .NET) |
| Platforms | Windows, macOS, Linux | Linux only (x86-64, ARM64) |
| Install | One executable from [proton.me](https://proton.me/drive/download) | `.deb`, `.rpm`, AUR, or an archive (see [Install](#install)) |
| Sign-in | In the browser, also from another device | In the terminal: password, 2FA code, mailbox password. No CAPTCHA yet |
| Saved login | The system keychain (libsecret on Linux) | A file in `~/.config/protondrive`, optionally encrypted with `systemd-creds` |
| Files | List, upload, download, trash | `ls`, `info`, `upload`, `download`, `mkdir`, `move`, `rename`, `delete` (to the trash or permanently) |
| Uploading over an existing name | Chosen per upload (`--conflict-strategy`, such as `skip`) | Never: nothing is uploaded if any name is taken |
| Sharing, invitations, public links | Yes | No |
| Two-way folder sync | No: it runs only when you run a command | Yes: once, or continuously as a per-user systemd service |
| Output for scripts | `--json` | Plain text and exit codes |
| AI assistants (MCP) | Not offered | `protondrive mcp` (see [AI assistants (MCP)](#ai-assistants-mcp)) |
| Business plans | Included in Proton for Business | No business-specific features |

## Status

| Feature | State |
| --- | --- |
| Login (SRP password, TOTP 2FA, two-password accounts) | ✅ |
| Session persistence and resume (token refresh saved automatically) | ✅ |
| Logout | ✅ |
| Human verification (CAPTCHA) | ❌ not supported yet |
| List a folder (`ls`) | ✅ |
| Download a file or folder (`download`) | ✅ |
| Upload a file or folder (`upload`), never overwriting | ✅ |
| Delete files or folders (`delete`): to the trash, or permanently | ✅ |
| Create folders (`mkdir`) | ✅ |
| Move or rename files and folders (`move`, `rename`), never overwriting | ✅ |
| Bidirectional sync of local folders (`sync`), once or continuously (`--watch`) | ✅ |
| MCP server for AI assistants (`mcp`), over stdio only | ✅ |

## Install

protondrive is installed system-wide, so every user on the machine can use it. Each user then signs in and
chooses folders on their own: logins, settings and sync state stay in each user's home folder.

The release archives are self-contained: no .NET runtime or other packages are needed. They work on
x86-64 and ARM64 Linux distributions with glibc 2.34 or newer (Ubuntu 22.04+, Debian 12+, Fedora 35+,
RHEL/Rocky/Alma 9+, openSUSE Leap 15.6+/Tumbleweed, Arch, and others). Alpine and other musl-based distributions
are not supported.

**On Debian, Ubuntu, Linux Mint and other .deb distributions**, download
`nsky-protondrive-client_<version>-1_amd64.deb` (or `_arm64.deb`) from the
[releases page](https://github.com/NSky/protondrive-client/releases) and open it with your software installer, or:

```bash
sudo apt install ./nsky-protondrive-client_0.2.12-1_amd64.deb
```

**On Fedora, openSUSE, RHEL and other .rpm distributions**, download
`nsky-protondrive-client-<version>-1.x86_64.rpm` (or `.aarch64.rpm`) and open it, or:

```bash
sudo dnf install ./nsky-protondrive-client-0.2.12-1.x86_64.rpm     # openSUSE: sudo zypper install ./...
```

The packages install into `/usr` (the table below, with `/usr` in place of `/usr/local`) and are removed with
`sudo apt remove nsky-protondrive-client` or `sudo dnf remove nsky-protondrive-client`. They are not in a package
repository yet, so updates are not automatic: install the next release's package the same way.

**On Arch Linux**, from the AUR: `yay -S nsky-protondrive-client-bin` (or any AUR helper, or `makepkg -si`).

**From a release** (download `protondrive-<version>-linux-x64.tar.gz` or `-linux-arm64.tar.gz` from the
[releases page](https://github.com/NSky/protondrive-client/releases), and check it against `SHA256SUMS`):

```bash
tar -xzf protondrive-0.2.0-linux-x64.tar.gz
sudo protondrive-0.2.0-linux-x64/install.sh            # into /usr/local; --prefix /usr is also possible
```

**From source** (needs the build prerequisites below):

```bash
make                  # as your user
sudo make install     # PREFIX=/usr/local by default; DESTDIR is supported for packaging
```

What goes where (with the default prefix `/usr/local`):

| What | Where |
| --- | --- |
| The program and its two native libraries | `/usr/local/lib/protondrive/` |
| The `protondrive` command (symlink) | `/usr/local/bin/protondrive` |
| systemd user units | `/usr/local/lib/systemd/user/` |
| README and license | `/usr/local/share/doc/protondrive/`, `/usr/local/share/licenses/protondrive/` |
| Login message about sync problems | `/etc/profile.d/protondrive.sh` (`SYSCONFDIR`, `--sysconfdir`) |

To remove it: `sudo ./install.sh --uninstall` from the release folder, or `sudo make uninstall`. Users' settings and
sync state in their home folders are left in place. Users who enabled background sync should first run
`protondrive service disable`.

### Background sync for each user

Each user who wants their folders kept in sync without a terminal open runs, as themselves (not with sudo):

```bash
protondrive login
protondrive sync add ~/Proton /Backup/Laptop
protondrive service enable            # continuous sync; or: protondrive service enable --timer (every 15 min)
protondrive service status
```

`service enable` enables a systemd **user** service, so each user runs their own instance under their own
account, independently of other users. It also enables *linger* for the user (`loginctl enable-linger`), so
the service starts at boot and keeps running after the user logs out. If the system does not allow users to do that,
`service enable` prints the command an administrator can run (`sudo loginctl enable-linger <user>`).

`protondrive service disable` stops it. Logs: `journalctl --user -u protondrive-sync-watch`.

**Updating.** Install the new version the same way (`sudo ./install.sh`, `sudo make install` or the package
manager); there is nothing to do per user. A running watch service notices the new program within a minute and
restarts on it, but only once no sync pass is running, so an upload or download in progress is never cut off. The
timer mode starts the new version at its next pass anyway. A `sync --watch` started in a terminal only prints that a
new version was installed. Services started by a version older than 0.2.7 do not do this yet: restart them once with
`protondrive service enable`.

## Building from source

### Prerequisites

- .NET SDK 10

### Proton packages

The Proton packages are not published on nuget.org. They come from the GitHub Packages feed
`https://nuget.pkg.github.com/NSky/index.json`, where GitHub Actions workflows publish them:

| Package | Built from | By |
| --- | --- | --- |
| `Proton.Sdk`, `Proton.Drive.Sdk`, `Proton.Drive.Sdk.Account` | [ProtonDriveApps/sdk](https://github.com/ProtonDriveApps/sdk) release tags, unchanged | `.github/workflows/proton-drive-sdk.yml` in this repository |
| `Proton.Cryptography` (linux-x64, linux-arm64) | [ProtonDriveApps/dotnet-crypto](https://github.com/ProtonDriveApps/dotnet-crypto), unchanged | `.github/workflows/proton-cryptography.yml` in this repository |

**`Proton.Cryptography`** is built here straight from Proton's repository. Every Monday the workflow checks whether
Proton's `main` branch has commits that the latest published package was not built from. If it has, it builds the
native library for each runtime, runs Proton's tests, and publishes the next patch version (0.40.1, then 0.40.2, …).
Proton's repository has no version numbers of its own, so these are this feed's. Each package's release notes name
the exact upstream commit, which is how the next check knows what was built. It can also be run by hand from the
Actions tab, for any upstream branch, tag or commit, with a chosen version, and with or without publishing. A new
package version is not used until the version in `ProtonDrive.Core.csproj` is raised. Publishing needs this
repository to have the **Write** role on the package (package settings, **Manage Actions access**). GitHub turns
off scheduled workflows in a repository with no activity for 60 days; re-enable it on the Actions tab if that happens.

**The SDK packages** are built here from Proton's C# releases. Every Monday, after the `Proton.Cryptography` check,
the workflow looks for Proton's latest `cs/vX.Y.Z` tag and, if that version is not on the feed yet, builds the three
packages with Proton's version number (so `cs/v0.33.1` becomes 0.33.1). The sources are unchanged; only the build
setup differs: `nuget.config` is replaced so that `Proton.Cryptography` comes from this feed, and Proton's NuGet lock
files are not used, because they pin Proton's own build of `Proton.Cryptography`. The SDK is built with the Rust
crypto backend, like Proton's own packages. The check stops with an error if the feed does not have the
`Proton.Cryptography` version that release needs (`RustCryptoVersion` in Proton's `config/cs/Packages.props`); build
it first with the `Proton.Cryptography` workflow and that version. Run by hand, the workflow builds any upstream ref;
one that is not a release tag needs an explicit version. Publishing needs the **Write** role on each of the three
packages, as above.

Both workflows share `.github/scripts/proton-package.sh`: it reads the feed, packs with the upstream repository and
commit recorded, checks the packages and pushes them.

Their versions are set in `src/ProtonDrive.Core/ProtonDrive.Core.csproj`, like any other package version (`Proton.Sdk`
comes with `Proton.Drive.Sdk`). Keep `Proton.Drive.Sdk` and `Proton.Drive.Sdk.Account` at the same version.

`nuget.config` sends every `Proton.*` package to that feed and everything else to nuget.org.

GitHub Packages requires authentication even for public packages. Create a classic personal access token
with the `read:packages` scope and export it before restoring:

```bash
export NUGET_GITHUB_USER=<your GitHub username>
export NUGET_GITHUB_TOKEN=<token>
```

### Build and run

```bash
dotnet build
dotnet run --project src/ProtonDrive.Cli -- login
dotnet run --project src/ProtonDrive.Cli -- whoami
```

The development build is `src/ProtonDrive.Cli/bin/Debug/net10.0/protondrive`.

| Make target | What it does |
| --- | --- |
| `make` | Self-contained release build for this machine's architecture into `artifacts/protondrive-<version>-<rid>/` (`RID=linux-arm64` to choose) |
| `sudo make install` / `sudo make uninstall` | Install or remove it system-wide (`PREFIX`, `DESTDIR`) |
| `make dist` | Also pack the release archive `artifacts/protondrive-<version>-<rid>.tar.gz` |
| `make packages` | After `make`, build the `.deb` and `.rpm` into `artifacts/` with [nfpm](https://nfpm.goreleaser.com) (`packaging/nfpm/nfpm.yaml`; `packaging/nfpm/install-nfpm.sh <dir>` fetches the pinned version, then pass `NFPM=<dir>/nfpm`) |
| `make test` | Run the unit tests (sync planner, session refresh) |

### Releases

Pushing a tag `v<version>` (matching `<Version>` in `Directory.Build.props`) runs
`.github/workflows/release.yml`. It builds and tests x86-64 and ARM64 archives on Ubuntu 22.04, smoke-tests the
installer, builds the `.deb` and `.rpm` and smoke-tests them (the `.deb` on the runner, the `.rpm` in a Fedora
container), and publishes them all with `SHA256SUMS` as a GitHub release (not marked as a pre-release). For the workflow to read the `Proton.*`
packages, each of the four packages must grant this repository read access (package settings, **Manage Actions
access**).

The release notes are the version's section of `CHANGELOG.md`, followed by a link to the full list of changes since
the previous version and the notice that it is unofficial and provided as is; `packaging/release-notes.sh <version>` prints them. Before tagging, change
the version's heading from `Unreleased` to the release date (`## [0.2.7] - 2026-11-27`): the workflow refuses a tag
whose section is missing or still marked `Unreleased`, before building anything.

After publishing the release, the workflow updates the AUR package
[`nsky-protondrive-client-bin`](https://aur.archlinux.org/packages/nsky-protondrive-client-bin) with
`packaging/aur/update-aur.sh`. In an Arch Linux container, the script sets the new `pkgver`, computes the
checksums from the archives it just built, regenerates `.SRCINFO`, test-builds and runs the package, and pushes.
The package's install script (the messages pacman shows after installing and before removing) is kept here as
`packaging/aur/nsky-protondrive-client-bin.install` and copied into the AUR package each time. If only that file
changed for a version already on the AUR, the script raises `pkgrel` so users get it.
This needs:

- the repository secret `AUR_SSH_PRIVATE_KEY`: the private half of an SSH key whose public half is added to the
  AUR account that maintains the package (AUR **My Account**, **SSH Public Key**);
- optionally, the repository variables `AUR_GIT_NAME` and `AUR_GIT_EMAIL` for the author of the AUR commit
  (by default the GitHub owner name and its noreply address).

To check an update by hand without pushing (on Arch), run
`packaging/aur/update-aur.sh <version> <folder with both archives>`.

### Projects

All namespaces start with `NSkyLabs.ProtonDrive`.

| Project | Contents |
| --- | --- |
| `src/ProtonDrive.Core` | Library: login and session, Drive navigation, the file operations (list, move, delete, upload, download, ...). No console output |
| `src/ProtonDrive.Sync` | Library: the sync engine (state database, local and remote scanning, planner, executor, watch mode) and the synced folders. No console output |
| `src/ProtonDrive.Cli` | The `protondrive` command and its MCP server: argument parsing, prompts, progress and messages, on top of the two libraries |
| `tests/ProtonDrive.Tests` | Unit tests of the libraries |
| `tests/ProtonDrive.Cli.Tests` | Unit tests of the command: messages, exit codes, prompts, the MCP tools |

## Commands

| Command | Description |
| --- | --- |
| `login [-u <name>]` | Sign in; password, 2FA code and mailbox password are prompted |
| `whoami` | Show the signed-in account and check that the keys unlock |
| `logout` | End the session on the server and delete the local session |
| `session status`, `session encrypt`, `session decrypt` | Show how the saved login is stored; encrypt it with systemd-creds, or store it as a plain file again |
| `ls [path]` | List one level of a folder in My files (default: the root) |
| `info <remote-path>...` | Show everything Proton Drive knows about a file or folder (also: `stat`) |
| `download <remote-path> <local-folder> [--no-progress]` | Download a file or a folder |
| `upload <local-path> [remote-folder] [--no-progress]` | Upload a file or a folder |
| `mkdir <remote-path>... [-p]` | Create folders; `-p` also creates missing parent folders |
| `move <source>... <destination>` | Move files or folders into a folder, or move or rename one item |
| `rename <remote-path> <new-name>` | Rename a file or folder, keeping it in its folder (also: `ren`) |
| `delete <remote-path>... [-r] [--permanent] [-y]` | Move files or folders to the Proton Drive trash, or delete them permanently |
| `sync add <local-folder> <remote-folder>` | Keep a local folder and a remote folder in sync |
| `sync remove <local-folder\|id>` | Stop syncing a folder; no files are changed |
| `sync list`, `sync status` | Show synced folders, their last sync and whether a sync is running |
| `sync [<local-folder\|id>] [--watch] [--dry-run] [--force] [--no-progress]` | Sync all folders (or one) once, or continuously |
| `mcp [--read-only] [--root <path>] [--local-dir <folder>] [--no-content] [--max-read <size>]` | Let an AI assistant use Proton Drive through the Model Context Protocol (see [AI assistants (MCP)](#ai-assistants-mcp)) |
| `service enable [--timer]`, `service disable`, `service status` | Sync in the background as your own systemd user service, also after logging out |

Remote paths are relative to My files: `Docs/2024` and `/Docs/2024` are the same.

**What it is doing right now.** Every command shows its current step while it works, so a long, silent step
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

`info` shows one block per path:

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

`download`:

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
- Exit code 1 if any file failed, 130 if cancelled with Ctrl+C.

`upload`:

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

`mkdir`, like `mkdir`:

- Creates each folder: `protondrive mkdir /Projects/2026 /Archive`.
- The parent folder must exist, and the folder must not, unless `--parents` (`-p`) is given: then missing parent
  folders are created too, and a folder that already exists is fine (`protondrive mkdir -p /Projects/2026/Q1`).
- A name taken by a file is reported, and the file is not replaced. Items in the trash do not block a name.
- Exit code 1 if any folder could not be created.

`move` (also `mv`), like `mv`:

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

`rename` (also `ren`) gives one file or folder a new name in the same folder:
`protondrive rename /Docs/old.txt new.txt`.

- `<new-name>` is a name, not a path: it cannot contain `/`. To move an item elsewhere, use `move`.
- It never moves the item: if a folder called `<new-name>` exists next to it, the rename is refused, where
  `move /Docs/old.txt /Docs/<name>` would move the item into that folder.
- **Nothing is overwritten**: if the name is taken, nothing is renamed. Names are case-sensitive, so `a.txt` can
  become `A.txt`.
- An item in a synced folder keeps its sync state, and the next sync renames the local copy too. Renaming the
  synced folder itself keeps it synced.
- Exit code 1 if the item could not be renamed, 2 if the new name is not valid.

`delete` (also `rm`):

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

## AI assistants (MCP)

`protondrive mcp` is a [Model Context Protocol](https://modelcontextprotocol.io) server. AI clients such as Claude
Code, Claude Desktop or Cursor start it themselves and talk to it over stdin and stdout. It **never listens on the
network**, so nothing else on this computer, and no web page, can reach it. It uses the login from `protondrive
login`, and runs safely alongside the sync service.

**What leaves this computer.** Files are decrypted here, but whatever a tool returns goes to the AI client, and with
a model in the cloud, to its provider: folder listings and file names, and with `read_text_file`, file contents. To
keep contents away from the model, use `--no-content`. The model can still use `upload` and `download`, which copy
files between Proton Drive and `--local-dir` without returning what is in them. Only a model running on this
computer keeps everything local.

| Tool | Does | Offered |
| --- | --- | --- |
| `list_folder` | List one level of a folder | always |
| `get_info` | Everything about files or folders, like `info` | always |
| `read_text_file` | Return a UTF-8 text file's contents, up to `--max-read` (default 1 MB) | without `--no-content` |
| `download` | Download a file or folder into `--local-dir` | with `--local-dir` |
| `upload` | Upload from `--local-dir` into a folder | with `--local-dir`, without `--read-only` |
| `create_folder`, `move`, `rename` | Like `mkdir`, `move`, `rename` | without `--read-only` |
| `trash` | Move items to the Proton Drive trash (folders need `recursive`) | without `--read-only` |

- Each tool uses the same library code as the matching command, with the same rules: **nothing is overwritten**, and
  moves in synced folders say what the next sync does. **Nothing can be deleted permanently**: there is no tool for it.
- `--read-only` offers no tool that changes Proton Drive (`download` still writes into `--local-dir`).
- `--root <path>` limits the server to one folder, which tools see as `/`. Paths cannot leave it (`..` stops at it),
  and the folder itself cannot be moved, renamed or trashed.
- `--local-dir <folder>` is the only local folder `upload` and `download` may use; without it, the server cannot read
  or write local files at all. Symbolic links that lead out of the folder are refused.
- Tools that change something run one at a time; tools that only read can run side by side. `trash` is marked
  destructive, and the read tools read-only, so clients can ask you
  before running the others.
- The model is told to treat file names and contents as data, not instructions. A document can still contain text
  written to mislead it, so prefer `--root`, `--read-only` and `--no-content` where they fit.

The server is called **Proton Drive** in the clients' settings.

Claude Code, for all your projects (without `--scope user`, it is only available in the folder you run this in):

```bash
claude mcp add --scope user ProtonDrive -- protondrive mcp --local-dir ~/ProtonDrive-AI
```

Claude Code allows only letters, digits, `-` and `_` in server names (no spaces), so there it is `ProtonDrive`.
Its tools show up as `mcp__ProtonDrive__list_folder` and so on. Check it with `claude mcp get ProtonDrive`; the server
is loaded when a session starts.

Claude Desktop, Cursor and most other clients (`claude_desktop_config.json`, `.cursor/mcp.json`, ...):

```json
{
  "mcpServers": {
    "Proton Drive": {
      "command": "protondrive",
      "args": ["mcp", "--root", "/Shared with AI", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

If the session ends, the tools say so; run `protondrive login`, then restart the server from the client. Messages
the server logs go to stderr, which clients keep as its log.

## Sync

```bash
protondrive sync add ~/Proton /Backup/Laptop   # creates either folder if missing
protondrive sync --dry-run                     # show what the first sync would do
protondrive sync                               # one pass over all synced folders
protondrive sync --watch                       # keep syncing until stopped
```

**How it decides.** Each synced folder has a state database recording, for every item, what both sides agreed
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

**Reading the output.** On a terminal, `sync` and `sync --dry-run` color each line by what it means, so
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

**Nothing is deleted permanently.** Remote deletions go to the Proton Drive trash; local ones to
`<synced folder>/.protondrive/trash/<date>/`. A local file is replaced by a download only if it is still
unchanged since the scan; if it changed meanwhile, it is left alone and synced on the next pass.

**Safety checks.** Proton Drive is the reference copy: the local folder follows it, but local accidents must not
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

**When something needs your attention.** Held deletions, a paused folder, a missing folder, an ended session,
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

**Finding changes.** Remote changes come from the Drive events feed: the first pass lists the whole remote
folder, later passes fetch only the events since the last one. The full listing (also used by `download`) goes
one folder level at a time: the contents of up to 8 folders are listed at once, and the details of a whole level
are fetched together, up to 50 items per request. New remote folders are likewise created a level at a time, up
to 8 at once. Local changes are found by a scan of names,
sizes and modification times (no file content is read). With `--watch`, file system events trigger a pass a few
seconds after changes settle, the events feed is polled every 30 seconds, and a full scan runs every 15 minutes.
A pass that fails is retried a minute later, with a warning. A pass that fails with "401 (Unauthorized)" is first
retried after 5 seconds without one: that is usually a single failed refresh of the access token (a network blip,
or the network not back yet after a resume), and the next try refreshes again. If it fails again, the warning says
why the refresh failed, when that is known. Once a pass succeeds after a warning, a line says so (for a 401:
"signed in to Proton Drive again"), so the log does not end on an error while sync works.

**Running it automatically.** `protondrive service enable` runs the sync as your own systemd user service (see
[Background sync for each user](#background-sync-for-each-user)). The installed units are:

- `protondrive-sync-watch.service`: runs `sync --watch` continuously (the default).
- `protondrive-sync.service` + `protondrive-sync.timer`: one pass every 15 minutes (`--timer`).

Two passes on the same folder never overlap (a lock per folder), so a sync started by hand or from cron while the
service runs is safe. If the Proton session ends, the watch service exits with code 3 and stays stopped; run
`protondrive login`, then `protondrive service enable` again.
When a new version is installed, the watch service restarts on it once no pass is running (if the restart cannot be
requested, it exits with code 75, which the unit treats as a clean exit, and systemd starts it again).

**Not synced:** symbolic links, special files (named pipes, sockets, devices: left alone on both sides), names that are not valid on this system, Proton Docs and Sheets
(they have no file content), and editor lock and swap files (`.~lock.*#`, `~$*`, `.*.swp`), `.DS_Store`,
`Thumbs.db`, `desktop.ini`. A folder that cannot be read is left unchanged on both sides.

**Known limitations:**

- A local move is recognized from file sizes and times, not from an ID (see above). A move that is not
  recognized is uploaded again at the new place and trashed at the old one.
- Two folders on the same computer cannot be synced to overlapping remote folders.
- Names are compared case-sensitively, as on Linux.

## Where data is stored

| What | Where |
| --- | --- |
| Session: tokens and the key passphrases derived from your password (`0600`) | `~/.config/protondrive/session.json`, or `session.cred` when encrypted |
| Synced folder pairs | `~/.config/protondrive/sync.json` |
| Sync state databases and locks | `~/.local/state/protondrive/sync/` (`$XDG_STATE_HOME`) |
| Downloads in progress, local trash | `<synced folder>/.protondrive/` |

Your password itself is never stored. The session file, however, is as good as a login: its tokens give access
to the account, and the key passphrases decrypt your files. Keep `~/.config/protondrive` out of backups and dotfile
repositories, and if the file is ever copied or shared, run `protondrive logout` (which ends the session on the
server) and log in again.

**Encrypting the session.** `protondrive session encrypt` encrypts it with `systemd-creds` (systemd 256 or newer),
using a key held by the system, and by the TPM when the computer has one, and bound to your user. A copy of
`session.cred` cannot be decrypted on another computer or by another user. Background sync keeps working, also
after logging out and after a reboot, because no desktop keyring is involved. Decrypting takes about 1.5 seconds,
so with encryption on every command starts that much later (the watch service only at startup). Logging out and in
again keeps it encrypted. `protondrive session decrypt` turns it off, and `protondrive session status` shows which
it is.

This protects copies of the file, not your running account: programs running as you can still ask systemd to
decrypt it, as they could read the plain file. If the key changes (a new TPM or motherboard, a reinstalled system),
the session cannot be decrypted any more: `protondrive logout` still removes it, then log in again.

Several processes can use the session at once, for example the sync service and a command run by hand. Proton
refresh tokens can only be used once, so token refreshes are coordinated through a lock file
(`session.lock`): a process that finds the tokens already refreshed by another one uses those instead of
refreshing again.

## Application identification

Requests carry `x-pm-appversion: external-drive-nsky_protondrive@<version>-stable`, as required by
Proton's [third-party usage guidelines](https://github.com/ProtonDriveApps/sdk#usage-guidelines-for-personal-projects).

## Disclaimer

- It is an **unofficial, third-party client**. It is not affiliated with, endorsed by, sponsored by or supported
  by Proton AG. "Proton" and "Proton Drive" are trademarks of Proton AG and are used here only to describe what
  the software works with. Do not contact Proton support about problems with it.
- It is provided **"as is", without warranty of any kind**, express or implied, as stated in the
  [MIT License](LICENSE). In no event shall the authors or copyright holders be liable for any claim, damages or
  other liability, including **loss or corruption of data** and problems with your Proton account, arising from
  its use.
- `sync`, `upload` and `download` create, change, move and delete files on your computer and in your Proton
  Drive. Try them on unimportant folders first, use `sync --dry-run` to preview, and **keep independent backups**.
- You are responsible for using it in line with Proton's terms of service and its
  [guidelines for third-party clients](https://github.com/ProtonDriveApps/sdk#usage-guidelines-for-personal-projects).

