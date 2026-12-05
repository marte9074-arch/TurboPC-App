$ErrorActionPreference = 'Stop'

$toolchain = Join-Path $env:LOCALAPPDATA 'TurboPC-Mobile'
$dotnet = Join-Path $toolchain '.dotnet\dotnet.exe'
$sdk = Join-Path $toolchain 'android-sdk'
$jdk = Join-Path $toolchain 'jdk17'
$keystore = Join-Path $PSScriptRoot 'keys\turbopc.keystore'
$passwordFile = Join-Path $PSScriptRoot 'keys\password.txt'

if (-not (Test-Path -LiteralPath $dotnet)) { throw "No se encontró .NET portátil en $dotnet" }
if (-not (Test-Path -LiteralPath $sdk)) { throw "No se encontró el Android SDK en $sdk" }
if (-not (Test-Path -LiteralPath $jdk)) { throw "No se encontró el JDK en $jdk" }
if (-not (Test-Path -LiteralPath $keystore)) { throw "No se encontró el keystore en $keystore" }
if (-not (Test-Path -LiteralPath $passwordFile)) { throw "No se encontró la contraseña en $passwordFile" }

$password = (Get-Content -LiteralPath $passwordFile -Raw).Trim()
if ([string]::IsNullOrWhiteSpace($password)) { throw 'La contraseña del keystore está vacía.' }

$env:JAVA_HOME = $jdk
$env:ANDROID_HOME = $sdk
$env:ANDROID_SDK_ROOT = $sdk

$project = Join-Path $PSScriptRoot 'TurboPCMobile\TurboPCMobile.csproj'

Write-Host '==> Compilando y firmando APK Release...'
& $dotnet publish $project -c Release -f net8.0-android `
    -p:AndroidSdkDirectory=$sdk `
    -p:JavaSdkDirectory=$jdk `
    -p:AcceptAndroidSDKLicenses=true `
    -p:AndroidKeyStore=true `
    -p:AndroidSigningKeyStore=$keystore `
    -p:AndroidSigningKeyAlias=turbopc `
    -p:AndroidSigningKeyPass=$password `
    -p:AndroidSigningStorePass=$password `
    -p:AndroidPackageFormats=apk `
    -p:EmbedAssembliesIntoApk=true `
    -p:AndroidLinkMode=SdkOnly

if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación del APK Release.' }

$outputDir = Join-Path $PSScriptRoot 'TurboPCMobile\bin\Release'
$apk = Get-ChildItem -LiteralPath $outputDir -Filter '*-Signed.apk' -Recurse -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

if (-not $apk) { throw 'No se generó ningún APK Release firmado.' }

$target = Join-Path $PSScriptRoot 'TurboPC-Mobile-release.apk'
Copy-Item -LiteralPath $apk.FullName -Destination $target -Force

Write-Host ''
Write-Host "APK Release listo: $target"
Get-Item -LiteralPath $target |
    Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } |
    Format-Table -AutoSize
