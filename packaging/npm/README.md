# protondrive-cli

An **unofficial** command-line client for [Proton Drive](https://proton.me/drive), built on Proton's own Drive SDK and
cryptography libraries. It is not made or supported by Proton.

- File commands: list, upload, download, move, rename, create folders, trash.
- Two-way folder sync, once or continuously (`sync --watch`).
- An MCP server (`protondrive mcp`) that lets AI assistants work with your Proton Drive.

This package runs the self-contained program for your platform: Linux (glibc 2.34 or newer), Windows and macOS, on
x64 and arm64. Node.js only starts it; nothing else needs installing.

```bash
npm install -g @nskylabs/protondrive-cli
protondrive login
protondrive ls /
```

Or without installing:

```bash
npx -y @nskylabs/protondrive-cli help
```

## MCP server

```json
{
  "mcpServers": {
    "protondrive": { "command": "protondrive", "args": ["mcp"] }
  }
}
```

Log in once with `protondrive login` first. Installing globally is better than `npx` here: `npx` downloads the
program (about 40 MB) on first use, which can take longer than an MCP client waits.

## Background sync

The npm package does not install the systemd units that `protondrive service enable` turns on. For background sync on
Linux, install from the release's `install.sh`, `.deb` or `.rpm`, or the AUR package `nsky-protondrive-client-bin`.

## Documentation

[README](https://github.com/NSky/protondrive-client#readme),
[commands](https://github.com/NSky/protondrive-client/blob/master/docs/COMMANDS.md),
[sync rules](https://github.com/NSky/protondrive-client/blob/master/docs/SYNC.md) and
[MCP server](https://github.com/NSky/protondrive-client/blob/master/docs/MCP.md).
