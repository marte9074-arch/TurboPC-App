# Compila el APK de TurboPC Mobile usando el toolchain portátil.
# Uso:  powershell -ExecutionPolicy Bypass -File .\build-apk.ps1

$ErrorActionPreference = 'Stop'

$toolchain = Join-Path $env:LOCALAPPDATA 'TurboPC-Mobile'
$dotnet = Join-Path $toolchain '.dotnet\dotnet.exe'
$sdk = Join-Path $toolchain 'android-sdk'
$jdk = Join-Path $toolchain 'jdk17'

if (-not (Test-Path -LiteralPath $dotnet)) { throw "No se encontró .NET portátil en $dotnet" }
if (-not (Test-Path -LiteralPath $sdk)) { throw "No se encontró el Android SDK en $sdk" }
if (-not (Test-Path -LiteralPath $jdk)) { throw "No se encontró el JDK en $jdk" }

$env:JAVA_HOME = $jdk
$env:ANDROID_HOME = $sdk
$env:ANDROID_SDK_ROOT = $sdk

$project = Join-Path $PSScriptRoot 'TurboPCMobile\TurboPCMobile.csproj'

Write-Host '==> Compilando APK (Debug)...'
& $dotnet build $project -c Debug -f net8.0-android `
    -p:AndroidSdkDirectory=$sdk `
    -p:JavaSdkDirectory=$jdk `
    -p:AcceptAndroidSDKLicenses=true

if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación del APK.' }

$outputDir = Join-Path $PSScriptRoot 'TurboPCMobile\bin\Debug\net8.0-android'
$apk = Get-ChildItem -LiteralPath $outputDir -Filter '*-Signed.apk' -Recurse -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

if (-not $apk) { throw 'No se generó ningún APK firmado.' }

$target = Join-Path $PSScriptRoot 'TurboPC-Mobile.apk'
Copy-Item -LiteralPath $apk.FullName -Destination $target -Force

Write-Host ''
Write-Host "APK listo: $target"
Get-Item -LiteralPath $target |
    Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } |
    Format-Table -AutoSize
