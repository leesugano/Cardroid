import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  CardroidState,
  ConnectionStatus,
  GamesLibrary,
  INITIAL_STATE,
  PairedBluetoothDevice,
  SearchResultItem,
} from '../protocol/types';
import { transport } from '../protocol/transport';
import {
  BrandLogo,
  IconBack,
  IconBluetooth,
  IconCaptions,
  IconCar,
  IconFastForward,
  IconFullscreen,
  IconGamepad,
  IconHome,
  IconKeyboard,
  IconLoad,
  IconMoon,
  IconMusic,
  IconNext,
  IconPause,
  IconPlay,
  IconPlus,
  IconPower,
  IconPrev,
  IconRemote,
  IconSave,
  IconSearch,
  IconSkipBack10,
  IconSkipFwd10,
  IconSun,
  IconTrash,
  IconVolume,
} from '../design-system/Icons';

type TabId = 'home' | 'music' | 'remote' | 'games' | 'car';

const HOME_APPS = [
  { id: 'ytmusic', name: 'YouTube Music', sub: 'Karaokê & Fila', grad: 'var(--grad-ytmusic)' },
  { id: 'youtube', name: 'YouTube', sub: 'Vídeos & Clipes', grad: 'var(--grad-youtube)' },
  { id: 'netflix', name: 'Netflix', sub: 'Full HD PlayReady', grad: 'var(--grad-netflix)' },
  { id: 'prime', name: 'Prime Video', sub: 'Amazon Cinema', grad: 'var(--grad-prime)' },
  { id: 'disney', name: 'Disney+', sub: 'Filmes & Séries', grad: 'var(--grad-disney)' },
  { id: 'games', name: 'Arcade', sub: 'Emuladores BT', grad: 'var(--grad-games)' },
] as const;

const QUICK_CHIPS = [
  'Karaokê',
  'Sertanejo',
  'MPB',
  'Pagode',
  'Rock Clássico',
  'Lo-Fi Roadtrip',
  'Eletrônica',
];

