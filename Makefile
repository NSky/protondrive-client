# protondrive: build and install
#
#   make                      build a self-contained release for this machine (as your user)
#   sudo make install         install system-wide into /usr/local (PREFIX=/usr for distribution packages)
#   sudo make uninstall       remove it again
#   make dist                 build the release archive artifacts/protondrive-<version>-<rid>.tar.gz
#   make packages             after "make", also build the .deb and .rpm into artifacts/ (needs nfpm)
#   make portable RID=<rid>   build the Windows (.zip) or macOS (.tar.gz) archive: win-x64, win-arm64, osx-x64, osx-arm64
#   make npm                  after "make" or "make portable", pack the npm packages into artifacts/npm/ (needs Node.js)
#   make test                 run the unit tests
#
# Building needs the .NET 10 SDK and the NUGET_GITHUB_USER / NUGET_GITHUB_TOKEN variables (see README).
# The installed program does not need .NET: it is self-contained.
# Build as your user and install with sudo: "sudo make install" only copies what "make" built.

PREFIX        ?= /usr/local
SYSCONFDIR    ?= /etc
DESTDIR       ?=
CONFIGURATION ?= Release
DOTNET        ?= dotnet
NFPM          ?= nfpm
NODE          ?= node
NPM           ?= npm
# The npm package; each platform's program is published as <name>-<rid> (@nskylabs/protondrive-cli-linux-x64).
NPM_NAME      ?= @nskylabs/protondrive-cli

