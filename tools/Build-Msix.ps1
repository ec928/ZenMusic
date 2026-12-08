# Build-Msix.ps1 - build and pack ZenMusic as an unsigned Store-ready MSIX package.
#
#   .\tools\Build-Msix.ps1              # build MSIX payload + pack -> dist-msix\ZenMusic.msix
#   .\tools\Build-Msix.ps1 -Register    # stage + register loose for local Store-identity testing

param(
    [switch]$Register,
    [string]$Version = $null
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path $PSScriptRoot -Parent
$csproj  = Join-Path $root 'ZenMusic.csproj'
$manifestSrc = Join-Path $root 'Package.appxmanifest'
$assets  = Join-Path $root 'Assets'
$stage   = Join-Path $root 'dist-msix\stage'
$outDir  = Join-Path $root 'dist-msix'

# Read version from ZenMusic.csproj
if (-not $Version) {
    $xml = Get-Content $csproj -Raw
    if ($xml -match '<Version>([0-9]+\.[0-9]+\.[0-9]+)</Version>') { $Version = $Matches[1] }
    else { throw "Could not read <Version> from ZenMusic.csproj" }
}
$pkgVersion = "$Version.0"
Write-Host "Packaging ZenMusic $pkgVersion (MSIX)" -ForegroundColor Cyan

# ---- Generate Store tile assets from ZenMusic.png ----
Add-Type -AssemblyName System.Drawing
$iconPath = Join-Path $root 'ZenMusic.png'
if (-not (Test-Path $iconPath)) { throw "Missing $iconPath" }
New-Item -ItemType Directory -Path $assets -Force | Out-Null

function Save-ResizedPng([System.Drawing.Image]$src, [int]$w, [int]$h, [int]$drawSize, [string]$dest) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $ox = [int](($w - $drawSize) / 2)
    $oy = [int](($h - $drawSize) / 2)
    $g.DrawImage($src, $ox, $oy, $drawSize, $drawSize)
    $g.Dispose()
    $bmp.Save($dest, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$srcImg = [System.Drawing.Image]::FromFile($iconPath)
try {
    Save-ResizedPng $srcImg 44  44  44  (Join-Path $assets 'Square44x44Logo.png')
    Save-ResizedPng $srcImg 50  50  50  (Join-Path $assets 'StoreLogo.png')
    Save-ResizedPng $srcImg 71  71  71  (Join-Path $assets 'Square71x71Logo.png')
    Save-ResizedPng $srcImg 150 150 150 (Join-Path $assets 'Square150x150Logo.png')
    Save-ResizedPng $srcImg 310 310 310 (Join-Path $assets 'Square310x310Logo.png')
    Save-ResizedPng $srcImg 310 150 136 (Join-Path $assets 'Wide310x150Logo.png')
    Save-ResizedPng $srcImg 620 300 220 (Join-Path $assets 'SplashScreen.png')
} finally {
    $srcImg.Dispose()
}
Write-Host "  Store assets generated in Assets\ (7 tiles)."

# ---- Keep Package.appxmanifest Version in sync ----
# Read as UTF-8 explicitly (PS 5.1 reads BOM-less files as ANSI and would mangle the en dash
# in DisplayName), and touch only the Identity element's Version, not TargetDeviceFamily MinVersion.
$mText = [System.IO.File]::ReadAllText($manifestSrc, [System.Text.Encoding]::UTF8)
$mUpdated = [regex]::Replace($mText, '(<Identity\b[^>]*?\sVersion=")[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+(")', "`${1}$pkgVersion`${2}")
if ($mUpdated -ne $mText) {
    [System.IO.File]::WriteAllText($manifestSrc, $mUpdated, (New-Object System.Text.UTF8Encoding($false)))
}

# ---- Clean stage & build packaged WinUI 3 output ----
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# Use MSBuild (dotnet build) with WindowsPackageType=MSIX so WindowsAppSDK + Win2D
# generate the full merged AppxManifest.xml (activatable classes) and resources.pri.
& dotnet build $csproj -c Release -p:Platform=x64 -p:WindowsPackageType=MSIX -p:GenerateAppxPackageOnBuild=false --no-restore
if ($LASTEXITCODE -ne 0) {
    & dotnet build $csproj -c Release -p:Platform=x64 -p:WindowsPackageType=MSIX -p:GenerateAppxPackageOnBuild=false
    if ($LASTEXITCODE -ne 0) { throw "MSIX dotnet build failed (exit $LASTEXITCODE)" }
}

# Strip debug symbols, build recipes, and portable markers from the MSIX payload
Get-ChildItem $stage -Include '*.pdb','*.build.appxrecipe' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force
foreach ($extra in @('portable.marker', 'Data', 'ZenMusic.deps.json.bak')) {
    $ep = Join-Path $stage $extra
    if (Test-Path $ep) { Remove-Item $ep -Recurse -Force }
}

$builtManifest = Join-Path $stage 'AppxManifest.xml'
if (-not (Test-Path $builtManifest)) {
    throw "Expected merged AppxManifest.xml in $stage -- not found!"
}
$priFile = Join-Path $stage 'resources.pri'
if (-not (Test-Path $priFile)) {
    Write-Host "  Warning: resources.pri not found in stage (checking *.pri)..." -ForegroundColor Yellow
    Get-ChildItem $stage -Filter '*.pri' | ForEach-Object { Write-Host "    $($_.Name)" }
}

if ($Register) {
    Write-Host "Registering loose MSIX package for testing..." -ForegroundColor Cyan
    Get-AppxPackage -Name 'ZenDevelopment.ZenMusicOfflineMusicPlayerOrganizer' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
    Add-AppxPackage -Register $builtManifest
    $pkg = Get-AppxPackage -Name 'ZenDevelopment.ZenMusicOfflineMusicPlayerOrganizer'
    Write-Host "Registered: $($pkg.PackageFullName)" -ForegroundColor Green
    return
}

# ---- Pack with MakeAppx ----
$makeAppx = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Filter 'MakeAppx.exe' -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $makeAppx) { throw "MakeAppx.exe not found under Windows Kits\10\bin" }

$msixPath = Join-Path $outDir 'ZenMusic.msix'
if (Test-Path $msixPath) { Remove-Item $msixPath -Force }
& $makeAppx pack /o /d $stage /p $msixPath
if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed (exit $LASTEXITCODE)" }

$sizeMb = [Math]::Round((Get-Item $msixPath).Length / 1MB, 1)
Write-Host ""
Write-Host "Package: $msixPath" -ForegroundColor Green
Write-Host "  $sizeMb MB (v$pkgVersion, unsigned Store-ready)"
