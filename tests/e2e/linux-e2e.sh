#!/bin/sh
# End-to-end test of dotvm on Linux using the REAL system paths
# (/usr/local/share/dotnet, /usr/local/bin/dotnet, /etc/dotnet/install_location).
# Must run as root. Run it in a VM/container/CI runner, or on a machine where you accept
# that .NET <major> is installed and removed system-wide.
#
#   sudo tests/e2e/linux-e2e.sh [path/to/dotvm] [major]
set -eu

DOTVM="${1:-dotvm}"
MAJOR="${2:-9}"
ROOT=/usr/local/share/dotnet
LINK=/usr/local/bin/dotnet

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
unset DOTNET_ROOT || true

step() { printf '\n=== %s\n' "$*"; }
fail() { printf 'E2E FAILED: %s\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "run as root (sudo $0 ...)"
command -v "$DOTVM" >/dev/null 2>&1 || [ -x "$DOTVM" ] || fail "dotvm not found: $DOTVM"

dotvm_sdks() { "$DOTVM" list sdks | awk '$3 == "dotvm" { print $1 }'; }
existing="$(dotvm_sdks | tr '\n' ' ')"

step "install $MAJOR"
"$DOTVM" install "$MAJOR" --yes
VERSION="$(dotvm_sdks | awk -v m="$MAJOR." 'index($0, m) == 1 { print; exit }')"
[ -n "$VERSION" ] || fail "dotvm list sdks does not show a dotvm-installed $MAJOR.x SDK"
echo "installed $VERSION"

step "verify layout"
[ -d "$ROOT/sdk/$VERSION" ] || fail "$ROOT/sdk/$VERSION missing"
[ "$(readlink "$LINK")" = "$ROOT/dotnet" ] || fail "$LINK does not point to $ROOT/dotnet"
[ "$(cat /etc/dotnet/install_location)" = "$ROOT" ] || fail "/etc/dotnet/install_location is wrong"
"$LINK" --list-sdks | grep -q "^$VERSION " || fail "dotnet --list-sdks does not show $VERSION"

step "build and run an app with the installed SDK"
APP="$(mktemp -d)"
trap 'rm -rf "$APP"' EXIT
printf '{ "sdk": { "version": "%s" } }\n' "$VERSION" > "$APP/global.json"
(cd "$APP" && "$LINK" new console -o hello --force >/dev/null && cd hello && "$LINK" run) | grep -q "Hello, World!" \
    || fail "dotnet new console + run failed"
echo "app ran"

step "install again is a no-op"
"$DOTVM" install "$VERSION" --yes | grep -q "already installed" || fail "second install was not a no-op"

step "remove"
"$DOTVM" remove "$VERSION" --yes
[ ! -d "$ROOT/sdk/$VERSION" ] || fail "$ROOT/sdk/$VERSION still exists"
dotvm_sdks | grep -qx "$VERSION" && fail "dotvm list sdks still shows $VERSION"
if [ -z "$existing" ]; then
    [ ! -e "$ROOT" ] || fail "$ROOT should be gone after removing the only SDK"
    [ ! -L "$LINK" ] || fail "$LINK should be gone"
    [ ! -e /etc/dotnet/install_location ] || fail "/etc/dotnet/install_location should be gone"
fi

step "reinstall exact version"
"$DOTVM" install "$VERSION" --yes
"$LINK" --version | grep -qx "$VERSION" || "$LINK" --list-sdks | grep -q "^$VERSION " || fail "reinstalled SDK not usable"

step "remove again"
"$DOTVM" remove "$VERSION" --yes
dotvm_sdks | grep -qx "$VERSION" && fail "$VERSION still listed"

printf '\nE2E PASSED: install, run, remove and reinstall of .NET SDK %s\n' "$VERSION"
