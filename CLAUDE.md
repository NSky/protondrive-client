# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Unofficial Proton Drive command-line client (`protondrive`) with bidirectional folder sync, in C# / .NET 10, cross-platform.
It is built on Proton's own Drive SDK and crypto libraries, never a reimplementation of Proton's API or encryption.

## Commands

Restoring needs `NUGET_GITHUB_USER` and `NUGET_GITHUB_TOKEN` (a classic PAT with `read:packages`): the `Proton.*`
packages come from the GitHub Packages feed `nuget.pkg.github.com/NSky`, not nuget.org (see `nuget.config`).

```bash
dotnet build                                          # solution: ProtonDrive.slnx
dotnet run --project src/ProtonDrive.Cli -- <command> # e.g. -- sync --dry-run
make test                                             # both test projects, below
dotnet run --project tests/ProtonDrive.Tests          # the libraries (Core, Sync)
dotnet run --project tests/ProtonDrive.Cli.Tests      # the CLI: wording, exit codes, prompts, MCP tools
dotnet run --project tests/ProtonDrive.Tests -- -class "*SyncPlannerTests"   # one class (xunit v3 runner)
dotnet run --project tests/ProtonDrive.Tests -- -method "*SomeTestName"      # one test
make                                                  # self-contained single-file release into artifacts/
make dist                                             # also the release .tar.gz
make portable RID=win-x64                             # Windows (.zip) or macOS (.tar.gz) archive, cross-built
```

Each test project is an xunit v3 executable, so it runs with `dotnet run` and takes xunit's own filter flags.
`sudo make install` only copies what `make` built; it never builds (no SDK or token under sudo).

## Architecture

Three projects, all namespaces under `NSkyLabs.ProtonDrive`:

- **`ProtonDrive.Core`**: login and session (`Auth/`), Drive navigation and path helpers (`Drive/`), the file
  services (`Files/`: move, delete, upload, download, mkdir, reading text files), the file lock.
  It pins the `Proton.Cryptography`, `Proton.Drive.Sdk` and `Proton.Drive.Sdk.Account` versions. Keep the two SDK
  packages at the same version.
- **`ProtonDrive.Sync`**: the sync engine. It has **no console output**: everything the user sees goes through
  `ISyncObserver`, which the CLI implements (`ConsoleSyncObserver`), and notices are worded by `IAttentionText`
  (`CliAttentionText` in the CLI).
- **`ProtonDrive.Cli`**: the `protondrive` executable. `Program.cs` dispatches commands with a plain `switch` (no
  command-line library). Subfolders: `Drive/` (file commands, thin wrappers over the public `DriveFiles`), `Sync/`,
  `Service/` (systemd units, the Windows task and the macOS launchd agent with their shared `service run` supervisor, update restart), `Terminal/` (progress, prompts, ANSI), `Notifications/` (attention file,
  desktop notifications, systemd status), `Mcp/` (`protondrive mcp`: a stdio MCP server whose tools, `McpTools`, call
  `DriveFiles` and word the results for the client; stdout carries the protocol, so nothing else may write to it, and
  the tools never touch the console. Tools that change something run one at a time, reads run side by side).

Types are mostly `internal`, opened to the CLI and tests with `InternalsVisibleTo`. The public API, for other apps
(a desktop app), is small and in namespace `NSkyLabs.ProtonDrive`: `ProtonDriveAccount` (login, resume, logout),
`ProtonDriveSession`, `DriveFiles` (list, read text, create folders, move, rename, plan and carry out deletions,
trash, delete, upload, download) in Core (`Core/Api/`), and `SyncFolders` (list, add with the overlap checks,
remove, run one pass, watch) in Sync (`Sync/Api/`), plus the SDK-free result, problem and option types they use. The
CLI and the MCP server are built on this API (`info`, `sync` runs and login details still use internals: they show
SDK details or need the engine's observer). Public signatures never use Proton SDK types: the API has its own (`DriveItem`,
`TransferOutcome`, `SyncRunResult`, ...). `PublicApiTests` pins the list of public types and fails on an SDK type in
a public signature; make a type public on purpose, and add it there. The public methods also never let an SDK
exception out: `ApiErrors.Translate` wraps each one and turns the SDK's `ProtonApiException` into
`ProtonDriveApiException` (with a `ProtonApiErrorKind`: session ended, human verification, other). The CLI still
catches the SDK's own exception for the commands that use internals. `DriveFiles` runs on `IDriveBackend`, so
`PublicApiBehaviourTests` covers it on `FakeDrive`. Both libraries ship XML docs.

