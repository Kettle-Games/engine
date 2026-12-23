@echo off
rem Download this one file and double-click it. It gets Kettle (into C:\Projects\kettle, or updates the copy already
rem in C:\Projects\engine) and opens the folder: Kettle Editor, Play Bards and Bards in Studio start with a double-click.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "if (-not (Get-Command git -ErrorAction SilentlyContinue)) { if (Get-Command winget -ErrorAction SilentlyContinue) { winget install --id Git.Git -e --accept-package-agreements --accept-source-agreements; $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User') } else { Start-Process 'https://git-scm.com/download/win'; Write-Host 'Install Git, then double-click this again.'; exit 1 } };" ^
  "$dir = 'C:\Projects\kettle'; if (Test-Path (Join-Path 'C:\Projects\engine' 'engine\games')) { $dir = 'C:\Projects\engine' };" ^
  "if (Test-Path (Join-Path $dir '.git')) { git -C $dir fetch -q origin main; if (git -C $dir status --porcelain) { git -C $dir stash push -q -u -m 'Kept by Get Kettle'; Write-Host 'Your local changes were put aside (git stash), not lost.' }; git -C $dir checkout -q main; if ($LASTEXITCODE) { exit 1 }; git -C $dir merge -q --ff-only origin/main; if ($LASTEXITCODE) { exit 1 } } else { git clone https://github.com/Kettle-Games/engine.git $dir; if ($LASTEXITCODE) { exit 1 } };" ^
  "Start-Process explorer.exe $dir"
if errorlevel 1 pause
