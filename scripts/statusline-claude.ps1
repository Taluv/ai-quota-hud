$ErrorActionPreference = "SilentlyContinue"

$raw = [Console]::In.ReadToEnd()
if ([string]::IsNullOrWhiteSpace($raw)) {
    exit 0
}

$cacheDir = Join-Path $env:LOCALAPPDATA "AIQuotaHUD"
if (-not (Test-Path $cacheDir)) {
    New-Item -ItemType Directory -Path $cacheDir | Out-Null
}

$cacheFile = Join-Path $cacheDir "claude_quota.json"
[System.IO.File]::WriteAllText($cacheFile, $raw, [System.Text.Encoding]::UTF8)

try {
    $d = $raw | ConvertFrom-Json
    $parts = @()
    if ($d.model -and $d.model.display_name) {
        $parts += $d.model.display_name
    }
    if ($d.rate_limits -and $d.rate_limits.five_hour -and $null -ne $d.rate_limits.five_hour.used_percentage) {
        $rem5 = [int][Math]::Round(100 - [double]$d.rate_limits.five_hour.used_percentage)
        $parts += "5h:$rem5%"
    }
    if ($d.rate_limits -and $d.rate_limits.seven_day -and $null -ne $d.rate_limits.seven_day.used_percentage) {
        $rem7 = [int][Math]::Round(100 - [double]$d.rate_limits.seven_day.used_percentage)
        $parts += "7d:$rem7%"
    }
    if ($parts.Count -gt 0) {
        Write-Output ($parts -join " | ")
    }
} catch {
    # Ignore parse error for terminal status line echo
}
