#!/bin/sh
# Downloads a pinned mcp-publisher release (the MCP Registry's publishing tool) into <dir> and checks it against the
# SHA-256 recorded here. Used by .github/workflows/release.yml to list the MCP server in the MCP Registry.
#
#   install-mcp-publisher.sh <dir>      installs <dir>/mcp-publisher
#
# To update: change MCP_PUBLISHER_VERSION and the two hashes, taken from that release's
# registry_<version>_checksums.txt (https://github.com/modelcontextprotocol/registry/releases).

set -eu

MCP_PUBLISHER_VERSION=1.8.21
SHA256_AMD64=ca2e5b24e8fc2718be4bb58ab086b39b7d60c79840c24b2057bc3f36d6ab2a59
SHA256_ARM64=5ee87144125cd110c87901a464adad49c56ab10476ad86f66ba80c2d7425dfe7

dir=${1:?usage: install-mcp-publisher.sh <dir>}

case "$(uname -m)" in
    x86_64|amd64) arch=amd64; sha=$SHA256_AMD64 ;;
    aarch64|arm64) arch=arm64; sha=$SHA256_ARM64 ;;
    *) echo "install-mcp-publisher.sh: unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

archive=mcp-publisher_linux_${arch}.tar.gz
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

curl -fsSL -o "$work/$archive" \
    "https://github.com/modelcontextprotocol/registry/releases/download/v${MCP_PUBLISHER_VERSION}/${archive}"
echo "$sha  $work/$archive" | sha256sum -c --quiet -
mkdir -p "$dir"
tar -xzf "$work/$archive" -C "$work" mcp-publisher
install -m 755 "$work/mcp-publisher" "$dir/mcp-publisher"
"$dir/mcp-publisher" --help > /dev/null
echo "Installed mcp-publisher $MCP_PUBLISHER_VERSION into $dir"
