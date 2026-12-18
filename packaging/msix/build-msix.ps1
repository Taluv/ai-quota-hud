param(
    [string]$IdentityName = "Taluv.AIQuotaHUD",
    [string]$Publisher = "CN=Taluv",
    [string]$PublisherDisplayName = "Taluv",
    [string]$Version = "1.2.2.0",
    [switch]$SkipBuild,
    [switch]$StageOnly,
    [switch]$SelfSign
)

$ErrorActionPreference = "Stop"

$MsixDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $MsixDir "..\..")
$DistDir = Join-Path $RepoRoot "dist"
$StageDir = Join-Path $DistDir "msix-stage"
$StageAssetsDir = Join-Path $StageDir "Assets"
$SrcAssetsDir = Join-Path $MsixDir "Assets"
$TemplatePath = Join-Path $MsixDir "AppxManifest.template.xml"
$ExePath = Join-Path $DistDir "AIQuotaHUD.exe"
$OutMsix = Join-Path $DistDir "AIQuotaHUD-store-x64.msix"

if (-not $SkipBuild) {
    & (Join-Path $RepoRoot "build.ps1")
}

if (-not (Test-Path $ExePath)) {
    throw "Executable not found at $ExePath"
}
if (-not (Test-Path $TemplatePath)) {
    throw "AppxManifest template not found at $TemplatePath"
}
if (-not (Test-Path $SrcAssetsDir)) {
    throw "MSIX Assets folder not found at $SrcAssetsDir"
}

if ($Version -match "^[vV]") {
    $Version = $Version.Substring(1)
}
$verParts = $Version.Split(".")
if ($verParts.Length -eq 3) {
    $Version = "$Version.0"
}
elseif ($verParts.Length -ne 4) {
    throw "Version must have 3 or 4 numeric parts (e.g. 1.2.0 or 1.2.0.0). Got: $Version"
}

if (Test-Path $StageDir) {
    Remove-Item -Recurse -Force $StageDir
}
New-Item -ItemType Directory -Path $StageAssetsDir -Force | Out-Null

Copy-Item $ExePath (Join-Path $StageDir "AIQuotaHUD.exe")

# Copy only package PNG assets (exclude .ico and Partner Center 300x300 store upload icon)
Get-ChildItem -Path $SrcAssetsDir -Filter "*.png" | Where-Object {
    $_.Name -ne "StoreIcon-300x300.png"
} | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $StageAssetsDir $_.Name)
}

$manifestRaw = Get-Content -Path $TemplatePath -Raw -Encoding UTF8
$manifestRendered = $manifestRaw `
    -replace "__IDENTITY_NAME__", ([System.Security.SecurityElement]::Escape($IdentityName)) `
    -replace "__PUBLISHER__", ([System.Security.SecurityElement]::Escape($Publisher)) `
    -replace "__PUBLISHER_DISPLAY_NAME__", ([System.Security.SecurityElement]::Escape($PublisherDisplayName)) `
    -replace "__VERSION__", ([System.Security.SecurityElement]::Escape($Version))

$ManifestOut = Join-Path $StageDir "AppxManifest.xml"
[System.IO.File]::WriteAllText($ManifestOut, $manifestRendered, [System.Text.UTF8Encoding]::new($false))

# Validate XML well-formedness & referenced paths
[xml]$xmlDoc = Get-Content -Path $ManifestOut -Raw -Encoding UTF8
$ns = New-Object System.Xml.XmlNamespaceManager($xmlDoc.NameTable)
$ns.AddNamespace("f", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
$ns.AddNamespace("uap", "http://schemas.microsoft.com/appx/manifest/uap/windows10")

$exeNode = $xmlDoc.SelectSingleNode("//f:Application", $ns)
if (-not (Test-Path (Join-Path $StageDir $exeNode.Executable))) {
    throw "Staged executable missing: $($exeNode.Executable)"
}

$logoNode = $xmlDoc.SelectSingleNode("//f:Properties/f:Logo", $ns)
$veNode = $xmlDoc.SelectSingleNode("//uap:VisualElements", $ns)
$tileNode = $xmlDoc.SelectSingleNode("//uap:DefaultTile", $ns)
$splashNode = $xmlDoc.SelectSingleNode("//uap:SplashScreen", $ns)

$requiredAssets = @(
    $logoNode.InnerText,
    $veNode.Square150x150Logo,
    $veNode.Square44x44Logo,
    $tileNode.Wide310x150Logo,
    $splashNode.Image
)

foreach ($relAsset in $requiredAssets) {
    $assetFull = Join-Path $StageDir $relAsset
    if (-not (Test-Path $assetFull)) {
        throw "Referenced MSIX asset missing in stage: $relAsset"
    }
}

Write-Host "MSIX stage validated cleanly: $StageDir" -ForegroundColor Green

if ($StageOnly) {
    Write-Host "StageOnly requested; skipping makeappx.exe packaging." -ForegroundColor Yellow
    return
}

function Find-SdkTool([string]$toolName) {
    $cmd = Get-Command $toolName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $kitsRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
    if (Test-Path $kitsRoot) {
        $found = Get-ChildItem -Path $kitsRoot -Filter $toolName -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

$MakeAppx = Find-SdkTool "makeappx.exe"
if (-not $MakeAppx) {
    throw "makeappx.exe not found. Install Windows 10/11 SDK, or run with -StageOnly locally and build on GitHub Actions (.github/workflows/msix.yml)."
}

Write-Host "Packing MSIX using $MakeAppx..." -ForegroundColor Cyan
& $MakeAppx pack /d $StageDir /p $OutMsix /o
if ($LASTEXITCODE -ne 0) {
    throw "makeappx.exe failed with exit code $LASTEXITCODE"
}

if ($SelfSign) {
    $SignTool = Find-SdkTool "signtool.exe"
    if (-not $SignTool) {
        throw "signtool.exe not found for -SelfSign."
    }
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature -FriendlyName "AIQuotaHUD Local Test Cert" -CertStoreLocation "Cert:\CurrentUser\My" -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    Write-Host "Self-signing MSIX with thumbprint $($cert.Thumbprint)..." -ForegroundColor Cyan
    & $SignTool sign /fd SHA256 /sha1 $cert.Thumbprint $OutMsix
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed with exit code $LASTEXITCODE"
    }
}

Write-Host "MSIX package ready: $OutMsix" -ForegroundColor Green
