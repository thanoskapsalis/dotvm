# AGENTS.md — dotvm

Guidance for coding agents (and humans) working on this repository. This file is the
source of truth for scope and design decisions. If code and this file disagree, raise
it with the user before changing either.

## What dotvm is

`dotvm` is a cross-platform CLI that installs, lists and removes .NET SDKs **in the
system's default .NET location**, using one command syntax on Windows, Linux and macOS.

The problem it solves: installing a specific .NET SDK is a different process on every
OS (different download, installer type, path, uninstall method). With dotvm a developer
types the same command everywhere:

```
dotvm install 10.0.303
```

### What dotvm is NOT

- **Not an nvm-style version switcher.** There is no `use` command, no shims, no
  per-shell switching. .NET SDKs live side by side in one root and `global.json`
  already selects the SDK per project. dotvm only manages what is installed.
- Not a CI/provisioning tool (interactive developer use is the target).
- Not a runtime manager in v1 (SDKs only; see Open questions).

## Commands (v1)

| Command | Behavior |
|---|---|
| `dotvm install <spec>` | Resolve `<spec>` to one SDK version and install it. |
| `dotvm install` | Read `global.json` (cwd, then parent dirs, same as `dotnet`) and install the **exact** `sdk.version` listed. `rollForward` is ignored. No `global.json` → error. |
| `dotvm list sdks` | List installed SDKs (see "List output"). |
| `dotvm remove <version>` | Remove one exact SDK version. |

### Version specs (`install`)

| Spec | Example | Resolves to |
|---|---|---|
| Exact | `10.0.303` | Exactly that SDK. Error if it doesn't exist. |
| Major | `10` | Latest stable SDK in the 10.0 channel. |
| Feature band | `10.0.3xx` | Latest stable SDK in the 10.0.3xx band. |

Stable releases only. Previews, RCs and nightlies are **out of scope for v1**, as are
`latest`, `lts` and `@` syntax. Reject them with a clear error.

### List output

Each row shows: version, architecture, install source (`msi`/`exe`, `pkg`, `dotvm`,
`dnf`/`apt`, `visual-studio`, `unknown`), and whether dotvm can remove it.

## Platform behavior

| | Windows | macOS | Linux |
|---|---|---|---|
| Install root | `C:\Program Files\dotnet` | `/usr/local/share/dotnet` | `/usr/local/share/dotnet` (same as macOS) |
| Install method | **winget** if installed; otherwise official SDK `.exe` | official `.pkg` via `installer -pkg <file> -target /` | official `.tar.gz` extracted into the install root |
| Remove method | **winget** if installed; otherwise port of dotnet-core-uninstall logic (MSI-aware) | Port of dotnet-core-uninstall logic | dotvm's own: delete `sdk/<version>` (+ orphaned components) |
| PATH | Handled by installer | Handled by installer | Symlink `/usr/local/bin/dotnet` → install root; write `/etc/dotnet/install_location` |

### Windows details
- **First step of every Windows install/remove: check whether winget is installed**
  (`winget --version` succeeds). winget is the preferred backend because it is a
  mature, ready-made tool.
- **winget present:**
  - Install: `winget install --id Microsoft.DotNet.SDK.<major> --version <exact> --exact --silent --accept-package-agreements --accept-source-agreements`
  - Remove: `winget uninstall --id Microsoft.DotNet.SDK.<major> --version <exact> --exact --silent`
  - dotvm still resolves the spec (`10`, `10.0.3xx`) to an exact version itself using
    Microsoft's release metadata, then passes that exact version to winget.
  - If winget's repo does not contain the exact version, fall back to direct download.
  - **Verify in M2:** how winget behaves when several patches of the same major
    (same package id) are installed side by side, especially for `uninstall --version`.
- **winget not present (same approach as macOS):** download the official installer to a
  fresh temp dir, verify SHA-512, run `/install /quiet /norestart`, **always delete the
  temp dir** (also on failure). Removal uses the ported dotnet-core-uninstall logic.
- Visual Studio protection applies to both backends: check before calling winget.
- Exit code `3010` = success, reboot required → report it to the user. Don't reboot.

