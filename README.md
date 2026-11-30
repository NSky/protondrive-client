<p align="center">
  <img src="docs/images/social-preview.png" width="800"
       alt="protondrive: command-line client for Proton Drive, with two-way folder sync and an MCP server for AI assistants">
</p>

# protondrive-client

Command-line client (CLI) for Proton Drive, written in C# on top of the
[Proton Drive SDK](https://github.com/ProtonDriveApps/sdk), with bidirectional synchronization of local
folders.

> [!NOTE]
> This is unofficial, third-party software. It is not affiliated with, endorsed by or
> supported by Proton AG; "Proton" and "Proton Drive" are trademarks of Proton AG. It is provided "as is",
> without warranty of any kind, and the authors accept no responsibility or liability for any loss of data,
> damage to your account or other harm resulting from its use. The sync feature changes and deletes files on
> both sides: keep independent backups of anything important. See [Disclaimer](#disclaimer).

## Contents

- [What it is, and what it isn't](#what-it-is-and-what-it-isnt)
- [Features](#features)
- [Install](#install)
  - [Background sync for each user](#background-sync-for-each-user)
- [Building from source](#building-from-source)
- [Commands](#commands)
- [AI assistants (MCP)](#ai-assistants-mcp)
- [Sync](#sync)
  - [Running it in the background](#running-it-in-the-background)
- [Where data is stored](#where-data-is-stored)
- [Application identification](#application-identification)
- [Disclaimer](#disclaimer)

## What it is, and what it isn't

- **Not an rclone wrapper, and not a reverse-engineered client.** It does not re-implement Proton's API or
  encryption.
- **Built on Proton's own open-source libraries:** the [Proton Drive SDK](https://github.com/ProtonDriveApps/sdk)
  and Proton's [cryptography library](https://github.com/ProtonDriveApps/dotnet-crypto). Login, keys,
  encryption and API calls all go through Proton's code; this project adds the command line and the sync
  engine.
- **Your password stays with Proton's code.** It is never stored, logged or accepted on the command line, and
  the login itself is Proton's (SRP: the password is not sent to the server). The
  [security review](docs/SECURITY-REVIEW.md) shows, with references to the code, how your password, session and files
  are handled.
- **Sync follows the Drive events feed.** After the first sync, it asks Drive what changed since the last pass
  instead of walking the whole remote folder tree each time. That keeps it fast, and light on the API, with
  large folders. See [Finding changes](docs/SYNC.md#finding-changes).

## Features

Proton's own [Proton Drive CLI](https://proton.me/support/drive-cli) (June 2026) runs only when you run a command:
as its [announcement](https://proton.me/blog/proton-drive-cli) says it does not include a full
synchronization engine. protondrive brings that sync to the Linux terminal.

| | Proton Drive CLI (official) | protondrive |
| --- | :---: | :---: |
| **Basic file operations** | ✅ | ✅ |
| **Two-way folder sync** | ❌ | ✅ |
| **Background sync** | ❌ | ✅ |
| **AI assistants** (MCP server) | ❌ | ✅ |
| **Linux packages** (`.deb`, `.rpm`, AUR) | ❌ | ✅ |
| **Saved login encrypted** | ✅ | ✅ |
| **Windows and macOS** | ✅ | ❌ |
| **Made and supported by Proton** | ✅ | ❌ |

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
| README, command and sync reference, license | `/usr/local/share/doc/protondrive/`, `/usr/local/share/licenses/protondrive/` |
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

See [BUILDING.md](docs/BUILDING.md): prerequisites, the Proton packages, build and install, releases, and the projects.

## Commands

| Command | Also | What it does |
| --- | --- | --- |
| `login`, `logout` | | Sign in (password, 2FA code and mailbox password are asked for), or end the session |
| `whoami` | `status` | Show the signed-in account |
| `session status\|encrypt\|decrypt` | | Show how the saved login is stored, or encrypt it with `systemd-creds` |
| `ls [path]` | `list` | List a folder in My files |
| `info <path>...` | `stat` | Show everything Proton Drive knows about a file or folder |
| `download <path> <local-folder>` | `get` | Download a file or folder |
| `upload <local-path> [folder]` | `put` | Upload a file or folder, never overwriting |
| `mkdir [-p] <path>...` | | Create folders |
| `move <source>... <destination>` | `mv` | Move or rename, never overwriting |
| `rename <path> <new-name>` | `ren` | Rename in the same folder |
| `delete [-r] [--permanent] <path>...` | `rm` | Move to the Proton Drive trash, or delete permanently |
| `sync add\|remove\|list\|status` | | Choose which folders to sync (see [Sync](#sync)) |
| `sync [--watch]` | | Sync once, or continuously |
| `service enable\|disable\|status` | | Sync in the background as your own systemd service |
| `mcp` | | Let an AI assistant use Proton Drive (see [AI assistants MCP](#ai-assistants-mcp)) |
| `version`, `help` | | Show the version, or the help |

Remote paths are relative to My files: `Docs/2024` and `/Docs/2024` are the same. Every option, the progress display
and each command's rules (what is checked first, exit codes) are in [COMMANDS.md](docs/COMMANDS.md).

## AI assistants (MCP)

`protondrive mcp` is a [Model Context Protocol](https://modelcontextprotocol.io) server. AI clients such as Claude
Code, Claude Desktop or Cursor start it themselves and talk to it over stdin and stdout. It **never listens on the
network**, so nothing else on your computer, and no web page, can reach it. It uses the login from `protondrive
login`, and runs safely alongside the sync service.

**What leaves your computer.** Files are decrypted here, but whatever a tool returns goes to the AI client, and with
a model in the cloud, to its provider: folder listings and file names, and with `read_text_file`, file contents. To
keep contents away from the model, use `--no-content`. The model can still use `upload` and `download`, which copy
files between Proton Drive and `--local-dir` without returning what is in them. Only a model running on your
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

### Running it in the background

`protondrive service enable` runs the sync as your own systemd user service, also after you log out (see
[Background sync for each user](#background-sync-for-each-user)). The installed units are:

- `protondrive-sync-watch.service`: runs `sync --watch` continuously (the default).
- `protondrive-sync.service` + `protondrive-sync.timer`: one pass every 15 minutes (`--timer`).

Two passes on the same folder never overlap (a lock per folder), so a sync started by hand or from cron while the
service runs is safe. If the Proton session ends, the watch service exits with code 3 and stays stopped; run
`protondrive login`, then `protondrive service enable` again. When a new version is installed, the watch service
restarts on it once no pass is running (if the restart cannot be requested, it exits with code 75, which the unit
treats as a clean exit, and systemd starts it again).

### How sync works

[SYNC.md](docs/SYNC.md) explains how sync decides what to do, what it never does (nothing is deleted permanently, and conflicts
keep both versions), the safety checks against accidents, and what is not synced.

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

