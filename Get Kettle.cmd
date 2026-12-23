@echo off
rem Download this one file and double-click it. It gets Kettle and its games side by side in C:\Projects, or
rem updates the copies already there: the engine (C:\Projects\engine), Meadow (C:\Projects\engine-meadow, the example
rem Kettle Editor opens) and Bards' port (C:\Projects\bards-kettle, private: GitHub may ask you to sign in). Then it
rem opens the engine's folder: Kettle Editor starts with a double-click; Play Bards is in bards-kettle.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "if (-not (Get-Command git -ErrorAction SilentlyContinue)) { if (Get-Command winget -ErrorAction SilentlyContinue) { winget install --id Git.Git -e --accept-package-agreements --accept-source-agreements; $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User') } else { Start-Process 'https://git-scm.com/download/win'; Write-Host 'Install Git, then double-click this again.'; exit 1 } };" ^
  "$top = 'C:\Projects'; $engine = Join-Path $top 'engine'; if (-not (Test-Path (Join-Path $engine '.git')) -and (Test-Path (Join-Path $top 'kettle\.git'))) { $engine = Join-Path $top 'kettle' };" ^
  "function Get-Repo([string] $name, [string] $dir) { if (Test-Path (Join-Path $dir '.git')) { git -C $dir fetch -q origin main; if ($LASTEXITCODE) { return $false }; if (git -C $dir status --porcelain) { git -C $dir stash push -q -u -m 'Kept by Get Kettle'; Write-Host ('Your local changes in ' + $dir + ' were put aside (git stash), not lost.') }; git -C $dir checkout -q main; if ($LASTEXITCODE) { return $false }; git -C $dir merge -q --ff-only origin/main } else { git clone ('https://github.com/Kettle-Games/' + $name + '.git') $dir }; return ($LASTEXITCODE -eq 0) };" ^
  "if (-not (Get-Repo 'engine' $engine)) { exit 1 };" ^
  "foreach ($g in 'engine-meadow', 'bards-kettle') { if (-not (Get-Repo $g (Join-Path $top $g))) { Write-Host ('Could not get or update ' + $g + '; the rest is ready.') -ForegroundColor Yellow } };" ^
  "Start-Process explorer.exe $engine"
if errorlevel 1 pause
