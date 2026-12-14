import React, { useEffect, useMemo, useState } from 'react';
import {
  CardroidState,
  GamesLibrary,
  INITIAL_STATE,
} from '../protocol/types';
import { transport } from '../protocol/transport';
import { GuestQr } from '../design-system/GuestQr';
import {
  BrandLogo,
  IconBluetooth,
  IconGamepad,
  IconMic,
  IconMusic,
  IconPlay,
  IconVolume,
  IconWifi,
} from '../design-system/Icons';

const APPS = [
  {
    id: 'ytmusic',
    name: 'YouTube Music',
    desc: 'Karaokê & Fila de Músicas',
    badge: 'Música',
    gradient: 'var(--grad-ytmusic)',
  },
  {
    id: 'youtube',
    name: 'YouTube',
    desc: 'Vídeos, Clipes & Shows',
    badge: 'Vídeo',
    gradient: 'var(--grad-youtube)',
  },
  {
    id: 'netflix',
    name: 'Netflix',
    desc: 'Filmes e Séries em Full HD',
    badge: '1080p DRM',
    gradient: 'var(--grad-netflix)',
  },
  {
    id: 'prime',
    name: 'Prime Video',
    desc: 'Amazon Originals & Cinema',
    badge: '1080p DRM',
    gradient: 'var(--grad-prime)',
  },
  {
    id: 'disney',
    name: 'Disney+',
    desc: 'Disney · Pixar · Marvel · Star',
    badge: '1080p DRM',
    gradient: 'var(--grad-disney)',
  },
  {
    id: 'games',
    name: 'Arcade',
    desc: 'Emuladores & Controle Bluetooth',
    badge: 'RetroArch',
    gradient: 'var(--grad-games)',
  },
] as const;

