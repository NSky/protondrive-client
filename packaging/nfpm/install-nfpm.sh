#!/bin/sh
# Downloads a pinned nfpm release into <dir> and checks it against the SHA-256 recorded here.
# Used by .github/workflows/release.yml; also handy for "make packages" on a machine without nfpm.
#
#   install-nfpm.sh <dir>      installs <dir>/nfpm
#
# To update: change NFPM_VERSION and the two hashes, taken from that release's checksums.txt.

set -eu

NFPM_VERSION=2.49.0
SHA256_X86_64=2afaa5ffb5e3493402e31e7c67a5a1fb42133e3f66fc315ca0051934125561c7
SHA256_ARM64=d4eee71839e92c68cbd3b101640bad32d2856fc551acae0635be9118e48c9d9c

dir=${1:?usage: install-nfpm.sh <dir>}

case "$(uname -m)" in
    x86_64|amd64) arch=x86_64; sha=$SHA256_X86_64 ;;
    aarch64|arm64) arch=arm64; sha=$SHA256_ARM64 ;;
    *) echo "install-nfpm.sh: unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

archive=nfpm_${NFPM_VERSION}_Linux_${arch}.tar.gz
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

curl -fsSL -o "$work/$archive" "https://github.com/goreleaser/nfpm/releases/download/v${NFPM_VERSION}/${archive}"
echo "$sha  $work/$archive" | sha256sum -c --quiet -
mkdir -p "$dir"
tar -xzf "$work/$archive" -C "$work" nfpm
install -m 755 "$work/nfpm" "$dir/nfpm"
"$dir/nfpm" --version > /dev/null
echo "Installed nfpm $NFPM_VERSION into $dir"
