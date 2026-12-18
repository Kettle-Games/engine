# Leaving and rejoining, with Bards as host + clients in headless processes on this machine (127.0.0.1 only).
#   powershell -ExecutionPolicy Bypass -File projects/bards/tools/net-rejoin.ps1 [-Port 7792] [-ChecksOnly]
# 1. client1 and client2 join the host.
# 2. client1 presses Leave (--net-leave-at: Bards' SessionController.Leave, a clean disconnect back to the Menu).
#    The host and client2 must despawn its player.
# 3. client2 is killed (no goodbye): the host must time it out and despawn its player.
# 4. client1 joins again from the Menu, in the same process (--net-rejoin-at), with a new client id.
# 5. client3, a new process, joins late: the variable digest it logs once synchronized must equal the one the host
#    logged for the snapshot it sent ([net-vars] lines), and every live player must be on every side.
# Logs: logs/net/host, client1, client2, client3 (latest.log each). Exit code 0 = every check passed.
param(
    [int]$Port = 7792,
    [string]$Size = "640x360",
    [switch]$ChecksOnly   # don't run anything: check the logs of the last run again
)
. "$PSScriptRoot/net-common.ps1"
if (-not $ChecksOnly) {
    Build-Bards

    $hostProc = Start-Bards "host" @("--size", $Size, "--frames", 12000, "--replay", "projects/bards/tests/replays/net-host.json",
        "--net-host", $Port, "--net-quit-when-alone", "--net-status", 150)
    Wait-Log "host" "\[net-status\] frame 300 " 120 $hostProc

    $join = @("--size", $Size, "--replay", "projects/bards/tests/replays/net-client.json", "--net-join", "127.0.0.1:$Port", "--net-status", 150)
    $c1 = Start-Bards "client1" ($join + @("--frames", 4200, "--net-leave-at", 900, "--net-rejoin-at", 1500,
        "--shot", "docs/status/net-rejoin-client1.png", "--shot-at", 4100))
    Wait-Log "client1" "\[Netcode\] Approved as client" 60 $c1
    $c2 = Start-Bards "client2" ($join + @("--frames", 12000))
    Wait-Log "client2" "\[Netcode\] Approved as client" 60 $c2
    Wait-Log "host" "\[net-status\] .*clients \[0,1,2\].* players: #\d+ owner 0 .*owner 1 .*owner 2 " 60 $hostProc

    # client1 leaves (its own frame 900); once the host has dropped it, kill client2 without a goodbye.
    Wait-Log "host" "\[Netcode\] Client 1 disconnected" 90 $hostProc
    Wait-Log "client2" "\[net-status\] .*clients \[0,2\]" 60 $c2   # client2 has logged a status line without client1
    Stop-Process -Id $c2.Id -Force
    Write-Host "killed client2 (pid $($c2.Id))"
    Wait-Log "host" "\[Netcode\] Client 2 disconnected" 40 $hostProc

    # client3 joins late.
    $c3 = Start-Bards "client3" ($join + @("--frames", 1200, "--shot", "docs/status/net-rejoin-client3.png", "--shot-at", 1100))
    Wait-Log "client3" "\[net-vars\] synchronized" 90 $c3
    $c1.WaitForExit(); $c3.WaitForExit()
    $hostProc.WaitForExit()
}

$errors = Show-NetSummary @("host", "client1", "client2", "client3")
Write-Host ""
Write-Host "==== checks"

# 2. clean leave
$h = Lines "host" "\[Netcode\] Client 1 disconnected \((.*)\)"
Check ($h.Count -eq 1) ("host: client 1 left cleanly: " + ($h -join " | "))
$afterLeave = Lines "client2" "\[net-status\].*clients \[0,2\]"
Check ($afterLeave.Count -gt 0 -and ($afterLeave[-1] -notmatch "owner 1 ")) "client2: client 1 and its player are gone after the leave"
$c1Back = Lines "client1" "\[net-status\].*not listening|\[net-cli\] Join Room .* again"
Check ($c1Back.Count -ge 1) "client1: back at the Menu, joins again"

# 3. killed client timed out
$h = Lines "host" "\[Netcode\] Client 2 disconnected \((.*)\)"
Check ($h.Count -eq 1 -and $h[0] -match "Timeout") ("host: client 2 timed out: " + ($h -join " | "))

# 4. client1 rejoined with a new id
$rejoin = Lines "client1" "\[Netcode\] Approved as client (\d+)"
Check ($rejoin.Count -eq 2) ("client1 approved twice: " + ($rejoin -join " | "))

# 5. late join: digests and players
foreach ($name in @("client1", "client3")) {
    $synced = Lines $name "\[net-vars\] synchronized as client (\d+): .*digest ([0-9a-f]{8})"
    foreach ($line in $synced) {
        if ($line -match "synchronized as client (\d+): .*digest ([0-9a-f]{8})") {
            $id = $Matches[1]; $digest = $Matches[2]
            $sent = Lines "host" "\[net-vars\] snapshot sent to client $($id): .*digest $digest"
            Check ($sent.Count -eq 1) "$name (client $id): synchronized state equals the host's snapshot (digest $digest)"
        }
    }
}
$hostPlayers = Lines "host" "\[net-status\].*clients \[0,3,4\]"
Check ($hostPlayers.Count -gt 0 -and ($hostPlayers[-1] -match "owner 0 .*owner 3 .*owner 4 |owner 0 .*owner 4 .*owner 3 ") -and ($hostPlayers[-1] -notmatch "owner [12] ")) "host: players of clients 0, 3, 4 only"
foreach ($name in @("client1", "client3")) {
    $s = Lines $name "\[net-status\].*clients \[0,3,4\]"
    Check ($s.Count -gt 0 -and ($s[-1] -match "owner 0 ") -and ($s[-1] -match "owner 3 ") -and ($s[-1] -match "owner 4 ") -and ($s[-1] -notmatch "owner [12] ")) "$($name): sees the players of clients 0, 3, 4"
}
Check ($errors -eq 0) "no [E] lines in any log ($errors)"
Show-CheckTotal
exit $(if ($script:fails -eq 0) { 0 } else { 1 })
