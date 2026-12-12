<#
.SYNOPSIS
    Prepara o Xiaomi MI 8 Lite via ADB para virar o controle dedicado Cardroid do carro.
    Uso:
      .\setup-mi8lite.ps1                       -> Instala APK, configura tela ligada no carregador e abre o app
      .\setup-mi8lite.ps1 -EnableDevUsbBridge   -> Também ativa 'adb reverse' para testar ao vivo neste PC sem Bluetooth
      .\setup-mi8lite.ps1 -EnableKioskOwner     -> Ativa Modo Kiosk rígido (Device Owner) — requer remover contas Google/Mi antes!
      .\setup-mi8lite.ps1 -DebloatMiui          -> Desabilita apps inúteis da MIUI (sem apagar dados pessoais, reversível)
#>
param(
    [switch]$EnableDevUsbBridge,
    [switch]$EnableKioskOwner,
    [switch]$DebloatMiui
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

$adb = Get-Command adb -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $adb) {
    $adb = Get-ChildItem -Path "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Filter "adb.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $adb) { throw "ADB não encontrado. Instale com: winget install Google.PlatformTools" }

$apk = "$Root\release\CardroidRemote-MI8Lite.apk"
if (-not (Test-Path $apk)) {
    $apk = "$Root\android\app\build\outputs\apk\debug\app-debug.apk"
}
if (-not (Test-Path $apk)) { throw "APK não encontrado. Execute scripts\build-all.ps1 primeiro." }

Write-Host "Verificando MI 8 Lite via ADB..." -ForegroundColor Cyan
& $adb devices -l

Write-Host "`nInstalando Cardroid Remote..." -ForegroundColor Cyan
& $adb install -r $apk

Write-Host "`nConfigurando comportamento automotivo (tela acesa enquanto na base USB)..." -ForegroundColor Cyan
& $adb shell svc power stayon usb
& $adb shell settings put system screen_off_timeout 30000
& $adb shell cmd appops set com.cardroid.remote RUN_IN_BACKGROUND allow
& $adb shell dumpsys deviceidle whitelist +com.cardroid.remote

if ($EnableDevUsbBridge) {
    Write-Host "`nAtivando ponte USB de teste (adb reverse tcp:48291 -> PC)..." -ForegroundColor Cyan
    & $adb reverse tcp:48291 tcp:48291
}

if ($DebloatMiui) {
    Write-Host "`nDesabilitando bloatware seguro da MIUI (reversível)..." -ForegroundColor Yellow
    $bloat = @(
        "com.miui.analytics",
        "com.miui.msa.global",
        "com.miui.daemon",
        "com.xiaomi.mipicks",
        "com.xiaomi.glgm",
        "com.xiaomi.payment",
        "com.miui.bugreport",
        "com.miui.yellowpage",
        "com.miui.hybrid",
        "com.miui.miservice",
        "com.miui.player",
        "com.miui.videoplayer",
        "com.miui.weather2",
        "com.facebook.appmanager",
        "com.facebook.services",
        "com.facebook.system"
    )
    foreach ($pkg in $bloat) {
        & $adb shell pm disable-user --user 0 $pkg 2>$null | Out-Null
    }
    Write-Host "Debloat seguro concluído!" -ForegroundColor Green
}

if ($EnableKioskOwner) {
    Write-Host "`nAtivando Modo Kiosk Rígido (Device Owner)..." -ForegroundColor Yellow
    Write-Host "OBS: Para funcionar, todas as contas (Google/Mi) precisam ter sido removidas em Configurações > Contas." -ForegroundColor Gray
    & $adb shell dpm set-device-owner com.cardroid.remote/.CardroidDeviceAdminReceiver
}

Write-Host "`nAbrindo Cardroid Remote no MI 8 Lite..." -ForegroundColor Green
& $adb shell am start -n com.cardroid.remote/.MainActivity
Write-Host "Pronto! Dica: para sair do Modo Kiosk quando ativado, toque 5x na versão (v1.0.0) na aba Carro." -ForegroundColor Cyan
