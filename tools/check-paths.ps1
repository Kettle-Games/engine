# Fails if the engine names the Bards folder: Kettle is general, a game is a project it's pointed at.
# Scans the sources under src/ and hosts/Kettle (the `kettle` executable) and the engine's built assemblies.
#   powershell -ExecutionPolicy Bypass -File tools/check-paths.ps1
$root = Split-Path -Parent $PSScriptRoot
$pattern = 'projects[\\/]+bards'
$hits = @()
$sources = Get-ChildItem -Path (Join-Path $root "src"), (Join-Path $root "hosts/Kettle") -Recurse -File -Include *.cs, *.csproj, *.props, *.targets, *.json, *.hlsl |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($f in $sources) {
    $m = Select-String -Path $f.FullName -Pattern $pattern -AllMatches
    if ($m) { $hits += $m | ForEach-Object { "$($_.Path):$($_.LineNumber): $($_.Line.Trim())" } }
}
# the engine's assemblies as built (Bards' own game and plug-in assemblies are Bards', not the engine's)
$bins = Get-ChildItem -Path (Join-Path $root "hosts/Kettle/bin") -Recurse -File -Include kettle.dll, Kettle.*.dll, UnityCompat.dll -ErrorAction SilentlyContinue
foreach ($b in $bins) {
    $text = [System.Text.Encoding]::Unicode.GetString([System.IO.File]::ReadAllBytes($b.FullName)) + [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($b.FullName))
    if ($text -match $pattern) { $hits += "$($b.FullName): names the Bards folder" }
}
if ($hits.Count -gt 0) {
    Write-Host "check-paths: the engine names the Bards folder:"
    $hits | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "check-paths: ok ($($sources.Count) source files, $($bins.Count) assemblies; no path under the Bards folder)"
exit 0
