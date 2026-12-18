$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

dotnet build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$shell = Get-Command pwsh -ErrorAction SilentlyContinue
if (-not $shell) { $shell = Get-Command powershell -ErrorAction SilentlyContinue }
if (-not $shell) {
    throw "PowerShell is required (pwsh or Windows PowerShell)."
}

$playwrightScript = Join-Path $PSScriptRoot "bin/Debug/net8.0/playwright.ps1"
if (-not (Test-Path $playwrightScript)) {
    throw "playwright.ps1 was not found. Restore the Microsoft.Playwright package."
}

& $shell.Source -NoProfile -File $playwrightScript install chromium
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet run --no-build
