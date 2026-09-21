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

# Installer/ is kept out of git on purpose (see .gitignore), so a fresh clone has this script but
# not the installer project it compiles. Fail here with an explanation rather than four minutes
# later, in the middle of step 3, with a bare "project file does not exist".
$installerProject = Join-Path $repo 'Installer\MascotaInstaller.csproj'
if (-not (Test-Path $installerProject)) {
    throw "No se encuentra 'Installer\MascotaInstaller.csproj'. La carpeta Installer\ se mantiene " +
          "fuera de git a proposito, asi que no viene al clonar el repositorio: tienes que tenerla " +
          "en local (copiala de otra maquina o de tu copia de seguridad) antes de construir el instalador."
}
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

# Second barrier. The .csproj already keeps ai-keys.json out of a publish, but this zip takes
# whatever is in $publishDir and hands it to every person who installs the app, so a stray key
# file here means a leaked API key. The same goes for conversation.json, the local transcript.
# Belt and braces on purpose: one forgotten flag in the .csproj should not be enough to ship
# either of them.
foreach ($secret in @('Config\ai-keys.json', 'ai-keys.json', 'conversation.json')) {
    $strays = Join-Path $publishDir $secret
    if (Test-Path $strays) {
        Write-Host "    Quitando $secret del directorio de publicacion antes de empaquetar" -ForegroundColor Yellow
        Remove-Item $strays -Force
    }
}

if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $payloadZip -Force

# And check the result rather than trusting the deletion: read the zip's entry names back and
# refuse to go on if anything that looks like a key or a transcript made it in.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($payloadZip)
try {
    $leaked = @($zip.Entries | Where-Object { $_.FullName -match 'ai-keys|conversation' } | ForEach-Object { $_.FullName })
}
finally {
    $zip.Dispose()
}
if ($leaked.Count -gt 0) {
    Remove-Item $payloadZip -Force
    throw "El payload contiene ficheros que no deben distribuirse: $($leaked -join ', '). " +
          "Se ha borrado el zip. Revisa que no queden claves ni transcripciones en '$publishDir' antes de volver a construir el instalador."
}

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
