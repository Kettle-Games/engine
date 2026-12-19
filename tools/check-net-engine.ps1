# The engine's own networking check, no game needed: tests/engine-project's Net scene (a NetworkManager with
# UnityTransport and a player prefab: NetworkObject + NetWalker) as a host and a client, two headless processes on
# 127.0.0.1. Checks: both exit 0 with no exception, [E] or "not yet"; the default player spawn gives each side both
# players with the right owner; the ServerRpc → ClientRpc hello reaches everyone; each side sees the other's player move
# (an owner-written NetworkVariable).
#   pwsh tools/check-net-engine.ps1 [-Port 7795] [-Out <folder>]
param([int]$Port = 7795, [string]$Out = (Join-Path ([System.IO.Path]::GetTempPath()) "kettle-net-check"))
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
dotnet build hosts/Kettle -nologo -v:q -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$exe = if ($IsLinux) { "hosts/Kettle/bin/Debug/net10.0/linux-x64/kettle" } else { "hosts/Kettle/bin/Debug/net10.0/win-x64/kettle.exe" }
$kettle = (Resolve-Path $exe).Path
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
$work = Join-Path $Out "project"
New-Item -ItemType Directory -Force $work | Out-Null
Get-ChildItem (Join-Path $root "tests/engine-project") -Force | Where-Object { $_.Name -notin @(".kettle", "logs", "builds") } | Copy-Item -Destination $work -Recurse

# build the scripts once, so the two runs start together
& $kettle run $work --headless --frames 2 --log-dir (Join-Path $Out "build") | Out-Null
if ($LASTEXITCODE -ne 0) { throw "the project didn't build (see $Out/build)" }

function Start-Side([string]$name, [string[]]$extra) {
    $a = @("run", $work, "--no-build", "--headless", "--scene", "Assets/Scenes/Net.unity", "--net-status", "60",
           "--log-dir", (Join-Path $Out $name)) + $extra
    return Start-Process -FilePath $kettle -ArgumentList $a -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $Out "$name.out")
}
function Log([string]$name) { $p = Join-Path $Out "$name/latest.log"; if (Test-Path $p) { Get-Content $p } else { @() } }

$hostProc = Start-Side "host" @("--frames", "4000", "--net-host", "$Port", "--net-quit-when-alone")
$deadline = (Get-Date).AddSeconds(120)
while (-not ((Log "host") -match "\[Netcode\] Host started")) {
    if ($hostProc.HasExited -or (Get-Date) -gt $deadline) { throw "the host didn't start (see $Out/host)" }
    Start-Sleep -Milliseconds 500
}
$clientProc = Start-Side "client" @("--frames", "420", "--net-join", "127.0.0.1:$Port", "--shot", (Join-Path $Out "client.png"))
$clientProc.WaitForExit()
if (-not $hostProc.WaitForExit(120000)) { $hostProc.Kill(); Write-Host "the host didn't quit when alone" }

$fails = 0
function Check([bool]$ok, [string]$what) { if ($ok) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:fails++ } }
$h = Log "host"; $c = Log "client"
Check ($hostProc.ExitCode -eq 0 -and $clientProc.ExitCode -eq 0) "exit codes: host $($hostProc.ExitCode), client $($clientProc.ExitCode)"
foreach ($side in @(@("host", $h), @("client", $c))) {
    $bad = @($side[1] | Where-Object { $_ -cmatch "Exception|^\[E\]|not yet: " })
    Check ($bad.Count -eq 0) "$($side[0]): no exception, [E] or not-yet ($($bad.Count))"
}
Check (($c -match "\[Netcode\] Approved as client 1\.").Count -gt 0) "the client is approved as client 1"
Check (($h -match "\[net-test\] player 0 spawned \(mine\)").Count -gt 0 -and ($h -match "\[net-test\] player 1 spawned \(remote\)").Count -gt 0) "host: its own player and the client's (default player spawn)"
Check (($c -match "\[net-test\] player 1 spawned \(mine\)").Count -gt 0 -and ($c -match "\[net-test\] player 0 spawned \(remote\)").Count -gt 0) "client: its own player and the host's"
Check (($h -match "hello from player 1").Count -gt 0 -and ($c -match "hello from player 1").Count -gt 0) "the client's hello: ServerRpc to the host, ClientRpc back to both"
# (the host says hello when it starts, before the client exists: RPCs aren't kept for clients that join later)
Check (($h -match "hello from player 0").Count -gt 0) "the host's own hello: ServerRpc and ClientRpc on the host"
# each side sees the other's player move: positions of the remote player across status lines
function Positions([string[]]$log, [int]$owner) {
    $log | Where-Object { $_ -match "\[net-status\]" } | ForEach-Object { if ($_ -match "owner $owner \(remote\) at ([-0-9.]+,[-0-9.]+,[-0-9.]+)") { $Matches[1] } } | Select-Object -Unique
}
$hp = @(Positions $h 1); $cp = @(Positions $c 0)
Check ($hp.Count -ge 2) "host sees the client's player move ($($hp.Count) positions: $($hp[0..2] -join ' '))"
Check ($cp.Count -ge 2) "client sees the host's player move ($($cp.Count) positions: $($cp[0..2] -join ' '))"
Write-Host "logs and shots in $Out"
if ($fails -gt 0) { exit 1 }
Write-Host "NET OK"
