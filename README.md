<p align="center">
  <img src="docs/images/social-preview.png" width="800"
       alt="protondrive-client: command-line client for Proton Drive, with two-way folder sync and an MCP server for AI assistants">
</p>

# protondrive-client

Command-line client (CLI) for Proton Drive, written in C# on top of the
[Proton Drive SDK](https://github.com/ProtonDriveApps/sdk), with bidirectional synchronization of local
folders and built-in MCP server for AI assistants.

> [!NOTE]
> This is unofficial, third-party software. It is not affiliated with, endorsed by or
> supported by Proton AG; "Proton" and "Proton Drive" are trademarks of Proton AG. It is provided "as is",
> without warranty of any kind, and the authors accept no responsibility or liability for any loss of data,
> damage to your account or other harm resulting from its use. See [Disclaimer](#disclaimer).

## Contents

- [What it is, and what it isn't](#what-it-is-and-what-it-isnt)
- [Features](#features)
- [Install](#install)
  - [Install details](#install-details)
- [Sync](#sync)
  - [Running it in the background](#running-it-in-the-background)
  - [How sync works](#how-sync-works)
- [AI assistants (MCP)](#ai-assistants-mcp)
  - [Add it to your AI tool](#add-it-to-your-ai-tool)
  - [Safeguards](#safeguards)
- [Building from source](#building-from-source)
- [Commands](#commands)
- [Update](#update)
- [Uninstall](#uninstall)
- [Where data is stored](#where-data-is-stored)
- [Application identification](#application-identification)
- [Disclaimer](#disclaimer)

## What it is, and what it is not

- **Not an rclone wrapper, and not a reverse-engineered client.** It does not re-implement Proton's API or
  encryption.
- **Built on Proton's own open-source libraries:** the [Proton Drive SDK](https://github.com/ProtonDriveApps/sdk)
  and Proton's [cryptography library](https://github.com/ProtonDriveApps/dotnet-crypto). Login, keys,
  encryption and API calls all go through Proton's code; this project adds the command line, the sync
  engine and MCP server for AI assistants
- **Your password stays with Proton's code.** It is never stored, logged or accepted on the command line, and
  the login itself is Proton's (SRP: the password is not sent to the server). The
  [security review](docs/SECURITY-REVIEW.md) shows, with references to the code, how your password, session and files
  are handled.
- **Sync follows the Drive events feed.** After the first sync, it asks Drive what changed since the last pass
  instead of walking the whole remote folder tree each time. That keeps it fast, and light on the API, with
  large folders. See [Finding changes](docs/SYNC.md#finding-changes).

## Features

**protondrive-client** brings two-way synchronization and AI assistants to the terminal on Linux, Windows and macOS.

| | Official Proton Drive CLI | **protondrive-client** |
| --- | :---: | :---: |
| **Basic file operations in the cloud** | ✅ | ✅ |
| **Two-way folder sync** | ❌ | ✅ |
| **Background sync** | ❌ | ✅ |
| **AI assistants** (MCP server) | ❌ | ✅ |
| **Linux packages** (`.deb`, `.rpm`, AUR) | ❌ | ✅ |
| **Saved login encrypted** | ✅ | ✅ |
| **Made and supported by Proton** | ✅ | ❌ |

## Install

Releases: [releases page](https://github.com/NSky/protondrive-client/releases), with `SHA256SUMS` to check the
downloads. Each is one self-contained program for x64 or arm64; nothing else is needed.

### On Linux

A package is recommended: it includes the systemd units for [background sync](#running-it-in-the-background).
Pick the one for your distribution.

**Debian, Ubuntu, Linux Mint:** download the `.deb` from the releases page (`_arm64.deb` for arm64), then

```bash
sudo apt install ./nsky-protondrive-client_0.4.2-1_amd64.deb
```

**Fedora, RHEL, openSUSE:** download the `.rpm` (`.aarch64.rpm` for arm64), then

```bash
sudo dnf install ./nsky-protondrive-client-0.4.2-1.x86_64.rpm     # openSUSE: sudo zypper install ./...
```

**Arch Linux:** from the AUR

```bash
yay -S nsky-protondrive-client-bin
```

**Other distributions:** the release archive

```bash
tar -xzf protondrive-0.4.2-linux-x64.tar.gz     # or -linux-arm64
sudo protondrive-0.4.2-linux-x64/install.sh     # into /usr/local; --prefix /usr also works
```

### On Windows and macOS (Linux too, but not recommended)

#### With npm:

Needs [Node.js](https://nodejs.org) 18 or newer, only to start the program. Not recommended on Linux:
it brings no systemd units, so background sync does not work there; use a package above.

```bash
npm install -g @nskylabs/protondrive-cli     # update: npm update -g @nskylabs/protondrive-cli
```

#### Or from the release archive if you don't want Node.js and npm:

Download the archive for your platform from the [releases page](https://github.com/NSky/protondrive-client/releases),
unpack it anywhere and add the unpacked folder to your `PATH`. On Windows, in PowerShell:

```powershell
Expand-Archive protondrive-0.4.2-win-x64.zip $env:LOCALAPPDATA\Programs    # or -win-arm64.zip
```

On macOS (`-osx-arm64` for Apple Silicon, `-osx-x64` for Intel):

```bash
tar -xzf protondrive-0.4.2-osx-arm64.tar.gz
xattr -dr com.apple.quarantine protondrive-0.4.2-osx-arm64     # macOS blocks unsigned downloads until this
```

Then [log in and add a folder](#sync), or [connect your AI assistant](#ai-assistants-mcp). To build it yourself, see
[Building from source](#building-from-source).

### Install details

On Windows and macOS `protondrive service enable` works from npm; on Linux it needs the systemd
units from a package or `install.sh`. A Linux package and `sudo npm install -g` both put the command in
`/usr/bin/protondrive` when npm installs into `/usr` (Arch, Fedora), so they clash: to have both, install npm
packages in your home folder, without sudo (`npm config set prefix ~/.local`).

**Windows and macOS archives** are not signed by a publisher. Windows SmartScreen warns on first run ("More info",
then "Run anyway"), and macOS refuses a downloaded copy until its quarantine flag is cleared, as above. The npm
install needs neither step.

**On Linux**, **protondrive-client** is installed system-wide, so every user on the machine can use it. Each user then signs in
and chooses folders on their own: logins, settings and sync state stay in each user's home folder.

## Sync

Choose a local folder and a Proton Drive folder to keep in sync, as yourself (not with sudo):

```bash
protondrive login                              # or: protondrive login --browser
protondrive sync add ~/Proton /Backup/Laptop   # local folder first, then the Proton Drive folder; creates either if missing
protondrive sync --dry-run                     # show what the first sync would do
protondrive sync                               # one pass over all synced folders
```

On Windows the local folder uses backslashes, and the Proton Drive folder still uses `/`:
`protondrive sync add C:\Users\you\Proton /Backup/Laptop`.

`protondrive login` asks for your password, 2FA code and mailbox password in the terminal. With `--browser` you sign
in on Proton's own page instead, as with Proton's apps, and no password passes through this application.

> [!WARNING]
> Sync keeps you signed in, and anyone who gets a copy of the saved login can reach and decrypt your files until you
> run `protondrive logout`. With systemd 256 or newer it is encrypted by default (`~/.config/protondrive/session.cred`),
> so a copy is useless on another computer or to another user, and background sync keeps working, also after a
> reboot. `protondrive session status` shows how yours is stored; if it is a plain file (`session.json`, saved by an
> older version), encrypt it:
>
> ```bash
> protondrive session encrypt
> ```
>
> See [Where data is stored](#where-data-is-stored) for what this protects and what it doesn't.

### Running it in the background

To keep your folders in sync without a terminal open, run it as your own systemd user service (on Windows a scheduled
task, on macOS a launch agent: see below). On Linux it keeps going after you log out and starts again at boot. There are two modes: pick one, you
don't need both. Enabling one turns the other off.

**Watch mode, the best choice for most users.** It syncs continuously: local changes within seconds, changes in
Proton Drive within about 30 seconds.

```bash
protondrive service enable
```

**Timer mode.** One sync pass every 15 minutes, and nothing running in between. Use it when a short delay doesn't
matter and you'd rather not have a program running all the time.

```bash
protondrive service enable --timer
```

To check on it, or see its logs:

```bash
protondrive service status
journalctl --user -u protondrive-sync-watch     # timer mode: -u protondrive-sync
```

To stop it (either mode):

```bash
protondrive service disable
```

macOS keeps background programs out of your Documents, Desktop and Downloads folders and iCloud Drive until you allow
it: a synced folder there fails with "Operation not permitted". `service enable` and `service status` say so when it
applies. Give protondrive Full Disk Access: System Settings → Privacy & Security → Full Disk Access, click +, press
Cmd+Shift+G and enter the path `which protondrive` prints (for npm, the platform package's program it points to), then
run `protondrive service enable` again. A folder elsewhere in your home folder needs nothing.

To sync continuously in a terminal instead, run `protondrive sync --watch` (Ctrl+C stops it).

Good to know:

- Each user runs their own service under their own account, independently of other users. `service enable` also
  enables *linger* for you (`loginctl enable-linger`), which lets the service run while you are logged out. If the
  system does not allow that, it prints the command an administrator can run (`sudo loginctl enable-linger <user>`).
- A sync started by hand while the service runs is safe: two passes on the same folder never overlap.
- If your Proton session ends, the watch service stops and stays stopped, on Windows and macOS too (it does not retry
  every minute, and at the next login it stops again at once). Run `protondrive login`, then `protondrive service enable`
  again.

### How sync works

[SYNC.md](docs/SYNC.md) explains how sync decides what to do, what it never does (nothing is deleted permanently, and conflicts
keep both versions), the safety checks against accidents, and what is not synced.

## AI assistants (MCP)

`protondrive mcp` lets AI assistants such as Claude Code, Claude Desktop or Cursor use your Proton Drive through the
[Model Context Protocol](https://modelcontextprotocol.io). It uses your `protondrive login`, and runs safely alongside
the sync service.

**It runs on your computer.** The AI client starts it and talks to it over stdin and stdout; it **never listens on
the network**, so nothing else on your computer, and no web page, can reach it. Your files are downloaded and
decrypted here, by Proton's code, as with any other command.

**File contents stay on your computer until the model reads one**, usually because you asked it to; your client can
ask you before each tool call. A tool's answer goes to the AI client, and with a model in the cloud, to its provider.
Listing a folder or showing an item's details sends names, sizes, dates and other details; only `read_text_file`
sends a file's contents. `upload` and `download` copy files between Proton Drive and `--local-dir` without the
model seeing what is in them. Only a model running on your computer keeps everything local.

### Add it to your AI tool

`--local-dir` is the only local folder the server may upload from or download into; leave it out and the server
never touches local files. On Windows, use a Windows path such as `C:\\Users\\you\\ProtonDrive-AI` in the JSON
configs (backslashes doubled).

**Claude Code**, for all your projects:

```bash
claude mcp add --scope user ProtonDrive -- protondrive mcp --local-dir ~/ProtonDrive-AI
```

**Claude Desktop**: Settings → Developer → Edit Config opens `claude_desktop_config.json`. Add the server, then restart
Claude Desktop:

```json
{
  "mcpServers": {
    "Proton Drive": {
      "command": "protondrive",
      "args": ["mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

If the file already has an `mcpServers` section, add only the `"Proton Drive"` entry to it.

No Developer section in Settings? Turn on Developer Mode: open the app menu (☰ in the top-left on Windows and Linux,
the menu bar on macOS), then Help → Troubleshooting → Enable Developer Mode. Instead of restarting, you can then choose
Developer → Reload MCP Configuration after each edit.

<sub>Windows only: if Claude Desktop was installed as an MSIX package, the app reads its config from a virtualized
location, while Edit Config opens the real <code>%APPDATA%\Claude\claude_desktop_config.json</code>, and the two
files never sync.</sub>

**Codex**

```bash
codex mcp add protondrive -- protondrive mcp --local-dir ~/ProtonDrive-AI
```

or in `~/.codex/config.toml`:

```toml
[mcp_servers.protondrive]
command = "protondrive"
args = ["mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
```

**VS Code / GitHub Copilot**: `.vscode/mcp.json` in a workspace, or *MCP: Open User Configuration* for all of them:

```json
{
  "servers": {
    "protondrive": {
      "type": "stdio",
      "command": "protondrive",
      "args": ["mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

**Cursor, Windsurf and others**: `.cursor/mcp.json`, `~/.codeium/windsurf/mcp_config.json` or your client's MCP
settings:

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

Then restart or reload the client and ask: *"What's in my Proton Drive?"*

### Safeguards

Each of these only takes power away:

- **`--no-content`**: the model can never read a file's contents; `read_text_file` is not offered at all.
- **`--root <path>`**: the model sees only that folder of your Proton Drive, and cannot leave it.
- **`--read-only`**: no tool that changes Proton Drive is offered.
- **`--local-dir <folder>`**: the only local folder it may upload from or download into. Without it, no local files
  at all.
- **Always**: nothing is overwritten, and nothing can be deleted permanently. There is no tool for it; `trash` moves
  items to the Proton Drive trash, and is marked destructive so your client can ask you first.

[MCP.md](docs/MCP.md) lists every tool and option, what reaches the model, and how to set up and check each client.

## Building from source

On Linux, with the prerequisites in [BUILDING.md](docs/BUILDING.md) (the .NET 10 SDK, and a GitHub token for the
Proton packages):

```bash
make                  # as your user
sudo make install     # PREFIX=/usr/local by default; DESTDIR is supported for packaging
```

[BUILDING.md](docs/BUILDING.md) has the rest: the Proton packages, Windows and macOS builds, releases, and the
projects.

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
| `service enable\|disable\|status` | | Sync in the background: a systemd user service on Linux, a scheduled task on Windows, a launch agent on macOS |
| `mcp` | | Let an AI assistant use Proton Drive (see [AI assistants MCP](#ai-assistants-mcp)) |
| `version`, `help` | | Show the version, or the help |

Remote paths are relative to My files: `Docs/2024` and `/Docs/2024` are the same. Every option, the progress display
and each command's rules (what is checked first, exit codes) are in [COMMANDS.md](docs/COMMANDS.md).

## Update

Each user's logins, settings and synced folders are kept: there is nothing to set up again.

**On Linux**, install the new version the way you installed the old one. Background sync restarts on the new
version by itself once no sync pass is running.

```bash
sudo apt install ./nsky-protondrive-client_0.4.2-1_amd64.deb     # Debian, Ubuntu, Linux Mint
```

```bash
sudo dnf install ./nsky-protondrive-client-0.4.2-1.x86_64.rpm    # Fedora, RHEL (openSUSE: sudo zypper install ./...)
```

```bash
yay -S nsky-protondrive-client-bin                               # Arch Linux, or yay -Syu with everything else
```

```bash
sudo protondrive-0.4.2-linux-x64/install.sh                      # release archive, from the new unpacked folder
```

**On Windows**, stop background sync first: Windows does not let a running program be replaced.

```powershell
protondrive service disable                   # if background sync is on
npm update -g @nskylabs/protondrive-cli       # npm; for an archive, unpack the new one over the old folder
protondrive service enable                    # turn background sync on again
```

**On macOS**, update, then restart background sync on the new version:

```bash
npm update -g @nskylabs/protondrive-cli       # npm; for an archive, unpack the new one and clear its quarantine flag
protondrive service enable                    # if background sync is on
```

## Uninstall

First, each user who used it stops background sync and signs out, as themselves:

```bash
protondrive service disable     # if background sync was enabled
protondrive logout              # ends the session on Proton's servers and deletes the saved login
```

Then remove the program the way it was installed, with one of these:

**Debian, Ubuntu, Linux Mint** (`.deb` package)

```bash
sudo apt remove nsky-protondrive-client
```

**Fedora, RHEL, openSUSE** (`.rpm` package)

```bash
sudo dnf remove nsky-protondrive-client       # openSUSE: sudo zypper remove nsky-protondrive-client
```

**Arch Linux** (AUR)

```bash
yay -R nsky-protondrive-client-bin            # or: sudo pacman -R nsky-protondrive-client-bin
```

**Linux release archive**, from its unpacked folder

```bash
sudo ./install.sh --uninstall
```

**npm**, on any platform

```bash
npm uninstall -g @nskylabs/protondrive-cli
```

**Windows or macOS release archive**: delete the folder you unpacked, and take it out of your `PATH`.

**Built from source**, from the source folder

```bash
sudo make uninstall
```

Users' logins, settings and sync state in their home folders are left in place, and synced files are never touched.

## Where data is stored

| What | Where |
| --- | --- |
| Session: tokens and the key passphrases derived from your password (`0600`) | `~/.config/protondrive/session.json`, or `session.cred` when encrypted |
| Synced folder pairs | `~/.config/protondrive/sync.json` |
| Sync state databases and locks | `~/.local/state/protondrive/sync/` (`$XDG_STATE_HOME`) |
| Downloads in progress, local trash | `<synced folder>/.protondrive/` |

On Windows the first two are in `%LOCALAPPDATA%\protondrive\` and the sync state in its `state\sync\` subfolder;
on macOS in `~/Library/Application Support/protondrive/` and its `state/sync/`. On Windows the session is
`session.cred`, encrypted with DPAPI (bound to your Windows user) unless you turn that off with
`protondrive session decrypt`.

Your password itself is never stored. The session file, however, is as good as a login: its tokens give access
to the account, and the key passphrases decrypt your files. Keep `~/.config/protondrive` out of backups and dotfile
repositories, and if the file is ever copied or shared, run `protondrive logout` (which ends the session on the
server) and log in again.

**Encrypting the session.** With systemd 256 or newer, a new login is saved encrypted with `systemd-creds` by
default, using a key held by the system, and by the TPM when the computer has one, and bound to your user. If
encrypting fails, the login is saved as a plain file instead. A login saved as a plain file before (by an older
version, or on an older systemd) stays plain until you run `protondrive session encrypt`. A copy of
`session.cred` cannot be decrypted on another computer or by another user. Background sync keeps working, also
after logging out and after a reboot, because no desktop keyring is involved. Decrypting takes about 1.5 seconds,
so with encryption on every command starts that much later (the watch service only at startup). Logging out and in
again keeps it encrypted. `protondrive session decrypt` turns it off, also for later logins, after a warning and a
y/N question (`--yes` skips them), and `protondrive session status` shows which it is.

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
The `User-Agent` is `protondrive/<version> (<os>; <architecture>)`, for example `protondrive/0.4.0 (linux; x64)`.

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