ARCH    := $(shell uname -m)
RID     ?= $(if $(filter x86_64 amd64,$(ARCH)),linux-x64,$(if $(filter aarch64 arm64,$(ARCH)),linux-arm64,unsupported-$(ARCH)))
# The version from Directory.Build.props, or a pre-release of it given on the command line (make dist VERSION=0.4.0-rc.1;
# release.yml does that for a v0.4.0-rc.1 tag). It names the archives and packages and is built into the program.
VERSION ?= $(shell sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
NAME    := protondrive-$(VERSION)-$(RID)
STAGE   := artifacts/$(NAME)
PKGROOT := artifacts/pkgroot
NFPM_ARCH := $(if $(filter linux-x64,$(RID)),amd64,$(if $(filter linux-arm64,$(RID)),arm64,unsupported))

.PHONY: all publish install uninstall dist packages portable npm test clean

all: publish

# Self-contained single-file build. The two native libraries (Proton crypto, SQLite) stay next to the
# executable instead of being bundled, so nothing is unpacked into users' home folders at run time.
publish:
	@case "$(RID)" in unsupported-*) echo "Unsupported architecture $(ARCH); set RID=linux-x64 or RID=linux-arm64" >&2; exit 1;; esac
	rm -rf $(STAGE)
	$(DOTNET) publish src/ProtonDrive.Cli -c $(CONFIGURATION) -r $(RID) --self-contained \
		-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none -p:Version=$(VERSION) \
		-o $(STAGE)/protondrive
	install -d $(STAGE)/systemd
	install -m 644 packaging/systemd/*.in $(STAGE)/systemd/
	install -d $(STAGE)/profile.d
	install -m 644 packaging/profile.d/protondrive.sh $(STAGE)/profile.d/
	install -m 755 packaging/install.sh $(STAGE)/
	install -m 644 README.md LICENSE $(STAGE)/
	install -d $(STAGE)/docs
	install -m 644 docs/COMMANDS.md docs/SYNC.md docs/MCP.md $(STAGE)/docs/
	echo "$(VERSION)" > $(STAGE)/VERSION
	@echo "Built $(STAGE). Install with: sudo make install"

# Deliberately not depending on "publish": under sudo there is usually no .NET SDK or NuGet token.
install:
	@test -x $(STAGE)/protondrive/protondrive || { echo "Nothing built for $(RID) yet: run 'make' first (as your user)." >&2; exit 1; }
	sh $(STAGE)/install.sh --prefix "$(PREFIX)" --sysconfdir "$(SYSCONFDIR)" --destdir "$(DESTDIR)"

uninstall:
	sh packaging/install.sh --uninstall --prefix "$(PREFIX)" --sysconfdir "$(SYSCONFDIR)" --destdir "$(DESTDIR)"

dist: publish
	tar -C artifacts -czf artifacts/$(NAME).tar.gz $(NAME)
	@echo "Created artifacts/$(NAME).tar.gz"

# The .deb and .rpm hold what install.sh puts into /usr; packaging/nfpm/nfpm.yaml lists the files.
# Like "install", this does not build: run "make" first. packaging/nfpm/install-nfpm.sh fetches nfpm if needed.
packages:
	@test -x $(STAGE)/protondrive/protondrive || { echo "Nothing built for $(RID) yet: run 'make' first." >&2; exit 1; }
	rm -rf $(PKGROOT)
	sh $(STAGE)/install.sh --prefix /usr --sysconfdir /etc --destdir "$(CURDIR)/$(PKGROOT)"
	VERSION=$(VERSION) NFPM_ARCH=$(NFPM_ARCH) \
		$(NFPM) package --config packaging/nfpm/nfpm.yaml --packager deb --target artifacts/
	VERSION=$(VERSION) NFPM_ARCH=$(NFPM_ARCH) \
		$(NFPM) package --config packaging/nfpm/nfpm.yaml --packager rpm --target artifacts/

# Windows and macOS: the program and its two native libraries, README, LICENSE and the docs, in one folder packed as
# artifacts/protondrive-<version>-<rid>.zip (Windows) or .tar.gz (macOS). There is no installer;
# `service enable` sets up background sync. It cross-builds from Linux: the SDK signs the macOS program ad hoc, which
# Apple Silicon requires, and the native libraries come signed in their packages.
portable:
	@case "$(RID)" in win-x64|win-arm64|osx-x64|osx-arm64) ;; *) echo "Set RID=win-x64, win-arm64, osx-x64 or osx-arm64" >&2; exit 1;; esac
	rm -rf $(STAGE) artifacts/$(NAME).zip artifacts/$(NAME).tar.gz
	$(DOTNET) publish src/ProtonDrive.Cli -c $(CONFIGURATION) -r $(RID) --self-contained \
		-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none -p:Version=$(VERSION) \
		-p:PublishReferencesDocumentationFiles=false -o $(STAGE)
	install -m 644 README.md LICENSE $(STAGE)/
	install -d $(STAGE)/docs
	install -m 644 docs/COMMANDS.md docs/SYNC.md docs/MCP.md $(STAGE)/docs/
	echo "$(VERSION)" > $(STAGE)/VERSION
	case "$(RID)" in \
		win-*) cd artifacts && zip -qr $(NAME).zip $(NAME) && echo "Created artifacts/$(NAME).zip" ;; \
		*) tar -C artifacts -czf artifacts/$(NAME).tar.gz $(NAME) && echo "Created artifacts/$(NAME).tar.gz" ;; \
	esac

# The npm packages for this RID: <name>-<rid> with the program and its native libraries, and <name> itself, the
# "protondrive" command that starts it (the same for every RID). Like "packages", this does not build: run "make"
# (Linux) or "make portable" first.
NPM_OUT     := artifacts/npm
NPM_PROGRAM := $(if $(filter linux-%,$(RID)),$(STAGE)/protondrive,$(STAGE))
npm:
	@test -f $(NPM_PROGRAM)/protondrive -o -f $(NPM_PROGRAM)/protondrive.exe || { echo "Nothing built for $(RID) yet: run 'make' or 'make portable' first." >&2; exit 1; }
	mkdir -p $(NPM_OUT)
	cd "$$($(NODE) packaging/npm/stage.mjs platform $(NPM_NAME) $(VERSION) $(RID) $(NPM_PROGRAM) $(NPM_OUT))" && \
		$(NPM) pack --silent --pack-destination "$(CURDIR)/$(NPM_OUT)"
	cd "$$($(NODE) packaging/npm/stage.mjs main $(NPM_NAME) $(VERSION) $(NPM_OUT))" && \
		$(NPM) pack --silent --pack-destination "$(CURDIR)/$(NPM_OUT)"
	@ls -l $(NPM_OUT)/*.tgz

test:
	$(DOTNET) run --project tests/ProtonDrive.Tests
	$(DOTNET) run --project tests/ProtonDrive.Cli.Tests

clean:
	rm -rf artifacts
	$(DOTNET) clean --nologo -v quiet
