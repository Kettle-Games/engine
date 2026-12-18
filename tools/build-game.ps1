# A standalone Windows build of a Kettle project: a folder players run without .NET, the project or the engine's source.
#   powershell -ExecutionPolicy Bypass -File tools/build-game.ps1 -Project <project folder> [-Out dir] [-Version 1.2.3] [-NoCheck]
# The same as `kettle build <project>`, the Build item in the editor's File menu, or `build` in Ctrl K.
# It ends with a check: the build copied to a fresh folder and run there with the project and the engine blocked;
# "BUILD READY" when it passes. Screenshots of each scene go to <project>/builds/check.
param(
    [Parameter(Mandatory = $true)][string]$Project,
    [string]$Out,
    [string]$Version,
    [switch]$NoCheck
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$projectPath = if ([IO.Path]::IsPathRooted($Project)) { $Project } else { Join-Path $root $Project }
$a = @("build", (Resolve-Path $projectPath).Path)
if ($Out) { $a += @("--out", $Out) }
if ($Version) { $a += @("--version", $Version) }
if ($NoCheck) { $a += "--no-check" }
dotnet build "$root/hosts/Kettle" -nologo -v:q -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& "$root/hosts/Kettle/bin/Debug/net10.0/win-x64/kettle.exe" @a
exit $LASTEXITCODE
