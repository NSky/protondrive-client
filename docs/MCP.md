# AI assistants (MCP)

How `protondrive mcp` lets an AI assistant use Proton Drive: what it can reach, what leaves your computer, every
tool and option, and how to add it to a client. The [README](../README.md#ai-assistants-mcp) has the quick start,
and [SECURITY-REVIEW.md](SECURITY-REVIEW.md#ai-assistants-mcp) how the limits are enforced.

`protondrive mcp` is a [Model Context Protocol](https://modelcontextprotocol.io) server. AI clients such as Claude
Code, Claude Desktop or Cursor start it themselves and talk to it over stdin and stdout. It **never listens on the
network**, so nothing else on your computer, and no web page, can reach it. It uses the login from `protondrive
login`, and runs safely alongside the sync service.

## What leaves your computer

Files are decrypted here, but whatever a tool returns goes to the AI client, and with
a model in the cloud, to its provider: folder listings and file names, and with `read_text_file`, file contents. To
keep contents away from the model, use `--no-content`. The model can still use `upload` and `download`, which copy
files between Proton Drive and `--local-dir` without returning what is in them. Only a model running on your
computer keeps everything local.

## Tools and options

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
- An option's value follows it (`--root /Docs`) or is joined to it with `=` (`--root=/Docs`).
- Tools that change something run one at a time; tools that only read can run side by side. `trash` is marked
  destructive, and the read tools read-only, so clients can ask you
  before running the others.
- The model is told to treat file names and contents as data, not instructions. A document can still contain text
  written to mislead it, so prefer `--root`, `--read-only` and `--no-content` where they fit.

## Setting it up

The server is called **Proton Drive** in the clients' settings. It is listed in the
[MCP Registry](https://registry.modelcontextprotocol.io) as `io.github.NSky/protondrive` (`server.json` in the
repository), so clients that browse the registry can find it and set it up from there.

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

Claude Desktop: Settings → Developer → Edit Config opens `claude_desktop_config.json`; restart Claude Desktop after
editing it. No Developer section? Open the app menu (☰ in the top-left on Windows and Linux, the menu bar on macOS),
then Help → Troubleshooting → Enable Developer Mode; Developer → Reload MCP Configuration then saves the restart. On
Windows, a Claude Desktop installed as an MSIX package reads its config from a virtualized location, while Edit
Config opens the real `%APPDATA%\Claude\claude_desktop_config.json`, and the two files never sync.

Cursor: `.cursor/mcp.json` in a project, or `~/.cursor/mcp.json` for all of them. Windsurf:
`~/.codeium/windsurf/mcp_config.json`. Both take the `mcpServers` entry above.

Codex:

```bash
codex mcp add protondrive -- protondrive mcp --local-dir ~/ProtonDrive-AI
```

or in `~/.codex/config.toml`:

```toml
[mcp_servers.protondrive]
command = "protondrive"
args = ["mcp", "--local-dir", "/home/you/ProtonDrive-AI"]
```

VS Code / GitHub Copilot: `.vscode/mcp.json` in a workspace, or *MCP: Open User Configuration* for all of them:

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

On Windows, write the folder as a Windows path with doubled backslashes in JSON (`"C:\\Users\\you\\ProtonDrive-AI"`),
and in TOML in single quotes (`'C:\Users\you\ProtonDrive-AI'`).

Installed with npm (`npm install -g @nskylabs/protondrive-cli`), the command is the same `protondrive`. A client can also
start it through `npx`, without a global install:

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

`npx` downloads the program (about 40 MB) the first time, which can take longer than a client waits for a server to
start: run `npx -y @nskylabs/protondrive-cli login` once first, which also fetches it. Either way, log in before adding the
server.

## If something goes wrong

If the session ends, the tools say so; run `protondrive login`, then restart the server from the client. Messages
the server logs go to stderr, which clients keep as its log.
