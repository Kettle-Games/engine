<#
  What the double-click launchers at the top of the repository run (Kettle Editor.cmd, Play Bards.cmd,
  Bards in Studio.cmd). It brings this copy up to date with GitHub, makes sure the .NET 10 SDK (and, for Bards,
  Microsoft's C++ build tools) are installed, offering to install them, then starts what was asked.
#>
param([ValidateSet('Kettle', 'Editor', 'Play', 'Studio')] [string] $What = 'Kettle')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$host.UI.RawUI.WindowTitle = "Kettle - $What"

function Say([string] $text) { Write-Host $text -ForegroundColor Cyan }
function Ask([string] $question) {
    $a = Read-Host "$question [Y/n]"
    return ($a -eq '' -or $a -match '^[yY]')
}
function Refresh-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

# 1. Up to date with GitHub's main. Local changes are never touched: then the update is skipped.
if (Get-Command git -ErrorAction SilentlyContinue) {
    $ErrorActionPreference = 'Continue'
    try {
        Say 'Getting the latest Kettle...'
        git -C $root fetch -q origin main 2>$null
        if ($LASTEXITCODE -ne 0) { throw 'offline' }
        $dirty = git -C $root status --porcelain --untracked-files=no
        $branch = git -C $root rev-parse --abbrev-ref HEAD
        if ($dirty) {
            Write-Host 'This copy has local changes, so it was not updated.' -ForegroundColor Yellow
        } elseif ($branch -ne 'main') {
            git -C $root show-ref -q --verify refs/heads/main
            if ($LASTEXITCODE -eq 0) { git -C $root checkout -q main } else { git -C $root checkout -q -b main --track origin/main }
            git -C $root merge -q --ff-only origin/main
        } else {
            git -C $root merge -q --ff-only origin/main
        }
    } catch {
        Write-Host 'Could not reach GitHub; starting the copy you have.' -ForegroundColor Yellow
    }
    $ErrorActionPreference = 'Stop'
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

# 3. Bards is built ahead of time for this PC, which needs Microsoft's C++ build tools.
if ($What -in 'Play', 'Studio') {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    function Has-Cpp { (Test-Path $vswhere) -and (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath) }
    if (-not (Has-Cpp)) {
        if ((Get-Command winget -ErrorAction SilentlyContinue) -and (Ask "Building Bards needs Microsoft's C++ build tools (a few GB). Install them now?")) {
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
    'Kettle' {
        # the start window: recent projects, Open folder (a Unity project is converted on the way in), New project
        Say 'Starting Kettle (the first start builds it, which takes a minute or two)...'
        & dotnet run --project (Join-Path $root 'engine\hosts\Editor') -c Release
    }
    'Editor' {
        # the editor saves every change as it's made: it works on a copy of Meadow, so this copy of Kettle stays clean
        $meadow = Join-Path $env:LOCALAPPDATA 'Kettle\Meadow'
        if (-not (Test-Path -LiteralPath $meadow)) {
            Say "Copying the Meadow example to $meadow..."
            Copy-Item -Recurse -LiteralPath (Join-Path $root 'engine\games\Meadow') -Destination $meadow
        }
        Say 'Starting the Kettle editor (the first start builds it, which takes a minute or two)...'
        & dotnet run --project (Join-Path $root 'engine\hosts\Editor') -c Release -- --project $meadow
    }
    'Play' {
        Say 'Converting and building Bards, then playing (the first time takes several minutes)...'
        & (Join-Path $root 'engine\ports\bards\try-bards.ps1') -Play
    }
    'Studio' {
        Say 'Converting Bards, then opening it in the editor (the first time takes several minutes)...'
        & (Join-Path $root 'engine\ports\bards\try-bards.ps1') -Studio
    }
}
if ($LASTEXITCODE) { exit $LASTEXITCODE }
