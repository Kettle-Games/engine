# Shared by projects/bards/tools/net-local.ps1 and projects/bards/tools/net-rejoin.ps1 (dot-sourced): build, start Bards processes with their own
# log folders (logs/net/<name>/latest.log, via --log-dir), wait for log lines, summarize the logs.
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../../..")).Path
Set-Location $root

function Build-Bards {
    dotnet build hosts/Bards -v q -nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    # Run the built executable itself (not `dotnet run`): one process per player, so a kill really drops the player.
    $script:BardsExe = Get-ChildItem hosts/Bards/bin -Recurse -Filter $(if ($IsLinux) { "Bards" } else { "Bards.exe" }) | Where-Object { -not $_.PSIsContainer } | Sort-Object LastWriteTime | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $script:BardsExe) { throw "Bards.exe not found under hosts/Bards/bin" }
}

function Get-NetLog([string]$name) { "logs/net/$name/latest.log" }

# Starts one headless Bards process logging to logs/net/<name>/latest.log; returns the Process.
function Start-Bards([string]$name, [string[]]$arguments) {
    $dir = "logs/net/$name"
    New-Item -ItemType Directory -Force $dir | Out-Null
    Remove-Item "$dir/latest.log", "$dir/stdout.txt", "$dir/stderr.txt" -ErrorAction SilentlyContinue
    $all = @("--headless", "--log-dir", $dir) + $arguments
    $p = Start-Process $script:BardsExe -ArgumentList $all -NoNewWindow -PassThru `
        -RedirectStandardOutput "$dir/stdout.txt" -RedirectStandardError "$dir/stderr.txt"
    $null = $p.Handle   # keeps the handle, so ExitCode is still readable after the process ends
    $p
}

# Waits until the log of process $name has a line matching $pattern (regex).
function Wait-Log([string]$name, [string]$pattern, [int]$seconds = 120, $proc = $null) {
    $log = Get-NetLog $name
    $deadline = (Get-Date).AddSeconds($seconds)
    while (-not ((Test-Path $log) -and (Select-String -Path $log -Pattern $pattern -Quiet))) {
        if ((Get-Date) -gt $deadline) { throw "timed out waiting for '$pattern' in $log" }
        if ($proc -ne $null -and $proc.HasExited) { throw "$name exited before '$pattern' (see $log)" }
        Start-Sleep -Milliseconds 250
    }
}

# Prints the session lines of each log and a one-line verdict per log; returns the total error count.
function Show-NetSummary([string[]]$names) {
    $total = 0
    foreach ($n in $names) {
        $log = Get-NetLog $n
        Write-Host "==== $n ($log)"
        if (-not (Test-Path $log)) { Write-Host "  (no log)"; $total++; continue }
        Select-String -Path $log -Pattern "\[net-cli\]|\[Netcode\] (Client|Host|Approved|Disconnected|Could)|\[Services\]|\[net-vars\]|\[E\]" | ForEach-Object { Write-Host ("  " + $_.Line) }
        Select-String -Path $log -Pattern "\[net-status\]" | Select-Object -Last 1 | ForEach-Object { Write-Host ("  " + $_.Line) }
        $errors = @(Select-String -Path $log -Pattern "^\[E\]").Count
        $exceptions = @(Select-String -Path $log -Pattern "Exception").Count
        $notYet = @(Select-String -Path $log -Pattern "not yet:").Count
        Write-Host ("  -> errors {0}, lines mentioning exceptions {1}, not-yet {2}" -f $errors, $exceptions, $notYet)
        $total += $errors
    }
    return $total
}

$script:checks = 0; $script:fails = 0
function Check([bool]$ok, [string]$what) {
    $script:checks++
    if (-not $ok) { $script:fails++ }
    Write-Host ("{0} {1}" -f $(if ($ok) { "ok  " } else { "FAIL" }), $what)
}
function Lines([string]$name, [string]$pattern) {
    $log = Get-NetLog $name
    if (-not (Test-Path $log)) { return ,@() }
    $found = @(Select-String -Path $log -Pattern $pattern | ForEach-Object { $_.Line })
    return ,$found   # always an array, even for one line (else $x[0] is its first character)
}
# Players in a [net-status] line: owner id -> @{ Id = object id; Mine = bool; Pos = [x,y,z] }.
function Get-Players([string]$statusLine) {
    $players = @{}
    foreach ($m in [regex]::Matches($statusLine, "#(\d+) owner (\d+) \((mine|remote)\) at (-?[\d.]+),(-?[\d.]+),(-?[\d.]+);")) {
        $players[[int]$m.Groups[2].Value] = @{ Id = [int]$m.Groups[1].Value; Mine = $m.Groups[3].Value -eq "mine";
            Pos = @([double]$m.Groups[4].Value, [double]$m.Groups[5].Value, [double]$m.Groups[6].Value) }
    }
    $players
}
function Show-CheckTotal {
    Write-Host ("{0}/{1} checks passed" -f ($script:checks - $script:fails), $script:checks)
}