The file commands run on services that print nothing: `MoveService`, `DeleteService`, `UploadService`,
`DownloadService` and `MkdirService` (`Core/Files/`), so other apps can use them too. The first four plan first,
checking every path and name without changing anything, and their `ExecuteAsync` refuses a plan with problems;
`MkdirService` handles each path on its own, like `mkdir`. They reach Proton Drive through small interfaces
(`IMoveDrive`, `IDeleteDrive`, `IUploadDrive`, `IDownloadDrive`, `IMkdirDrive`), implemented by `SdkDrive` in the
app (which also holds the SDK's transfer retry loops) and by `FakeDrive`, an in-memory tree, in the tests. The
services know nothing about sync settings: the move and delete notes take `SyncedFolder` records (Core), which
`SyncPair.ToSyncedFolder()` provides. The commands call `DriveFiles` and only print, ask for confirmation, show
progress (`TransferDisplay` implements `ITransferEvents` and feeds `TransferProgress`) and pick the exit code. `info`
reads the SDK nodes directly, for details the API does not carry.

The libraries take their folders and identity from `ProtonDriveOptions` (Core): the config folder (session,
`sync.json`), the state folder (sync databases, attention summaries), the Proton app version and the user agent.
`ProtonDriveOptions.ForUser(folderName, appVersion, userAgent)` gives an app the usual per-user folders (XDG on
Linux, `%LOCALAPPDATA%` on Windows, never the roaming `%APPDATA%`, and `~/Library/Application Support` on macOS).
The saved session is encrypted by `SessionProtectors.ForThisOS()`: systemd-creds on Linux by default with systemd 256+, run only from `SystemdCredentialProtector.TrustedFolders` or a path the user accepted (`systemd-creds.path`). Before a login signs in, `SessionStore.PrepareNewLogin` round-trips test data and asks the app's `ILoginStorageConsent` (accept a systemd-creds found elsewhere; use a plain file when encrypting fails); with no consent, or a no, the login does not start. `SaveNewLogin` then saves as decided, and `AuthService` ends the server session if that still fails,
DPAPI on Windows by default, AES-GCM under a key in the login keychain on macOS by default (`KeychainProtector`,
through `/usr/bin/security`) (`ISessionProtector.EncryptsByDefault`). The CLI builds with `InvariantGlobalization`
only for Linux; `LocalNameRules` falls back to a cautious key when `string.Normalize` does nothing in that mode.
The CLI's own name, version and identity are in `AppInfo` (in the CLI, not Core): `Program.cs` builds the options
once with `AppInfo.ForThisUser()` and passes them down; `AuthenticatedContext.Options` and `SyncPairStore.Options`
carry them on, so another app (or a test, on temporary folders) can keep its data elsewhere. The libraries never
write to the console: the HTTP trace goes to `ProtonDriveOptions.HttpLog`, which the CLI points at stderr when
`PROTONDRIVE_DEBUG_HTTP` is set. `AttentionTextTests` fails on `Console.` in Core or Sync code.

Progress and session state are per operation, never process-wide. Library code reports long steps with
`Activity.Begin(...)`; they go to the `ActivityTracker` the caller set with `Activity.Track(tracker)`, carried by an
`AsyncLocal` into awaits, tasks and parallel loops, so two operations at once (a desktop app) each see only their
own steps. The CLI tracks the whole command with one tracker in `Program.cs`, which `ActivityStatus` shows. Why a
token refresh failed is kept per session (`AuthenticatedContext.TokenRefresh`, passed to watch mode through
`SyncWatchOptions.TokenRefresh`). Do not add static mutable state to the libraries.

The libraries report problems as data and word them neutrally; telling the user what to run is the app's job.
Attention notices carry a kind, reason, items and counts (`AttentionNotice`); mkdir returns `MkdirProblem`, upload
and download throw refusals with a kind (`UploadRefusal`, `DownloadRefusal`) and report per-file `TransferFailure`s,
and `TextFileReader` returns an outcome. The CLI's wording lives in `CliAttentionText`, `CliMessages`,
`MkdirCommand.Describe`, `McpServerCommand.DescribeReadFailure` and `McpTools`. `AttentionTextTests` fails if Core or Sync code
names a CLI command or option again, and pins the CLI's notice texts.

Tests are in two projects: `tests/ProtonDrive.Tests` for the libraries (no reference to the CLI) and
`tests/ProtonDrive.Cli.Tests` for the CLI's wording, exit codes, prompts and MCP tools. The CLI tests link
`FakeDrive.cs` from the library tests. CLI tests that capture console output (`ConsoleCapture`) belong to
`[Collection(ConsoleCollection.Name)]`: the console is shared by the whole process, so they must not run in parallel.

**One sync pass** (`SyncEngine.RunPassAsync`):

1. `RemoteTree` reads the remote side: a full listing on the first pass, then only the Drive events feed since
   the last one.
2. `LocalScanner` scans local names, sizes and modification times. It reads no file content.
3. `SyncPlanner.Plan` compares both with the per-item record in `SyncStateStore` (SQLite, one database per pair),
   so it knows which side changed.
4. `SyncSafety.Check` holds back plans that look like accidents: mass local deletions, or a side that is
   suddenly empty.
5. `SyncExecutor` applies the plan. `SyncAttention` raises or clears "needs attention" notices.

`SyncWatchService` runs passes continuously for `sync --watch`. It reacts to file system events, polls the events
feed every 30 s, and runs a full scan every 15 min.

`SyncPlanner` and `SyncSafety` are pure, and most unit tests target them.

Sync invariants worth preserving (`docs/SYNC.md` has the full rules):

- Nothing is deleted permanently. Remote deletions go to the Proton Drive trash, local ones to
  `<folder>/.protondrive/trash/<date>/`.
- Downloads are written as `*.protondrive-part` and renamed when complete.
- Proton Drive is the reference copy: local accidents must never spread to it.
- An edit wins over a deletion.
- Conflicts keep both versions.
- Proton Docs and Sheets have no content blocks, so they are skipped.
- Paths compare ordinally, but the local file system may not: `LocalNameRules.Probe` finds out each pass whether it
  ignores case or Unicode normalization, and `NameClashes` leaves out paths that would become one local entry
  (unless a planned move is a case-only rename). Local renames go through `LocalMove.Rename`.
- Only regular files are ever read. .NET shows FIFOs, sockets and devices as ordinary files, so check
  `LocalFileType` (`Core/IO/`: `statx` on Linux, `lstat` on macOS, file attributes on Windows) before reading a
  local file; reading a FIFO blocks forever.

**Deployment model**: installed system-wide as root, but sync runs as per-user systemd **user** units (templates
in `packaging/systemd/*.in`, installed by `packaging/install.sh` or `make install`; `ServiceCommand` only enables them). Per-user data lives in `~/.config/protondrive/`
(`session.json`, or `session.cred` when encrypted with systemd-creds, the default with systemd 256+; `sync.json`) and
`~/.local/state/protondrive/sync/`. Several processes can share one session
(they coordinate through `session.lock`).

Exit codes the units rely on:

| Code | Meaning |
| --- | --- |
| 3 | Session ended (`RestartPreventExitStatus`) |
| 75 | Restart onto a newly installed version |
| 130 | Ctrl+C |

## Releases and docs

- The version lives only in `Directory.Build.props` (`<Version>`); a pre-release tag adds its suffix at build time.
- Every user-visible change gets an entry in `docs/CHANGELOG.md` (Keep a Changelog, with a bold one-line summary per
  entry).
- `README.md` documents behaviour in detail, with each command's rules in `docs/COMMANDS.md`, the sync rules in `docs/SYNC.md` and the MCP server in `docs/MCP.md`
  (all installed with the README) and building, packages, releases and projects in `docs/BUILDING.md`. The other docs are in `docs/` too
  (`CHANGELOG.md`, `SECURITY-REVIEW.md`); `CLAUDE.md` stays at the root, where Claude Code reads it. Update them along with behaviour changes.
- `.github/workflows/tests.yml` runs both test projects on linux, osx and win, x64 and arm64, for pull requests that
  change code or tests, by hand on any branch, and from the release workflow.
- Pushing tag `v<version>` runs `.github/workflows/release.yml`: it checks the tag and changelog, runs `tests.yml`,
  builds all six platforms on Ubuntu in one matrix (`make dist` and `make packages` with `packaging/nfpm/` for linux,
  `make portable` for win and osx), smoke-tests each platform's files on its own runner, publishes the GitHub release,
  publishes the npm packages (`@nskylabs/protondrive-cli` and `@nskylabs/protondrive-cli-<rid>`, from `make npm` and `packaging/npm/`;
  trusted publishing, or the secret `NPM_TOKEN` while it is set), lists the MCP server in the MCP Registry
  (`server.json` at the root, as `io.github.NSky/protondrive`, with `mcp-publisher` and GitHub OIDC; the npm package's
  `mcpName` comes from `server.json`), and updates the AUR package via
  `packaging/aur/update-aur.sh`. A tag `v<version>-<suffix>` (`v0.4.0-rc.1`) builds that
  version (`make ... VERSION=`), publishes a GitHub pre-release with the base version's notes (may be `Unreleased`)
  and skips npm, the MCP Registry and the AUR.
- `.github/workflows/proton-cryptography.yml` builds Proton's unchanged `ProtonDriveApps/dotnet-crypto` into the
  `Proton.Cryptography` package on the same feed. It has no schedule: it is run by hand, or called by the SDK workflow,
  always with an explicit version (upstream has none), and never changes the version this app references.
- `.github/workflows/proton-drive-sdk.yml` does the same for `Proton.Sdk`, `Proton.Drive.Sdk` and
  `Proton.Drive.Sdk.Account` from `ProtonDriveApps/sdk`, weekly, taking the version from Proton's latest `cs/v*` tag.
  It reads the `Proton.Cryptography` version that release needs from the SDK's `packages.lock.json`; if the feed lacks
  it, it calls the workflow above to build it from upstream `main`, and waits for it.
  Both share `.github/scripts/proton-package.sh` (feed lookups, pack, verify, push).
- The workflow refuses a tag whose CHANGELOG section is missing or still says `Unreleased`. Replace it with the
  date before tagging.
