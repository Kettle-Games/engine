# Kettle.World check: the terrain tools read the project's world settings, and a sculpt saved with every tool loads
# back to exactly the same heights.
#   powershell -ExecutionPolicy Bypass -File projects/bards/tools/check-world.ps1 [-Edits <scratch folder>]
param([string]$Edits = (Join-Path ([System.IO.Path]::GetTempPath()) "kettle-world-check"))
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../../..")).Path
Set-Location $root
dotnet build hosts/Bards -v q -nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw "build failed" }
if (Test-Path $Edits) { Remove-Item -Recurse -Force $Edits }
New-Item -ItemType Directory -Force $Edits | Out-Null
$fails = 0
function Check($ok, $what) { if ($ok) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:fails++ } }
$run = @("run", "--no-build", "--project", "hosts/Bards", "--", "--headless", "--scene", "Assets/Overworld.unity", "--fixed-dt", "0.0166667", "--edits", $Edits)

# 1. sculpt with every tool and paint, then save into the scratch edit layer
& dotnet @run --frames 120 --edit-script projects/bards/tests/edits/world-save.json --log-dir "$Edits/logs-save" | Out-Null
Check ($LASTEXITCODE -eq 0) "the sculpting run exits 0"
$log = Get-Content "$Edits/logs-save/latest.log"
Check (@($log | Select-String "Exception").Count -eq 0) "no exceptions while sculpting"
$file = Join-Path $Edits "Assets/World/Overworld.edits.json"
Check (Test-Path $file) "saved where the project's world settings say (Assets/World/Overworld.edits.json)"
Check (@($log | Select-String "clearing 1 linked mask").Count -gt 0) "paint found the road mask the Bards plugin links"
$saved = ($log | Select-String "terrain edits: saved .* heights ([0-9a-f]{16})" | Select-Object -Last 1).Matches.Groups[1].Value

# 2. load it again
& dotnet @run --frames 40 --log-dir "$Edits/logs-load" | Out-Null
Check ($LASTEXITCODE -eq 0) "the loading run exits 0"
$log = Get-Content "$Edits/logs-load/latest.log"
$loaded = ($log | Select-String "terrain edits: applied .* heights ([0-9a-f]{16})" | Select-Object -Last 1).Matches.Groups[1].Value
Check ($saved -and $saved -eq $loaded) "the heights load back exactly (saved $saved, loaded $loaded)"
Check ((Get-Content -Raw $file) -match '\[[-0-9.]+,[-0-9.]+,[-0-9.]+,[-0-9.]+,[-0-9.]+\]') "grab dabs keep their pull ([x, z, p, dx, dz])"

if ($fails -eq 0) { Write-Host "WORLD OK" } else { Write-Host "$fails check(s) failed"; exit 1 }
