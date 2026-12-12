<#
.SYNOPSIS
    Compila todo o projeto Cardroid:
    1. Apple Design System UI (TV 14" + Controle Vertical MI 8 Lite)
    2. CardroidHost para Windows 10/11 (CHUWI N5100) — self-contained pronto pra copiar!
    3. CardroidRemote APK nativo para Android 10 (Xiaomi MI 8 Lite)
#>
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

$env:Path = "C:\Program Files\nodejs;" + [Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [Environment]::GetEnvironmentVariable("Path","User")
$jdk = Get-Item "C:\Program Files\Eclipse Adoptium\jdk-17*" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
if ($jdk) {
    $env:JAVA_HOME = $jdk
    $env:Path = "$jdk\bin;" + $env:Path
}
$env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"

Write-Host "`n[1/4] Compilando Apple Design System UI (TV 14`" + Controle MI 8 Lite)..." -ForegroundColor Cyan
Push-Location "$Root\ui"
& "C:\Program Files\nodejs\npm.cmd" run build
Pop-Location

Write-Host "`n[2/4] Copiando UI do Controle para assets do app Android..." -ForegroundColor Cyan
$androidAssets = "$Root\android\app\src\main\assets\www"
if (Test-Path $androidAssets) { Remove-Item -Recurse -Force $androidAssets }
New-Item -ItemType Directory -Force -Path $androidAssets | Out-Null
Copy-Item -Recurse -Force "$Root\ui\dist\remote\*" $androidAssets

Write-Host "`n[3/4] Publicando CardroidHost.exe (Windows x64 para o CHUWI)..." -ForegroundColor Cyan
$hostOut = "$Root\release\CardroidHost-CHUWI"
Push-Location "$Root\host\CardroidHost"
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false -o $hostOut
Pop-Location

Write-Host "`n[4/4] Compilando APK Android (CardroidRemote para MI 8 Lite)..." -ForegroundColor Cyan
$gradle = Get-Command gradle -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $gradle) {
    $gradle = Get-ChildItem -Path "$env:LOCALAPPDATA\Android", "$env:LOCALAPPDATA\Microsoft\WinGet\Packages", "C:\Gradle" -Filter "gradle.bat" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $gradle) { throw "Gradle não encontrado no PATH." }

Push-Location "$Root\android"
"sdk.dir=$($env:ANDROID_HOME -replace '\\', '\\')" | Set-Content -Encoding ASCII "$Root\android\local.properties"
& $gradle assembleDebug --no-daemon
Pop-Location

$apkSrc = "$Root\android\app\build\outputs\apk\debug\app-debug.apk"
New-Item -ItemType Directory -Force -Path "$Root\release" | Out-Null
Copy-Item -Force $apkSrc "$Root\release\CardroidRemote-MI8Lite.apk"

Write-Host "`nBUILD CONCLUIDO COM SUCESSO!" -ForegroundColor Green
Write-Host "  - Host CHUWI (copie a pasta inteira): $hostOut"
Write-Host "  - APK MI 8 Lite:                      $Root\release\CardroidRemote-MI8Lite.apk"
