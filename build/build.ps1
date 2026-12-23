#requires -Version 5.1
<#
Builds release artifacts for DST Hosting:
  dist/panel-linux/dst-panel          Linux x64 self-contained single-file panel
  dist/admin-app/DST Hosting Admin.exe Tauri Admin console (embeds panel + installer)
  dist/player-app/DST Hosting Player.exe Tauri Player client
  dist/DSTHosting-windows-x64.zip      Distributable zip (both apps)
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$version = "1.0.0"

$dist = Join-Path $root "dist"
$panelOut = Join-Path $dist "panel-linux"
$adminOut = Join-Path $dist "admin-app"
$playerOut = Join-Path $dist "player-app"
$zip = Join-Path $dist "DSTHosting-windows-x64.zip"

foreach ($p in @($panelOut, $adminOut, $playerOut)) {
  if (Test-Path $p) { Remove-Item -Recurse -Force $p }
}
if (Test-Path $zip) { Remove-Item -Force $zip }
# Legacy artifacts from the old WinForms single-app build.
foreach ($legacy in @((Join-Path $dist "app"), (Join-Path $dist "DSTHosting-win-x64.zip"))) {
  if (Test-Path $legacy) { Remove-Item -Recurse -Force $legacy }
}
New-Item -ItemType Directory -Force -Path $dist | Out-Null

function Invoke-TauriAppBuild([string]$appDir, [string[]]$exeNames, [string]$displayName, [string]$outDir) {
  $nodeModules = Join-Path $appDir "node_modules"
  if (-not (Test-Path $nodeModules)) {
    Write-Host "[build] Installing npm dependencies for $displayName..."
    Push-Location $appDir
    try {
      $ErrorActionPreference = "Continue"
      & npm install --no-audit --no-fund 2>&1 | ForEach-Object { Write-Host $_ }
      $code = $LASTEXITCODE
      $ErrorActionPreference = "Stop"
      if ($code -ne 0) { throw "npm install failed for $appDir." }
    } finally { Pop-Location }
  }
  Write-Host "[build] Building $displayName (Tauri, no installer bundle)..."
  Push-Location $appDir
  try {
    $ErrorActionPreference = "Continue"
    & cargo tauri build --no-bundle 2>&1 | ForEach-Object { Write-Host $_ }
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    if ($code -ne 0) { throw "Tauri build failed for $appDir." }
  } finally { Pop-Location }

  $release = Join-Path $appDir "src-tauri/target/release"
  $found = $null
  foreach ($name in $exeNames) {
    $candidate = Join-Path $release $name
    if (Test-Path $candidate) { $found = $candidate; break }
  }
  if (-not $found) {
    $exes = Get-ChildItem -Path $release -Filter "*.exe" -File -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name
    throw "Built exe not found for $displayName in $release. Found: $($exes -join ', ')"
  }
  New-Item -ItemType Directory -Force -Path $outDir | Out-Null
  $target = Join-Path $outDir ($displayName + ".exe")
  Copy-Item -Force $found $target
  Write-Host "[build] Built $displayName -> $target"
  return $target
}

Write-Host "[build] Publishing Linux panel (self-contained single file)..."
dotnet publish src/DSTHosting.Panel/DSTHosting.Panel.csproj -c Release -r linux-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:Version=$version -o $panelOut --nologo
if ($LASTEXITCODE -ne 0) { throw "Panel publish failed." }

$panelBin = Join-Path $panelOut "dst-panel"
$panelExe = Join-Path $panelOut "dst-panel.exe"
if (Test-Path $panelExe) { Move-Item -Force $panelExe $panelBin }
if (-not (Test-Path $panelBin)) { throw "Published panel binary not found at $panelBin" }

# Refresh the payload embedded into the Admin app (compile-time include_bytes/include_str).
$adminResources = Join-Path $root "apps/admin-app/src-tauri/resources"
New-Item -ItemType Directory -Force -Path $adminResources | Out-Null
Copy-Item -Force (Join-Path $root "scripts/install.sh") (Join-Path $adminResources "install.sh")
$legacyPanelResource = Join-Path $adminResources "dst-panel"
if (Test-Path $legacyPanelResource) { Remove-Item -Force $legacyPanelResource }
$panelGz = Join-Path $adminResources "dst-panel.gz"
Write-Host "[build] Compressing panel payload (gzip level 9) for faster SSH upload..."
& python -c "import gzip, pathlib, sys; src=pathlib.Path(sys.argv[1]); dst=pathlib.Path(sys.argv[2]); dst.write_bytes(gzip.compress(src.read_bytes(), compresslevel=9, mtime=0)); print(f'  dst-panel: {src.stat().st_size/1048576:.1f} MB -> gzip {dst.stat().st_size/1048576:.1f} MB')" $panelBin $panelGz
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $panelGz)) { throw "Panel gzip payload generation failed." }

$playerExe = Invoke-TauriAppBuild (Join-Path $root "apps/player-app") @("dst-hosting-player.exe", "DST Hosting Player.exe") "DST Hosting Player" $playerOut

$playerGz = Join-Path $adminResources "dst-player.exe.gz"
Write-Host "[build] Compressing Player client payload (gzip level 9) for Admin install/update..."
& python -c "import gzip, pathlib, sys; src=pathlib.Path(sys.argv[1]); dst=pathlib.Path(sys.argv[2]); dst.write_bytes(gzip.compress(src.read_bytes(), compresslevel=9, mtime=0)); print(f'  dst-player: {src.stat().st_size/1048576:.1f} MB -> gzip {dst.stat().st_size/1048576:.1f} MB')" $playerExe $playerGz
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $playerGz)) { throw "Player gzip payload generation failed." }

$adminExe = Invoke-TauriAppBuild (Join-Path $root "apps/admin-app") @("dst-hosting-admin.exe", "DST Hosting Admin.exe") "DST Hosting Admin" $adminOut

Write-Host "[build] Creating zip (deflate level 9, max compression)..."
& python -c @"
import pathlib, sys, zipfile
out = pathlib.Path(sys.argv[1])
roots = [pathlib.Path(p) for p in sys.argv[2:]]
base = roots[0].parent
with zipfile.ZipFile(out, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9, allowZip64=True) as z:
    for root in roots:
        for f in sorted(root.rglob('*')):
            if f.is_file():
                z.write(f, str(f.relative_to(base)))
print(f'  zip: {out.stat().st_size/1048576:.1f} MB')
"@ $zip $adminOut $playerOut
if ($LASTEXITCODE -ne 0) { throw "Zip creation failed." }

Write-Host "[build] Done:"
Write-Host "  panel : $panelBin"
Write-Host "  admin : $adminExe"
Write-Host "  player: $playerExe"
Write-Host "  zip   : $zip"
