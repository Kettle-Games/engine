# Bards as a host + N clients, each a headless process on this machine (127.0.0.1 only, no firewall prompt).
#   powershell -ExecutionPolicy Bypass -File projects/bards/tools/net-local.ps1 [-Clients 2] [-Port 7791] [-HostFrames 4500] [-ClientFrames 2400] [-ChecksOnly]
# The host goes through Bards' Create Room, each client through Join Room (engine options --net-host / --net-join,
# see src/UnityCompat/Net/NetCommandLine.cs): client 1 with the address, the others with the room code the host
# logged. Replays: projects/bards/tests/replays/net-host.json, net-client.json (client 1), net-client2.json (the others).
# Logs: logs/net/host/latest.log, logs/net/client1/latest.log, logs/net/client2/latest.log, ...
# Screenshots: docs/status/net-host.png, net-client-start.png, net-client.png (client 1), net-client2.png, ...
# Leaving and rejoining: projects/bards/tools/net-rejoin.ps1.
param(
    [int]$Clients = 2,
    [int]$Port = 7791,
    [int]$HostFrames = 4500,
    [int]$ClientFrames = 2400,
    [string]$Size = "960x540",
    [switch]$ChecksOnly   # don't run anything: check the logs of the last run again
)
. "$PSScriptRoot/net-common.ps1"
$procs = @()
if (-not $ChecksOnly) {
    Build-Bards

    $hostProc = Start-Bards "host" @("--size", $Size, "--frames", $HostFrames, "--replay", "projects/bards/tests/replays/net-host.json",
        "--net-host", $Port, "--net-quit-when-alone", "--net-status", 150, "--shot", "docs/status/net-host.png", "--shot-at", 2000)

    # Join once the host has run the game scene for a while (status line at frame 300): its first frames there take
    # seconds (shaders, uploads), and a client joining then sits in "Joining room..." with its replay clock running.
    Wait-Log "host" "\[net-status\] frame 300 " 120 $hostProc
    $code = (Select-String -Path (Get-NetLog "host") -Pattern "\[Services\] Hosting room (\S+) " | Select-Object -First 1).Matches[0].Groups[1].Value
    Write-Host "room code $code"

    for ($i = 1; $i -le $Clients; $i++) {
        $shot = if ($i -eq 1) { "docs/status/net-client.png" } else { "docs/status/net-client$i.png" }
        $replay = if ($i -eq 1) { "projects/bards/tests/replays/net-client.json" } else { "projects/bards/tests/replays/net-client2.json" }
        $join = if ($i -eq 1) { "127.0.0.1:$Port" } else { $code }
        $cargs = @("--size", $Size, "--frames", $ClientFrames, "--replay", $replay,
            "--net-join", $join, "--net-status", 150, "--shot", $shot, "--shot-at", ($ClientFrames - 100))
        if ($i -eq 1) { $cargs += @("--shot", "docs/status/net-client-start.png", "--shot-at", 500) }
        $p = Start-Bards "client$i" $cargs
        $procs += $p
        # One at a time, so client ids follow the order (client1 = id 1, ...).
        Wait-Log "client$i" "\[Netcode\] Approved as client" 60 $p
    }
    foreach ($p in $procs) { $p.WaitForExit() }
    $hostProc.WaitForExit()
}

$names = @("host") + (1..$Clients | ForEach-Object { "client$_" })
$errors = Show-NetSummary $names
Write-Host ""
Write-Host "==== checks"
if (-not $ChecksOnly) { Check ($hostProc.ExitCode -eq 0 -and @($procs | Where-Object { $_.ExitCode -ne 0 }).Count -eq 0) ("exit codes: host {0}, clients {1}" -f $hostProc.ExitCode, (($procs | ForEach-Object { $_.ExitCode }) -join ",")) }
$all = "clients \[" + ((0..$Clients) -join ",") + "\]"
$seen = @{}
for ($i = 0; $i -le $Clients; $i++) {
    $name = $names[$i]
    $s = Lines $name "\[net-status\].*$all,"
    $players = if ($s.Count -gt 0) { Get-Players $s[-1] } else { @{} }
    $seen[$name] = $players
    $right = $players.Count -eq ($Clients + 1)
    foreach ($id in 0..$Clients) { if (-not $players.ContainsKey($id) -or $players[$id].Mine -ne ($id -eq $i)) { $right = $false } }
    Check $right "$($name): all $($Clients + 1) players, owners 0..$Clients, only its own marked mine"
}
# The same player is at the same place on every side (the replays end long before the last status line).
$worst = 0.0
foreach ($id in 0..$Clients) {
    foreach ($name in $names) {
        if (-not $seen[$name].ContainsKey($id) -or -not $seen["host"].ContainsKey($id)) { $worst = 999; continue }
        for ($k = 0; $k -lt 3; $k++) { $worst = [Math]::Max($worst, [Math]::Abs($seen[$name][$id].Pos[$k] - $seen["host"][$id].Pos[$k])) }
    }
}
Check ($worst -le 0.3) "every player at the same place on every side (largest difference $worst)"
# Messages from each client reach the host and the other clients (variables relayed by the host, RPCs forwarded).
for ($i = 1; $i -le $Clients; $i++) {
    $obj = if ($seen["host"].ContainsKey($i)) { $seen["host"][$i].Id } else { -1 }
    Check ((Lines "host" "\[Netcode\] first .* \(#$obj\) from client $i").Count -gt 0) "host: variables / RPCs from client $i (player #$obj)"
    for ($j = 1; $j -le $Clients; $j++) {
        if ($j -eq $i) { continue }
        Check ((Lines "client$j" "\[Netcode\] first .* delta on .*\(#$obj\)").Count -gt 0) "client$($j): variables of client $i's player #$obj"
        Check ((Lines "client$j" "\[Netcode\] first \S+Rpc on .*\(#$obj\) from client $i").Count -gt 0) "client$($j): RPCs from client $i"
    }
}
for ($i = 1; $i -le $Clients; $i++) {
    $sync = Lines "client$i" "\[net-vars\] synchronized as client $($i): .*digest ([0-9a-f]{8})"
    $digest = if ($sync.Count -gt 0 -and $sync[0] -match "digest ([0-9a-f]{8})") { $Matches[1] } else { "none" }
    Check ((Lines "host" "\[net-vars\] snapshot sent to client $($i): .*digest $digest").Count -eq 1) "client$($i): synchronized state equals the host's snapshot (digest $digest)"
}
Check ($errors -eq 0) "no [E] lines in any log ($errors)"
Show-CheckTotal
exit $(if ($script:fails -eq 0) { 0 } else { 1 })
