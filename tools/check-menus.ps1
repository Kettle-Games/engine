# The editor's menus on Kettle.UI (EditorMenu): a click opens the main menu, hovering opens View, then Theme,
# a click on Daylight switches the theme and closes the menu; the scenes chip opens its list, Esc closes it;
# an edit script opens Game > Speed. Shots: docs/status/editor-menus*.png. Run from the repo root.
param([string]$Logs = (Join-Path ([IO.Path]::GetTempPath()) "kettle-check-menus"))
$ErrorActionPreference = "Stop"
$failed = 0
function Check($ok, $what) { if ($ok) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:failed++ } }
Remove-Item -Recurse -Force $Logs -ErrorAction SilentlyContinue
dotnet run --no-build --project hosts/Bards -- --headless --scene Assets/Overworld.unity --edits none --fixed-dt 0.0166667 --frames 300 `
    --edit-script tests/edit-scripts/editor-menus.json --replay tools/replays/editor-menus.json --log-dir $Logs `
    --shot docs/status/editor-menus.png --shot-at 140 --shot docs/status/editor-menus-scenes.png --shot-at 255 --shot docs/status/editor-menus-closed.png --shot-at 270 --shot docs/status/editor-menus-speed.png --shot-at 286 | Out-Null
Check ($LASTEXITCODE -eq 0) "the run exits 0"
$log = Get-Content "$Logs/latest.log"
Check (@($log | Select-String "Exception").Count -eq 0) "no exceptions"
Check (@($log | Select-String "editor: menu main: Daylight").Count -eq 1) "a click on View > Theme > Daylight"
Check (@($log | Select-String "editor: theme 'Daylight'").Count -eq 1) "switched the theme"
Check (@($log | Select-String "editor: menu main/Game/Speed open").Count -eq 1) "Game > Speed opens by its labels"
if ($failed) { Write-Host "$failed check(s) failed"; exit 1 } else { Write-Host "MENUS OK" }
