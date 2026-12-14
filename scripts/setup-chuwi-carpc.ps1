<#
.SYNOPSIS
    Configura o CHUWI GemiBook Pro 14 (Windows 10/11) para rodar o Cardroid como central automotiva:
    - Cria pastas de ROMs e Capas (C:\Cardroid\Roms e C:\Cardroid\Covers)
    - Instala/configura autostart do CardroidHost em modo tela cheia (--kiosk)
    - Configura RetroArch (UDP Network Commands na porta 55355) se instalado
    - Otimiza energia para carro (não suspender tela durante vídeo, suspender seguro ao perder energia)
    - (Opcional) Grava a chave do servidor cardroid.leesugano.space para os passageiros pedirem músicas pelo celular
.EXAMPLE
    .\setup-chuwi-carpc.ps1 -RelaySecret (Get-Content .\relay-secret.local.txt)
#>
param(
    [string]$InstallDir = "C:\Cardroid\Host",
    [switch]$EnableAutoStart,
    [switch]$InstallRetroArch,
    # Mesma chave configurada como HOST_SECRET no Coolify (servidor Eden). Vazio = não mexe.
    [string]$RelaySecret = ""
)

$ErrorActionPreference = 'Stop'

Write-Host "=== Configurando CHUWI GemiBook Pro 14 (Cardroid CarPC) ===" -ForegroundColor Cyan

# 1. Pastas de ROMs e Capas
$consoles = @("snes","megadrive","gba","nes","ps1","n64","psp","dreamcast","arcade","gamecube")
foreach ($c in $consoles) {
    New-Item -ItemType Directory -Force -Path "C:\Cardroid\Roms\$c" | Out-Null
    New-Item -ItemType Directory -Force -Path "C:\Cardroid\Covers\$c" | Out-Null
}
Write-Host "[OK] Pastas de ROMs e Capas prontas em C:\Cardroid\Roms e C:\Cardroid\Covers" -ForegroundColor Green

# 2. Instalar RetroArch opcionalmente via winget
if ($InstallRetroArch) {
    Write-Host "Instalando RetroArch via winget..." -ForegroundColor Cyan
    winget install --id Libretro.RetroArch --exact --accept-package-agreements --accept-source-agreements
}

# 3. Ativar UDP Network Commands no retroarch.cfg (para Save/Load/Reset/Quit pelo MI 8 Lite!)
$raCfgs = @(
    "C:\RetroArch-Win64\retroarch.cfg",
    "$env:APPDATA\RetroArch\retroarch.cfg",
    "C:\Program Files\RetroArch\retroarch.cfg"
)
foreach ($cfg in $raCfgs) {
    if (Test-Path $cfg) {
        $text = Get-Content $cfg -Raw
        if ($text -match 'network_cmd_enable') {
            $text = $text -replace 'network_cmd_enable\s*=\s*"[^"]*"', 'network_cmd_enable = "true"'
        } else {
            $text += "`nnetwork_cmd_enable = `"true`"`n"
        }
        if ($text -match 'network_cmd_port') {
            $text = $text -replace 'network_cmd_port\s*=\s*"[^"]*"', 'network_cmd_port = "55355"'
        } else {
            $text += "network_cmd_port = `"55355`"`n"
        }
        Set-Content -Path $cfg -Value $text -Encoding UTF8
        Write-Host "[OK] RetroArch UDP habilitado em $cfg" -ForegroundColor Green
    }
}

# 4. Autostart do CardroidHost em tela cheia (--kiosk) ao ligar o CHUWI
if ($EnableAutoStart) {
    $exe = Join-Path $InstallDir "CardroidHost.exe"
    $startupDir = [Environment]::GetFolderPath("Startup")
    $lnkPath = Join-Path $startupDir "CardroidHost.lnk"
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($lnkPath)
    $sc.TargetPath = $exe
    $sc.Arguments = "--kiosk"
    $sc.WorkingDirectory = $InstallDir
    $sc.Save()
    Write-Host "[OK] Autostart em tela cheia criado: $lnkPath" -ForegroundColor Green
}

# 5. Energia amigável para uso automotivo (tela nunca apaga na tomada 12V/USB-C PD)
powercfg /change monitor-timeout-ac 0
powercfg /change standby-timeout-ac 0
powercfg /change standby-timeout-dc 5
Write-Host "[OK] Plano de energia ajustado (AC = sempre ligado; Bateria = suspende em 5 min)." -ForegroundColor Green

# 6. Celulares dos passageiros (cardroid.leesugano.space)
if ($RelaySecret) {
    if ($RelaySecret.Trim().Length -lt 24) { throw "RelaySecret muito curta (mínimo 24 caracteres)." }
    $running = Get-Process -Name CardroidHost -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "Fechando o CardroidHost para gravar a chave (abra de novo depois)..." -ForegroundColor Yellow
        $running | Stop-Process -Force
        Start-Sleep -Seconds 2
    }
    $cfgDir = Join-Path $env:LOCALAPPDATA "Cardroid"
    $cfgPath = Join-Path $cfgDir "config.json"
    New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
    $cfg = if (Test-Path $cfgPath) { Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json } else { [pscustomobject]@{} }
    $values = @{
        RelaySecret        = $RelaySecret.Trim()
        RelayUrl           = "wss://cardroid.leesugano.space/host"
        GuestPublicUrl     = "https://cardroid.leesugano.space"
        GuestAccessEnabled = $true
    }
    foreach ($k in $values.Keys) {
        if ($cfg.PSObject.Properties[$k]) { $cfg.$k = $values[$k] } else { $cfg | Add-Member -NotePropertyName $k -NotePropertyValue $values[$k] }
    }
    [IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json -Depth 8), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "[OK] Chave do servidor de passageiros gravada em $cfgPath" -ForegroundColor Green
}

Write-Host "`nPróximos passos no CHUWI:" -ForegroundColor Yellow
Write-Host "  1. Pareie o MI 8 Lite no Bluetooth do Windows (Configurações > Bluetooth)."
Write-Host "  2. Pareie o som do carro (Áudio Bluetooth) e seus controles de videogame Bluetooth."
Write-Host "  3. Copie a pasta 'release\CardroidHost-CHUWI' para '$InstallDir' e execute CardroidHost.exe --kiosk."
Write-Host "  4. No MI 8 Lite, toque na Dynamic Island no topo e selecione o CHUWI via Bluetooth!"
if ($RelaySecret) {
    Write-Host "  5. Passageiros: escaneiem o QR code na tela inicial do carro (ou em Carro > Celulares dos Passageiros no MI 8 Lite)."
}
