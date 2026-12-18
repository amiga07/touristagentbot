#!/usr/bin/env sh
set -e

cd "$(dirname "$0")"
dotnet build

if command -v pwsh >/dev/null 2>&1; then
    pwsh -NoProfile -File bin/Debug/net8.0/playwright.ps1 install chromium
else
    echo "Для установки браузера Playwright нужен PowerShell (pwsh)." >&2
    exit 1
fi

dotnet run --no-build
