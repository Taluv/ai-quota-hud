$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $RootDir "src"
$DistDir = Join-Path $RootDir "dist"
$OutExe = Join-Path $DistDir "AIQuotaHUD.exe"

if (-not (Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir | Out-Null
}

$FwDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$Csc = Join-Path $FwDir "csc.exe"
if (-not (Test-Path $Csc)) {
    throw "csc.exe not found at $Csc"
}

$Refs = @(
    (Join-Path $FwDir "WPF\PresentationCore.dll"),
    (Join-Path $FwDir "WPF\PresentationFramework.dll"),
    (Join-Path $FwDir "WPF\WindowsBase.dll"),
    (Join-Path $FwDir "System.Xaml.dll"),
    (Join-Path $FwDir "System.Windows.Forms.dll"),
    (Join-Path $FwDir "System.Drawing.dll"),
    (Join-Path $FwDir "System.Web.Extensions.dll"),
    (Join-Path $FwDir "System.Core.dll"),
    (Join-Path $FwDir "System.dll")
)

$SrcFiles = @(
    (Join-Path $SrcDir "Localization.cs"),
    (Join-Path $SrcDir "Models.cs"),
    (Join-Path $SrcDir "Analytics.cs"),
    (Join-Path $SrcDir "QrCode.cs"),
    (Join-Path $SrcDir "CompanionServer.cs"),
    (Join-Path $SrcDir "Updater.cs"),
    (Join-Path $SrcDir "Parsers.cs"),
    (Join-Path $SrcDir "Providers.cs"),
    (Join-Path $SrcDir "HudWindow.cs"),
    (Join-Path $SrcDir "Program.cs")
)

$ArgsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:x64",
    "/codepage:65001",
    "/utf8output",
    "/out:$OutExe"
)

$IconPath = Join-Path $RootDir "packaging\msix\Assets\AIQuotaHUD.ico"
if (Test-Path $IconPath) {
    $ArgsList += "/win32icon:$IconPath"
}

foreach ($r in $Refs) {
    if (-not (Test-Path $r)) {
        throw "Missing reference assembly: $r"
    }
    $ArgsList += "/reference:$r"
}

foreach ($s in $SrcFiles) {
    if (-not (Test-Path $s)) {
        throw "Missing source file: $s"
    }
    $ArgsList += $s
}

Write-Host "Building AIQuotaHUD.exe..." -ForegroundColor Cyan
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $OutExe" -ForegroundColor Green
