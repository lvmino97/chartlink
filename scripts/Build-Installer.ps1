# Rebuilds ChartLinkSetup.exe from source.
# Needs: .NET SDK 8 (or newer), Python 3 with PyInstaller + Pillow, Inno Setup 7 (ISCC), and a Clone Hero v1.1
# install with BepInEx already run once (source of the bundled BepInEx runtime files).
# Usage: .\scripts\Build-Installer.ps1 -GameDir "C:\path\to\Clone Hero" [-Dotnet dotnet] [-Iscc ISCC.exe]
param(
    [string]$GameDir = $env:CHARTLINK_GAME_DIR,
    [string]$Dotnet = 'dotnet',
    [string]$Iscc = 'ISCC.exe',
    [string]$Python = 'python'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

if (-not $GameDir) {
    $candidates = @(
        (Join-Path $env:USERPROFILE 'Games\Clone Hero'),
        (Join-Path $env:USERPROFILE 'Clone Hero'),
        'C:\Program Files\Clone Hero',
        'C:\Program Files (x86)\Clone Hero'
    )
    $GameDir = $candidates | Where-Object { Test-Path (Join-Path $_ 'Clone Hero.exe') } | Select-Object -First 1
}
if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir 'Clone Hero.exe'))) {
    throw 'Clone Hero install not found. Pass -GameDir "C:\path\to\Clone Hero" or set CHARTLINK_GAME_DIR.'
}
foreach ($req in 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'dotnet\coreclr.dll', 'BepInEx\core\BepInEx.Unity.IL2CPP.dll', 'BepInEx\config\BepInEx.cfg') {
    if (-not (Test-Path (Join-Path $GameDir $req))) {
        throw "BepInEx runtime file missing: $req. Run Clone Hero with BepInEx once first."
    }
}

Write-Output '== 1/4 Building plugin + release zip =='
& (Join-Path $PSScriptRoot 'Build-Release.ps1') -GameDir $GameDir -Dotnet $Dotnet | Out-Host

Write-Output '== 2/4 Building standalone relay executable =='
& $Python -m PyInstaller --noconfirm --onefile --console --name ChartLinkRelay --icon (Join-Path $root 'installer\assets\chartlink.ico') `
    --distpath (Join-Path $root 'build\relay-dist') --workpath (Join-Path $root 'build\relay-build') --specpath (Join-Path $root 'build\relay-spec') `
    (Join-Path $root 'relay\relay.py') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'PyInstaller failed' }

Write-Output '== 3/4 Staging installer payload =='
$dist = Join-Path $root 'dist\ChartLink-1.0.0'
$stage = Join-Path $root 'installer\stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\plugin", "$stage\bepinex\BepInEx\config", "$stage\relay", "$stage\docs\screenshots" | Out-Null
Copy-Item (Join-Path $dist 'BepInEx\plugins\ChartLink\*.dll') "$stage\plugin" -Force
foreach ($f in 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version') { Copy-Item (Join-Path $GameDir $f) "$stage\bepinex\$f" -Force }
Copy-Item (Join-Path $GameDir 'dotnet') "$stage\bepinex\dotnet" -Recurse -Force
# Only the BepInEx runtime is bundled. Interop assemblies and Unity base libraries are generated on first launch
# by BepInEx itself, so the public installer does not redistribute game-derived or Unity binaries.
Copy-Item (Join-Path $GameDir 'BepInEx\core') "$stage\bepinex\BepInEx\core" -Recurse -Force
Copy-Item (Join-Path $GameDir 'BepInEx\config\BepInEx.cfg') "$stage\bepinex\BepInEx\config\BepInEx.cfg" -Force
$bepAssets = Join-Path $root 'installer\assets\bepinex'
if (Test-Path $bepAssets) { Copy-Item (Join-Path $bepAssets '*') "$stage\bepinex\BepInEx" -Force }
Copy-Item (Join-Path $root 'relay\relay.py'), (Join-Path $root 'relay\README.md') "$stage\relay" -Force
Copy-Item (Join-Path $root 'build\relay-dist\ChartLinkRelay.exe') "$stage\relay\ChartLinkRelay.exe" -Force
Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'THIRD_PARTY_NOTICES.txt'), (Join-Path $root 'LICENSE') "$stage\docs" -Force
Copy-Item (Join-Path $root 'docs\screenshots\*.png') "$stage\docs\screenshots" -Force

Write-Output '== 4/4 Compiling installer =='
& $Iscc (Join-Path $root 'installer\ChartLink.iss') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compile failed' }
Get-Item (Join-Path $root 'dist\ChartLinkSetup-1.0.0.exe') | Select-Object @{n='MB'; e={[math]::Round($_.Length/1MB,2)}}, FullName | Format-List
