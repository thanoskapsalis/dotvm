# dotvm

Install, list and remove .NET SDKs with the same commands on Windows, macOS and Linux.

```
dotvm install 10.0.303     # exact version
dotvm install 10           # latest stable 10.0.x SDK
dotvm install 10.0.3xx     # latest SDK in the 3xx feature band
dotvm install              # the exact version in global.json
dotvm list sdks            # every SDK on the machine, where it came from, removable or not
dotvm remove 10.0.303      # remove one SDK
```

SDKs go to the system's default .NET location: `C:\Program Files\dotnet` (winget or
Microsoft's installer), `/usr/local/share/dotnet` on macOS (Microsoft's `.pkg`) and on
Linux (Microsoft's tarball, linked as `/usr/local/bin/dotnet`). Every download is checked
against Microsoft's published SHA-512. `install` and `remove` need admin/root.
SDKs installed by something else (dnf/apt, Homebrew, Visual Studio, per-user installs) are
listed but never modified.

## Install dotvm

Linux / macOS:

```sh
curl -fsSL https://github.com/thanoskapsalis/dotvm/releases/latest/download/install.sh | sh
```

Windows (elevated PowerShell):

```powershell
irm https://github.com/thanoskapsalis/dotvm/releases/latest/download/install.ps1 | iex
```

## Build from source

```sh
dotnet test DotVm.slnx
dotnet publish src/DotVm.Cli -c Release -r linux-x64 -o out   # Native AOT; needs clang on Linux
sudo sh install/install.sh --binary out/dotvm
```

See [AGENTS.md](AGENTS.md) for the design, decisions and roadmap.
