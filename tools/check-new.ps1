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

# "New scene" in a Kettle project: Kettle JSON, its IDs in kettle.assets.json (no .meta files), and it loads
$ns = Join-Path $Folder ".kettle/new-scene.json"
Set-Content -Encoding ascii $ns '{"commands":[{"f":10,"do":"run","line":"new-scene Cave","who":"typed"}]}'
& $kettle edit $Folder --headless --frames 60 --edit-script $ns --log-dir $logs --no-build | Out-Null
$cave = "$Folder/Assets/Cave.unity"
Check ((Test-Path $cave) -and ((Get-Content -Raw $cave) -match '"kettle": "scene"') -and ((Get-Content -Raw "$Folder/Assets/Cave Ground.mat") -match '"kettle": "asset"')) "new-scene wrote the scene and its material as Kettle JSON"
$index = Get-Content -Raw "$Folder/kettle.assets.json"
Check (($index -match '"Assets/Cave.unity"') -and ($index -match '"Assets/Cave Ground.mat"') -and -not (Test-Path "$cave.meta")) "their IDs are in kettle.assets.json, no .meta files"
& $kettle run $Folder --scene Assets/Cave.unity --headless --frames 30 --shot "$Folder/.kettle/cave.png" --log-dir $logs --no-build | Out-Null
Check ($LASTEXITCODE -eq 0 -and @(Get-Content "$logs/latest.log" | Select-String "Exception|not found|missing").Count -eq 0) "the new scene loads in a fresh run"

# G3: the editor's project switcher (commands as Ctrl K and the File menu run them): a new project made from the
# editor, then opened in a new editor while this one saves its change and closes
$second = "$Folder-2"
if (Test-Path $second) { Remove-Item -Recurse -Force $second }
$switch = Join-Path $Folder ".kettle/switch.json"
$f2 = $second.Replace('\', '/')
Set-Content -Encoding ascii $switch ('{"commands":[{"f":10,"do":"run","line":"new-project ' + $f2 + '","who":"typed"},{"f":30,"do":"set","object":"Spinning Cube","component":"Spinner","field":"bobHeight","value":"0.5"},{"f":40,"do":"run","line":"open-project ' + $f2 + '","who":"typed"}]}')
$swlogs = Join-Path $Folder ".kettle/switch-logs"
& $kettle edit $Folder --headless --frames 600 --edit-script $switch --log-dir $swlogs --no-build | Out-Null
$first = Get-Content "$swlogs/latest.log"
Check (Test-Path "$second/kettle.project.json") "new-project made a project from the editor"
Check (@($first | Select-String "projects: opening").Count -eq 1 -and ($first[-1] -match "open-project")) "open-project hands over and this editor closes"
Check ((Get-Content -Raw "$Folder/Assets/Scenes/Main.unity") -match '"bobHeight": 0.5') "unsaved changes were saved first"
$deadline = (Get-Date).AddSeconds(90)
while (-not ((Test-Path "$swlogs/next/latest.log") -and (Select-String -Path "$swlogs/next/latest.log" -Pattern "render: camera" -Quiet))) { if ((Get-Date) -gt $deadline) { break }; Start-Sleep 1 }
Check ((Test-Path "$swlogs/next/latest.log") -and (Select-String -Path "$swlogs/next/latest.log" -Pattern ([regex]::Escape("from $f2")) -Quiet)) "the next editor opened the other project"
Start-Sleep 5
Remove-Item -Recurse -Force $second -ErrorAction SilentlyContinue
if ($fails -eq 0) { Write-Host "NEW PROJECT OK"; exit 0 } else { Write-Host "$fails check(s) failed"; exit 1 }
