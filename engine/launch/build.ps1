<#
  Building and starting the Kettle editor, for launch.ps1 and a port's try script (dot-source it). A Kettle that is
  open keeps its program's files locked, and a build then fails halfway, with some files new and some old: so while one
  is open nothing is updated or built, and another window of the same version starts.
#>
function Get-KettleOutput([string] $engine) { Join-Path $engine 'hosts\Editor\bin\Release' }

function Test-KettleBuilt([string] $engine) {
    $bin = Get-KettleOutput $engine
    return (Test-Path -LiteralPath $bin) -and [bool](Get-ChildItem -LiteralPath $bin -Recurse -Filter 'kettle.dll' -File | Select-Object -First 1)
}

function Test-KettleOpen([string] $engine) {
    $bin = (Get-KettleOutput $engine) + '\'
    foreach ($p in @(Get-Process -Name kettle -ErrorAction SilentlyContinue)) {
        if ($p.Path -and $p.Path.StartsWith($bin, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

# Builds the editor. True when there is one to start: the new one, or the last that built (said, with the errors above).
function Build-Kettle([string] $engine) {
    $built = Test-KettleBuilt $engine
    if ($built -and (Test-KettleOpen $engine)) {
        Write-Host 'Kettle is already open, so this starts another of the same version. Close every Kettle to get updates.' -ForegroundColor Yellow
        return $true
    }
    & dotnet build (Join-Path $engine 'hosts\Editor') -c Release -nologo -v quiet -clp:ErrorsOnly | Out-Host
    if ($LASTEXITCODE -eq 0) { return $true }
    if ($built) { Write-Host 'This version of Kettle did not build (above): starting the last one that did.' -ForegroundColor Yellow; return $true }
    Write-Host 'Kettle did not build (above).' -ForegroundColor Red
    return $false
}
