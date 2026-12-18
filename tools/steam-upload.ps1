# Uploads a Kettle build to a Steam beta branch with steamcmd.
#
#   powershell -ExecutionPolicy Bypass -File tools/steam-upload.ps1 -User <steam account> -Project <project folder> [-Branch kettle] [-Build <folder>] [-Upload]
#
# Without -Upload it's a dry run: steamcmd checks the build ("Preview" "1") and uploads nothing.
# It never asks for or stores a password. Log into steamcmd once yourself first (Steam Guard asks for a code once):
#   steamcmd +login <steam account> +quit
# and this script reuses that cached login.
#
# The app and depot ids come from the game's Steam config (a Unity-compatible project: its BuildPipeline/Steam/
# steam.config.json; else the project's settings steamAppId / steamDepot). The branch must already exist in
# Steamworks (App Admin > SteamPipe > Builds); "default" and "public" are refused: this script never sets a build live
# for everyone.
param(
    [Parameter(Mandatory = $true)][string]$User,
    [string]$Branch = "kettle",
    [Parameter(Mandatory = $true)][string]$Project,
    [string]$Build,
    [string]$SteamCmd,
    [switch]$Upload
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($Branch -in @("default", "public", "")) { throw "refusing branch '$Branch': uploads go to a beta branch (e.g. kettle)" }

$projectDir = if ([IO.Path]::IsPathRooted($Project)) { $Project } else { Join-Path $root $Project }
$projectFile = Join-Path $projectDir "kettle.project.json"
$proj = Get-Content $projectFile -Raw | ConvertFrom-Json

# ids: the Unity project's Steam config, else the project's settings
$appId = $null; $depotId = $null; $exeName = $proj.name
if ($proj.compat -and $proj.compat.unity -and $proj.compat.unity.root) {
    $config = Join-Path $proj.compat.unity.root "BuildPipeline/Steam/steam.config.json"
    if (Test-Path $config) {
        $c = Get-Content $config -Raw | ConvertFrom-Json
        $appId = $c.appId; $depotId = $c.depotId
        if ($c.executableName) { $exeName = $c.executableName }
    }
}
if (-not $appId) { $appId = $proj.settings.steamAppId; $depotId = $proj.settings.steamDepot }
if (-not $appId -or -not $depotId) { throw "no Steam app or depot id (steam.config.json or the project's settings steamAppId / steamDepot)" }

# the build: the newest one of this project unless named
if (-not $Build) {
    $latest = Get-ChildItem (Join-Path $projectDir "builds") -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName ".kettle-build") } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $latest) { throw "no build yet: run tools/build-game.ps1 first" }
    $Build = $latest.FullName
}
$Build = (Resolve-Path $Build).Path
if (-not (Test-Path (Join-Path $Build "kettle.project.json"))) { throw "$Build isn't a Kettle build" }
if (-not (Test-Path (Join-Path $Build "$exeName.exe"))) { Write-Warning "$exeName.exe isn't in the build: Steam's launch option must name the program that is" }
if (Test-Path (Join-Path $Build "steam_appid.txt")) { throw "the build has a steam_appid.txt: that file is for development only" }
$version = (Get-Content (Join-Path $Build "version.txt") -ErrorAction SilentlyContinue | Select-Object -First 1)

# the app build and depot scripts
$work = Join-Path $projectDir ".kettle/steam"
New-Item -ItemType Directory -Force (Join-Path $work "output") | Out-Null
$preview = if ($Upload) { "0" } else { "1" }
$appVdf = Join-Path $work "app_build_$appId.vdf"
$depotVdf = Join-Path $work "depot_build_$depotId.vdf"
@"
"AppBuild"
{
	"AppID" "$appId"
	"Desc" "$($proj.name) $version (Kettle)"
	"Preview" "$preview"
	"SetLive" "$Branch"
	"ContentRoot" "$Build"
	"BuildOutput" "$(Join-Path $work 'output')"
	"Depots"
	{
		"$depotId" "$depotVdf"
	}
}
"@ | ForEach-Object { [IO.File]::WriteAllText($appVdf, $_) }
@"
"DepotBuild"
{
	"DepotID" "$depotId"
	"FileMapping"
	{
		"LocalPath" "*"
		"DepotPath" "."
		"Recursive" "1"
	}
	"FileExclusion" "*.pdb"
	"FileExclusion" "steam_appid.txt"
	"FileExclusion" ".kettle-build"
}
"@ | ForEach-Object { [IO.File]::WriteAllText($depotVdf, $_) }
Write-Host "steam-upload: $($proj.name) $version from $Build"
Write-Host "  app $appId, depot $depotId, branch '$Branch', $(if ($Upload) { 'UPLOAD' } else { 'dry run (Preview)' })"
Write-Host "  scripts: $appVdf"

# steamcmd
if (-not $SteamCmd) {
    $found = Get-Command steamcmd -ErrorAction SilentlyContinue
    $SteamCmd = if ($found) { $found.Source } elseif (Test-Path "C:\steamcmd\steamcmd.exe") { "C:\steamcmd\steamcmd.exe" } else { $null }
}
if (-not $SteamCmd) {
    Write-Host "steamcmd isn't installed: get it from Valve (https://developer.valvesoftware.com/wiki/SteamCMD), unzip it to C:\steamcmd,"
    Write-Host "log in once (steamcmd +login $User +quit), then run this again. The scripts above are ready."
    exit 2
}
& $SteamCmd +login $User +run_app_build $appVdf +quit
exit $LASTEXITCODE
