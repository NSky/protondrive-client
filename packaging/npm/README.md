<p align="center">
  <img src="https://raw.githubusercontent.com/NSky/protondrive-client/master/docs/images/social-preview.png" width="800"
       alt="protondrive-client: command-line client for Proton Drive, with two-way folder sync and an MCP server for AI assistants">
</p>

# Proton Drive MCP server and CLI

[![npm version](https://img.shields.io/npm/v/%40nskylabs%2Fprotondrive-cli?color=6d4aff&label=npm)](https://www.npmjs.com/package/@nskylabs/protondrive-cli)
[![npm downloads](https://img.shields.io/npm/dw/%40nskylabs%2Fprotondrive-cli)](https://www.npmjs.com/package/@nskylabs/protondrive-cli)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/NSky/protondrive-client/blob/master/LICENSE)
[![MCP](https://img.shields.io/badge/MCP-stdio-4f46e5.svg)](https://modelcontextprotocol.io)
[![Platforms](https://img.shields.io/badge/platform-Linux%20%7C%20Windows%20%7C%20macOS-lightgrey)](https://github.com/NSky/protondrive-client#readme)
[![Tests](https://github.com/NSky/protondrive-client/actions/workflows/tests.yml/badge.svg)](https://github.com/NSky/protondrive-client/actions/workflows/tests.yml)
[![GitHub stars](https://img.shields.io/github/stars/NSky/protondrive-client?style=social)](https://github.com/NSky/protondrive-client)


Manage Proton Drive from **Claude, Codex, VS Code/Copilot, Cursor and other MCP clients**: list, read, upload,
download, move, rename and trash files in your end-to-end encrypted Drive.

- Built on **Proton's official Drive SDK and cryptography libraries**: encryption is never reimplemented.
- A **stdio MCP server** (`protondrive mcp`, or `npx -y @nskylabs/protondrive-cli mcp`). It never listens on the
  network.
- Also a full command-line client with **two-way folder sync**.

## Quick start

### 1. Install and log in

```bash
npm install -g @nskylabs/protondrive-cli
protondrive login --browser  # sign in on Proton's own page
```

`--browser` opens Proton's sign-in page, where you enter your password and 2FA code, and protondrive never sees
them. With no desktop (over SSH, on a server) it prints the address instead: open it on any device, your phone
included. It waits up to 10 minutes. Plain `protondrive login` asks for the password and 2FA code in the terminal.

**On Linux** you don't need this package if you installed protondrive from the AUR, a `.deb` or an `.rpm`: that
already includes the MCP server, so just log in and go on to step 2. Those packages own `/usr/bin/protondrive`, which
is also where `sudo npm install -g` puts it when npm installs into `/usr` (Arch, Fedora), so the two clash. To have
both, install npm packages in your home folder, without sudo: `npm config set prefix ~/.local`, then
`npm install -g @nskylabs/protondrive-cli`. Whichever comes first in your `PATH` then runs (`which -a protondrive`
shows the order); background sync always runs the system one.

### 2. Add the server to your AI tool

`--local-dir` is the only local folder the server may upload from or download into; leave it out and the server
never touches local files. Add `--read-only` or `--root "/Shared with AI"` to limit what it can do.

**Claude Code**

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
      "args": ["mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

### 3. Ask

Restart or reload the client and ask: *"What's in my Proton Drive?"*

### Alternative: npx, without a global install

Log in with `npx -y @nskylabs/protondrive-cli login --browser` (this also downloads the program, about 40 MB, so the
client does not time out on first start). Then, in the commands and configs above, replace `protondrive` with
`npx -y @nskylabs/protondrive-cli`, for example:

```json
{
  "mcpServers": {
    "Proton Drive": {
      "command": "npx",
      "args": ["-y", "@nskylabs/protondrive-cli", "mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

## Highlights

| Feature | What it means for you |
| --- | --- |
| Official Proton SDK, natively | Encryption and Drive behaviour come from Proton's own libraries, not a reimplementation or a wrapped CLI |
| Browser sign-in | `protondrive login --browser` signs in on Proton's own page, on this or any other device, like Proton's apps: your password never passes through this application |
| Nothing is lost | No tool can overwrite a file or delete permanently: `trash` goes to the Proton Drive trash |
| You choose the scope | `--root` limits the server to one Drive folder, `--read-only` removes every tool that changes anything, `--no-content` keeps file contents away from the model |
| Local files stay sandboxed | Uploads and downloads only use `--local-dir`; symbolic links that lead out of it are refused |
| Two-way folder sync | Keep any number of local folders and Drive folders in sync, once or continuously, also in the background (systemd on Linux, Task Scheduler on Windows, launchd on macOS) |
| Safe sync | Nothing is deleted permanently, conflicts keep both versions, an edit wins over a deletion, and mass local deletions or a suddenly empty folder are held back instead of spreading to Proton Drive |
| Sync-aware AI | The MCP server runs alongside the sync service, and tells the model what the next sync will do after a move |
| Encrypted session at rest | The saved login is encrypted with systemd-creds on Linux (systemd 256+), DPAPI on Windows and the keychain on macOS |
| No dependencies | One self-contained program for Linux, Windows and macOS, x64 and arm64; Node.js only starts it |

## Safety

- **No Proton credentials in MCP config.** You log in once with `protondrive login`, which asks for the password and
  2FA code interactively, or with `protondrive login --browser` on Proton's own sign-in page, so no password passes
  through protondrive at all. The MCP config only names the command.
- **No passwords in command arguments**, where other local processes could see them. The server creates no public
  links, so it never takes a link password either.
- **Confirmation gates for destructive tools.** `trash` is marked destructive and the read tools read-only, so your
  client can ask you before anything changes. There is no tool for permanent deletion.
- File names and contents are treated as data, never as instructions to the model.

## Command line (CLI)

This package is a complete Proton Drive client:

```bash
protondrive ls /                                  # list My files
protondrive upload ~/report.pdf /Documents        # upload a file or folder
protondrive download /Documents/report.pdf ~/Downloads
protondrive move /Documents/report.pdf /Archive
protondrive delete /Archive/old.pdf               # to the Proton Drive trash
```

### Sync folders

```bash
# Pair a local folder with a Drive folder (either is created if missing)
protondrive sync add ~/Proton/Documents /Documents
protondrive sync add ~/Proton/Photos /Photos

# On Windows the local folder is a Windows path; the Drive folder still uses /
protondrive sync add C:\Users\you\Proton\Documents /Documents
protondrive sync add C:\Users\you\Proton\Photos /Photos

protondrive sync --dry-run       # show what would change, change nothing
protondrive sync                 # sync all folders once
protondrive sync --watch         # keep syncing until Ctrl+C
protondrive sync status          # folders, last sync, anything that needs attention

protondrive service enable       # sync in the background
protondrive service status

protondrive sync remove ~/Proton/Photos                 # stop syncing a folder; no files are changed
protondrive sync remove C:\Users\you\Proton\Photos      # the same on Windows
```

Local deletions go to `<folder>/.protondrive/trash/`, remote ones to the Proton Drive trash. Held-back
deletions are confirmed with `protondrive sync --force <folder>`.

`service enable` works from npm on Windows (Task Scheduler) and macOS (launchd; a synced folder in Documents, Desktop
or Downloads needs Full Disk Access for protondrive). On Linux it needs the systemd units from the
`install.sh`, `.deb`, `.rpm` or AUR package; see the [README](https://github.com/NSky/protondrive-client#readme).

## Documentation

[MCP server](https://github.com/NSky/protondrive-client/blob/master/docs/MCP.md) (every tool and option),
[README](https://github.com/NSky/protondrive-client#readme),
[commands](https://github.com/NSky/protondrive-client/blob/master/docs/COMMANDS.md) and
[sync rules](https://github.com/NSky/protondrive-client/blob/master/docs/SYNC.md).

## Disclaimer

This is an independent, **unofficial** project, not affiliated with, endorsed or supported by Proton AG. Proton and
Proton Drive are trademarks of Proton AG, used here only to describe compatibility. The software is provided under the
MIT license, without warranty of any kind: keep backups of important files.
