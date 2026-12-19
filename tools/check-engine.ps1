# The engine's own checks: every edit script in tests/engine/edits runs in the editor on tests/engine-project (a copy
# of it each time, so saves don't touch the checked-in project), with the replay of the same name from tools/replays
# when there is one. A script passes when the run exits 0 and logs no exception and no [E] line. Each run leaves its
# log and a screenshot of its last frame in the output folder, to look at.
#   pwsh tools/check-engine.ps1 [-Only name] [-Out <folder>]
param([string]$Only, [string]$Out = (Join-Path ([System.IO.Path]::GetTempPath()) "kettle-engine-check"))
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
dotnet build hosts/Kettle -nologo -v:q -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$exe = if ($IsLinux) { "hosts/Kettle/bin/Debug/net10.0/linux-x64/kettle" } else { "hosts/Kettle/bin/Debug/net10.0/win-x64/kettle.exe" }
$kettle = (Resolve-Path $exe).Path
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force $Out | Out-Null
$project = Join-Path $root "tests/engine-project"
$fails = 0; $n = 0
foreach ($script in Get-ChildItem tests/engine/edits/*.json | Sort-Object Name) {
    $name = $script.BaseName
    if ($Only -and $name -ne $Only) { continue }
    $n++
    $work = Join-Path $Out "$name/project"
    New-Item -ItemType Directory -Force $work | Out-Null
    Get-ChildItem $project -Force | Where-Object { $_.Name -notin @(".kettle", "logs", "builds") } | Copy-Item -Destination $work -Recurse
    $last = ((Get-Content $script.FullName -Raw | ConvertFrom-Json).commands | ForEach-Object { $_.f } | Measure-Object -Maximum).Maximum
    $a = @("edit", $work, "--headless", "--frames", ($last + 40), "--edit-script", $script.FullName,
           "--log-dir", (Join-Path $Out "$name/logs"), "--shot", (Join-Path $Out "$name.png"))
    $replay = Join-Path $root "tools/replays/$name.json"
    if (Test-Path $replay) { $a += @("--replay", $replay) }
    & $kettle @a | Out-Null
    $code = $LASTEXITCODE
    $log = Get-Content (Join-Path $Out "$name/logs/latest.log") -ErrorAction SilentlyContinue
    # ThrowProbe (src/UnityCompat/Editing/Probes.cs) throws on purpose to test safe-edit rollback.
    $log = @($log | Where-Object { $_ -notmatch "thrown on purpose" })
    $exc = @($log | Select-String -CaseSensitive "Exception").Count
    $err = @($log | Select-String "^\[E\]").Count
    if ($code -eq 0 -and $exc -eq 0 -and $err -eq 0) { Write-Host "ok   $name" }
    else { Write-Host "FAIL $name (exit $code, $exc exception line(s), $err [E] line(s))"; $fails++ }
}
Write-Host "$($n - $fails)/$n engine checks pass; logs and shots in $Out"
if ($fails -gt 0) { exit 1 }
Write-Host "ENGINE OK"
