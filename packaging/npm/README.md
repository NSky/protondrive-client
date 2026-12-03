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
- A **stdio MCP server**, runnable with `npx -y @nskylabs/protondrive-cli mcp`. It never listens on the network.
- Also a full command-line client with two-way folder sync.

## Quick start

1. Log in once (this also downloads the program, about 40 MB):

   ```bash
   npx -y @nskylabs/protondrive-cli login
   ```

2. Add the server to your MCP client:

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

3. Ask your assistant: *"What's in my Proton Drive?"*

`--local-dir` is the only local folder the server may upload from or download into; leave it out and the server
never touches local files. Prefer a global install for a faster start: `npm install -g @nskylabs/protondrive-cli`,
then use `"command": "protondrive", "args": ["mcp", ...]`.

## Why this one

| Feature | What it means for you |
| --- | --- |
| Official Proton SDK, natively | Login, encryption and Drive behaviour come from Proton's own libraries, not a reimplementation or a wrapped CLI |
| Nothing is lost | No tool can overwrite a file or delete permanently: `trash` goes to the Proton Drive trash |
| You choose the scope | `--root` limits the server to one Drive folder, `--read-only` removes every tool that changes anything, `--no-content` keeps file contents away from the model |
| Local files stay sandboxed | Uploads and downloads only use `--local-dir`; symbolic links that lead out of it are refused |
| Encrypted session at rest | The saved login is encrypted with systemd-creds on Linux (systemd 256+) and DPAPI on Windows |
| Sync-aware | Runs alongside the two-way sync service, and tells the model what the next sync will do after a move |
| No dependencies | One self-contained program for Linux, Windows and macOS, x64 and arm64; Node.js only starts it |

## Safety

- **No Proton credentials in MCP config.** You log in once with `protondrive login`, which asks for the password and
  2FA code interactively; the MCP config only names the command.
- **No passwords in command arguments**, where other local processes could see them. The server creates no public
  links, so it never takes a link password either.
- **Confirmation gates for destructive tools.** `trash` is marked destructive and the read tools read-only, so your
  client can ask you before anything changes. There is no tool for permanent deletion.
- File names and contents are treated as data, never as instructions to the model.

## Installation per AI tool

Log in first (step 1 of the quick start). The examples use `npx`; with a global install, replace
`npx -y @nskylabs/protondrive-cli` with `protondrive`.

**Claude Code**

```bash
claude mcp add --scope user ProtonDrive -- npx -y @nskylabs/protondrive-cli mcp --local-dir ~/ProtonDrive-AI
```

**Claude Desktop**: Settings → Developer → Edit Config (`claude_desktop_config.json`), then add the JSON from the quick
start.

**Codex**

```bash
codex mcp add protondrive -- npx -y @nskylabs/protondrive-cli mcp --local-dir ~/ProtonDrive-AI
```

or in `~/.codex/config.toml`:

```toml
[mcp_servers.protondrive]
command = "npx"
args = ["-y", "@nskylabs/protondrive-cli", "mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
```

**VS Code / GitHub Copilot**: `.vscode/mcp.json` in a workspace, or *MCP: Open User Configuration* for all of them:

```json
{
  "servers": {
    "protondrive": {
      "type": "stdio",
      "command": "npx",
      "args": ["-y", "@nskylabs/protondrive-cli", "mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
    }
  }
}
```

**Cursor, Windsurf and others**: the `mcpServers` JSON from the quick start, in `.cursor/mcp.json`,
`~/.codeium/windsurf/mcp_config.json` or your client's MCP settings.

## Command line

The same package is a complete Proton Drive client:

```bash
npm install -g @nskylabs/protondrive-cli
protondrive login
protondrive ls /
protondrive sync --watch
```

Background sync as a service is not installed by npm; see the
[README](https://github.com/NSky/protondrive-client#readme) for `.deb`, `.rpm`, the AUR and Windows.

## Documentation

[MCP server](https://github.com/NSky/protondrive-client/blob/master/docs/MCP.md) (every tool and option),
[README](https://github.com/NSky/protondrive-client#readme),
[commands](https://github.com/NSky/protondrive-client/blob/master/docs/COMMANDS.md) and
[sync rules](https://github.com/NSky/protondrive-client/blob/master/docs/SYNC.md).

## Disclaimer

This is an independent, **unofficial** project, not affiliated with, endorsed or supported by Proton AG. Proton and
Proton Drive are trademarks of Proton AG, used here only to describe compatibility. The software is provided under the
MIT license, without warranty of any kind: keep backups of important files.
