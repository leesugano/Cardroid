<#
.SYNOPSIS
    Empacota e publica uma atualização OTA do Cardroid no GitHub Releases com 1 comando!
    Exemplo:
      .\scripts\publish-release.ps1 -Version "1.1.0" -Repo "seu-usuario/cardroid" -Notes "Novo visual e melhorias"
      .\scripts\publish-release.ps1 -Version "1.1.0" -ApkCode 2 -Repo "seu-usuario/cardroid" -PushToGitHub
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [int]$ApkCode = 1,

    [string]$Repo = "leesugano/Cardroid",

    [string]$Notes = "Atualização do Cardroid.",

    [switch]$PushToGitHub
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

# 1. Atualizar versão no Host (.NET) e Android (build.gradle.kts)
Write-Host "`n[1/4] Atualizando versão para v$Version (APK #$ApkCode)..." -ForegroundColor Cyan

$otaCs = "$Root\host\CardroidHost\Services\OtaUpdateService.cs"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$otaText = [System.IO.File]::ReadAllText($otaCs, $utf8NoBom) -replace 'CurrentHostVersion\s*=\s*"[^"]+"', "CurrentHostVersion = `"$Version`""
[System.IO.File]::WriteAllText($otaCs, $otaText, $utf8NoBom)

$appGradle = "$Root\android\app\build.gradle.kts"
$gText = [System.IO.File]::ReadAllText($appGradle, $utf8NoBom)
$gText = $gText -replace 'versionCode\s*=\s*\d+', "versionCode = $ApkCode"
$gText = $gText -replace 'versionName\s*=\s*"[^"]+"', "versionName = `"$Version`""
[System.IO.File]::WriteAllText($appGradle, $gText, $utf8NoBom)

# 2. Compilar tudo (UI + Host + APK)
Write-Host "`n[2/4] Compilando UI, CardroidHost e APK Android..." -ForegroundColor Cyan
Stop-Process -Name "CardroidHost" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400
& "$PSScriptRoot\build-all.ps1"

# 3. Criar pacotes OTA + SHA-256 + latest.json
Write-Host "`n[3/4] Gerando pacotes OTA com SHA-256 e latest.json..." -ForegroundColor Cyan
$otaOut = "$Root\release\ota-v$Version"
if (Test-Path $otaOut) { Remove-Item -Recurse -Force $otaOut }
New-Item -ItemType Directory -Force -Path $otaOut | Out-Null

$hostZip = "$otaOut\CardroidHost-win-x64.zip"
$uiZip = "$otaOut\cardroid-remote-ui.zip"
$apkOut = "$otaOut\CardroidRemote-MI8Lite.apk"

Compress-Archive -Path "$Root\release\CardroidHost-CHUWI\*" -DestinationPath $hostZip -Force
Compress-Archive -Path "$Root\ui\dist\remote\*" -DestinationPath $uiZip -Force
Copy-Item -Force "$Root\release\CardroidRemote-MI8Lite.apk" $apkOut

function Get-Sha256($p) { (Get-FileHash -Algorithm SHA256 -Path $p).Hash.ToLowerInvariant() }

$repoSlug = if ($Repo) { $Repo.Trim('/') } else { "SEU-USUARIO/cardroid" }
$tag = "v$Version"
$baseDownload = "https://github.com/$repoSlug/releases/download/$tag"

$manifest = [ordered]@{
    version        = $Version
    uiVersion      = $Version
    apkVersionCode = $ApkCode
    notes          = $Notes
    publishedAt    = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    host           = [ordered]@{
        url    = "$baseDownload/CardroidHost-win-x64.zip"
        sha256 = Get-Sha256 $hostZip
        size   = (Get-Item $hostZip).Length
    }
    remoteUi       = [ordered]@{
        url    = "$baseDownload/cardroid-remote-ui.zip"
        sha256 = Get-Sha256 $uiZip
        size   = (Get-Item $uiZip).Length
    }
    remoteApk      = [ordered]@{
        url    = "$baseDownload/CardroidRemote-MI8Lite.apk"
        sha256 = Get-Sha256 $apkOut
        size   = (Get-Item $apkOut).Length
    }
}

$manifestPath = "$otaOut\latest.json"
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 $manifestPath

Write-Host "`nPacotes OTA prontos em: $otaOut" -ForegroundColor Green
Get-ChildItem $otaOut | Select-Object Name, Length | Format-Table -AutoSize

# 4. Publicar no GitHub Releases via GitHub CLI (gh) se solicitado
if ($PushToGitHub) {
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $gh) {
        Write-Host "`n[AVISO] GitHub CLI ('gh') não instalado. Instale com: winget install GitHub.cli && gh auth login" -ForegroundColor Yellow
        Write-Host "Ou suba os 4 arquivos de '$otaOut' manualmente na Release '$tag' do GitHub." -ForegroundColor Yellow
    } else {
        Write-Host "`n[4/4] Publicando Release $tag em $repoSlug no GitHub..." -ForegroundColor Cyan
        & gh release create $tag $manifestPath $hostZip $uiZip $apkOut `
            --repo $repoSlug `
            --title "Cardroid $tag" `
            --notes $Notes `
            --latest
        Write-Host "Release $tag publicada! Basta tocar em 'Buscar Atualização' no MI 8 Lite no carro!" -ForegroundColor Green
    }
} else {
    Write-Host "`nPara publicar direto no GitHub Releases com 1 comando:" -ForegroundColor Yellow
    Write-Host "  gh release create $tag `"$manifestPath`" `"$hostZip`" `"$uiZip`" `"$apkOut`" --repo $repoSlug --title `"Cardroid $tag`" --notes `"$Notes`" --latest"
}