function fmtTime(sec: number): string {
  if (!sec || sec < 0 || !isFinite(sec)) return '0:00';
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${s < 10 ? '0' : ''}${s}`;
}

export const RemoteApp: React.FC = () => {
  const [tab, setTab] = useState<TabId>('home');
  const [state, setState] = useState<CardroidState>(INITIAL_STATE);
  const [conn, setConn] = useState<ConnectionStatus>({
    connected: false,
    transport: 'disconnected',
    peerName: '',
    detail: 'Conectando...',
  });

  // Music / Karaoke state
  const [musicSubTab, setMusicSubTab] = useState<'ytmusic' | 'youtube' | 'queue'>('ytmusic');
  const [query, setQuery] = useState('');
  const [searching, setSearching] = useState(false);
  const [results, setResults] = useState<SearchResultItem[]>([]);
  const [addedIds, setAddedIds] = useState<Record<string, boolean>>({});
  const [localToast, setLocalToast] = useState<string | null>(null);

  // Remote Clickpad state
  const [padMode, setPadMode] = useState<'touchpad' | 'dpad'>('touchpad');
  const [showKeyboard, setShowKeyboard] = useState(false);
  const [kbText, setKbText] = useState('');
  const [kbLiveMode, setKbLiveMode] = useState(true);
  const lastLiveKbRef = useRef('');

  // Games library state
  const [library, setLibrary] = useState<GamesLibrary>({
    consoles: [],
    games: [],
    retroArchFound: false,
    romsRoot: 'C:\\Cardroid\\Roms',
  });
  const [selectedConsole, setSelectedConsole] = useState('all');
  const [gameQuery, setGameQuery] = useState('');
  const [visibleGamesCount, setVisibleGamesCount] = useState(24);

  // Connection sheet & Bluetooth devices
  const [showConnSheet, setShowConnSheet] = useState(false);
  const [btDevices, setBtDevices] = useState<PairedBluetoothDevice[]>([]);
  const [usbUrl, setUsbUrl] = useState('ws://127.0.0.1:48291/ws');

  // Power 2-tap safety confirmation & Kiosk 5-tap escape hatch
  const [powerConfirm, setPowerConfirm] = useState<'sleep' | 'shutdown' | null>(null);
  const [kioskTaps, setKioskTaps] = useState(0);
  const [thumbTick, setThumbTick] = useState(0);
  const [clock, setClock] = useState('');
  const [repoInput, setRepoInput] = useState('');
  const [editingRepo, setEditingRepo] = useState(false);

  // Touchpad throttling refs (keeps Bluetooth radio smooth alongside A2DP audio!)
  const touchRef = useRef<{ x: number; y: number; moved: boolean; startTs: number } | null>(null);
  const pendingDelta = useRef({ dx: 0, dy: 0 });
  const deltaTimer = useRef<number | null>(null);
  const scrollTouchY = useRef<number | null>(null);

  useEffect(() => {
    transport.init('remote');

    const unsubStatus = transport.onStatus((s) => {
      setConn(s);
      if (s.connected) {
        transport.send('games.list', {});
      }
    });

    const unsubMsg = transport.onMessage((msg) => {
      if (msg.type === 'state.snapshot' && msg.payload) {
        const next = msg.payload as CardroidState;
        setState(next);
        if (next.mode === 'game_running') {
          setTab('games');
        }
      } else if (msg.type === 'search.results' && msg.payload) {
        setSearching(false);
        const items = (msg.payload.items || []) as SearchResultItem[];
        setResults(items);
        // Request thumbnails lazily (cached on phone disk!)
        items.slice(0, 10).forEach((it) => {
          if (it.thumbKey) transport.requestThumb(it.thumbKey, it.thumbUrl);
        });
      } else if (msg.type === 'games.library' && msg.payload) {
        const lib = msg.payload as GamesLibrary;
        setLibrary(lib);
        lib.games.slice(0, 12).forEach((g) => {
          if (g.hasThumb && g.thumbKey) transport.requestThumb(g.thumbKey);
        });
      } else if (msg.type === 'thumb.data') {
        setThumbTick((t) => t + 1);
      }
    });

    return () => {
      unsubStatus();
      unsubMsg();
    };
  }, []);

  useEffect(() => {
    document.documentElement.setAttribute('data-theme', state.system.theme || 'dark');
  }, [state.system.theme]);

  useEffect(() => {
    const tick = () =>
      setClock(new Date().toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' }));
    tick();
    const id = window.setInterval(tick, 10000);
    return () => window.clearInterval(id);
  }, []);

  useEffect(() => {
    if (state.nowPlaying.thumbKey) {
      transport.requestThumb(state.nowPlaying.thumbKey);
    }
  }, [state.nowPlaying.thumbKey]);

  const currentArt = useMemo(() => {
    void thumbTick;
    return state.nowPlaying.thumbKey ? transport.getCachedThumb(state.nowPlaying.thumbKey) : null;
  }, [state.nowPlaying.thumbKey, thumbTick]);

  const flashToast = (text: string) => {
    setLocalToast(text);
    window.setTimeout(() => setLocalToast((cur) => (cur === text ? null : cur)), 1900);
  };

  const openApp = (id: string) => {
    transport.haptic('medium');
    transport.send('app.launch', { target: id });
    if (id === 'ytmusic') {
      setMusicSubTab('ytmusic');
      setTab('music');
    } else if (id === 'youtube') {
      setMusicSubTab('youtube');
      setTab('music');
    } else if (id === 'netflix' || id === 'prime' || id === 'disney') {
      setTab('remote');
    } else if (id === 'games') {
      transport.send('games.list', {});
      setTab('games');
    }
  };

  const runSearch = (overrideQuery?: string, overrideSource?: 'ytmusic' | 'youtube') => {
    const q = (overrideQuery ?? query).trim();
    if (!q) return;
    const src = overrideSource ?? (musicSubTab === 'youtube' ? 'youtube' : 'ytmusic');
    setQuery(q);
    setSearching(true);
    transport.haptic('light');
    transport.send('youtube.search', {
      requestId: String(Date.now()),
      source: src,
      query: q,
    });
  };

  const flushMouseDelta = () => {
    deltaTimer.current = null;
    const { dx, dy } = pendingDelta.current;
    if (dx !== 0 || dy !== 0) {
      pendingDelta.current = { dx: 0, dy: 0 };
      transport.send('input.mouse', { action: 'move', dx: Math.round(dx), dy: Math.round(dy) });
    }
  };

  const handlePadTouchStart = (e: React.TouchEvent) => {
    const t = e.touches[0];
    touchRef.current = { x: t.clientX, y: t.clientY, moved: false, startTs: Date.now() };
  };

  const handlePadTouchMove = (e: React.TouchEvent) => {
    if (!touchRef.current) return;
    const t = e.touches[0];
    const dx = (t.clientX - touchRef.current.x) * 2.2;
    const dy = (t.clientY - touchRef.current.y) * 2.2;
    if (Math.abs(dx) > 2 || Math.abs(dy) > 2) {
      touchRef.current.moved = true;
    }
    touchRef.current.x = t.clientX;
    touchRef.current.y = t.clientY;
    pendingDelta.current.dx += dx;
    pendingDelta.current.dy += dy;
    if (!deltaTimer.current) {
      deltaTimer.current = window.setTimeout(flushMouseDelta, 33); // ~30Hz BT friendly
    }
  };

  const handlePadTouchEnd = () => {
    if (!touchRef.current) return;
    const wasTap = !touchRef.current.moved && Date.now() - touchRef.current.startTs < 260;
    touchRef.current = null;
    if (wasTap) {
      transport.haptic('medium');
      transport.send('input.mouse', { action: 'click' });
    }
  };

  const sendKey = (key: string) => {
    transport.haptic('light');
    transport.send('input.key', { key });
  };

  const handleKbInputChange = (nextVal: string) => {
    if (!kbLiveMode) {
      setKbText(nextVal);
      return;
    }
    const prevVal = lastLiveKbRef.current;
    // Compute common prefix so live typing, paste, AND phone backspace all sync cleanly to PC!
    let common = 0;
    const minLen = Math.min(prevVal.length, nextVal.length);
    while (common < minLen && prevVal[common] === nextVal[common]) {
      common++;
    }
    const deletions = prevVal.length - common;
    const additions = nextVal.slice(common);

    for (let i = 0; i < deletions; i++) {
      transport.send('input.key', { key: 'backspace' });
    }
    if (additions.length > 0) {
      transport.send('input.text', { text: additions, submit: false });
    }
    lastLiveKbRef.current = nextVal;
    setKbText(nextVal);
  };

  const sendKeyboardText = (submit: boolean) => {
    transport.haptic('medium');
    if (kbLiveMode) {
      if (submit) transport.send('input.key', { key: 'enter' });
      lastLiveKbRef.current = '';
      setKbText('');
      if (submit) setShowKeyboard(false);
      return;
    }
    if (!kbText && !submit) return;
    transport.send('input.text', { text: kbText, submit });
    setKbText('');
    if (submit) setShowKeyboard(false);
  };

  const tapQuickDigit = (digit: string) => {
    transport.haptic('light');
    transport.send('input.text', { text: digit, submit: false });
  };

  const openConnSheet = () => {
    transport.haptic('light');
    setBtDevices(transport.getPairedBluetoothDevices());
    setShowConnSheet(true);
  };

  const handleKioskVersionTap = () => {
    const next = kioskTaps + 1;
    if (next >= 5) {
      setKioskTaps(0);
      transport.haptic('heavy');
      transport.exitKiosk();
    } else {
      setKioskTaps(next);
      window.setTimeout(() => setKioskTaps(0), 2500);
    }
  };

  const filteredGames = useMemo(() => {
    const q = gameQuery.trim().toLowerCase();
    return library.games.filter((g) => {
      if (selectedConsole !== 'all' && g.console !== selectedConsole) return false;
      if (q && !g.title.toLowerCase().includes(q) && !g.consoleName.toLowerCase().includes(q)) return false;
      return true;
    });
  }, [library.games, selectedConsole, gameQuery]);

  // Lazy-request cover thumbnails for currently visible games slice (cached on phone disk!)
  useEffect(() => {
    if (tab !== 'games') return;
    filteredGames.slice(0, visibleGamesCount).forEach((g) => {
      if (g.hasThumb && g.thumbKey) transport.requestThumb(g.thumbKey);
    });
  }, [tab, filteredGames, visibleGamesCount]);

  const ambientColor = useMemo(() => {
    if (tab === 'music') return '#ff2d55';
    if (tab === 'games') return '#8e44ff';
    if (tab === 'remote') return '#0a84ff';
    if (tab === 'car') return '#30d158';
    return '#5e5ce6';
  }, [tab]);

  const progressPct =
    state.nowPlaying.durationSec > 0
      ? Math.min(100, (state.nowPlaying.positionSec / state.nowPlaying.durationSec) * 100)
      : 0;

  return (
    <>
      {/* Ambient Apple Vibrancy Background */}
      <div className="ambient-backdrop">
        {currentArt && (
          <div className="ambient-art" style={{ backgroundImage: `url(${currentArt})` }} />
        )}
        <div
          className="ambient-orb"
          style={{ width: 320, height: 320, top: -90, left: -70, background: ambientColor }}
        />
        <div
          className="ambient-orb"
          style={{ width: 290, height: 290, bottom: -80, right: -80, background: '#0a84ff' }}
        />
      </div>

      {/* Local instant Apple HUD toast on MI 8 Lite */}
      {localToast && (
        <div className="remote-toast apple-glass-strong">{localToast}</div>
      )}

      <div className="remote-root">
        {/* DYNAMIC ISLAND HEADER */}
        <header className="island-wrap">
          <button
            className="island-icon-btn pressable"
            aria-label="Início no PC"
            onClick={() => {
              transport.haptic('medium');
              transport.send('app.launch', { target: 'home' });
              setTab('home');
            }}
          >
            <IconHome size={19} />
          </button>

          <button className="dynamic-island pressable" onClick={openConnSheet}>
            <div className="island-left">
              <span
                className={`status-dot ${
                  !conn.connected ? 'off' : conn.transport === 'bluetooth' ? 'bt' : 'usb'
                }`}
              />
              <span className="island-title">
                {conn.connected ? state.system.pcName || conn.peerName : 'Conectar PC'}
              </span>
            </div>
            <span className="island-badge tabular">
              {conn.connected ? (conn.transport === 'bluetooth' ? 'BT' : 'USB') : clock}
            </span>
          </button>

          <button
            className={`island-icon-btn pressable ${state.system.nightDimmer > 0 ? 'active' : ''}`}
            aria-label="Modo Noturno"
            onClick={() => {
              transport.haptic('light');
              transport.send('system.command', {
                action: 'setNightDimmer',
                value: state.system.nightDimmer > 0 ? 0 : 45,
              });
            }}
          >
            {state.system.nightDimmer > 0 ? <IconMoon size={19} /> : <IconSun size={19} />}
          </button>
        </header>

        {/* TAB VIEWS */}
        <main className="remote-content scroll-y">
          {/* ================= TAB 1: INÍCIO ================= */}
          {tab === 'home' && (
            <>
              <div className="section-heading">
                <span>Cardroid</span>
                <span className="section-sub tabular">{clock}</span>
              </div>

              <div className="remote-app-grid">
                {HOME_APPS.map((app) => (
                  <button
                    key={app.id}
                    className={`remote-app-card pressable ${state.mode === app.id ? 'active' : ''}`}
                    style={{ background: app.grad }}
                    onClick={() => openApp(app.id)}
                  >
                    <BrandLogo service={app.id} size={30} />
                    <div>
                      <div className="remote-app-name">{app.name}</div>
                      <div className="remote-app-sub">{app.sub}</div>
                    </div>
                  </button>
                ))}
              </div>

              {/* Control Center Quick Volume + Brightness */}
              <div className="cc-card apple-glass">
                <div className="cc-slider-row">
                  <button
                    className="cc-slider-icon pressable"
                    onClick={() => {
                      transport.haptic('light');
                      transport.send('system.command', { action: 'toggleMute' });
                    }}
                  >
                    <IconVolume size={18} muted={state.system.muted} />
                  </button>
                  <div className="cc-slider-track">
                    <div
                      className="cc-slider-fill"
                      style={{ width: `${state.system.muted ? 0 : state.system.volume}%` }}
                    />
                    <input
                      className="cc-slider-input"
                      type="range"
                      min={0}
                      max={100}
                      value={state.system.volume}
                      onChange={(e) =>
                        transport.send('system.command', {
                          action: 'setVolume',
                          value: Number(e.target.value),
                        })
                      }
                    />
                  </div>
                  <span className="cc-slider-val tabular">
                    {state.system.muted ? 'Mudo' : `${state.system.volume}%`}
                  </span>
                </div>

                <div className="cc-slider-row">
                  <div className="cc-slider-icon">
                    <IconSun size={18} />
                  </div>
                  <div className="cc-slider-track">
                    <div
                      className="cc-slider-fill"
                      style={{ width: `${state.system.brightness}%` }}
                    />
                    <input
                      className="cc-slider-input"
                      type="range"
                      min={10}
                      max={100}
                      value={state.system.brightness}
                      onChange={(e) =>
                        transport.send('system.command', {
                          action: 'setBrightness',
                          value: Number(e.target.value),
                        })
                      }
                    />
                  </div>
                  <span className="cc-slider-val tabular">{state.system.brightness}%</span>
                </div>
              </div>
            </>
          )}

          {/* ================= TAB 2: MÚSICA & KARAOKÊ ================= */}
          {tab === 'music' && (
            <>
              <div className="segmented">
                <button
                  className={musicSubTab === 'ytmusic' ? 'active' : ''}
                  onClick={() => {
                    transport.haptic('selection');
                    setMusicSubTab('ytmusic');
                  }}
                >
                  YT Music
                </button>
                <button
                  className={musicSubTab === 'youtube' ? 'active' : ''}
                  onClick={() => {
                    transport.haptic('selection');
                    setMusicSubTab('youtube');
                  }}
                >
                  YouTube
                </button>
                <button
                  className={musicSubTab === 'queue' ? 'active' : ''}
                  onClick={() => {
                    transport.haptic('selection');
                    setMusicSubTab('queue');
                  }}
                >
                  Fila ({state.queue.length})
                </button>
              </div>

              {musicSubTab !== 'queue' ? (
                <>
                  <form
                    className="search-bar apple-glass"
                    onSubmit={(e) => {
                      e.preventDefault();
                      runSearch();
                    }}
                  >
                    <IconSearch size={18} />
                    <input
                      type="text"
                      value={query}
                      onChange={(e) => setQuery(e.target.value)}
                      placeholder={
                        musicSubTab === 'ytmusic'
                          ? 'Buscar música, artista ou karaokê...'
                          : 'Buscar vídeo no YouTube...'
                      }
                    />
                    <button type="submit" className="search-go-btn pressable">
                      Buscar
                    </button>
                  </form>

                  <div className="chip-row scroll-x">
                    {QUICK_CHIPS.map((c) => (
                      <button
                        key={c}
                        className="chip pressable"
                        onClick={() => runSearch(c)}
                      >
                        {c}
                      </button>
                    ))}
                  </div>

                  <div className="media-list scroll-y">
                    {searching && (
                      <div style={{ textAlign: 'center', padding: 28, color: 'var(--label-secondary)' }}>
                        Buscando no {musicSubTab === 'ytmusic' ? 'YouTube Music' : 'YouTube'}...
                      </div>
                    )}
                    {!searching && results.length === 0 && (
                      <div style={{ textAlign: 'center', padding: 32, color: 'var(--label-secondary)', fontSize: 14 }}>
                        Digite uma música ou toque em um estilo acima para buscar e montar sua fila de karaokê.
                      </div>
                    )}
                    {!searching &&
                      results.map((item) => {
                        void thumbTick;
                        const thumb = transport.getCachedThumb(item.thumbKey);
                        return (
                          <div key={item.videoId} className="media-row">
                            <div className="media-thumb">
                              {thumb ? <img src={thumb} alt="" /> : <IconMusic size={22} />}
                            </div>
                            <div className="media-info">
                              <div className="media-title">{item.title}</div>
                              <div className="media-sub">
                                {item.artist} {item.duration ? `· ${item.duration}` : ''}
                              </div>
                            </div>
                            <div className="media-actions">
                              <button
                                className="pill-btn primary pressable"
                                onClick={() => {
                                  transport.haptic('medium');
                                  transport.send('queue.add', { item, playNow: true });
                                  flashToast(`Tocando: ${item.title.slice(0, 26)}`);
                                }}
                              >
                                <IconPlay size={11} /> Tocar
                              </button>
                              <button
                                className="pill-btn subtle pressable"
                                style={addedIds[item.videoId] ? { background: 'var(--apple-green)', color: '#000' } : undefined}
                                onClick={() => {
                                  transport.haptic('light');
                                  transport.send('queue.add', { item, playNow: false });
                                  setAddedIds((prev) => ({ ...prev, [item.videoId]: true }));
                                  flashToast('Adicionado à fila!');
                                  window.setTimeout(
                                    () => setAddedIds((prev) => ({ ...prev, [item.videoId]: false })),
                                    1600
                                  );
                                }}
                              >
                                {addedIds[item.videoId] ? '✓ Na fila' : <><IconPlus size={12} /> Fila</>}
                              </button>
                            </div>
                          </div>
                        );
                      })}
                  </div>
                </>
              ) : (
                <>
                  {/* Apple Music Full Now Playing Card */}
                  <div className="np-card apple-glass">
                    <div className="np-top">
                      <div className="np-art">
                        {currentArt ? <img src={currentArt} alt="" /> : <IconMusic size={28} />}
                      </div>
                      <div className="media-info">
                        <div className="media-title" style={{ fontSize: 16 }}>
                          {state.nowPlaying.title || 'Nada tocando'}
                        </div>
                        <div className="media-sub">{state.nowPlaying.artist || 'Escolha na aba busca'}</div>
                      </div>
                    </div>

                    <div>
                      <div
                        style={{
                          height: 6,
                          borderRadius: 99,
                          background: 'rgba(255,255,255,0.16)',
                          overflow: 'hidden',
                        }}
                      >
                        <div
                          style={{
                            width: `${progressPct}%`,
                            height: '100%',
                            background: '#fff',
                          }}
                        />
                      </div>
                      <div
                        className="tabular"
                        style={{
                          display: 'flex',
                          justifyContent: 'space-between',
                          fontSize: 11,
                          color: 'var(--label-secondary)',
                          marginTop: 5,
                        }}
                      >
                        <span>{fmtTime(state.nowPlaying.positionSec)}</span>
                        <span>{fmtTime(state.nowPlaying.durationSec)}</span>
                      </div>
                    </div>

                    <div className="np-controls">
                      <button
                        className="np-ghost pressable"
                        onClick={() => {
                          transport.haptic('light');
                          transport.send('media.command', { action: 'prev' });
                        }}
                      >
                        <IconPrev size={20} />
                      </button>
                      <button
                        className="np-circle pressable"
                        onClick={() => {
                          transport.haptic('medium');
                          transport.send('media.command', { action: 'playPause' });
                        }}
                      >
                        {state.nowPlaying.isPlaying ? <IconPause size={22} /> : <IconPlay size={22} />}
                      </button>
                      <button
                        className="np-ghost pressable"
                        onClick={() => {
                          transport.haptic('light');
                          transport.send('media.command', { action: 'next' });
                        }}
                      >
                        <IconNext size={20} />
                      </button>
                      <button
                        className="np-ghost pressable"
                        title="Alternar Vídeo / Palco Karaokê"
                        onClick={() => {
                          transport.haptic('light');
                          transport.send('media.command', { action: 'toggleVideoView' });
                        }}
                      >
                        <IconFullscreen size={18} />
                      </button>
                    </div>
                  </div>

                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <span className="settings-group-title">A Seguir ({state.queue.length})</span>
                    {state.queue.length > 0 && (
                      <button
                        className="pill-btn danger pressable"
                        onClick={() => {
                          transport.haptic('medium');
                          transport.send('queue.clear', {});
                        }}
                      >
                        Limpar Fila
                      </button>
                    )}
                  </div>

                  <div className="media-list scroll-y">
                    {state.queue.map((q, idx) => {
                      const thumb = transport.getCachedThumb(q.thumbKey);
                      const isCur = idx === state.queueIndex;
                      return (
                        <div key={q.id} className={`media-row ${isCur ? 'playing' : ''}`}>
                          <div
                            className="media-thumb pressable"
                            onClick={() => {
                              transport.haptic('light');
                              transport.send('queue.playIndex', { index: idx });
                            }}
                          >
                            {thumb ? <img src={thumb} alt="" /> : <IconMusic size={20} />}
                          </div>
                          <div
                            className="media-info pressable"
                            onClick={() => {
                              transport.haptic('light');
                              transport.send('queue.playIndex', { index: idx });
                            }}
                          >
                            <div className="media-title">{q.title}</div>
                            <div className="media-sub">
                              #{idx + 1} · {q.artist}
                            </div>
                          </div>
                          <button
                            className="pill-btn danger pressable"
                            onClick={() => {
                              transport.haptic('light');
                              transport.send('queue.remove', { id: q.id });
                            }}
                          >
                            <IconTrash size={14} />
                          </button>
                        </div>
                      );
                    })}
                  </div>
                </>
              )}
            </>
          )}

          {/* ================= TAB 3: CONTROLE APPLE TV ================= */}
          {tab === 'remote' && (
            <>
              <div className="segmented">
                <button
                  className={padMode === 'touchpad' ? 'active' : ''}
                  onClick={() => {
                    transport.haptic('selection');
                    setPadMode('touchpad');
                  }}
                >
                  Touchpad
                </button>
                <button
                  className={padMode === 'dpad' ? 'active' : ''}
                  onClick={() => {
                    transport.haptic('selection');
                    setPadMode('dpad');
                  }}
                >
                  D-Pad TV
                </button>
              </div>

              {padMode === 'touchpad' ? (
                <div
                  className="clickpad-area apple-glass"
                  onTouchStart={handlePadTouchStart}
                  onTouchMove={handlePadTouchMove}
                  onTouchEnd={handlePadTouchEnd}
                >
                  <div className="clickpad-hint">
                    <div style={{ fontWeight: 600, fontSize: 15, color: 'var(--label-secondary)' }}>
                      Clickpad Apple
                    </div>
                    <div style={{ marginTop: 4 }}>Deslize para mover · Toque para clicar</div>
                  </div>
                  <div
                    className="clickpad-scroll-strip"
                    onTouchStart={(e) => {
                      e.stopPropagation();
                      scrollTouchY.current = e.touches[0].clientY;
                    }}
                    onTouchMove={(e) => {
                      e.stopPropagation();
                      if (scrollTouchY.current === null) return;
                      const dy = scrollTouchY.current - e.touches[0].clientY;
                      if (Math.abs(dy) > 14) {
                        scrollTouchY.current = e.touches[0].clientY;
                        transport.send('input.mouse', {
                          action: 'scroll',
                          dy: dy > 0 ? -120 : 120,
                        });
                      }
                    }}
                    onTouchEnd={(e) => {
                      e.stopPropagation();
                      scrollTouchY.current = null;
                    }}
                  >
                    <span>▲</span>
                    <span style={{ writingMode: 'vertical-rl', fontSize: 9 }}>ROLAR</span>
                    <span>▼</span>
                  </div>
                </div>
              ) : (
                <div className="clickpad-area apple-glass">
                  <div className="dpad-ring">
                    <button className="dpad-btn up pressable" onClick={() => sendKey('up')}>▲</button>
                    <button className="dpad-btn down pressable" onClick={() => sendKey('down')}>▼</button>
                    <button className="dpad-btn left pressable" onClick={() => sendKey('left')}>◀</button>
                    <button className="dpad-btn right pressable" onClick={() => sendKey('right')}>▶</button>
                    <button className="dpad-ok pressable" onClick={() => sendKey('enter')}>OK</button>
                  </div>
                </div>
              )}

              {/* Circular Apple Remote Action Row */}
              <div className="remote-action-row">
                <button className="remote-round-btn pressable" onClick={() => sendKey('back')}>
                  <IconBack size={18} />
                  <span>Voltar</span>
                </button>
                <button
                  className="remote-round-btn pressable"
                  onClick={() => {
                    transport.haptic('medium');
                    transport.send('app.launch', { target: 'home' });
                  }}
                >
                  <IconHome size={18} />
                  <span>Início</span>
                </button>
                <button
                  className="remote-round-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    setShowKeyboard(true);
                  }}
                >
                  <IconKeyboard size={18} />
                  <span>Teclado</span>
                </button>
                <button
                  className="remote-round-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'toggleFullscreen' });
                  }}
                >
                  <IconFullscreen size={18} />
                  <span>Tela</span>
                </button>
                <button
                  className="remote-round-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'toggleCaptions' });
                  }}
                >
                  <IconCaptions size={18} />
                  <span>Legenda</span>
                </button>
              </div>

              {/* Media Transport (Prev / -10s / Play / +10s / Next) */}
              <div className="remote-transport-row">
                <button
                  className="remote-transport-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'prev' });
                  }}
                >
                  <IconPrev size={20} />
                </button>
                <button
                  className="remote-transport-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'seekDelta', value: -10 });
                  }}
                >
                  <IconSkipBack10 size={21} />
                </button>
                <button
                  className="remote-transport-btn play pressable"
                  onClick={() => {
                    transport.haptic('medium');
                    transport.send('media.command', { action: 'playPause' });
                  }}
                >
                  {state.nowPlaying.isPlaying ? <IconPause size={24} /> : <IconPlay size={24} />}
                </button>
                <button
                  className="remote-transport-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'seekDelta', value: 10 });
                  }}
                >
                  <IconSkipFwd10 size={21} />
                </button>
                <button
                  className="remote-transport-btn pressable"
                  onClick={() => {
                    transport.haptic('light');
                    transport.send('media.command', { action: 'next' });
                  }}
                >
                  <IconNext size={20} />
                </button>
              </div>

              {/* Volume Bar */}
              <div className="cc-card apple-glass" style={{ padding: '10px 14px' }}>
                <div className="cc-slider-row">
                  <button
                    className="cc-slider-icon pressable"
                    onClick={() => transport.send('system.command', { action: 'toggleMute' })}
                  >
                    <IconVolume size={18} muted={state.system.muted} />
                  </button>
                  <div className="cc-slider-track">
                    <div
                      className="cc-slider-fill"
                      style={{ width: `${state.system.muted ? 0 : state.system.volume}%` }}
                    />
                    <input
                      className="cc-slider-input"
                      type="range"
                      min={0}
                      max={100}
                      value={state.system.volume}
                      onChange={(e) =>
                        transport.send('system.command', {
                          action: 'setVolume',
                          value: Number(e.target.value),
                        })
                      }
                    />
                  </div>
                  <span className="cc-slider-val tabular">{state.system.volume}%</span>
                </div>
              </div>
            </>
          )}

          {/* ================= TAB 4: JOGOS / ARCADE ================= */}
          {tab === 'games' && (
            <>
              {state.mode === 'game_running' && state.activeGame ? (
                <>
                  <div className="settings-group apple-glass">
                    <span className="settings-group-title">
                      Jogando · {state.activeGame.console}
                    </span>
                    <div style={{ fontFamily: 'var(--font-display)', fontSize: 21, fontWeight: 700 }}>
                      {state.activeGame.title}
                    </div>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                      <span className="section-sub">Slot de Save: #{state.activeGame.slot}</span>
                      <div style={{ display: 'flex', gap: 8 }}>
                        <button
                          className="pill-btn subtle pressable"
                          onClick={() => transport.send('games.command', { action: 'slotPrev' })}
                        >
                          −
                        </button>
                        <button
                          className="pill-btn subtle pressable"
                          onClick={() => transport.send('games.command', { action: 'slotNext' })}
                        >
                          +
                        </button>
                      </div>
                    </div>
                  </div>

                  <div className="companion-grid">
                    <button
                      className="companion-btn pressable"
                      onClick={() => {
                        transport.haptic('medium');
                        transport.send('games.command', { action: 'saveState' });
                      }}
                    >
                      <IconSave size={22} />
                      <span>Salvar Estado</span>
                    </button>
                    <button
                      className="companion-btn pressable"
                      onClick={() => {
                        transport.haptic('medium');
                        transport.send('games.command', { action: 'loadState' });
                      }}
                    >
                      <IconLoad size={22} />
                      <span>Carregar Estado</span>
                    </button>
                    <button
                      className={`companion-btn pressable ${state.activeGame.paused ? 'active' : ''}`}
                      onClick={() => {
                        transport.haptic('light');
                        transport.send('games.command', { action: 'pause' });
                      }}
                    >
                      <IconPause size={22} />
                      <span>{state.activeGame.paused ? 'Continuar' : 'Pausar'}</span>
                    </button>
                    <button
                      className={`companion-btn pressable ${state.activeGame.fastForward ? 'active' : ''}`}
                      onClick={() => {
                        transport.haptic('light');
                        transport.send('games.command', { action: 'fastForward' });
                      }}
                    >
                      <IconFastForward size={22} />
                      <span>Avanço Rápido</span>
                    </button>
                    <button
                      className="companion-btn pressable"
                      onClick={() => {
                        transport.haptic('light');
                        transport.send('games.command', { action: 'diskSwap' });
                      }}
                    >
                      <IconGamepad size={22} />
                      <span>Trocar Disco</span>
                    </button>
                    <button
                      className="companion-btn pressable"
                      onClick={() => {
                        transport.haptic('medium');
                        transport.send('games.command', { action: 'reset' });
                      }}
                    >
                      <IconLoad size={22} />
                      <span>Reiniciar</span>
                    </button>
                    <button
                      className="companion-btn exit pressable"
                      onClick={() => {
                        transport.haptic('heavy');
                        transport.send('games.command', { action: 'quit' });
                      }}
                    >
                      <IconPower size={19} />
                      <span>Sair do Jogo (Voltar ao Menu)</span>
                    </button>
                  </div>
                </>
              ) : (
                <>
                  <div className="section-heading">
                    <span>Arcade</span>
                    <span className="section-sub">
                      {library.retroArchFound ? `RetroArch OK · ${filteredGames.length}` : 'RetroArch pendente'}
                    </span>
                  </div>

                  <div className="search-bar apple-glass" style={{ padding: '4px 12px' }}>
                    <IconSearch size={17} />
                    <input
                      type="text"
                      value={gameQuery}
                      onChange={(e) => {
                        setGameQuery(e.target.value);
                        setVisibleGamesCount(24);
                      }}
                      placeholder={`Buscar entre ${library.games.length} jogos...`}
                    />
                    {gameQuery && (
                      <button
                        className="pill-btn subtle"
                        onClick={() => setGameQuery('')}
                      >
                        ✕
                      </button>
                    )}
                  </div>

                  <div className="chip-row scroll-x">
                    <button
                      className={`chip pressable ${selectedConsole === 'all' ? 'active' : ''}`}
                      onClick={() => {
                        setSelectedConsole('all');
                        setVisibleGamesCount(24);
                      }}
                    >
                      Todos ({library.games.length})
                    </button>
                    {library.consoles.map((c) => (
                      <button
                        key={c.id}
                        className={`chip pressable ${selectedConsole === c.id ? 'active' : ''}`}
                        onClick={() => {
                          setSelectedConsole(c.id);
                          setVisibleGamesCount(24);
                        }}
                      >
                        {c.shortName} ({c.count})
                      </button>
                    ))}
                  </div>

                  <div className="remote-games-grid scroll-y">
                    {filteredGames.slice(0, visibleGamesCount).map((game) => {
                      void thumbTick;
                      const cover = transport.getCachedThumb(game.thumbKey);
                      return (
                        <button
                          key={game.id}
                          className="remote-game-card pressable"
                          onClick={() => {
                            transport.haptic('medium');
                            transport.send('games.launch', { gameId: game.id });
                          }}
                        >
                          <div className="remote-game-art">
                            {cover ? <img src={cover} alt={game.title} /> : <IconGamepad size={34} />}
                            <span className="remote-game-tag">{game.consoleName}</span>
                          </div>
                          <div className="remote-game-name">{game.title}</div>
                        </button>
                      );
                    })}
                    {visibleGamesCount < filteredGames.length && (
                      <button
                        className="pill-btn subtle pressable"
                        style={{ gridColumn: 'span 2', height: 46, fontSize: 14 }}
                        onClick={() => {
                          transport.haptic('light');
                          setVisibleGamesCount((c) => c + 24);
                        }}
                      >
                        Mostrar mais jogos ({filteredGames.length - visibleGamesCount} restantes)
                      </button>
                    )}
                  </div>
                </>
              )}
            </>
          )}

          {/* ================= TAB 5: CARRO / SISTEMA ================= */}
          {tab === 'car' && (
            <>
              <div className="section-heading">
                <span>Sistema do Carro</span>
                <span className="section-sub" onClick={handleKioskVersionTap}>
                  v{state.system.hostVersion}
                </span>
              </div>

              {/* Tela & Dimmer Noturno */}
              <div className="settings-group apple-glass">
                <span className="settings-group-title">Tela 14" & Aparência</span>

                <div className="cc-slider-row">
                  <div className="cc-slider-icon"><IconSun size={17} /></div>
                  <div className="cc-slider-track">
                    <div className="cc-slider-fill" style={{ width: `${state.system.brightness}%` }} />
                    <input
                      className="cc-slider-input"
                      type="range"
                      min={10}
                      max={100}
                      value={state.system.brightness}
                      onChange={(e) =>
                        transport.send('system.command', {
                          action: 'setBrightness',
                          value: Number(e.target.value),
                        })
                      }
                    />
                  </div>
                  <span className="cc-slider-val tabular">{state.system.brightness}%</span>
                </div>

                <div className="cc-slider-row">
                  <div className="cc-slider-icon"><IconMoon size={17} /></div>
                  <div className="cc-slider-track">
                    <div className="cc-slider-fill" style={{ width: `${state.system.nightDimmer}%` }} />
                    <input
                      className="cc-slider-input"
                      type="range"
                      min={0}
                      max={75}
                      value={state.system.nightDimmer}
                      onChange={(e) =>
                        transport.send('system.command', {
                          action: 'setNightDimmer',
                          value: Number(e.target.value),
                        })
                      }
                    />
                  </div>
                  <span className="cc-slider-val tabular">{state.system.nightDimmer}%</span>
                </div>

                <div className="segmented">
                  <button
                    className={state.system.theme === 'dark' ? 'active' : ''}
                    onClick={() => transport.send('system.command', { action: 'setTheme', value: 'dark' })}
                  >
                    Modo Escuro
                  </button>
                  <button
                    className={state.system.theme === 'light' ? 'active' : ''}
                    onClick={() => transport.send('system.command', { action: 'setTheme', value: 'light' })}
                  >
                    Modo Claro
                  </button>
                </div>
              </div>

              {/* Conexão & Áudio Bluetooth */}
              <div className="settings-group apple-glass">
                <span className="settings-group-title">Bluetooth & Conexão</span>
                <button className="settings-row-btn pressable" onClick={openConnSheet}>
                  <span style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                    <IconBluetooth size={18} />
                    <span>{conn.connected ? `${conn.peerName} (${conn.transport.toUpperCase()})` : 'Selecionar PC Bluetooth'}</span>
                  </span>
                  <span className="section-sub">Trocar</span>
                </button>
                <button
                  className="settings-row-btn pressable"
                  onClick={() => {
                    transport.haptic('medium');
                    transport.send('system.command', { action: 'btAudioReconnect' });
                  }}
                >
                  <span>Áudio BT: {state.system.btAudioName || 'Som do Carro'}</span>
                  <span style={{ color: 'var(--apple-blue)', fontSize: 13 }}>Reconectar</span>
                </button>
              </div>

              {/* Login Rápido nas Contas */}
              <div className="settings-group apple-glass">
                <span className="settings-group-title">Contas de Streaming (Login no PC)</span>
                <div className="login-grid">
                  {[
                    { id: 'youtube', label: 'Google / YT' },
                    { id: 'netflix', label: 'Netflix' },
                    { id: 'prime', label: 'Prime Video' },
                    { id: 'disney', label: 'Disney+' },
                  ].map((svc) => (
                    <button
                      key={svc.id}
                      className="settings-row-btn pressable"
                      onClick={() => {
                        transport.haptic('light');
                        transport.send('system.command', { action: 'openLogin', value: svc.id });
                        setShowKeyboard(true);
                      }}
                    >
                      <span>{svc.label}</span>
                      <IconKeyboard size={16} />
                    </button>
                  ))}
                </div>
              </div>

              {/* Atualização de Software (OTA via GitHub + Bluetooth Push) */}
              <div className="settings-group apple-glass">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                  <span className="settings-group-title">Atualização de Software (OTA)</span>
                  <span
                    className="pill-btn subtle tabular"
                    style={{
                      fontSize: 11,
                      padding: '4px 9px',
                      background: state.ota?.updateAvailable ? 'rgba(10,132,255,0.22)' : undefined,
                      color: state.ota?.updateAvailable ? 'var(--apple-blue)' : undefined,
                    }}
                  >
                    {state.ota?.updateAvailable
                      ? `v${state.ota.latestVersion} disponível`
                      : `Host v${state.ota?.currentHostVersion || state.system.hostVersion}`}
                  </span>
                </div>

                <div style={{ fontSize: 12.5, color: 'var(--label-secondary)', lineHeight: 1.35 }}>
                  {state.ota?.detail || 'GitHub Releases → CHUWI → MI 8 Lite via Bluetooth'}
                </div>

                {(state.ota?.status === 'downloading' ||
                  state.ota?.status === 'pushing_ui' ||
                  state.ota?.status === 'pushing_apk' ||
                  state.ota?.status === 'applying_host' ||
                  state.ota?.status === 'installing_remote') && (
                  <div>
                    <div
                      style={{
                        height: 7,
                        borderRadius: 99,
                        background: 'rgba(255,255,255,0.14)',
                        overflow: 'hidden',
                      }}
                    >
                      <div
                        style={{
                          width: `${Math.max(5, state.ota.progressPct || 0)}%`,
                          height: '100%',
                          background: 'var(--apple-blue)',
                          transition: 'width 200ms linear',
                        }}
                      />
                    </div>
                    <div className="section-sub tabular" style={{ marginTop: 4, textAlign: 'right' }}>
                      {state.ota.progressPct}%
                    </div>
                  </div>
                )}

                {state.ota?.releaseNotes && state.ota.updateAvailable && (
                  <div
                    style={{
                      fontSize: 12.5,
                      padding: '8px 10px',
                      borderRadius: 12,
                      background: 'var(--glass-bg-subtle)',
                      color: 'var(--label-primary)',
                    }}
                  >
                    {state.ota.releaseNotes}
                  </div>
                )}

                {editingRepo ? (
                  <div className="search-bar apple-glass" style={{ padding: '4px 8px 4px 12px' }}>
                    <input
                      type="text"
                      value={repoInput}
                      onChange={(e) => setRepoInput(e.target.value)}
                      placeholder="seu-usuario/cardroid"
                    />
                    <button
                      className="search-go-btn pressable"
                      style={{ background: 'var(--apple-blue)' }}
                      onClick={() => {
                        transport.haptic('medium');
                        transport.send('ota.setRepo', { repo: repoInput.trim() });
                        setEditingRepo(false);
                      }}
                    >
                      Salvar
                    </button>
                  </div>
                ) : (
                  <button
                    className="settings-row-btn pressable"
                    onClick={() => {
                      setRepoInput(state.ota?.githubRepo || '');
                      setEditingRepo(true);
                    }}
                  >
                    <span style={{ fontSize: 13 }}>
                      GitHub: {state.ota?.githubRepo || 'Não configurado'}
                    </span>
                    <span style={{ color: 'var(--apple-blue)', fontSize: 12.5 }}>Editar</span>
                  </button>
                )}

                <div style={{ display: 'flex', gap: 8 }}>
                  <button
                    className="pill-btn subtle pressable"
                    style={{ flex: 1, height: 42 }}
                    onClick={() => {
                      transport.haptic('light');
                      transport.send('ota.check', {});
                    }}
                  >
                    Buscar Atualização
                  </button>
                  {state.ota?.updateAvailable && (
                    <button
                      className="pill-btn primary pressable"
                      style={{ flex: 1.25, height: 42, background: 'var(--apple-blue)' }}
                      onClick={() => {
                        transport.haptic('heavy');
                        transport.send('ota.install', {});
                      }}
                    >
                      Atualizar Agora
                    </button>
                  )}
                </div>

                <div style={{ fontSize: 11.5, color: 'var(--label-tertiary)' }}>
                  Celular: UI v{state.ota?.currentRemoteUiVersion || '1.0.0'} · APK #{state.ota?.currentRemoteApkCode || 1}{' '}
                  {state.ota?.remoteDeviceOwner ? '· Kiosk OTA Silencioso OK' : ''}
                </div>
              </div>

              {/* Energia do PC */}
              <div className="settings-group apple-glass">
                <span className="settings-group-title">Energia do CHUWI</span>
                <div className="power-grid">
                  <button
                    className="settings-row-btn pressable"
                    style={
                      powerConfirm === 'sleep'
                        ? { background: 'var(--apple-orange)', color: '#000', borderColor: 'transparent' }
                        : undefined
                    }
                    onClick={() => {
                      if (powerConfirm === 'sleep') {
                        transport.haptic('heavy');
                        transport.send('system.command', { action: 'sleep' });
                        setPowerConfirm(null);
                      } else {
                        setPowerConfirm('sleep');
                        window.setTimeout(() => setPowerConfirm(null), 4000);
                      }
                    }}
                  >
                    <span>{powerConfirm === 'sleep' ? 'Confirmar?' : 'Suspender'}</span>
                    <IconMoon size={16} />
                  </button>

                  <button
                    className="settings-row-btn pressable"
                    style={
                      powerConfirm === 'shutdown'
                        ? { background: 'var(--apple-red)', color: '#fff', borderColor: 'transparent' }
                        : undefined
                    }
                    onClick={() => {
                      if (powerConfirm === 'shutdown') {
                        transport.haptic('heavy');
                        transport.send('system.command', { action: 'shutdown' });
                        setPowerConfirm(null);
                      } else {
                        setPowerConfirm('shutdown');
                        window.setTimeout(() => setPowerConfirm(null), 4000);
                      }
                    }}
                  >
                    <span>{powerConfirm === 'shutdown' ? 'Confirmar?' : 'Desligar'}</span>
                    <IconPower size={16} />
                  </button>
                </div>
              </div>
            </>
          )}
        </main>

        {/* FLOATING APPLE MUSIC MINI-PLAYER */}
        {state.nowPlaying.title && tab !== 'music' && (
          <div
            className="mini-player apple-glass-strong pressable"
            onClick={() => {
              setMusicSubTab('queue');
              setTab('music');
            }}
          >
            <div className="mini-art">
              {currentArt ? <img src={currentArt} alt="" /> : <IconMusic size={18} />}
            </div>
            <div className="media-info">
              <div className="media-title" style={{ WebkitLineClamp: 1, fontSize: 13.5 }}>
                {state.nowPlaying.title}
              </div>
              <div className="media-sub">{state.nowPlaying.artist || 'Tocando no PC'}</div>
            </div>
            <button
              className="np-ghost pressable"
              style={{ width: 38, height: 38 }}
              onClick={(e) => {
                e.stopPropagation();
                transport.haptic('medium');
                transport.send('media.command', { action: 'playPause' });
              }}
            >
              {state.nowPlaying.isPlaying ? <IconPause size={17} /> : <IconPlay size={17} />}
            </button>
            <button
              className="np-ghost pressable"
              style={{ width: 38, height: 38 }}
              onClick={(e) => {
                e.stopPropagation();
                transport.haptic('light');
                transport.send('media.command', { action: 'next' });
              }}
            >
              <IconNext size={17} />
            </button>
          </div>
        )}

        {/* BOTTOM APPLE TRANSLUCENT TAB BAR */}
        <nav className="tab-bar apple-glass-strong">
          {[
            { id: 'home', label: 'Início', icon: <IconHome size={20} /> },
            { id: 'music', label: 'Música', icon: <IconMusic size={20} /> },
            { id: 'remote', label: 'Controle', icon: <IconRemote size={20} /> },
            { id: 'games', label: 'Jogos', icon: <IconGamepad size={20} /> },
            { id: 'car', label: 'Carro', icon: <IconCar size={20} /> },
          ].map((t) => (
            <button
              key={t.id}
              className={`tab-item pressable ${tab === t.id ? 'active' : ''}`}
              onClick={() => {
                transport.haptic('selection');
                setTab(t.id as TabId);
              }}
            >
              {t.icon}
              <span>{t.label}</span>
            </button>
          ))}
        </nav>
      </div>

      {/* APPLE SPOTLIGHT REMOTE KEYBOARD SHEET (Anchored at TOP so Android keyboard NEVER covers it!) */}
      {showKeyboard && (
        <div
          className="sheet-backdrop top-sheet"
          onClick={() => {
            lastLiveKbRef.current = '';
            setKbText('');
            setShowKeyboard(false);
          }}
        >
          <div className="sheet-panel spotlight apple-glass-strong" onClick={(e) => e.stopPropagation()}>
            <div className="section-heading" style={{ fontSize: 16.5 }}>
              <span>Teclado Remoto</span>
              <div style={{ display: 'flex', gap: 6 }}>
                <button
                  className={`pill-btn pressable ${kbLiveMode ? 'primary' : 'subtle'}`}
                  style={kbLiveMode ? { background: 'var(--apple-green)', color: '#000' } : undefined}
                  onClick={() => {
                    transport.haptic('selection');
                    lastLiveKbRef.current = '';
                    setKbText('');
                    setKbLiveMode((v) => !v);
                  }}
                >
                  {kbLiveMode ? 'Ao Vivo: ON' : 'Modo Bloco'}
                </button>
                <button
                  className="pill-btn subtle pressable"
                  onClick={() => {
                    lastLiveKbRef.current = '';
                    setKbText('');
                    setShowKeyboard(false);
                  }}
                >
                  Fechar
                </button>
              </div>
            </div>

            <div className="search-bar apple-glass">
              <input
                autoFocus
                type="text"
                autoComplete="off"
                autoCorrect="off"
                spellCheck={false}
                value={kbText}
                onChange={(e) => handleKbInputChange(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    e.preventDefault();
                    sendKeyboardText(true);
                  } else if (e.key === 'Backspace' && kbLiveMode && kbText.length === 0) {
                    sendKey('backspace');
                  }
                }}
                placeholder={
                  kbLiveMode
                    ? 'Digite aqui — aparece na hora no PC...'
                    : 'Digite o texto completo e toque em Enviar...'
                }
              />
            </div>

            {/* Quick Numpad for Netflix / Prime / Disney+ login codes & PINs */}
            <div className="numpad-grid">
              {['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'].map((d) => (
                <button key={d} className="numpad-key pressable" onClick={() => tapQuickDigit(d)}>
                  {d}
                </button>
              ))}
              <button className="numpad-key danger pressable" onClick={() => sendKey('backspace')}>
                ⌫
              </button>
              <button className="numpad-key accent pressable" onClick={() => sendKey('enter')}>
                ↵
              </button>
            </div>

            <div style={{ display: 'flex', gap: 7 }}>
              <button
                className="pill-btn subtle pressable"
                style={{ flex: 1, height: 38 }}
                onClick={() => sendKey('tab')}
              >
                Tab
              </button>
              <button
                className="pill-btn subtle pressable"
                style={{ flex: 1, height: 38 }}
                onClick={() => sendKey('space')}
              >
                Espaço
              </button>
              {!kbLiveMode && (
                <button
                  className="pill-btn primary pressable"
                  style={{ flex: 1.3, height: 38 }}
                  onClick={() => sendKeyboardText(false)}
                >
                  Enviar
                </button>
              )}
              <button
                className="pill-btn primary pressable"
                style={{ flex: 1.4, height: 38, background: 'var(--apple-blue)' }}
                onClick={() => sendKeyboardText(true)}
              >
                Confirmar (Enter)
              </button>
            </div>
          </div>
        </div>
      )}

      {/* BLUETOOTH / USB CONNECTION PICKER SHEET */}
      {showConnSheet && (
        <div className="sheet-backdrop" onClick={() => setShowConnSheet(false)}>
          <div className="sheet-panel apple-glass-strong scroll-y" onClick={(e) => e.stopPropagation()}>
            <div className="sheet-handle" />
            <div className="section-heading" style={{ fontSize: 18 }}>
              <span>Conectar ao Cardroid Host</span>
              <button className="pill-btn subtle" onClick={() => setShowConnSheet(false)}>
                Fechar
              </button>
            </div>

            <span className="settings-group-title">Bluetooth Pareados (Padrão no Carro)</span>
            {btDevices.length === 0 ? (
              <div style={{ fontSize: 13.5, color: 'var(--label-secondary)', padding: '8px 2px' }}>
                {transport.isNativeAndroid()
                  ? 'Nenhum PC pareado encontrado. Pareie o CHUWI nas configurações de Bluetooth do Android.'
                  : 'Modo navegador — use Bluetooth no APK nativo do MI 8 Lite.'}
              </div>
            ) : (
              btDevices.map((d) => (
                <button
                  key={d.address}
                  className="settings-row-btn pressable"
                  onClick={() => {
                    transport.haptic('medium');
                    transport.connectBluetooth(d.address);
                    setShowConnSheet(false);
                  }}
                >
                  <span>{d.name || d.address}</span>
                  <span style={{ color: 'var(--apple-blue)', fontSize: 13 }}>
                    {d.connected ? 'Conectado' : 'Conectar BT'}
                  </span>
                </button>
              ))
            )}

            <span className="settings-group-title" style={{ marginTop: 6 }}>
              Modo Teste USB / Local (adb reverse)
            </span>
            <div className="search-bar apple-glass">
              <input
                type="text"
                value={usbUrl}
                onChange={(e) => setUsbUrl(e.target.value)}
                placeholder="ws://127.0.0.1:48291/ws"
              />
              <button
                className="search-go-btn pressable"
                style={{ background: 'var(--apple-green)' }}
                onClick={() => {
                  transport.haptic('medium');
                  transport.connectUsbDev(usbUrl);
                  setShowConnSheet(false);
                }}
              >
                Conectar
              </button>
            </div>
          </div>
        </div>
      )}
    </>
  );
};
