# Builds ChartLink, tests, the headless test peer, and the plugin-only release zip.
# Usage: .\scripts\Build-Release.ps1 -GameDir "C:\path\to\Clone Hero" [-Dotnet dotnet]
param(
    [string]$GameDir = $env:CHARTLINK_GAME_DIR,
    [string]$Dotnet = 'dotnet'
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
if (-not (Test-Path (Join-Path $GameDir 'BepInEx\interop\CloneHero.dll'))) {
    throw "BepInEx interop assemblies were not found in $GameDir. Run Clone Hero with BepInEx once first."
}

$dist = Join-Path $root 'dist'
$pkg = Join-Path $dist 'ChartLink-1.0.0'
$zip = Join-Path $dist 'ChartLink-1.0.0.zip'

& $Dotnet build (Join-Path $root 'src\ChartLink\ChartLink.csproj') -c Release "-p:GameDir=$GameDir" -p:CopyToPlugins=false | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'plugin build failed' }
& $Dotnet build (Join-Path $root 'tests\ChartLink.Tests\ChartLink.Tests.csproj') -c Release | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'tests build failed' }

if (Test-Path $pkg) { Remove-Item $pkg -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force (Join-Path $pkg 'BepInEx\plugins\ChartLink'), (Join-Path $pkg 'relay'), (Join-Path $pkg 'tools') | Out-Null
Copy-Item (Join-Path $root 'src\ChartLink\bin\Release\ChartLink.dll') (Join-Path $pkg 'BepInEx\plugins\ChartLink\ChartLink.dll')
Copy-Item (Join-Path $root 'src\ChartLink\bin\Release\ChartLink.Core.dll') (Join-Path $pkg 'BepInEx\plugins\ChartLink\ChartLink.Core.dll')
Copy-Item (Join-Path $root 'relay\relay.py'), (Join-Path $root 'relay\README.md') (Join-Path $pkg 'relay')
Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'THIRD_PARTY_NOTICES.txt'), (Join-Path $root 'LICENSE') $pkg
New-Item -ItemType Directory -Force (Join-Path $pkg 'docs\screenshots') | Out-Null
Copy-Item (Join-Path $root 'docs\screenshots\*.png') (Join-Path $pkg 'docs\screenshots')

# Self-contained headless friend used for UI tests (optional for end users).
& $Dotnet publish (Join-Path $root 'tests\ChartLink.TestPeer\ChartLink.TestPeer.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o (Join-Path $pkg 'tools\testpeer') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'testpeer publish failed' }

Compress-Archive -Path (Join-Path $pkg '*') -DestinationPath $zip -Force
Get-Item $zip | Select-Object @{n='MB';e={[math]::Round($_.Length/1MB,2)}}, FullName | Format-List
