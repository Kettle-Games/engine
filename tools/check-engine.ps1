# The engine's own checks: every edit script in tests/engine/edits runs in the editor on tests/engine-project (a copy
# of it each time, so saves don't touch the checked-in project), with the replay of the same name from tools/replays
# when there is one. A script passes when the run exits 0 and logs no exception, no [E] line, no "not yet"
# and no edit-script command that did nothing. Each run leaves its
# log and a screenshot of its last frame in the output folder, to look at.
# <name>.then.json, if present, runs next on the same project copy (e.g. to load what the first run saved).
# <name>.expect.txt, if present, lists regular expressions (one per line, # comments) that the logs must contain.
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
function Run-Script([string]$script, [string]$work, [string]$tag) {
    $last = ((Get-Content $script -Raw | ConvertFrom-Json).commands | ForEach-Object { $_.f } | Measure-Object -Maximum).Maximum
    $logs = Join-Path $Out "$tag/logs"
    $a = @("edit", $work, "--headless", "--frames", ($last + 40), "--edit-script", $script,
           "--log-dir", $logs, "--shot", (Join-Path $Out "$tag.png"))
    $replay = Join-Path $root "tools/replays/$tag.json"
    if (Test-Path $replay) { $a += @("--replay", $replay) }
    $env:KETTLE_INBOX = Join-Path $Out "$tag/inbox"   # the agents' inbox, for scripts that drop files into it
    New-Item -ItemType Directory -Force $env:KETTLE_INBOX | Out-Null
    & $kettle @a | Out-Null
    $code = $LASTEXITCODE
    $log = @(Get-Content (Join-Path $logs "latest.log") -ErrorAction SilentlyContinue)
    # ThrowProbe (src/UnityCompat/Editing/Probes.cs) throws on purpose to test safe-edit rollback.
    $clean = @($log | Where-Object { $_ -notmatch "thrown on purpose" })
    $exc = @($clean | Select-String -CaseSensitive "Exception").Count
    $err = @($clean | Select-String "^\[E\]").Count
    # a command that did nothing (unknown, no such object or asset, text not found) is a broken check, not a pass
    $noop = @($clean | Select-String -CaseSensitive "^\[W\] edit script: (unknown command|no |'.*' isn't in)").Count
    $problems = @()
    if ($noop -gt 0) { $problems += "$noop command(s) did nothing" }
    # the engine project uses only what the engine has: a "not yet" here is a gap to fill (or to take out of the test)
    $notYet = @($clean | Select-String -CaseSensitive "not yet: ").Count
    if ($notYet -gt 0) { $problems += "$notYet not-yet line(s)" }
    if ($code -ne 0) { $problems += "exit $code" }
    if ($exc -gt 0) { $problems += "$exc exception line(s)" }
    if ($err -gt 0) { $problems += "$err [E] line(s)" }
    return @{ Problems = $problems; Log = $log }
}

$fails = 0; $n = 0
foreach ($script in Get-ChildItem tests/engine/edits/*.json | Where-Object { $_.BaseName -notlike "*.then" } | Sort-Object Name) {
    $name = $script.BaseName
    if ($Only -and $name -ne $Only) { continue }
    $n++
    $work = Join-Path $Out "$name/project"
    New-Item -ItemType Directory -Force $work | Out-Null
    Get-ChildItem $project -Force | Where-Object { $_.Name -notin @(".kettle", "logs", "builds") } | Copy-Item -Destination $work -Recurse
    $r = Run-Script $script.FullName $work $name
    $problems = $r.Problems; $log = $r.Log
    $then = Join-Path $script.DirectoryName "$name.then.json"
    if ($problems.Count -eq 0 -and (Test-Path $then)) {
        $r2 = Run-Script $then $work "$name.then"
        $problems += @($r2.Problems | ForEach-Object { "then: $_" }); $log += $r2.Log
    }
    $expect = Join-Path $script.DirectoryName "$name.expect.txt"
    if (Test-Path $expect) {
        foreach ($pattern in Get-Content $expect | Where-Object { $_.Trim() -and -not $_.StartsWith("#") }) {
            if (-not ($log | Select-String -CaseSensitive -Pattern $pattern)) { $problems += "missing: $pattern" }
        }
    }
    if ($problems.Count -eq 0) { Write-Host "ok   $name" }
    else { Write-Host "FAIL $name ($($problems -join '; '))"; $fails++ }
}
Write-Host "$($n - $fails)/$n engine checks pass; logs and shots in $Out"
if ($fails -gt 0) { exit 1 }
Write-Host "ENGINE OK"
