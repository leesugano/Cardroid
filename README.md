# Cardroid — Central Multimídia, Karaokê e Console Automotivo (Apple Design System)

Sistema completo pensado sob medida para:
- **Tela 14" do Carro (`2160 × 1440`, 3:2):** CHUWI GemiBook Pro 14 (Intel Celeron N5100, 8 GB RAM, SSD 256 GB, Wi-Fi 6 / Bluetooth 5 AX201) rodando **Windows 10/11 enxuto** com **PlayReady Full HD** para streaming.
- **Controle pelo celular do dono (web):** `https://cardroid.leesugano.space/controle` — o controle completo em qualquer celular, pela internet, sem instalar app (escaneia o QR uma vez só).
- *(Opcional)* **Controle Dedicado Vertical (`1080 × 2280`):** Xiaomi **MI 8 Lite** (`platina`, Android 10) via **Bluetooth Classic (RFCOMM)** — continua funcionando, mas não é mais necessário.

---

## Arquitetura

| Camada | Pasta | Tecnologia | Função |
|---|---|---|---|
| **Apple Design System UI** | `ui/` | React + TypeScript + Vite | Duas interfaces compartilhando o mesmo Design System Apple: `tv.html` (14" 3:2 estilo tvOS/CarPlay) e `remote.html` (MI 8 Lite vertical estilo Apple TV Remote + Apple Music + Control Center) |
| **Cardroid Host (PC do Carro)** | `host/CardroidHost/` | C# / .NET 9 + WPF + WebView2 + WinRT Bluetooth | Servidor nativo Bluetooth RFCOMM (`UUID e7c4a1b0-5d9f-4c8e-9a21-6b8d7f3e2c10`) + ponte USB WebSocket (`48291`), busca ao vivo YouTube/YT Music (InnerTube sem chave de API), fila de karaokê automática, Netflix/Prime/Disney+ em Full HD PlayReady, RetroArch via UDP, volume CoreAudio, brilho WMI + Dimmer Noturno e `SendInput` Unicode |
| **Cardroid Remote (MI 8 Lite)** | `android/` | Kotlin + Android 10 SDK | App nativo com Bluetooth RFCOMM com reconexão automática em Foreground Service, cache local de capas/miniaturas em disco (economiza banda Bluetooth), resposta tátil (Haptics), tela acesa automática no carregador do carro e suporte a **Modo Kiosk rígido (`Device Owner`)** |
| **Relay dos Passageiros** | `relay/` | Node.js + `ws` (Docker no Coolify, servidor Eden) | `cardroid.leesugano.space`: serve a página dos passageiros e repassa mensagens entre os celulares e o CHUWI, que se conecta para fora (funciona atrás de 4G/CGNAT) |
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

---

## Controle pelo celular do dono (sem o MI 8 Lite)

O seu próprio celular vira o controle completo do carro (mídia, fila, volume, streaming, jogos, energia, teclado/mouse remoto e **atualização do sistema**) em `https://cardroid.leesugano.space/controle`, pela internet do CHUWI.

1. **Instalar o CardroidHost no CHUWI sem cabo e sem MI 8 Lite:**
   ```powershell
   .\scripts\setup-chuwi-carpc.ps1 -EnableAutoStart -InstallLatest -RelaySecret (Get-Content .\relay-secret.local.txt)
   ```
   *(Baixa a última release do GitHub, confere o SHA-256, instala em `C:\Cardroid\Host` e abre o programa.)*
2. Enquanto nenhum celular é dono, a tela inicial do carro mostra o QR **"Configure o seu celular"**. Escaneie com o **seu** celular, digite o nome e toque em **Configurar** → ele abre o controle e conecta sozinho nas próximas viagens (cookie `HttpOnly` de 400 dias). O QR some assim que existe um dono e o código usado é trocado.
3. **Mais de um dono:** em *Carro → Celulares do Carro*, toque em **Tornar dono** num celular que já entrou como passageiro (o carro sempre mantém pelo menos um dono).
4. **Atualizar o carro pelo celular:** *Carro → Atualização de Software* → **Buscar atualização** → **Atualizar agora**. O repositório de atualização só pode ser trocado no próprio CHUWI (não pela internet).
5. **Perdeu o celular do dono?** No CHUWI: `.\scripts\setup-chuwi-carpc.ps1 -ResetOwner` — ninguém mais é dono e o QR de configuração volta para a tela do carro. Para tirar também o acesso daquele celular, depois use **Remover** na lista.

> O celular do dono controla o PC do carro inteiro (inclusive teclado e mouse remotos): mantenha ele com bloqueio de tela.

## Celulares dos passageiros (cardroid.leesugano.space)

Qualquer pessoa no carro pode buscar músicas, karaokês e vídeos e colocar na fila **pelo próprio celular**, sem instalar nada. O controle completo fica só nos celulares de dono (acima).

**Como funciona**

```
celular do passageiro ──wss /guest──►  relay (Coolify/Eden)  ◄──wss /host── CHUWI (CardroidHost)
```

- O CHUWI está na internet do celular (CGNAT), então ninguém consegue chegar nele direto: é ele que **disca para fora** até o relay, autenticado com uma chave (`RelaySecret` no CHUWI = `HOST_SECRET` no Coolify).
- **Escaneia uma vez só:** o QR code (tela inicial do carro, tela do karaokê ou *Carro → Celulares dos Passageiros* no MI 8 Lite) leva a `https://cardroid.leesugano.space/#p=CÓDIGO`. O passageiro digita o nome e o carro entrega uma **chave própria daquele celular**, guardada como cookie `HttpOnly` de 400 dias (renovado a cada visita). Nas próximas viagens basta abrir o site: ele entra sozinho.
- **Segurança:** o CHUWI guarda só o *hash* SHA-256 de cada chave; o código do QR viaja no `#` da URL (não aparece em logs); passageiros só podem *buscar, adicionar à fila e remover o que eles mesmos adicionaram* — o relay e o CHUWI aplicam essa lista, cada um do seu lado. Limites de taxa, no máximo 15 pedidos pendentes por pessoa e 8 tentativas de pareamento a cada 10 min por IP.
- **Controle do motorista** (celular do dono ou MI 8 Lite → *Carro → Celulares do Carro*): ligar/desligar o acesso, mostrar o QR, **remover um celular**, **remover passageiros** (os donos ficam) ou gerar **novo QR code** (bloqueia o QR antigo sem desconectar quem já entrou). O passageiro também pode tocar em *Sair deste carro*.

**Configuração (uma vez)**

1. Coolify (Eden): aplicação Dockerfile, *Base Directory* `/`, *Dockerfile* `/relay/Dockerfile`, porta `3000`, domínio `https://cardroid.leesugano.space`, variável `HOST_SECRET` (≥ 24 caracteres, aleatória).
2. CHUWI: `.\scripts\setup-chuwi-carpc.ps1 -RelaySecret "<a mesma chave>"` (grava em `%LOCALAPPDATA%\Cardroid\config.json`) e abra o CardroidHost.
3. Pronto: o status aparece em *Carro → Celulares do Carro* e o QR surge na tela do carro quando ele está online.

**Desenvolvimento:** `cd relay && npm test` (testes ponta a ponta do relay); `cd ui && npm run dev:guest` com `HOST_SECRET=... node relay/server.mjs` rodando na porta 3000 (`/` = passageiros, `/controle` = controle do dono).

