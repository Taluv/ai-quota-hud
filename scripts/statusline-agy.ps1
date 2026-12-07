$ErrorActionPreference = "SilentlyContinue"

$raw = [Console]::In.ReadToEnd()
if ([string]::IsNullOrWhiteSpace($raw)) {
    exit 0
}

$cacheDir = Join-Path $env:LOCALAPPDATA "AIQuotaHUD"
if (-not (Test-Path $cacheDir)) {
    New-Item -ItemType Directory -Path $cacheDir | Out-Null
}

$cacheFile = Join-Path $cacheDir "agy_quota.json"
[System.IO.File]::WriteAllText($cacheFile, $raw, [System.Text.Encoding]::UTF8)

try {
    $data = $raw | ConvertFrom-Json
    if ($data.quota) {
        $parts = @()
        foreach ($prop in $data.quota.PSObject.Properties) {
            $frac = $prop.Value.remaining_fraction
            if ($null -ne $frac) {
                $pct = [int][Math]::Round([double]$frac * 100)
                $parts += "$($prop.Name): $pct%"
            }
        }
        if ($parts.Count -gt 0) {
            Write-Output ($parts -join " | ")
        }
    }
} catch {
    # Ignore parse error for terminal status line echo
}
