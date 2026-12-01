<#
.SYNOPSIS
    Installs dotvm on Windows.

.DESCRIPTION
    Downloads the dotvm release for this machine (x64 or arm64), verifies its SHA-512,
    installs it to "$env:ProgramFiles\dotvm" and adds that folder to the machine PATH.
    Must run from an elevated (Administrator) PowerShell, because dotvm installs SDKs
    machine-wide.

    irm https://github.com/thanoskapsalis/dotvm/releases/latest/download/install.ps1 | iex

.PARAMETER Version
    Release tag to install. Default: latest.
.PARAMETER Repo
    GitHub repository (owner/name). Default: $env:DOTVM_REPO.
.PARAMETER Binary
    Install a local dotvm.exe instead of downloading one.
.PARAMETER InstallDir
    Install folder. Default: $env:ProgramFiles\dotvm.
.PARAMETER Uninstall
    Remove dotvm (installed .NET SDKs are left alone).
#>
[CmdletBinding()]
param(
    [string]$Version = $(if ($env:DOTVM_VERSION) { $env:DOTVM_VERSION } else { 'latest' }),
    [string]$Repo = $(if ($env:DOTVM_REPO) { $env:DOTVM_REPO } else { 'thanoskapsalis/dotvm' }),
    [string]$Binary,
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'dotvm'),
    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Say([string]$Message) { Write-Host "dotvm-install: $Message" }
function Die([string]$Message) { throw "dotvm-install: error: $Message" }

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Die 'run this from an elevated PowerShell (Run as administrator).'
}

function Get-MachinePath { [Environment]::GetEnvironmentVariable('Path', 'Machine') }
function Set-MachinePath([string]$Value) { [Environment]::SetEnvironmentVariable('Path', $Value, 'Machine') }

$target = Join-Path $InstallDir 'dotvm.exe'

if ($Uninstall) {
    if (Test-Path $target) { Remove-Item $target -Force }
    if ((Test-Path $InstallDir) -and -not (Get-ChildItem $InstallDir)) { Remove-Item $InstallDir }
    $parts = (Get-MachinePath) -split ';' | Where-Object { $_ -and ($_.TrimEnd('\') -ne $InstallDir.TrimEnd('\')) }
    Set-MachinePath ($parts -join ';')
    Say "removed dotvm (installed .NET SDKs were left alone; remove them first with 'dotvm remove')"
    return
}

# Native OS architecture. Don't use [RuntimeInformation]::OSArchitecture: Windows PowerShell 5.1 on
# older .NET Framework doesn't have it, and under StrictMode that fails with "property cannot be found".
# The machine environment key holds the native value even when PowerShell itself runs as x86 or as
# x64 emulated on arm64 (where $env:PROCESSOR_ARCHITECTURE would report the emulated architecture).
function Get-NativeArchitecture {
    $machineEnv = 'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    $value = [Microsoft.Win32.Registry]::GetValue($machineEnv, 'PROCESSOR_ARCHITECTURE', $null)
    if (-not $value) { $value = $env:PROCESSOR_ARCHITEW6432 }
    if (-not $value) { $value = $env:PROCESSOR_ARCHITECTURE }
    return $value
}

$nativeArch = Get-NativeArchitecture
$arch = switch ($nativeArch) {
    'AMD64' { 'x64' }
    'ARM64' { 'arm64' }
    default { Die "unsupported CPU architecture '$nativeArch'. dotvm supports x64 and arm64." }
}
$rid = "win-$arch"

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("dotvm-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $exe = Join-Path $tmp 'dotvm.exe'
    if ($Binary) {
        if (-not (Test-Path $Binary)) { Die "binary not found: $Binary" }
        Copy-Item $Binary $exe
    }
    else {
        if (-not $Repo) { Die 'set the GitHub repository with -Repo <owner/name> or $env:DOTVM_REPO.' }
        $base = if ($Version -eq 'latest') { "https://github.com/$Repo/releases/latest/download" } else { "https://github.com/$Repo/releases/download/$Version" }
        $archive = "dotvm-$rid.zip"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.ServicePointManager]::SecurityProtocol

        Say "downloading $base/$archive"
        Invoke-WebRequest -UseBasicParsing -Uri "$base/$archive" -OutFile (Join-Path $tmp $archive)
        Invoke-WebRequest -UseBasicParsing -Uri "$base/$archive.sha512" -OutFile (Join-Path $tmp "$archive.sha512")

        $expected = ((Get-Content (Join-Path $tmp "$archive.sha512") -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        $actual = (Get-FileHash -Algorithm SHA512 (Join-Path $tmp $archive)).Hash.ToLowerInvariant()
        if ($expected -ne $actual) { Die "SHA-512 mismatch for $archive; refusing to install." }
        Say 'checksum verified'

        Expand-Archive -Path (Join-Path $tmp $archive) -DestinationPath $tmp -Force
        if (-not (Test-Path $exe)) { Die 'archive does not contain dotvm.exe.' }
    }

    & $exe --version | Out-Null
    if ($LASTEXITCODE -ne 0) { Die "the dotvm binary does not run on this machine ($rid)." }

    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Copy-Item $exe $target -Force

    $parts = (Get-MachinePath) -split ';' | Where-Object { $_ }
    if (-not ($parts | Where-Object { $_.TrimEnd('\') -eq $InstallDir.TrimEnd('\') })) {
        Set-MachinePath ((@($parts) + $InstallDir) -join ';')
        Say "added $InstallDir to the machine PATH (open a new terminal to use it)"
    }
    $env:Path = "$env:Path;$InstallDir"

    Say "installed dotvm $(& $target --version) to $target"
    Say 'try: dotvm list sdks'
}
finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
