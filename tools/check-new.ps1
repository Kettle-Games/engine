# G2 check: `kettle new` makes a project that plays, and the editor saves into it in Kettle's format.
#   powershell -ExecutionPolicy Bypass -File tools/check-new.ps1 [-Folder <empty or new folder>]
param([string]$Folder = (Join-Path $env:TEMP "kettle-new-check"))
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
dotnet build hosts/Kettle -v q -nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$kettle = "hosts/Kettle/bin/Debug/net10.0/win-x64/kettle.exe"
if (Test-Path $Folder) { Remove-Item -Recurse -Force $Folder }
$fails = 0
function Check($ok, $what) { if ($ok) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:fails++ } }

& $kettle new $Folder --no-open | Out-Host
Check ($LASTEXITCODE -eq 0) "kettle new"
Check ((Get-Content "$Folder/Assets/Scenes/Main.unity" -TotalCount 2) -join "" -match '"kettle": "scene"') "the scene is a Kettle document"
Check (-not (Get-ChildItem $Folder -Recurse -Filter *.meta)) "no .meta files (kettle.assets.json holds the IDs)"

$logs = Join-Path $Folder ".kettle/check-logs"
& $kettle run $Folder --headless --frames 90 --shot docs/status/new-project.png --log-dir $logs | Out-Null
Check ($LASTEXITCODE -eq 0) "kettle run exits 0"
$log = Get-Content "$logs/latest.log"
Check (@($log | Select-String "Exception").Count -eq 0) "no exceptions"

$script = Join-Path $Folder ".kettle/save.json"
Set-Content -Encoding ascii $script '{"commands":[{"f":10,"do":"set","object":"Spinning Cube","component":"Spinner","field":"degreesPerSecond","value":"120"},{"f":12,"do":"create","name":"Marker"},{"f":20,"do":"save"}]}'
& $kettle edit $Folder --headless --frames 40 --edit-script $script --log-dir $logs --no-build | Out-Null
$scene = Get-Content -Raw "$Folder/Assets/Scenes/Main.unity"
Check ($scene -match '"kettle": "scene"' -and $scene -match '"degreesPerSecond": 120' -and $scene -match '"m_Name": "Marker"') "the editor saved into the project, still Kettle JSON"
& $kettle run $Folder --headless --frames 20 --log-dir $logs --no-build | Out-Null
Check ($LASTEXITCODE -eq 0 -and @(Get-Content "$logs/latest.log" | Select-String "Exception").Count -eq 0) "the saved scene loads"
if ($fails -eq 0) { Write-Host "NEW PROJECT OK"; exit 0 } else { Write-Host "$fails check(s) failed"; exit 1 }
