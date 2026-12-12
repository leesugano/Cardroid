# Cardroid — Central Multimídia, Karaokê e Console Automotivo (Apple Design System)

Sistema completo pensado sob medida para:
- **Tela 14" do Carro (`2160 × 1440`, 3:2):** CHUWI GemiBook Pro 14 (Intel Celeron N5100, 8 GB RAM, SSD 256 GB, Wi-Fi 6 / Bluetooth 5 AX201) rodando **Windows 10/11 enxuto** com **PlayReady Full HD** para streaming.
- **Controle Dedicado Vertical (`1080 × 2280`):** Xiaomi **MI 8 Lite** (`platina`, Android 10) em base de carregamento, conectado **100% via Bluetooth Classic (RFCOMM)** — sem precisar de Wi-Fi nem chip no celular!

---

## Arquitetura

| Camada | Pasta | Tecnologia | Função |
|---|---|---|---|
| **Apple Design System UI** | `ui/` | React + TypeScript + Vite | Duas interfaces compartilhando o mesmo Design System Apple: `tv.html` (14" 3:2 estilo tvOS/CarPlay) e `remote.html` (MI 8 Lite vertical estilo Apple TV Remote + Apple Music + Control Center) |
| **Cardroid Host (PC do Carro)** | `host/CardroidHost/` | C# / .NET 9 + WPF + WebView2 + WinRT Bluetooth | Servidor nativo Bluetooth RFCOMM (`UUID e7c4a1b0-5d9f-4c8e-9a21-6b8d7f3e2c10`) + ponte USB WebSocket (`48291`), busca ao vivo YouTube/YT Music (InnerTube sem chave de API), fila de karaokê automática, Netflix/Prime/Disney+ em Full HD PlayReady, RetroArch via UDP, volume CoreAudio, brilho WMI + Dimmer Noturno e `SendInput` Unicode |
| **Cardroid Remote (MI 8 Lite)** | `android/` | Kotlin + Android 10 SDK | App nativo com Bluetooth RFCOMM com reconexão automática em Foreground Service, cache local de capas/miniaturas em disco (economiza banda Bluetooth), resposta tátil (Haptics), tela acesa automática no carregador do carro e suporte a **Modo Kiosk rígido (`Device Owner`)** |
| **Automação** | `scripts/` | PowerShell | `build-all.ps1`, `setup-mi8lite.ps1`, `setup-chuwi-carpc.ps1` |

---

## Como usar no carro (CHUWI + MI 8 Lite via Bluetooth puro)

1. **No CHUWI (Windows 10/11):**
   - Copie a pasta `release\CardroidHost-CHUWI\` para `C:\Cardroid\Host\`.
   - Execute `scripts\setup-chuwi-carpc.ps1 -EnableAutoStart -InstallRetroArch`.
   - Pareie o **MI 8 Lite**, o **som Bluetooth do carro** e seus **controles Bluetooth** nas configurações do Windows.
   - Coloque suas ROMs em `C:\Cardroid\Roms\<console>\` (`snes`, `megadrive`, `gba`, `nes`, `ps1`, `n64`, `psp`, `dreamcast`, `arcade`, `gamecube`) e as capas opcionais em `C:\Cardroid\Covers\<console>\`.
   - Abra `CardroidHost.exe --kiosk` (atalhos de manutenção: `F11` alterna janela/tela cheia, `Ctrl + Esc` fecha).

2. **No MI 8 Lite (Android 10):**
   - Instale e configure via USB:
     ```powershell
     .\scripts\setup-mi8lite.ps1 -DebloatMiui
     ```
   - Para ativar o **Modo Kiosk Rígido (Device Owner)** depois de remover todas as contas Google/Mi do aparelho:
     ```powershell
     .\scripts\setup-mi8lite.ps1 -EnableKioskOwner
     ```
   - *(Para sair do Modo Kiosk quando precisar de manutenção: vá na aba **Carro** e toque **5 vezes** em `v1.0.0` no canto superior direito.)*
   - No topo do app (Dynamic Island), toque para escolher o **CHUWI** na lista de dispositivos Bluetooth pareados. A partir daí ele reconecta sozinho toda vez que você ligar o carro!

3. **Login nas contas (YouTube / Netflix / Prime / Disney+):**
   - Na aba **Carro** do MI 8 Lite, toque no serviço em **Contas de Streaming** — o PC abre a tela de login e o teclado remoto sobe automaticamente no celular para digitar e-mail/senha via Bluetooth (salvo de forma persistente no perfil WebView2 do CHUWI).

---

## Atualizações OTA sem cabo (GitHub Releases → CHUWI → MI 8 Lite via Bluetooth)

1. **Publicar nova versão no seu PC de casa (1 comando):**
   ```powershell
   .\scripts\publish-release.ps1 -Version "1.1.0" -ApkCode 2 -Repo "seu-usuario/cardroid" -Notes "Novas funções" -PushToGitHub
   ```
   *(Ou apenas dê `git tag v1.1.0 && git push --tags` — o workflow `.github/workflows/release.yml` compila e publica automaticamente no GitHub Releases!)*

2. **Atualizar no carro (sem cabo e sem pen drive):**
   - Na aba **Carro** do MI 8 Lite, em **Atualização de Software (OTA)**, informe uma única vez o seu repositório (`seu-usuario/cardroid`).
   - Quando o CHUWI tiver internet (Wi-Fi de casa ou hotspot do celular), toque em **Buscar Atualização** → **Atualizar Agora**.
   - O **CHUWI** baixa os pacotes verificando **SHA-256**, envia a nova interface (`~70 KB`, menos de 1s!) ou o novo APK (`~3,8 MB`, ~20s — instalação silenciosa automática em Modo Kiosk `Device Owner`) para o **MI 8 Lite via Bluetooth**, e se reinicia já atualizado!
