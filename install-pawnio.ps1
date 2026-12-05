# Instala el driver de sensores PawnIO de forma silenciosa.
# Se descarga desde el repositorio oficial y se verifica su hash SHA-256.

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$url = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe'
$expected = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'
$file = Join-Path $env:TEMP 'PawnIO_setup.exe'

Write-Host 'Descargando PawnIO...'
Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing

$hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash
if ($hash -ne $expected) {
    Write-Error "El hash de PawnIO no coincide. Se cancela la instalación."
    exit 1
}

Write-Host 'Instalando PawnIO en modo silencioso...'
$process = Start-Process -FilePath $file -ArgumentList '-install', '-silent' -Wait -PassThru

# 3010 = instalado correctamente, pero requiere reiniciar.
if ($process.ExitCode -eq 0 -or $process.ExitCode -eq 3010) {
    exit 0
}

Write-Error "PawnIO devolvió el código $($process.ExitCode)."
exit $process.ExitCode
