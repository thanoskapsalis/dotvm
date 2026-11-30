#!/bin/sh
# Installs dotvm on Linux and macOS.
#
#   curl -fsSL https://github.com/thanoskapsalis/dotvm/releases/latest/download/install.sh | sh
#
# Options (or environment variables):
#   --version <tag>     Release tag to install (DOTVM_VERSION, default: latest)
#   --repo <owner/name> GitHub repository (DOTVM_REPO)
#   --binary <path>     Install a local dotvm binary instead of downloading one
#   --prefix <dir>      Install directory (DOTVM_INSTALL_DIR, default: /usr/local/bin)
#   --uninstall         Remove dotvm (does not touch installed .NET SDKs)
set -eu

REPO="${DOTVM_REPO:-thanoskapsalis/dotvm}"
VERSION="${DOTVM_VERSION:-latest}"
INSTALL_DIR="${DOTVM_INSTALL_DIR:-/usr/local/bin}"
BINARY=""
UNINSTALL=0

say() { printf '%s\n' "dotvm-install: $*"; }
die() { printf '%s\n' "dotvm-install: error: $*" >&2; exit 1; }

while [ $# -gt 0 ]; do
    case "$1" in
        --version) VERSION="${2:?--version needs a value}"; shift 2 ;;
        --repo) REPO="${2:?--repo needs a value}"; shift 2 ;;
        --binary) BINARY="${2:?--binary needs a value}"; shift 2 ;;
        --prefix) INSTALL_DIR="${2:?--prefix needs a value}"; shift 2 ;;
        --uninstall) UNINSTALL=1; shift ;;
        -h|--help) sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) die "unknown option: $1" ;;
    esac
done

# Run a command as root when the target isn't writable.
SUDO=""
if [ ! -w "$INSTALL_DIR" ] && [ "$(id -u)" -ne 0 ]; then
    if [ -d "$INSTALL_DIR" ] || [ ! -w "$(dirname "$INSTALL_DIR")" ]; then
        command -v sudo >/dev/null 2>&1 || die "$INSTALL_DIR is not writable and sudo is not available. Re-run as root."
        SUDO="sudo"
    fi
fi

TARGET="$INSTALL_DIR/dotvm"

if [ "$UNINSTALL" -eq 1 ]; then
    if [ -e "$TARGET" ]; then
        $SUDO rm -f "$TARGET"
        say "removed $TARGET (installed .NET SDKs were left alone; remove them first with 'dotvm remove')"
    else
        say "dotvm is not installed in $INSTALL_DIR"
    fi
    exit 0
fi

# ---- detect platform -------------------------------------------------------
case "$(uname -s)" in
    Linux) OS=linux ;;
    Darwin) OS=osx ;;
    *) die "unsupported OS $(uname -s). On Windows use install.ps1." ;;
esac

case "$(uname -m)" in
    x86_64|amd64) ARCH=x64 ;;
    aarch64|arm64) ARCH=arm64 ;;
    *) die "unsupported CPU architecture $(uname -m). dotvm supports x64 and arm64." ;;
esac

# Apple Silicon running this script under Rosetta still gets the native build.
if [ "$OS" = osx ] && [ "$ARCH" = x64 ] && [ "$(sysctl -n sysctl.proc_translated 2>/dev/null || echo 0)" = 1 ]; then
    ARCH=arm64
fi

if [ "$OS" = linux ] && ls /lib/ld-musl-* >/dev/null 2>&1; then
    die "musl-based distributions (e.g. Alpine) are not supported yet."
fi

RID="$OS-$ARCH"

TMP="$(mktemp -d 2>/dev/null || mktemp -d -t dotvm)"
trap 'rm -rf "$TMP"' EXIT INT TERM

# ---- get the binary --------------------------------------------------------
if [ -n "$BINARY" ]; then
    [ -f "$BINARY" ] || die "binary not found: $BINARY"
    cp "$BINARY" "$TMP/dotvm"
else
    [ -n "$REPO" ] || die "set the GitHub repository with --repo <owner/name> or DOTVM_REPO."

    if [ "$VERSION" = latest ]; then
        BASE="https://github.com/$REPO/releases/latest/download"
    else
        BASE="https://github.com/$REPO/releases/download/$VERSION"
    fi
    ARCHIVE="dotvm-$RID.tar.gz"

    download() {
        if command -v curl >/dev/null 2>&1; then
            curl -fsSL --proto '=https' --tlsv1.2 -o "$2" "$1"
        elif command -v wget >/dev/null 2>&1; then
            wget -q --https-only -O "$2" "$1"
        else
            die "curl or wget is required."
        fi
    }

    say "downloading $BASE/$ARCHIVE"
    download "$BASE/$ARCHIVE" "$TMP/$ARCHIVE" || die "download failed. Is there a release for $RID?"
    download "$BASE/$ARCHIVE.sha512" "$TMP/$ARCHIVE.sha512" || die "checksum download failed."

    EXPECTED="$(cut -d ' ' -f 1 < "$TMP/$ARCHIVE.sha512" | tr 'A-F' 'a-f')"
    if command -v sha512sum >/dev/null 2>&1; then
        ACTUAL="$(sha512sum "$TMP/$ARCHIVE" | cut -d ' ' -f 1)"
    else
        ACTUAL="$(shasum -a 512 "$TMP/$ARCHIVE" | cut -d ' ' -f 1)"
    fi
    [ "$EXPECTED" = "$ACTUAL" ] || die "SHA-512 mismatch for $ARCHIVE; refusing to install."
    say "checksum verified"

    tar -xzf "$TMP/$ARCHIVE" -C "$TMP"
    [ -f "$TMP/dotvm" ] || die "archive does not contain dotvm."
fi

chmod 755 "$TMP/dotvm"
"$TMP/dotvm" --version >/dev/null 2>&1 || die "the dotvm binary does not run on this machine ($RID)."

# ---- install ---------------------------------------------------------------
$SUDO mkdir -p "$INSTALL_DIR"
$SUDO cp "$TMP/dotvm" "$TARGET.new"
$SUDO chmod 755 "$TARGET.new"
$SUDO mv -f "$TARGET.new" "$TARGET"

say "installed dotvm $("$TARGET" --version) to $TARGET"
case ":$PATH:" in
    *":$INSTALL_DIR:"*) ;;
    *) say "note: $INSTALL_DIR is not on your PATH" ;;
esac
say "try: dotvm list sdks"
