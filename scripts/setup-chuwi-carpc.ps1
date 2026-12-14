<#
.SYNOPSIS
    Configura o CHUWI GemiBook Pro 14 (Windows 10/11) para rodar o Cardroid como central automotiva:
    - Cria pastas de ROMs e Capas (C:\Cardroid\Roms e C:\Cardroid\Covers)
    - Instala/configura autostart do CardroidHost em modo tela cheia (--kiosk)
    - Configura RetroArch (UDP Network Commands na porta 55355) se instalado
    - Otimiza energia para carro (não suspender tela durante vídeo, suspender seguro ao perder energia)
    - (Opcional) Grava a chave do servidor cardroid.leesugano.space (controle pelo celular do dono + passageiros)
    - (Opcional) Instala a versão mais nova do CardroidHost direto do GitHub (-InstallLatest)
    - (Opcional) Libera de novo o QR "Configure o seu celular" se o celular do dono foi perdido (-ResetOwner)
.EXAMPLE
    .\setup-chuwi-carpc.ps1 -InstallLatest -RelaySecret (Get-Content .\relay-secret.local.txt)
.EXAMPLE
    .\setup-chuwi-carpc.ps1 -ResetOwner
#>
param(
    [string]$InstallDir = "C:\Cardroid\Host",
    [switch]$EnableAutoStart,
    [switch]$InstallRetroArch,
    # Mesma chave configurada como HOST_SECRET no Coolify (servidor Eden). Vazio = não mexe.
    [string]$RelaySecret = "",
    # Baixa a última release do GitHub (latest.json), confere o SHA-256 e instala em $InstallDir
    [switch]$InstallLatest,
    [string]$GithubRepo = "leesugano/Cardroid",
    # Tira o papel de dono de todos os celulares: a tela do carro volta a mostrar o QR de configuração
    [switch]$ResetOwner
)

$ErrorActionPreference = 'Stop'
$hostWasStopped = $false

function Stop-CardroidHost {
    $running = Get-Process -Name CardroidHost -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "Fechando o CardroidHost..." -ForegroundColor Yellow
        $running | Stop-Process -Force
        Start-Sleep -Seconds 2
        $script:hostWasStopped = $true
    }
}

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

# 6. Versão mais nova do CardroidHost direto do GitHub (sem precisar do MI 8 Lite)
if ($InstallLatest) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $tmp = Join-Path $env:TEMP "cardroid-install"
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    $manifestUrl = "https://github.com/$GithubRepo/releases/latest/download/latest.json"
    Write-Host "Buscando a última versão em $manifestUrl ..." -ForegroundColor Cyan
    $manifest = Invoke-RestMethod -UseBasicParsing -Uri $manifestUrl
    if (-not $manifest.host.url) { throw "latest.json sem o pacote do CardroidHost." }
    $zip = Join-Path $tmp "CardroidHost-win-x64.zip"
    Invoke-WebRequest -UseBasicParsing -Uri $manifest.host.url -OutFile $zip
    $sha = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
    if ($sha -ne ([string]$manifest.host.sha256).ToLowerInvariant()) { throw "SHA-256 do pacote não confere — download corrompido. Nada foi instalado." }
    Stop-CardroidHost
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Expand-Archive -Path $zip -DestinationPath $InstallDir -Force
    Remove-Item $tmp -Recurse -Force
    $hostWasStopped = $true
    Write-Host "[OK] CardroidHost v$($manifest.version) instalado em $InstallDir" -ForegroundColor Green
}

# 7. Controle pelo celular do dono + passageiros (cardroid.leesugano.space)
if ($RelaySecret -or $ResetOwner) {
    if ($RelaySecret -and $RelaySecret.Trim().Length -lt 24) { throw "RelaySecret muito curta (mínimo 24 caracteres)." }
    Stop-CardroidHost
    $cfgDir = Join-Path $env:LOCALAPPDATA "Cardroid"
    $cfgPath = Join-Path $cfgDir "config.json"
    New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
    $cfg = if (Test-Path $cfgPath) { Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json } else { [pscustomobject]@{} }
    $values = @{}
    if ($RelaySecret) {
        $values.RelaySecret        = $RelaySecret.Trim()
        $values.RelayUrl           = "wss://cardroid.leesugano.space/host"
        $values.GuestPublicUrl     = "https://cardroid.leesugano.space"
        $values.GuestAccessEnabled = $true
    }
    if ($ResetOwner) {
        # Código novo de configuração é gerado ao abrir o CardroidHost; os celulares continuam como passageiros
        $values.OwnerPairingCode = ""
        foreach ($d in @($cfg.GuestDevices)) {
            if ($null -eq $d) { continue }
            if ($d.PSObject.Properties['IsOwner']) { $d.IsOwner = $false } else { $d | Add-Member -NotePropertyName IsOwner -NotePropertyValue $false }
        }
    }
    foreach ($k in $values.Keys) {
        if ($cfg.PSObject.Properties[$k]) { $cfg.$k = $values[$k] } else { $cfg | Add-Member -NotePropertyName $k -NotePropertyValue $values[$k] }
    }
    [IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json -Depth 8), (New-Object System.Text.UTF8Encoding($false)))
    if ($RelaySecret) { Write-Host "[OK] Chave do servidor cardroid.leesugano.space gravada em $cfgPath" -ForegroundColor Green }
    if ($ResetOwner) { Write-Host "[OK] Nenhum celular é dono agora: a tela inicial do carro vai mostrar o QR 'Configure o seu celular'." -ForegroundColor Green }
}

# Abre de novo o CardroidHost se o script precisou fechá-lo (ou acabou de instalar)
$exePath = Join-Path $InstallDir "CardroidHost.exe"
if ($hostWasStopped -and (Test-Path $exePath)) {
    Start-Process -FilePath $exePath -ArgumentList "--kiosk" -WorkingDirectory $InstallDir
    Write-Host "[OK] CardroidHost aberto de novo." -ForegroundColor Green
}

Write-Host "`nPróximos passos no CHUWI:" -ForegroundColor Yellow
Write-Host "  1. Pareie o som do carro (Áudio Bluetooth) e seus controles de videogame Bluetooth."
if (-not $InstallLatest) {
    Write-Host "  2. Instale o programa: rode de novo com -InstallLatest (ou copie 'release\CardroidHost-CHUWI' para '$InstallDir')."
}
Write-Host "  3. Na tela inicial do carro aparece 'Configure o seu celular': escaneie com o SEU celular."
Write-Host "     Ele vira o controle completo em cardroid.leesugano.space/controle e conecta sozinho nas próximas viagens."
Write-Host "  4. Passageiros: escaneiem o QR 'Escolha músicas pelo celular' na tela do carro (ou mostre o QR no seu celular)."
Write-Host "  (O MI 8 Lite continua funcionando pelo Bluetooth, se quiser usar.)"
