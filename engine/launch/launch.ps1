<#
  What the double-click launchers run: Kettle Editor.cmd at the top of this repository, and a game's own launchers in
  its repository beside this one (a port's "Play" and "Studio" launchers pass -Port <its folder>). It brings this copy,
  and the game's, up to date with GitHub, makes sure the .NET 10 SDK (and, to build a game, Microsoft's C++ build
  tools) are installed, offering to install them, then starts what was asked.
#>
param([ValidateSet('Editor', 'Play', 'Studio')] [string] $What = 'Editor', [string] $Port)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
# the games' repositories sit beside the engine's (C:\Projects\engine, C:\Projects\meadow, ...)
$beside = Split-Path -Parent $root
if ($What -ne 'Editor') {
    if (-not $Port -or -not (Test-Path -LiteralPath (Join-Path $Port 'port.json'))) {
        throw "Play and Studio need a port folder (one with port.json): launch.ps1 $What -Port <folder>"
    }
    $Port = (Resolve-Path -LiteralPath $Port).Path
}
$host.UI.RawUI.WindowTitle = "Kettle - $What"

function Say([string] $text) { Write-Host $text -ForegroundColor Cyan }
function Ask([string] $question) {
    $a = Read-Host "$question [Y/n]"
    return ($a -eq '' -or $a -match '^[yY]')
}
function Refresh-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

# 1. Up to date with GitHub's main: this copy, and the game's. Local changes are never touched: then the update is skipped.
function Update-Copy([string] $dir, [string] $what) {
    if (-not (Test-Path -LiteralPath (Join-Path $dir '.git'))) { return }
    $ErrorActionPreference = 'Continue'
    try {
        Say "Getting the latest $what..."
        git -C $dir fetch -q origin main 2>$null
        if ($LASTEXITCODE -ne 0) { throw 'offline' }
        $dirty = git -C $dir status --porcelain --untracked-files=no
        $branch = git -C $dir rev-parse --abbrev-ref HEAD
        if ($dirty) {
            Write-Host "$dir has local changes, so it was not updated." -ForegroundColor Yellow
        } elseif ($branch -ne 'main') {
            git -C $dir show-ref -q --verify refs/heads/main
            if ($LASTEXITCODE -eq 0) { git -C $dir checkout -q main } else { git -C $dir checkout -q -b main --track origin/main }
            git -C $dir merge -q --ff-only origin/main
        } else {
            git -C $dir merge -q --ff-only origin/main
        }
    } catch {
        Write-Host "Could not reach GitHub; starting the copy of $what you have." -ForegroundColor Yellow
    }
    $ErrorActionPreference = 'Stop'
}
if (Get-Command git -ErrorAction SilentlyContinue) {
    Update-Copy $root 'Kettle'
    if ($Port) { Update-Copy $Port (Split-Path -Leaf $Port) }
}

# 2. The .NET 10 SDK.
function Has-Sdk10 {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    return [bool](@(& dotnet --list-sdks 2>$null) | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 10 })
}
if (-not (Has-Sdk10)) {
    if ((Get-Command winget -ErrorAction SilentlyContinue) -and (Ask 'Kettle needs the .NET 10 SDK. Install it now?')) {
        winget install --id Microsoft.DotNet.SDK.10 -e --accept-package-agreements --accept-source-agreements
        Refresh-Path
    }
    if (-not (Has-Sdk10)) {
        Start-Process 'https://dotnet.microsoft.com/download/dotnet/10.0'
        throw 'Install the .NET 10 SDK (x64) from the page that just opened, then double-click this again.'
    }
}

# 3. A game is built ahead of time for this PC, which needs Microsoft's C++ build tools.
if ($What -ne 'Editor') {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    function Has-Cpp { (Test-Path $vswhere) -and (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath) }
    if (-not (Has-Cpp)) {
        if ((Get-Command winget -ErrorAction SilentlyContinue) -and (Ask "Building the game needs Microsoft's C++ build tools (a few GB). Install them now?")) {
            winget install --id Microsoft.VisualStudio.2022.BuildTools -e --accept-package-agreements --accept-source-agreements `
                --override '--quiet --wait --norestart --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended'
        }
        if (-not (Has-Cpp)) {
            Start-Process 'https://visualstudio.microsoft.com/downloads/'
            throw "Install 'Build Tools for Visual Studio' with 'Desktop development with C++' from the page that just opened, then double-click this again."
        }
    }
}

# 4. Start it.
Set-Location $root
switch ($What) {
    'Editor' {
        # the editor saves every change as it's made: it works on a copy of Meadow (the clone beside this one, or
        # KETTLE_MEADOW), so the clone stays clean
        $meadow = Join-Path $env:LOCALAPPDATA 'Kettle\Meadow'
        if (-not (Test-Path -LiteralPath $meadow)) {
            $from = if ($env:KETTLE_MEADOW) { $env:KETTLE_MEADOW } else { Join-Path $beside 'meadow' }
            # until Meadow has its own repository, it is still in this one
            if (-not $env:KETTLE_MEADOW -and -not (Test-Path -LiteralPath $from)) { $from = Join-Path $root 'engine\games\Meadow' }
            if (-not (Test-Path -LiteralPath (Join-Path $from 'kettle.project.json'))) {
                throw "Meadow isn't at $from. Double-click Get Kettle.cmd (it fetches Meadow beside Kettle), or set KETTLE_MEADOW."
            }
            Say "Copying the Meadow example to $meadow..."
            Copy-Item -Recurse -LiteralPath $from -Destination $meadow
            Remove-Item -Recurse -Force -LiteralPath (Join-Path $meadow '.git') -ErrorAction SilentlyContinue
        }
        Say 'Starting the Kettle editor (the first start builds it, which takes a minute or two)...'
        & dotnet run --project (Join-Path $root 'engine\hosts\Editor') -c Release -- --project $meadow
    }
    { $_ -in 'Play', 'Studio' } {
        # kettle try with the port: it finds the Unity project from port.json's sources, converts it (only read), builds
        # the game for this PC, then plays it or opens it in the Studio editor
        $name = Split-Path -Leaf $Port
        Say "Converting and building $name, then $(if ($What -eq 'Play') { 'playing' } else { 'opening it in the editor' }) (the first time takes several minutes)..."
        & dotnet run --project (Join-Path $root 'engine\hosts\Editor') -c Release -- try --port $Port $(if ($What -eq 'Play') { '--play' } else { '--studio' })
    }
}
if ($LASTEXITCODE) { exit $LASTEXITCODE }
