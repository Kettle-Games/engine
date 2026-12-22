<#
.SYNOPSIS
  Bards on Kettle in one command: converts the Bards Unity project (only read, never changed), builds the game for
  this PC, then plays it or opens it in the Studio editor.

.EXAMPLE
  .\try-bards.ps1                      # finds C:\Projects\bards, converts, builds, then asks: play or Studio
  .\try-bards.ps1 D:\Work\bards -Play  # Bards somewhere else; play straight away
  .\try-bards.ps1 -Studio -Reuse       # open the last build in the Studio editor, without converting again
  .\try-bards.ps1 -Share               # edit together: the Studio in a session, and a link for the others
  .\try-bards.ps1 -Join kettle://join/192.168.1.20:7777/...   # join the session that link names

.NOTES
  The converted project and the built game go in %LOCALAPPDATA%\Kettle\bards (or -Out), never in Bards or in this
  repository. See TryBards.md. This finds Kettle's engine (KETTLE_ENGINE, else the engine repository beside this one)
  and Bards, and hands Bards to `kettle try` with Bards' name and port (this folder); `kettle try` works for any Unity
  project.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)] [string] $Bards,
    [string] $Out,
    [switch] $Play,
    [switch] $Studio,
    [switch] $BuildOnly,
    # edit together: open the Studio editor in a session other machines join (prints the link they need)
    [switch] $Share,
    # join a session from the link the sharing machine printed (kettle://join/...)
    [string] $Join,
    [switch] $Reuse,
    # stop after checking what's needed (used by the engine's checks)
    [switch] $CheckOnly
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

function Fail([string] $message) {
    Write-Host "error: $message" -ForegroundColor Red
    exit 1
}

# 0. Kettle's engine folder (the one holding Kettle.slnx): KETTLE_ENGINE, else the engine repository beside this one
$engine = $null
$engineTried = @()
foreach ($c in @($env:KETTLE_ENGINE, (Join-Path $here (Join-Path '..' (Join-Path 'engine' 'engine'))), (Join-Path $here (Join-Path '..' '..')))) {
    if (-not $c) { continue }
    $engineTried += $c
    if (Test-Path -LiteralPath (Join-Path $c 'Kettle.slnx')) { $engine = (Resolve-Path -LiteralPath $c).Path; break }
}
if (-not $engine) {
    Fail ("couldn't find Kettle's engine. Looked in:`n  " + ($engineTried -join "`n  ") +
          "`n  Clone https://github.com/Kettle-Games/engine beside this folder, or set KETTLE_ENGINE to its engine folder.")
}

# 1. the .NET 10 SDK
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Fail ("the .NET 10 SDK isn't installed (there's no 'dotnet' command).`n" +
          "  Install the .NET 10 SDK (x64) from https://dotnet.microsoft.com/download/dotnet/10.0,`n" +
          "  then open a new PowerShell window and run this again.")
}
$sdks = @(& dotnet --list-sdks 2>$null)
$sdk10 = $sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 10 }
if (-not $sdk10) {
    $have = if ($sdks.Count) { ($sdks -join '; ') } else { 'none' }
    Fail ("Kettle needs the .NET 10 SDK; this PC has: $have.`n" +
          "  Install the .NET 10 SDK (x64) from https://dotnet.microsoft.com/download/dotnet/10.0, then run this again.")
}

# 2. on Windows, Microsoft's C++ linker: the game is compiled ahead of time (NativeAOT), which links with it
$onWindows = ($env:OS -eq 'Windows_NT')
# sharing or joining opens the Studio editor only: no game is built, so the C++ tools aren't needed
$together = $Share -or $Join
if ($onWindows -and -not $together) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vc = $null
    if (Test-Path $vswhere) {
        $vc = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if (-not $vc) {
        Fail ("building the game needs Microsoft's C++ build tools, and none were found.`n" +
              "  Install 'Build Tools for Visual Studio' (2022 or 2026) from https://visualstudio.microsoft.com/downloads/`n" +
              "  with the 'Desktop development with C++' workload (or add that workload to your Visual Studio),`n" +
              "  then run this again.")
    }
}

# 3. Bards: the folder given, else KETTLE_BARDS, C:\Projects\bards or a bards folder beside this repository
function Test-UnityProject([string] $dir) {
    return (Test-Path -LiteralPath (Join-Path $dir 'Assets') -PathType Container) -and
           (Test-Path -LiteralPath (Join-Path $dir 'ProjectSettings') -PathType Container)
}
if ($Bards) {
    if (-not (Test-Path -LiteralPath $Bards -PathType Container)) {
        Fail "no folder at $Bards. Give the Bards Unity project's folder (the one holding Assets and ProjectSettings)."
    }
    $Bards = (Resolve-Path -LiteralPath $Bards).Path
    if (-not (Test-UnityProject $Bards)) {
        Fail "$Bards isn't a Unity project: it has no Assets and ProjectSettings folders. Give the Bards folder itself."
    }
} else {
    $tried = @()
    $candidates = @()
    if ($env:KETTLE_BARDS) { $candidates += $env:KETTLE_BARDS }
    if ($onWindows) { $candidates += 'C:\Projects\bards' }
    $candidates += (Join-Path $here (Join-Path '..' 'bards'))
    foreach ($c in $candidates) {
        $tried += $c
        if ((Test-Path -LiteralPath $c -PathType Container) -and (Test-UnityProject $c)) { $Bards = (Resolve-Path -LiteralPath $c).Path; break }
    }
    if (-not $Bards) {
        Fail ("couldn't find Bards. Looked in:`n  " + ($tried -join "`n  ") +
              "`n  Give its folder: .\try-bards.ps1 <folder>   (or set KETTLE_BARDS)")
    }
}

$picked = @($Play, $Studio, $BuildOnly, $Share, [bool]$Join) | Where-Object { $_ }
if ($picked.Count -gt 1) { Fail 'choose one of -Play, -Studio, -BuildOnly, -Share and -Join.' }
if ($Join -and $Join -notmatch '^kettle://join/') { Fail "-Join takes the link the sharing machine printed (kettle://join/...), not '$Join'." }

if ($CheckOnly) {
    Write-Host "ready: .NET SDK $(($sdk10 | Select-Object -First 1) -replace ' .*', ''), Bards at $Bards"
    exit 0
}

# 4. kettle try with Bards' name and port: convert, build, then play or open the Studio editor
# Bards' port is this folder (port.json, its replacements)
$port = $here
$kettleArgs = @('try', $Bards, '--name', 'Bards', '--port', $port)
if ($Out) { $kettleArgs += @('--out', $Out) }
if ($Play) { $kettleArgs += '--play' }
if ($Studio) { $kettleArgs += '--studio' }
if ($BuildOnly) { $kettleArgs += '--build-only' }
if ($Share) { $kettleArgs += '--share' }
if ($Join) { $kettleArgs += @('--join', $Join) }
if ($Reuse) { $kettleArgs += '--reuse' }
$env:KETTLE_TRY_COMMAND = (Join-Path $here 'try-bards.ps1')
$env:KETTLE_JOIN_COMMAND = (Join-Path $here 'try-bards.ps1')
Write-Host 'compiling the Kettle editor (a minute or two the first time)...'
& dotnet run --project (Join-Path $engine 'hosts/Editor') -c Release -- @kettleArgs
exit $LASTEXITCODE