### macOS details
- Do **not** use Homebrew: it refuses to run as root, and its casks don't give exact patch versions.

### Linux details
- If a distro-packaged .NET is detected (dnf/apt-owned `/usr/lib64/dotnet`,
  `/usr/lib/dotnet`, or `/usr/share/dotnet` owned by a package), **warn** that dotvm's
  install will take precedence (`/usr/local/bin` comes before `/usr/bin` on PATH) and
  ask for confirmation. Never modify package-manager-owned files.
- glibc only in v1. musl/Alpine is deferred.

## Cross-cutting rules

- **Admin required.** `install` and `remove` need admin/root. Unix: if `geteuid() != 0`,
  tell the user to run `sudo dotvm ...`. Windows: relaunch the process with admin rights (UAC) for
  install/remove. `list` should work without admin.
- **Architecture** is detected automatically (`RuntimeInformation.OSArchitecture`).
  Supported: x64 and arm64. No x64-on-arm64 emulation installs in v1.
- **Version data** comes from Microsoft's release metadata
  (`https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json`
  → per-channel `releases.json`). Never scrape web pages.
- **Every download is verified** against the SHA-512 in `releases.json` before use.
  Mismatch → delete the file and fail.
- **Visual Studio protection.** If an SDK is likely used by Visual Studio (same
  heuristics as dotnet-core-uninstall), `remove` fails with an error that explains why.
  No `--force` in v1.
- **Removal only for SDKs dotvm can remove safely.** SDKs owned by dnf/apt or unknown
  sources are listed but `remove` refuses with an explanatory error.
- Temp files are always cleaned up, including on failure or Ctrl+C.

- **Linux prerequisites.** After an install, dotvm warns if libssl (OpenSSL 3/1.x) or ICU
  is missing. Fedora 45 ships OpenSSL 4 only by default; .NET needs `openssl3-libs`.
- **Testing without root.** `DOTVM_ROOT_PREFIX=/some/dir` relocates everything dotvm
  writes on Linux (root, link, install_location) under that folder and skips the root
  check. For development and tests only.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success (including "already installed") |
