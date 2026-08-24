# Builds the distributable installer: one self-contained .exe that carries the whole app and
# installs it on any Windows 10 1809+ x64 PC with no .NET, no admin rights and no extra files.
#
# Run this after changing anything in DesktopPet/ (code, Config/*.json, Assets/) to refresh the
# installer with those changes:
#
#     powershell -ExecutionPolicy Bypass -File build-installer.ps1
#
# Result: "<Desktop>\Instalador Mascota\MascotaInstalador.exe" (plus LEEME.txt / Desinstalar.bat,
# which are left untouched if they already exist).

$ErrorActionPreference = 'Stop'

$repo = $PSScriptRoot
$publishDir = Join-Path $repo 'PublishInstaller'
$payloadZip = Join-Path $repo 'Installer\MascotaApp.zip'
$installerOut = Join-Path $repo 'InstallerOut'
$deliverable = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Instalador Mascota'

Write-Host '=== 1/4  Publicando la app (self-contained, un solo archivo) ===' -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish (Join-Path $repo 'DesktopPet\DesktopPet.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish de la app fallo.' }

# The .pdb is debug symbols only — shipping it would add weight to the installer for nothing.
Get-ChildItem $publishDir -Filter *.pdb | Remove-Item -Force

Write-Host '=== 2/4  Empaquetando el payload ===' -ForegroundColor Cyan
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $payloadZip -Force

Write-Host '=== 3/4  Compilando el instalador ===' -ForegroundColor Cyan
if (Test-Path $installerOut) { Remove-Item $installerOut -Recurse -Force }
dotnet publish (Join-Path $repo 'Installer\MascotaInstaller.csproj') -c Release -o $installerOut
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish del instalador fallo.' }

Write-Host '=== 4/4  Copiando a la carpeta de entrega ===' -ForegroundColor Cyan
New-Item -ItemType Directory -Path $deliverable -Force | Out-Null
Copy-Item (Join-Path $installerOut 'MascotaInstalador.exe') $deliverable -Force

$size = [math]::Round((Get-Item (Join-Path $deliverable 'MascotaInstalador.exe')).Length / 1MB, 1)

Write-Host ''
Write-Host '============================================' -ForegroundColor Green
Write-Host '  Instalador listo' -ForegroundColor Green
Write-Host "  $deliverable\MascotaInstalador.exe  ($size MB)" -ForegroundColor Green
Write-Host '============================================' -ForegroundColor Green
