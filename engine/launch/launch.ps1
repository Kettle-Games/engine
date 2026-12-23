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

. (Join-Path $PSScriptRoot 'build.ps1')
$engine = Join-Path $root 'engine'

# Fetches main, giving up after a minute: a network that takes the connection and never answers, or a sign-in window
# nobody sees, must not keep Kettle from starting.
function Get-Main {
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'never'
    if (-not $env:GIT_SSH_COMMAND) { $env:GIT_SSH_COMMAND = 'ssh -oBatchMode=yes -oConnectTimeout=10' }
    $git = Start-Process git -ArgumentList '-C', "`"$root`"", '-c', 'http.lowSpeedLimit=1000', '-c', 'http.lowSpeedTime=15', 'fetch', '-q', 'origin', 'main' -NoNewWindow -PassThru
    $null = $git.Handle   # without it PowerShell 5.1 never learns the exit code
    if (-not $git.WaitForExit(60000)) {
        & taskkill /T /F /PID $git.Id 2>$null | Out-Null
        return $false
    }
    return $git.ExitCode -eq 0
}

# 1. Up to date with GitHub's main. Local changes are never touched: then the update is skipped. So it is while a Kettle
# is open (build.ps1).
if ((Get-Command git -ErrorAction SilentlyContinue) -and -not (Test-KettleOpen $engine)) {
    $ErrorActionPreference = 'Continue'
    try {
        Say 'Getting the latest Kettle...'
        if (-not (Get-Main)) { throw 'offline' }
        $dirty = git -C $root status --porcelain --untracked-files=no
        $branch = git -C $root rev-parse --abbrev-ref HEAD
        if ($dirty) {
            Write-Host 'This copy has local changes, so it was not updated.' -ForegroundColor Yellow
        } else {
            $ok = $true
            if ($branch -ne 'main') {
                git -C $root show-ref -q --verify refs/heads/main
                if ($LASTEXITCODE -eq 0) { git -C $root checkout -q main } else { git -C $root checkout -q -b main --track origin/main }
                $ok = $LASTEXITCODE -eq 0
            }
            if ($ok) { git -C $root merge -q --ff-only origin/main; $ok = $LASTEXITCODE -eq 0 }
            if (-not $ok) { Write-Host 'This copy could not be updated (above); starting it as it is.' -ForegroundColor Yellow }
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
Set-Location -LiteralPath $root
switch ($What) {
    'Kettle' {
        # the start window: recent projects, Open folder (a Unity project is converted on the way in), New project
        Say 'Starting Kettle (the first start builds it, which takes a minute or two)...'
        if (-not (Build-Kettle $engine)) { exit 1 }
        & dotnet run --project (Join-Path $engine 'hosts\Editor') -c Release --no-build
    }
    'Editor' {
        # the old "Kettle Editor" launcher opens the start window too (Meadow is in its list once opened)
        if (-not (Build-Kettle $engine)) { exit 1 }
        & dotnet run --project (Join-Path $engine 'hosts\Editor') -c Release --no-build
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
# always 1: a crash's exit code is negative, and the launchers' `if errorlevel 1 pause` closes the window on those, with
# the error unread
if ($LASTEXITCODE) {
    Write-Host "Kettle ended with an error ($LASTEXITCODE); it is above." -ForegroundColor Red
    exit 1
}