function fmtTime(sec: number): string {
  if (!sec || sec < 0 || !isFinite(sec)) return '0:00';
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${s < 10 ? '0' : ''}${s}`;
}

export const TvApp: React.FC = () => {
  const [state, setState] = useState<CardroidState>(INITIAL_STATE);
  const [library, setLibrary] = useState<GamesLibrary>({
    consoles: [],
    games: [],
    retroArchFound: false,
    romsRoot: 'C:\\Cardroid\\Roms',
  });
  const [selectedConsole, setSelectedConsole] = useState<string>('all');
  const [clock, setClock] = useState<string>('');
  const [thumbTick, setThumbTick] = useState(0);
  const [visibleToast, setVisibleToast] = useState<CardroidState['toast']>(null);

  useEffect(() => {
    transport.init('tv');

    const unsub = transport.onMessage((msg) => {
      if (msg.type === 'state.snapshot' && msg.payload) {
        const next = msg.payload as CardroidState;
        setState(next);
        if (next.toast && Date.now() - next.toast.ts < 3000) {
          setVisibleToast(next.toast);
        }
      } else if (msg.type === 'games.library' && msg.payload) {
        setLibrary(msg.payload as GamesLibrary);
      } else if (msg.type === 'thumb.data') {
        setThumbTick((t) => t + 1);
      }
    });

    transport.send('games.list', {});
    return () => unsub();
  }, []);

  // Auto-hide Apple HUD Toast
  useEffect(() => {
    if (!visibleToast) return;
    const timer = window.setTimeout(() => setVisibleToast(null), 2400);
    return () => window.clearTimeout(timer);
  }, [visibleToast]);

  // Clock updater
  useEffect(() => {
    const update = () => {
      const now = new Date();
      setClock(
        now.toLocaleTimeString('pt-BR', {
          hour: '2-digit',
          minute: '2-digit',
        })
      );
    };
    update();
    const id = window.setInterval(update, 5000);
    return () => window.clearInterval(id);
  }, []);

  // Apply theme to document
  useEffect(() => {
    document.documentElement.setAttribute('data-theme', state.system.theme || 'dark');
  }, [state.system.theme]);

  // Request current track, queue & suggestion artwork if needed
  useEffect(() => {
    if (state.nowPlaying.thumbKey) {
      transport.requestThumb(state.nowPlaying.thumbKey);
    }
    (state.musicQueue || []).slice(0, 8).forEach((q) => {
      if (q.thumbKey) transport.requestThumb(q.thumbKey, q.thumbUrl);
    });
    (state.musicSuggestions || []).slice(0, 8).forEach((s) => {
      if (s.thumbKey) transport.requestThumb(s.thumbKey, s.thumbUrl);
    });
    (state.videoSuggestions || []).slice(0, 12).forEach((s) => {
      if (s.thumbKey) transport.requestThumb(s.thumbKey, s.thumbUrl);
    });
  }, [state.nowPlaying.thumbKey, state.musicQueue, state.musicSuggestions, state.videoSuggestions]);

  const currentArt = useMemo(() => {
    void thumbTick;
    if (!state.nowPlaying.thumbKey) return null;
    return transport.getCachedThumb(state.nowPlaying.thumbKey);
  }, [state.nowPlaying.thumbKey, thumbTick]);

  const remoteConnected =
    state.system.btClientConnected || state.system.wsClientsCount > 0;

  const filteredGames = useMemo(() => {
    if (selectedConsole === 'all') return library.games;
    return library.games.filter((g) => g.console === selectedConsole);
  }, [library.games, selectedConsole]);

  // Request cover thumbnails for visible games in TV Arcade view
  useEffect(() => {
    if (state.mode !== 'games') return;
    filteredGames.slice(0, 32).forEach((g) => {
      if (g.hasThumb && g.thumbKey) transport.requestThumb(g.thumbKey);
    });
  }, [state.mode, filteredGames]);

  const ambientColor = useMemo(() => {
    switch (state.mode) {
      case 'ytmusic':
        return '#ff2d55';
      case 'youtube':
        return '#ff3b30';
      case 'netflix':
        return '#e50914';
      case 'prime':
        return '#00a8e1';
      case 'disney':
        return '#1a6dff';
      case 'games':
      case 'game_running':
        return '#8e44ff';
      default:
        return '#0a84ff';
    }
  }, [state.mode]);

  // Passengers scan this once (cardroid.leesugano.space); only shown while the car is online
  const guests = state.guests;
  const guestQrUrl = guests?.enabled && guests.relayConnected ? guests.pairingUrl : '';
  // Until a phone owns the car (fresh install or setup -ResetOwner), the home screen offers the owner setup
  const ownerSetupUrl = guests?.relayConnected ? guests.ownerSetupUrl || '' : '';

  const progressPct =
    state.nowPlaying.durationSec > 0
      ? Math.min(100, (state.nowPlaying.positionSec / state.nowPlaying.durationSec) * 100)
      : 0;

  return (
    <>
      {/* Ambient Apple Vibrancy Backdrop */}
      <div className="ambient-backdrop">
        {currentArt && (state.mode === 'ytmusic' || state.mode === 'home') && (
          <div
            className="ambient-art"
            style={{ backgroundImage: `url(${currentArt})` }}
          />
        )}
        <div
          className="ambient-orb"
          style={{
            width: 720,
            height: 720,
            top: -180,
            left: -120,
            background: ambientColor,
          }}
        />
        <div
          className="ambient-orb"
          style={{
            width: 640,
            height: 640,
            bottom: -200,
            right: -120,
            background: '#5e5ce6',
          }}
        />
      </div>

      {/* Software Night Dimmer Overlay */}
      {state.system.nightDimmer > 0 && (
        <div
          className="night-dimmer-overlay"
          style={{ opacity: Math.min(0.75, state.system.nightDimmer / 100) }}
        />
      )}

      {/* Apple HUD Toast */}
      {visibleToast && (
        <div className="tv-toast apple-glass-strong">
          <span>{visibleToast.text}</span>
        </div>
      )}

      <div className="tv-root">
        {/* Top Apple CarPlay / tvOS Status Bar */}
        <header className="tv-topbar">
          <div
            className="tv-brand-pill apple-glass pressable"
            onClick={() => transport.send('app.launch', { target: 'home' })}
          >
            <span className={`tv-brand-dot ${remoteConnected ? '' : 'offline'}`} />
            <span className="tv-brand-title">Cardroid</span>
            <span className="tv-brand-sub">
              {remoteConnected
                ? state.system.btClientConnected
                  ? 'MI 8 Lite · Bluetooth'
                  : 'MI 8 Lite · USB'
                : 'Aguardando MI 8 Lite'}
            </span>
          </div>

          <div className="tv-status-group">
            {state.system.btGamepads.length > 0 && (
              <div className="tv-pill apple-glass">
                <IconGamepad size={18} />
                <span>{state.system.btGamepads.length} Controle(s)</span>
              </div>
            )}
            <div className="tv-pill apple-glass">
              <IconBluetooth size={17} />
              <span>{state.system.btAudioName || 'Áudio BT'}</span>
            </div>
            <div className="tv-pill apple-glass">
              <IconWifi size={17} />
              <span>{state.system.wifiConnected ? (state.system.wifiSsid || 'Online') : 'Offline'}</span>
            </div>
            <div className="tv-pill apple-glass tabular">
              <IconVolume size={17} muted={state.system.muted} />
              <span>{state.system.muted ? 'Mudo' : `${state.system.volume}%`}</span>
            </div>
            <div className="tv-clock apple-glass tabular">{clock}</div>
          </div>
        </header>

        {/* MAIN STAGE BY MODE */}
        <main className="tv-stage">
          {state.mode === 'home' && (
            <>
              {/* Hero Spotlight */}
              <section className="tv-hero apple-glass">
                {currentArt && (
                  <div
                    className="tv-hero-bg"
                    style={{ backgroundImage: `url(${currentArt})` }}
                  />
                )}
                <div className="tv-hero-content">
                  <div className="tv-hero-eyebrow">
                    {state.nowPlaying.title ? (
                      <>
                        {state.nowPlaying.isPlaying && (
                          <span className="eq-bars">
                            <span />
                            <span />
                            <span />
                            <span />
                          </span>
                        )}
                        <span>
                          {state.nowPlaying.isPlaying ? 'Tocando Agora' : 'Pausado'} ·{' '}
                          {state.queue.length > 0 ? `${state.queue.length} na fila` : 'Central Multimídia'}
                        </span>
                      </>
                    ) : (
                      <>
                        <IconMic size={15} />
                        <span>Central Multimídia & Karaokê Automotivo</span>
                      </>
                    )}
                  </div>
                  <h1 className="tv-hero-title">
                    {state.nowPlaying.title || 'Pronto para a estrada.'}
                  </h1>
                  <p className="tv-hero-subtitle">
                    {state.nowPlaying.artist ||
                      'Use o MI 8 Lite na base para escolher músicas, vídeos, filmes em Full HD ou jogos com controle Bluetooth.'}
                  </p>
                  <div className="tv-hero-actions">
                    <button
                      className="tv-hero-btn primary pressable"
                      onClick={() =>
                        transport.send(
                          state.nowPlaying.title ? 'media.command' : 'app.launch',
                          state.nowPlaying.title ? { action: 'playPause' } : { target: 'ytmusic' }
                        )
                      }
                    >
                      <IconPlay size={16} />
                      <span>{state.nowPlaying.title ? (state.nowPlaying.isPlaying ? 'Pausar' : 'Continuar') : 'Abrir Karaokê'}</span>
                    </button>
                    <button
                      className="tv-hero-btn pressable"
                      onClick={() => transport.send('app.launch', { target: 'games' })}
                    >
                      <IconGamepad size={17} />
                      <span>Arcade ({library.games.length})</span>
                    </button>
                  </div>
                </div>
                {ownerSetupUrl ? (
                  <div className="tv-guest-qr tv-owner-qr">
                    <GuestQr value={ownerSetupUrl} size={150} className="tv-guest-qr-code" />
                    <div className="tv-guest-qr-text">
                      <strong>Configure o seu celular</strong>
                      <span>Escaneie com o celular do dono — ele vira o controle do carro</span>
                    </div>
                  </div>
                ) : (
                  guestQrUrl && (
                    <div className="tv-guest-qr">
                      <GuestQr value={guestQrUrl} size={150} className="tv-guest-qr-code" />
                      <div className="tv-guest-qr-text">
                        <strong>Escolha músicas pelo celular</strong>
                        <span>Escaneie uma vez — depois conecta sozinho</span>
                      </div>
                    </div>
                  )
                )}
                <div className="tv-hero-art">
                  {currentArt ? (
                    <img src={currentArt} alt="" />
                  ) : (
                    <IconMusic size={72} />
                  )}
                </div>
              </section>

              {/* 6-Tile Apple TV App Grid */}
              <div style={{ flex: 1, display: 'flex', flexDirection: 'column', minHeight: 0 }}>
                <h2 className="tv-section-label">Entretenimento & Jogos</h2>
                <div className="tv-app-grid">
                  {APPS.map((app) => (
                    <button
                      key={app.id}
                      className="tv-app-tile pressable"
                      style={{ background: app.gradient }}
                      onClick={() => transport.send('app.launch', { target: app.id })}
                    >
                      <div className="tv-app-tile-head">
                        <BrandLogo service={app.id} size={42} />
                        <span className="tv-app-badge">{app.badge}</span>
                      </div>
                      <div>
                        <h3 className="tv-app-name">{app.name}</h3>
                        <p className="tv-app-desc">{app.desc}</p>
                      </div>
                    </button>
                  ))}
                </div>
              </div>
            </>
          )}

          {state.mode === 'ytmusic' && (
            <section className="tv-karaoke">
              <div className="tv-now-stage apple-glass">
                {guestQrUrl && (
                  <div className="tv-guest-qr compact">
                    <GuestQr value={guestQrUrl} size={96} className="tv-guest-qr-code" />
                    <span>Peça sua música</span>
                  </div>
                )}
                <div className="tv-hero-eyebrow" style={{ alignSelf: 'flex-start' }}>
                  <IconMusic size={16} />
                  <span>
                    {state.musicQueueEnded
                      ? 'YouTube Music · Fim da Fila — Escolha uma Sugestão'
                      : 'YouTube Music · Modo Karaokê'}
                  </span>
                </div>

                <div className={`tv-album-art-lg ${state.nowPlaying.isPlaying ? '' : 'paused'}`}>
                  {currentArt ? <img src={currentArt} alt="" /> : <IconMusic size={96} />}
                </div>

                <div className="tv-track-meta">
                  <h1 className="tv-track-title">
                    {state.nowPlaying.source === 'ytmusic' && state.nowPlaying.title
                      ? state.nowPlaying.title
                      : 'Escolha uma música no MI 8 Lite'}
                  </h1>
                  <p className="tv-track-artist">
                    {state.nowPlaying.source === 'ytmusic' && state.nowPlaying.artist
                      ? state.nowPlaying.artist
                      : 'Fila dedicada apenas para músicas e karaokê'}
                  </p>
                  <div className="tv-progress-wrap">
                    <div className="tv-progress-track">
                      <div className="tv-progress-fill" style={{ width: `${progressPct}%` }} />
                    </div>
                    <div className="tv-progress-times tabular">
                      <span>{fmtTime(state.nowPlaying.positionSec)}</span>
                      <span>{fmtTime(state.nowPlaying.durationSec)}</span>
                    </div>
                  </div>
                </div>
              </div>

              <div className="tv-queue-panel apple-glass">
                <div className="tv-queue-header">
                  <h2>{state.musicQueueEnded ? 'Sugestões a Seguir' : 'Fila de Músicas'}</h2>
                  <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                    <button
                      className={`tv-console-pill pressable ${state.musicAutoplay ? 'active' : ''}`}
                      style={{ padding: '6px 14px', fontSize: 13 }}
                      onClick={() =>
                        transport.send('queue.setAutoplay', {
                          channel: 'ytmusic',
                          enabled: !state.musicAutoplay,
                        })
                      }
                    >
                      ∞ Autoplay {state.musicAutoplay ? 'ON' : 'OFF'}
                    </button>
                    <span className="tv-brand-sub tabular">{(state.musicQueue || []).length} na fila</span>
                  </div>
                </div>

                <div className="tv-queue-list scroll-y">
                  {!state.musicQueueEnded && (state.musicQueue || []).length === 0 && (state.musicSuggestions || []).length === 0 && (
                    <div style={{ color: 'var(--label-secondary)', margin: 'auto', textAlign: 'center', fontSize: 18 }}>
                      A fila de músicas está vazia.<br />
                      Busque músicas no MI 8 Lite e toque em <strong>+ Fila</strong>.
                    </div>
                  )}

                  {!state.musicQueueEnded &&
                    (state.musicQueue || []).map((item, idx) => {
                      void thumbTick;
                      const thumb = transport.getCachedThumb(item.thumbKey) || item.thumbUrl;
                      const isCurrent = idx === state.musicQueueIndex;
                      return (
                        <div
                          key={item.id}
                          className={`tv-queue-item pressable ${isCurrent ? 'current' : ''}`}
                          onClick={() => transport.send('queue.playIndex', { channel: 'ytmusic', index: idx })}
                        >
                          <div className="tv-queue-idx tabular">
                            {isCurrent ? (
                              <span className="eq-bars" style={{ height: 14 }}>
                                <span />
                                <span />
                                <span />
                              </span>
                            ) : (
                              idx + 1
                            )}
                          </div>
                          {thumb ? (
                            <img className="tv-queue-thumb" src={thumb} alt="" />
                          ) : (
                            <div className="tv-queue-thumb" />
                          )}
                          <div className="tv-queue-info">
                            <div className="tv-queue-title">{item.title}</div>
                            <div className="tv-queue-sub">
                              {item.artist}
                              {item.addedBy ? ` · pedida por ${item.addedBy}` : ''}
                            </div>
                          </div>
                          <span className="tv-brand-sub tabular">{item.duration}</span>
                        </div>
                      );
                    })}

                  {(state.musicSuggestions || []).length > 0 && (
                    <>
                      <div className="tv-sugg-divider">
                        <span>{state.musicQueueEnded ? 'Fim da fila · Próximas Sugestões' : 'Sugestões Relacionadas'}</span>
                        <span>Toque para tocar</span>
                      </div>
                      {(state.musicSuggestions || []).slice(0, 8).map((sug) => {
                        void thumbTick;
                        const thumb = transport.getCachedThumb(sug.thumbKey) || sug.thumbUrl;
                        return (
                          <div
                            key={sug.videoId}
                            className="tv-queue-item pressable"
                            onClick={() =>
                              transport.send('queue.add', {
                                channel: 'ytmusic',
                                item: { ...sug, source: 'ytmusic' },
                                playNow: true,
                              })
                            }
                          >
                            {thumb ? (
                              <img className="tv-queue-thumb" src={thumb} alt="" />
                            ) : (
                              <div className="tv-queue-thumb" />
                            )}
                            <div className="tv-queue-info">
                              <div className="tv-queue-title">{sug.title}</div>
                              <div className="tv-queue-sub">{sug.artist}</div>
                            </div>
                            <span className="tv-brand-sub tabular">{sug.duration}</span>
                          </div>
                        );
                      })}
                    </>
                  )}
                </div>
              </div>
            </section>
          )}

          {state.mode === 'youtube_suggestions' && (
            <section className="tv-games-view">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 16 }}>
                <div>
                  <div className="tv-hero-eyebrow" style={{ color: 'var(--apple-red)' }}>
                    <IconPlay size={14} />
                    <span>YouTube Vídeos · Fim da Fila</span>
                  </div>
                  <h1 className="tv-track-title" style={{ marginTop: 4 }}>
                    Próximos Vídeos Sugeridos
                  </h1>
                </div>
                <div style={{ display: 'flex', gap: 10 }}>
                  <button
                    className={`tv-console-pill pressable ${state.videoAutoplay ? 'active' : ''}`}
                    onClick={() =>
                      transport.send('queue.setAutoplay', {
                        channel: 'youtube',
                        enabled: !state.videoAutoplay,
                      })
                    }
                  >
                    ∞ Autoplay {state.videoAutoplay ? 'ON' : 'OFF'}
                  </button>
                  <button
                    className="tv-console-pill pressable"
                    onClick={() => transport.send('app.launch', { target: 'home' })}
                  >
                    Início
                  </button>
                </div>
              </div>

              <div className="tv-video-sugg-grid scroll-y">
                {(state.videoSuggestions || []).map((sug) => {
                  void thumbTick;
                  const thumb = transport.getCachedThumb(sug.thumbKey) || sug.thumbUrl;
                  return (
                    <button
                      key={sug.videoId}
                      className="tv-video-sugg-card pressable"
                      onClick={() =>
                        transport.send('queue.add', {
                          channel: 'youtube',
                          item: { ...sug, source: 'youtube' },
                          playNow: true,
                        })
                      }
                    >
                      <div className="tv-video-sugg-thumb">
                        {thumb && <img src={thumb} alt={sug.title} />}
                        {sug.duration && <span className="tv-video-sugg-dur tabular">{sug.duration}</span>}
                      </div>
                      <div className="tv-game-meta">
                        <div className="tv-game-title">{sug.title}</div>
                        <div className="tv-queue-sub" style={{ marginTop: 4 }}>{sug.artist}</div>
                      </div>
                    </button>
                  );
                })}
              </div>
            </section>
          )}

          {state.mode === 'games' && (
            <section className="tv-games-view">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <div className="tv-console-pills scroll-x">
                  <button
                    className={`tv-console-pill pressable ${selectedConsole === 'all' ? 'active' : ''}`}
                    onClick={() => setSelectedConsole('all')}
                  >
                    Todos ({library.games.length})
                  </button>
                  {library.consoles.map((c) => (
                    <button
                      key={c.id}
                      className={`tv-console-pill pressable ${selectedConsole === c.id ? 'active' : ''}`}
                      onClick={() => setSelectedConsole(c.id)}
                    >
                      {c.shortName} ({c.count})
                    </button>
                  ))}
                </div>
                <div className="tv-pill apple-glass">
                  <IconGamepad size={18} />
                  <span>{library.retroArchFound ? 'RetroArch Pronto' : `Pasta: ${library.romsRoot}`}</span>
                </div>
              </div>

              <div className="tv-games-grid scroll-y">
                {filteredGames.slice(0, 48).map((game) => {
                  void thumbTick;
                  const cover = transport.getCachedThumb(game.thumbKey);
                  return (
                    <div
                      key={game.id}
                      className="tv-game-card pressable"
                      onClick={() => transport.send('games.launch', { gameId: game.id })}
                    >
                      <div className="tv-game-cover">
                        {cover ? <img src={cover} alt={game.title} /> : <IconGamepad size={52} />}
                        <span className="tv-game-console-tag">{game.consoleName}</span>
                      </div>
                      <div className="tv-game-meta">
                        <div className="tv-game-title">{game.title}</div>
                      </div>
                    </div>
                  );
                })}
              </div>
            </section>
          )}

          {state.mode === 'game_running' && state.activeGame && (
            <section className="tv-hero apple-glass" style={{ flex: 1 }}>
              <div className="tv-hero-content">
                <div className="tv-hero-eyebrow">
                  <IconGamepad size={16} />
                  <span>Emulador Ativo · {state.activeGame.console}</span>
                </div>
                <h1 className="tv-hero-title">{state.activeGame.title}</h1>
                <p className="tv-hero-subtitle">
                  Use o controle Bluetooth para jogar e o MI 8 Lite para Salvar/Carregar Estado, Pausar ou Sair.
                </p>
              </div>
            </section>
          )}

          {state.mode === 'settings' && (
            <section className="tv-settings-grid">
              <div className="tv-settings-card apple-glass">
                <h3>Conexão & Bluetooth</h3>
                <div className="tv-kv">
                  <span>Computador</span>
                  <span>{state.system.pcName}</span>
                </div>
                <div className="tv-kv">
                  <span>Servidor Bluetooth RFCOMM</span>
                  <span>{state.system.btServerActive ? 'Ativo (Aguardando / Pareado)' : 'Indisponível neste PC'}</span>
                </div>
                <div className="tv-kv">
                  <span>MI 8 Lite Conectado</span>
                  <span>
                    {state.system.btClientConnected
                      ? 'Sim (Bluetooth)'
                      : state.system.wsClientsCount > 0
                        ? 'Sim (USB / WebSocket)'
                        : 'Desconectado'}
                  </span>
                </div>
                <div className="tv-kv">
                  <span>Áudio do Carro</span>
                  <span>{state.system.btAudioName || 'Padrão do Sistema'}</span>
                </div>
              </div>

              <div className="tv-settings-card apple-glass">
                <h3>Hardware & Emulação</h3>
                <div className="tv-kv">
                  <span>Pasta de ROMs</span>
                  <span>{library.romsRoot}</span>
                </div>
                <div className="tv-kv">
                  <span>RetroArch</span>
                  <span>{library.retroArchFound ? 'Detectado (UDP Ativo)' : 'Não instalado ainda'}</span>
                </div>
                <div className="tv-kv">
                  <span>Tema / Dimmer Noturno</span>
                  <span>{state.system.theme === 'dark' ? 'Escuro' : 'Claro'} · {state.system.nightDimmer}%</span>
                </div>
                <div className="tv-kv">
                  <span>Versão Cardroid Host</span>
                  <span>
                    v{state.system.hostVersion}
                    {state.ota?.updateAvailable ? ` → v${state.ota.latestVersion} disponível` : ''}
                  </span>
                </div>
                <div className="tv-kv">
                  <span>OTA GitHub Releases</span>
                  <span>{state.ota?.githubRepo || 'Configure pelo MI 8 Lite'}</span>
                </div>
              </div>
            </section>
          )}
        </main>
      </div>
    </>
  );
};
