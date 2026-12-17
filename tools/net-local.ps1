# Bards as host + client in two headless processes on this machine (127.0.0.1 only, no firewall prompt).
#   powershell -File tools/net-local.ps1 [-Port 7791] [-HostFrames 3600] [-ClientFrames 2400]
# The host goes through Bards' Create Room, the client through Join Room (engine options --net-host / --net-join,
# see src/UnityCompat/Net/NetCommandLine.cs). Replays: tools/replays/net-host.json, net-client.json.
# Logs: logs/latest.log (host), logs/latest-2.log (client). Screenshots: docs/status/net-*.png.
param(
    [int]$Port = 7791,
    [int]$HostFrames = 4500,
    [int]$ClientFrames = 2400,
    [string]$Size = "960x540"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

dotnet build hosts/Bards -v q -nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw "build failed" }
# Stale logs from an earlier run would satisfy the wait below.
Remove-Item logs/latest.log, logs/latest-2.log -ErrorAction SilentlyContinue

$hostArgs = @("run", "--project", "hosts/Bards", "--no-build", "--", "--headless", "--size", $Size,
    "--frames", $HostFrames, "--replay", "tools/replays/net-host.json", "--net-host", $Port, "--net-quit-when-alone", "--net-status", 150,
    "--shot", "docs/status/net-host.png", "--shot-at", 2000)
$hostProc = Start-Process dotnet -ArgumentList $hostArgs -NoNewWindow -PassThru -RedirectStandardOutput "$env:TEMP\kettle-net-host.out" -RedirectStandardError "$env:TEMP\kettle-net-host.err"

# Join once the host has run the game scene for a while (status line at frame 300): its first frames there take
# seconds (shaders, uploads), and a client joining then sits in "Joining room..." with its replay clock running.
$deadline = (Get-Date).AddSeconds(120)
while (-not ((Test-Path logs/latest.log) -and (Select-String -Path logs/latest.log -Pattern "\[net-status\] frame 300 " -Quiet))) {
    if ((Get-Date) -gt $deadline -or $hostProc.HasExited) { throw "the host did not come up (see logs/latest.log)" }
    Start-Sleep -Milliseconds 500
}

$clientArgs = @("run", "--project", "hosts/Bards", "--no-build", "--", "--headless", "--size", $Size,
    "--frames", $ClientFrames, "--replay", "tools/replays/net-client.json", "--net-join", "127.0.0.1:$Port", "--net-status", 150,
    "--shot", "docs/status/net-client-start.png", "--shot-at", 500,
    "--shot", "docs/status/net-client.png", "--shot-at", ($ClientFrames - 100))
$clientProc = Start-Process dotnet -ArgumentList $clientArgs -NoNewWindow -PassThru -RedirectStandardOutput "$env:TEMP\kettle-net-client.out" -RedirectStandardError "$env:TEMP\kettle-net-client.err"
$clientProc.WaitForExit()
$hostProc.WaitForExit()

foreach ($log in @("logs/latest.log", "logs/latest-2.log")) {
    Write-Host "==== $log"
    Select-String -Path $log -Pattern "\[net-cli\]|\[Netcode\]|\[net\]|\[E\]" | ForEach-Object { $_.Line }
    Select-String -Path $log -Pattern "\[net-status\]" | Select-Object -Last 1 | ForEach-Object { $_.Line }
}
