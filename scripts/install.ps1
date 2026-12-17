$ErrorActionPreference = "Stop"

# One-line installer / updater for AI Quota HUD (Windows x64)
# Usage: irm https://raw.githubusercontent.com/Taluv/ai-quota-hud/main/scripts/install.ps1 | iex

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Repo = "Taluv/ai-quota-hud"
$InstallDir = Join-Path $env:LOCALAPPDATA "AIQuotaHUD"
$ExePath = Join-Path $InstallDir "AIQuotaHUD.exe"
$ApiUrl = "https://api.github.com/repos/$Repo/releases/latest"

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

Write-Host "Checking latest release for $Repo..." -ForegroundColor Cyan
$Headers = @{ "User-Agent" = "AIQuotaHUD-Installer" }
$Release = Invoke-RestMethod -Uri $ApiUrl -Headers $Headers
$Asset = $Release.assets | Where-Object { $_.name -eq "AIQuotaHUD-windows-x64.exe" } | Select-Object -First 1

if (-not $Asset) {
    $DownloadUrl = "https://github.com/$Repo/releases/latest/download/AIQuotaHUD-windows-x64.exe"
    $VersionTag = "latest"
} else {
    $DownloadUrl = $Asset.browser_download_url
    $VersionTag = $Release.tag_name
}

# Stop any running instance cleanly before replacing binary
Get-Process -Name "AIQuotaHUD" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

Write-Host "Downloading AI Quota HUD ($VersionTag)..." -ForegroundColor Cyan
$TempPath = "$ExePath.download"
Invoke-WebRequest -Uri $DownloadUrl -OutFile $TempPath -UseBasicParsing
Move-Item -Path $TempPath -Destination $ExePath -Force
Unblock-File -Path $ExePath -ErrorAction SilentlyContinue

# Create Start Menu shortcut
$StartMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\AI Quota HUD.lnk"
try {
    $Wsh = New-Object -ComObject WScript.Shell
    $Shortcut = $Wsh.CreateShortcut($StartMenu)
    $Shortcut.TargetPath = $ExePath
    $Shortcut.WorkingDirectory = $InstallDir
    $Shortcut.Description = "AI Quota HUD - Antigravity, Claude Code & Codex CLI"
    $Shortcut.Save()
} catch {
    # Shortcut creation is optional
}

Write-Host "Installed AI Quota HUD ($VersionTag) to: $ExePath" -ForegroundColor Green
Write-Host "Starting AI Quota HUD..." -ForegroundColor Cyan
Start-Process -FilePath $ExePath