| 1 | Unexpected error (network, IO) |
| 2 | Invalid input (bad version spec, bad global.json) |
| 3 | Not found (version doesn't exist / not installed) |
| 4 | Needs admin/root |
| 5 | Refused (not removable, VS-protected, confirmation not given) |
| 6 | Verification failed (SHA-512 mismatch, unsafe archive, non-HTTPS URL) |
| 7 | Unsupported platform |
| 130 | Cancelled |

## Technology

- **C# / .NET 10 (LTS)**, published as **Native AOT single binaries**. dotvm must run
  on a machine with no .NET installed. Dev machines with only a newer runtime work
  because `RollForward=Major` is set in `Directory.Build.props`.
- Target RIDs: `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64`.
  AOT can't build for another OS, so CI builds each RID on its own OS runner.
- **All warnings are errors**, including trim/AOT analyzer warnings
  (`TreatWarningsAsErrors`, `IsAotCompatible` on libraries, `IlcTreatWarningsAsErrors`
  and `-warnaserror` on publish). Never suppress an IL2xxx/IL3xxx warning; fix it.
- AOT rules: no reflection-based serialization (use `System.Text.Json` source
  generators), no dynamic loading, regexes via `[GeneratedRegex]`.
- CLI parsing: `System.CommandLine` 2.0.
- Windows/macOS removal follows dotnet-core-uninstall's approach
  ([dotnet/cli-lab](https://github.com/dotnet/cli-lab), MIT): registered bundle
  uninstaller + "newest SDK per major.minor is VS-protected" on Windows; delete
  `sdk/<v>` + `pkgutil --forget` on macOS. dotvm does not shell out to
  `dotnet-core-uninstall`. If code is ever copied verbatim, add `THIRD-PARTY-NOTICES`.
- dotvm itself is distributed as GitHub release binaries
  (`dotvm-<rid>.tar.gz|zip` + `.sha512`) plus `install/install.sh` and
  `install/install.ps1` (both verify the SHA-512; `--binary` installs a local build).

### Layout

```
src/
  DotVm.Core/         # SdkVersion, VersionSpec, release metadata (source-gen JSON), SdkResolver,
                      # GlobalJson, Downloads (HTTPS-only + SHA-512), IPlatformInstaller
  DotVm.Platform/     # LinuxInstaller (+ TarGzExtractor, SdkManifest ref-counting),
                      # WindowsInstaller (winget / .exe), MacInstaller (.pkg), SdkDiscovery
  DotVm.Cli/          # Program.cs (System.CommandLine), DotVmApp (testable command logic)
tests/
  DotVm.Tests/             # unit tests: no network, no root; Linux installer tests use fake tarballs
  DotVm.Integration.Tests/ # live Microsoft metadata + real .NET 9 install into a temp root
                           # (opt-in: DOTVM_INTEGRATION=1; no root needed)
  e2e/linux-e2e.sh         # root, real system paths: install/run app/remove/reinstall
install/                   # install.sh (Linux/macOS), install.ps1 (Windows) for dotvm itself
.github/workflows/ci.yml   # tests on 3 OSes, AOT for 6 RIDs, Linux e2e, release on v* tags
```

OS-specific code stays behind `IPlatformInstaller` so resolution and CLI logic are
platform-agnostic and unit-testable.

### How the Linux installer stays safe

- Tarball entries are checked: no absolute paths, no `..`, no links escaping the folder.
- Extraction goes to a staging folder inside the root, then files are moved in. On
  failure every moved file is removed and replaced host files are restored.
- Each install writes `<root>/.dotvm/sdks/<version>.json` listing its components
  (`sdk/<v>`, `shared/<fw>/<v>`, `host/fxr/<v>`, ...) and whether dotvm owns each one.
  `remove` deletes a component only if dotvm owns it and no other dotvm SDK uses it.
- The root `dotnet` host is replaced only when the new SDK ships a newer hostfxr.
- Removing the last SDK removes the link, `install_location` and the (empty) root.

## Testing

```
dotnet test DotVm.slnx                                   # unit tests (all OSes)
DOTVM_INTEGRATION=1 dotnet test tests/DotVm.Integration.Tests   # live, downloads .NET 9
sudo tests/e2e/linux-e2e.sh /usr/local/bin/dotvm 9       # root, real paths (VM/container/CI)
```

- .NET 9 is the test major (the maintainer doesn't use it day-to-day).
- The root e2e can be run in a disposable Fedora container with podman:
  install `libicu openssl3-libs`, run `install/install.sh --binary ...`, then the e2e script.
- Every change must keep unit tests green on all OSes.

## Milestones / goals

1. **M1 — Core + Linux: done.** 120 unit tests, 3 live integration tests, root e2e
   passing on Fedora 45 (container) with real paths; install → run an app → remove →
   reinstall → remove of .NET 9 leaves nothing behind.
2. **M2 — Windows (code written, not yet run on Windows).** winget path + `.exe`
   fallback, registry-based uninstall, VS protection. To do: validate on real Windows
   (especially `winget uninstall --version` with several patches of one major), UAC
   relaunch (today: error asking for an elevated terminal), Windows e2e script.
3. **M3 — macOS (code written, not yet run on macOS).** `.pkg` install, delete +
   `pkgutil --forget`. To do: validate on real macOS, macOS e2e script.
4. **M4 — Distribution (pipeline written, not yet run on GitHub).** CI matrix,
   release packaging, install scripts. Repo: github.com/thanoskapsalis/dotvm (private). To do: first green CI run,
   first tagged release. While the repo is private, the `curl | sh` / `irm | iex`
   one-liners can't download release assets anonymously.

## Decided

- `install` of an already-installed version: no-op, exit 0.
- `install 11` when 11 only exists as preview: error "No stable .NET 11 SDK has been released yet" (exit 3).
- `install 10` installing a newer patch leaves older patches alone.
- `remove` takes an exact version only; `uninstall` is an alias.

## Open questions

- Runtimes: SDK-only for v1? If so, should `list sdks` become `list`?
- Deferred features: `latest`, `lts`, previews/nightlies, `update`, `--force`,
  musl, x64-on-arm64, runtime installs, `--json` output.
