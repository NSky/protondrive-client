# Building protondrive from source

How to build and install protondrive from this repository, how the Proton packages it needs are built, how
releases are made, and how the code is organized. For using it, see the [README](../README.md).

## Prerequisites

- .NET SDK 10

## Proton packages

The Proton packages are not published on nuget.org. They come from the GitHub Packages feed
`https://nuget.pkg.github.com/NSky/index.json`, where GitHub Actions workflows publish them:

| Package | Built from | By |
| --- | --- | --- |
| `Proton.Sdk`, `Proton.Drive.Sdk`, `Proton.Drive.Sdk.Account` | [ProtonDriveApps/sdk](https://github.com/ProtonDriveApps/sdk) release tags, unchanged | `.github/workflows/proton-drive-sdk.yml` in this repository |
| `Proton.Cryptography` (Linux, Windows and macOS, each x64 and arm64) | [ProtonDriveApps/dotnet-crypto](https://github.com/ProtonDriveApps/dotnet-crypto), unchanged | `.github/workflows/proton-cryptography.yml` in this repository |

**`Proton.Cryptography`** is built here straight from Proton's repository. The workflow builds the native library for
each runtime on a runner of that platform, runs Proton's tests there against it, and publishes the package. Proton's
repository has no version numbers of its own, so the version is always given, never guessed. The SDK workflow (below)
starts it when an SDK release needs a version that is not on the feed yet, and it then builds the top of Proton's
`main` branch under that version number. It can also be run by hand from the Actions tab, for any upstream branch, tag
or commit, with or without publishing. It has no schedule. A version already on the feed is never built again or
replaced. Each package's release notes name the exact upstream commit. Publishing needs this repository to have the
**Write** role on the package (package settings, **Manage Actions access**).

**The SDK packages** are built here from Proton's C# releases. Every Friday the workflow looks for Proton's latest
`cs/vX.Y.Z` tag and, if that version is not on the feed yet, builds the three packages with Proton's version number
(so `cs/v0.33.1` becomes 0.33.1). The sources are unchanged; only the build setup differs: `nuget.config` is replaced
so that `Proton.Cryptography` comes from this feed, and Proton's NuGet lock files are not used, because they pin
Proton's own build of `Proton.Cryptography`. The SDK is built with the Rust crypto backend, like Proton's own packages.

Each release needs one exact `Proton.Cryptography` version, which the workflow reads from the SDK's lock file
(`client/cs/src/Proton.Drive.Sdk/packages.lock.json`). If the feed has it, the SDK build goes ahead. If not, the
workflow runs the `Proton.Cryptography` workflow with that version as part of the same run, waits until the package is
on the feed, and then builds the SDK. A run by hand that does not publish stops with an error instead, since the SDK
can only be built with that package on the feed.

Run by hand, the workflow builds any upstream ref; one that is not a release tag needs an explicit version. Publishing
needs the **Write** role on each of the three packages and on `Proton.Cryptography`, as above. A new package version is
not used until the versions in `ProtonDrive.Core.csproj` are raised. GitHub turns off scheduled workflows in a
repository with no activity for 60 days; re-enable it on the Actions tab if that happens.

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

## Build and run

```bash
dotnet build
dotnet run --project src/ProtonDrive.Cli -- login
dotnet run --project src/ProtonDrive.Cli -- whoami
```

The development build is `src/ProtonDrive.Cli/bin/Debug/net10.0/protondrive`.

| Make target | What it does |
| --- | --- |
| `make` | Self-contained release build for your computer's architecture into `artifacts/protondrive-<version>-<rid>/` (`RID=linux-arm64` to choose) |
| `sudo make install` / `sudo make uninstall` | Install or remove it system-wide (`PREFIX`, `DESTDIR`) |
| `make dist` | Also pack the release archive `artifacts/protondrive-<version>-<rid>.tar.gz` |
| `make packages` | After `make`, build the `.deb` and `.rpm` into `artifacts/` with [nfpm](https://nfpm.goreleaser.com) (`packaging/nfpm/nfpm.yaml`; `packaging/nfpm/install-nfpm.sh <dir>` fetches the pinned version, then pass `NFPM=<dir>/nfpm`) |
| `make portable RID=<rid>` | Build the Windows or macOS archive `artifacts/protondrive-<version>-<rid>.zip` (`win-x64`, `win-arm64`) or `.tar.gz` (`osx-x64`, `osx-arm64`): the program, its two native libraries, README, docs and LICENSE. It cross-builds from Linux; the SDK signs the macOS program ad hoc, as Apple Silicon requires (needs `zip` for Windows) |
| `make npm` | After `make` or `make portable` for the same `RID`, pack the npm packages into `artifacts/npm/`: `@nskylabs/protondrive-cli-<rid>` (the program and its native libraries) and `@nskylabs/protondrive-cli` (the `protondrive` command, `packaging/npm/protondrive.js`, which starts the platform package npm installed). `NPM_NAME=` changes the name. Needs Node.js |
| `make test` | Run the unit tests (sync planner, session refresh) |

## Tests

`.github/workflows/tests.yml` runs both test projects on Linux (Ubuntu 22.04), macOS and Windows, each on x64 and
arm64. It runs when a pull request is opened, updated or reopened and changes the code, its tests or the build
settings; by hand on any branch (Actions tab, **Tests**, **Run workflow**, or
`gh workflow run tests.yml --ref <branch>`); and from the release workflow. Tests that need something only some systems have skip themselves elsewhere:
`[UnixFact]` (FIFOs, sockets, Unix permissions) runs on Linux and macOS, the Windows-only tests skip elsewhere, and
the systemd-creds test needs systemd 256 or newer (so it runs on developers' machines, not on the Ubuntu 22.04
runners).

## Releases

Pushing a tag `v<version>` (matching `<Version>` in `Directory.Build.props`) runs
`.github/workflows/release.yml`. It first checks that the tag matches the version and that the changelog has the
release's section, then runs the tests on every platform (`.github/workflows/tests.yml`, above). Only then does it
build, all on one Ubuntu runner type, since nothing depends on the machine that builds: the Linux x86-64 and ARM64
archives with their `.deb` and `.rpm` (`make dist`, `make packages`), and the Windows and macOS archives
(`make portable`). Each platform's files are then smoke-tested on that platform's own runner, as a user downloads
them: every archive runs `version`, `help` and `session status`; on Linux (Ubuntu 22.04, the oldest supported base)
also the installer, the `.deb` on the runner and the `.rpm` in a Fedora container; on Apple Silicon also the code
signatures. It publishes them all with `SHA256SUMS` as a GitHub release (not marked as a pre-release). For the workflow to read the `Proton.*`
packages, each of the four packages must grant this repository read access (package settings, **Manage Actions
access**).

The release notes are the version's section of `docs/CHANGELOG.md`, followed by a link to the full list of changes since
the previous version and the notice that it is unofficial and provided as is; `packaging/release-notes.sh <version>` prints them. Before tagging, change
the version's heading from `Unreleased` to the release date (`## [0.2.7] - 2026-11-27`): the workflow refuses a tag
whose section is missing or still marked `Unreleased`, before building anything.

**Pre-releases.** A tag with a suffix after the version, such as `v0.4.0-rc.1` while `Directory.Build.props` says
`0.4.0`, makes a pre-release. It goes through the same checks, builds and, apart from one platform (below), tests and
smoke tests, built as `0.4.0-rc.1`: `protondrive version` and the archive names say so, and the `.deb` and `.rpm` are
`0.4.0~rc.1`, which package managers sort before `0.4.0`. Proton is told `0.4.0-beta` (`x-pm-appversion` allows only a
release number and a channel). It is published as a GitHub pre-release, so it is not the Latest release, with the
notes of the `0.4.0` section, which may still be marked `Unreleased`, and a line saying it is a pre-release. It is not
published to npm, and the AUR package is not updated. It skips the tests and the smoke test on macOS on Apple Silicon,
whose runners can keep a job waiting for a long time: the `osx-arm64` archive and npm package are still built and
published, but only a release checks them on a Mac. A suffix has only letters, digits and dots (`rc.1`, `beta.2`). To
make one:

```bash
git tag v0.4.0-rc.1
git push origin v0.4.0-rc.1
```

`make dist`, `make packages`, `make portable` and `make npm` take the same `VERSION=0.4.0-rc.1` to build one locally.

**npm.** Each platform's build job also packs the npm packages (`make npm`), and the smoke tests install them from
those files with `npm install --offline` and check that `protondrive` runs and passes on its exit code. After the
GitHub release of a release (not a pre-release, like the AUR package), the `npm` job publishes the six platform
packages `@nskylabs/protondrive-cli-<rid>`, then `@nskylabs/protondrive-cli`, which lists them as
`optionalDependencies`: npm installs only the one whose `os`, `cpu` and `libc` match. Each is published with
provenance. It goes to the `latest` dist-tag. A version already on npm is skipped, so a failed job can be re-run. It
publishes with npm's **trusted publishing**: on npmjs.com, each of the seven packages has this repository and
`release.yml` as its trusted publisher (package **Settings**, **Trusted Publisher**, GitHub Actions), and npm accepts
the workflow run's GitHub identity, with no secret. A package can name a trusted publisher only once it exists, so the
first versions were published with the repository secret `NPM_TOKEN`, a token that can publish to the `@nskylabs`
scope. npm uses the token while the secret is set; delete the secret, and the token on npmjs.com, once every package
has its trusted publisher. npm revokes tokens that publish without two-factor authentication in January 2027 anyway.

**MCP Registry.** Once the npm packages are out, the `mcp-registry` job lists the MCP server in the
[MCP Registry](https://registry.modelcontextprotocol.io) as `io.github.NSky/protondrive`. It publishes `server.json`
from the repository root, with this release's version filled in, using `mcp-publisher` (a pinned release, checked
against its SHA-256 by `packaging/mcp-registry/install-mcp-publisher.sh`). The registry checks that the npm package
`@nskylabs/protondrive-cli` names the server in its `mcpName` field, which `packaging/npm/stage.mjs` copies from
`server.json`. `mcp-publisher` signs in with the workflow run's GitHub identity (OIDC), which may publish in the NSky
organization's namespace; no secret is needed. A version the registry already has is skipped, so the job can be
re-run. Pre-releases are not listed. Check the server description with `mcp-publisher validate` after changing
`server.json`; the registry allows 100 characters.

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

## Projects

All namespaces start with `NSkyLabs.ProtonDrive`.

| Project | Contents |
| --- | --- |
| `src/ProtonDrive.Core` | Library: login and session, Drive navigation, the file operations (list, move, delete, upload, download, ...). No console output |
| `src/ProtonDrive.Sync` | Library: the sync engine (state database, local and remote scanning, planner, executor, watch mode) and the synced folders. No console output |
| `src/ProtonDrive.Cli` | The `protondrive` command and its MCP server: argument parsing, prompts, progress and messages, on top of the two libraries |
| `tests/ProtonDrive.Tests` | Unit tests of the libraries |
| `tests/ProtonDrive.Cli.Tests` | Unit tests of the command: messages, exit codes, prompts, the MCP tools |
