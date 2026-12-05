# Genera el ejecutable autocontenido y el instalador de TurboPC.
# Uso:  powershell -ExecutionPolicy Bypass -File .\build-installer.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location -LiteralPath $root

Write-Host '==> Cerrando instancias abiertas de TurboPC...'
Get-Process -Name 'TurboPC-App' -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host '==> Publicando ejecutable autocontenido...'
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -v q --nologo -o publish

if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación del ejecutable.' }

Write-Host '==> Buscando Inno Setup (ISCC.exe)...'
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

if (-not $iscc) {
    $iscc = (Get-ChildItem -Path "$env:ProgramFiles", "${env:ProgramFiles(x86)}", "$env:LOCALAPPDATA\Programs" `
            -Filter ISCC.exe -Recurse -ErrorAction SilentlyContinue |
            Select-Object -First 1).FullName
}

if (-not $iscc) {
    throw 'No se encontró Inno Setup. Instálalo con: winget install JRSoftware.InnoSetup'
}

Write-Host "==> Compilando instalador con $iscc ..."
& $iscc '.\TurboPC.iss'
if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación del instalador.' }

Write-Host ''
Write-Host 'Listo. Instalador generado en: .\installer'
Get-ChildItem -LiteralPath '.\installer' -Filter '*.exe' |
    Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } |
    Format-Table -AutoSize
