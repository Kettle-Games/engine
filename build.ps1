# Builds the Kettle engine and the Bards host. Usage: ./build.ps1 [-Configuration Release]
param([string]$Configuration = "Debug")
$ErrorActionPreference = "Stop"
dotnet build "$PSScriptRoot/Kettle.sln" -c $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Run: dotnet run --project hosts/Bards -c $Configuration"
