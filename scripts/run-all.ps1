# Starts the Temporal dev server, worker and web app in separate windows (Windows / PowerShell 7+).
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Start-Process pwsh -ArgumentList "-NoExit", "-Command", "temporal server start-dev --db-filename quickbite.db"
Start-Sleep -Seconds 4
Start-Process pwsh -ArgumentList "-NoExit", "-Command", "dotnet run --project src/QuickBite.Worker"
Start-Process pwsh -ArgumentList "-NoExit", "-Command", "dotnet run --project src/QuickBite.Web"

Write-Host "Temporal UI : http://localhost:8233"
Write-Host "QuickBite   : http://localhost:5080"
