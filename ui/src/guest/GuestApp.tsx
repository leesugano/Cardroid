import React, { useEffect, useMemo, useRef, useState } from 'react';
import { ProtocolMessage, QueueItem, SearchResultItem } from '../protocol/types';
import { IconMusic, IconPlay, IconPlus, IconSearch, IconTrash } from '../design-system/Icons';
import { clearDeviceCookie, guestClient, saveDeviceCookie } from './guestClient';

type Channel = 'ytmusic' | 'youtube';

/** The slice of the car state the relay forwards to passengers (see GuestStateView on the host). */
interface GuestState {
  mode: string;
  activeChannel: Channel;
  nowPlaying: {
    title: string;
    artist: string;
    source: string;
    videoId: string;
    durationSec: number;
    positionSec: number;
    isPlaying: boolean;
  };
  musicQueue: QueueItem[];
  musicQueueIndex: number;
  musicQueueEnded: boolean;
  musicSuggestions: SearchResultItem[];
  videoQueue: QueueItem[];
  videoQueueIndex: number;
  videoQueueEnded: boolean;
  videoSuggestions: SearchResultItem[];
  theme: 'dark' | 'light';
}

const MUSIC_CHIPS = ['Karaokê', 'Sertanejo', 'MPB', 'Pagode', 'Rock Clássico', 'Gospel', 'Lo-Fi Roadtrip', 'Eletrônica'];
const VIDEO_CHIPS = ['Clipes Oficiais', 'Podcasts', 'Comédia', 'Shows ao Vivo', 'Games', 'Documentários'];

const PAIRED_FLAG = 'cardroid.guest.paired';
const NAME_KEY = 'cardroid.guest.name';
const PENDING_CODE_KEY = 'cardroid.guest.pendingCode';
const PENDING_OWNER_KEY = 'cardroid.guest.pendingOwner'; // the car's one-time "set up the owner's phone" QR

const NOTICE_TEXT: Record<string, string> = {
  added: 'Adicionada à fila do carro!',
  already_queued: 'Essa já está na fila',
  guest_limit: 'Você já tem 15 na fila — espere algumas tocarem',
  queue_full: 'A fila está cheia agora',
};

function readPairingCodeFromUrl(): string | null {
  const params = new URLSearchParams(location.hash.slice(1));
  const ownerCode = (params.get('o') || '').trim().toUpperCase();
  const code = ownerCode || (params.get('p') || '').trim().toUpperCase();
  if (location.hash) history.replaceState(null, '', location.pathname); // keep the code out of history/bookmarks
  if (/^[A-Z0-9]{6,16}$/.test(code)) {
    sessionStorage.setItem(PENDING_CODE_KEY, code);
    if (ownerCode) sessionStorage.setItem(PENDING_OWNER_KEY, '1');
    else sessionStorage.removeItem(PENDING_OWNER_KEY);
    return code;
  }
  return sessionStorage.getItem(PENDING_CODE_KEY);
}

function storageGet(key: string) {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function storageSet(key: string, value: string | null) {
  try {
    if (value === null) localStorage.removeItem(key);
    else localStorage.setItem(key, value);
  } catch {
    /* private mode */
  }
}

function thumbFor(it: { thumbUrl?: string; videoId: string }) {
  return it.thumbUrl || (it.videoId ? `https://i.ytimg.com/vi/${it.videoId}/mqdefault.jpg` : '');
}

function fmtTime(sec: number): string {
  if (!sec || sec < 0 || !isFinite(sec)) return '0:00';
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${s < 10 ? '0' : ''}${s}`;
}

const Thumb: React.FC<{ src: string; video?: boolean }> = ({ src, video }) => {
  const [failed, setFailed] = useState(false);
  if (!src || failed) return video ? <IconPlay size={18} /> : <IconMusic size={20} />;
  return <img src={src} alt="" loading="lazy" onError={() => setFailed(true)} />;
};

export const GuestApp: React.FC = () => {
  const [pendingCode, setPendingCode] = useState<string | null>(() => readPairingCodeFromUrl());
  const ownerSetup = Boolean(pendingCode) && sessionStorage.getItem(PENDING_OWNER_KEY) === '1';
  const [nameInput, setNameInput] = useState(() => storageGet(NAME_KEY) || '');
  const [nameConfirmed, setNameConfirmed] = useState(false);
  const pairSentRef = useRef(false);

  const [socketOpen, setSocketOpen] = useState(false);
  const [hostOnline, setHostOnline] = useState<boolean | null>(null);
  const [checkDone, setCheckDone] = useState(false);
  const [admitted, setAdmitted] = useState<{ deviceId: string; name: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const wasPaired = storageGet(PAIRED_FLAG) === '1';

  const [state, setState] = useState<GuestState | null>(null);
  const [receivedAt, setReceivedAt] = useState(Date.now());
  const [now, setNow] = useState(Date.now());

  const [channel, setChannel] = useState<Channel>('ytmusic');
  const [view, setView] = useState<'search' | 'queue'>('search');
  const [query, setQuery] = useState<Record<Channel, string>>({ ytmusic: '', youtube: '' });
  const [results, setResults] = useState<Record<Channel, SearchResultItem[]>>({ ytmusic: [], youtube: [] });
  const [searching, setSearching] = useState<Record<Channel, boolean>>({ ytmusic: false, youtube: false });
  const lastReq = useRef<Record<Channel, string>>({ ytmusic: '', youtube: '' });
  const [justAdded, setJustAdded] = useState<Record<string, boolean>>({});
  const [toast, setToast] = useState<string | null>(null);
  const [leaveConfirm, setLeaveConfirm] = useState(false);

  const flash = (text: string) => {
    setToast(text);
    window.setTimeout(() => setToast((cur) => (cur === text ? null : cur)), 2200);
  };

  const forgetPendingCode = () => {
    sessionStorage.removeItem(PENDING_CODE_KEY);
    sessionStorage.removeItem(PENDING_OWNER_KEY);
    setPendingCode(null);
    setNameConfirmed(false);
    pairSentRef.current = false;
  };

  // ---------------------------------------------------------------- connection & messages
  useEffect(() => {
    const offOpen = guestClient.onOpenChange((open) => {
      setSocketOpen(open);
      if (!open) {
        setHostOnline(null);
        pairSentRef.current = false;
      }
    });

    const offMsg = guestClient.onMessage((msg: ProtocolMessage) => {
      const p = msg.payload || {};
      switch (msg.type) {
        case 'relay.status':
          setHostOnline(Boolean(p.hostOnline));
          break;

        case 'guest.welcome':
          if (p.role === 'owner') {
            // The owner's phone gets the full remote control instead of this song page
            storageSet(PAIRED_FLAG, '1');
            forgetPendingCode();
            location.replace('/controle');
            break;
          }
          setAdmitted({ deviceId: String(p.deviceId || ''), name: String(p.name || '') });
          storageSet(PAIRED_FLAG, '1');
          setProblem(null);
          setCheckDone(true);
          forgetPendingCode();
          break;

        case 'guest.paired':
          storageSet(PAIRED_FLAG, '1');
          forgetPendingCode();
          // Hand the device key to the relay as an HttpOnly cookie, then reconnect so it is used from now on
          saveDeviceCookie(String(p.token || '')).then((ok) => {
            if (ok) guestClient.reconnectNow();
          });
          break;

        case 'guest.error': {
          const code = String(p.code || '');
          setCheckDone(true);
          if (code === 'revoked' || code === 'left') {
            void clearDeviceCookie();
            storageSet(PAIRED_FLAG, null);
            setAdmitted(null);
            setState(null);
            setProblem(
              code === 'left'
                ? 'Você saiu deste carro. Para voltar, escaneie o QR code na tela do carro.'
                : 'Este celular foi removido do carro. Escaneie o QR code de novo para entrar.'
            );
          } else if (code === 'disabled') {
            setAdmitted(null);
            setState(null);
            setProblem('O motorista desligou o acesso pelo celular por enquanto.');
          } else if (code === 'bad_code') {
            forgetPendingCode();
            setProblem('Esse QR code não vale mais. Peça para mostrarem o QR code novo no carro.');
          } else if (code === 'too_many_attempts') {
            setNameConfirmed(false);
            pairSentRef.current = false;
            setProblem('Muitas tentativas seguidas. Espere alguns minutos e tente de novo.');
          } else if (code === 'unauthorized') {
            setAdmitted(null);
          }
          break;
        }

        case 'state.snapshot':
          setState(p as GuestState);
          setReceivedAt(Date.now());
          break;

        case 'search.results': {
          const src: Channel = p.source === 'youtube' ? 'youtube' : 'ytmusic';
          if (p.requestId && p.requestId !== lastReq.current[src]) break; // an older search
          setSearching((s) => ({ ...s, [src]: false }));
          if (p.error === 'slow_down') {
            flash('Calma! Uma busca de cada vez');
            break;
          }
          setResults((r) => ({ ...r, [src]: (p.items || []) as SearchResultItem[] }));
          break;
        }

        case 'guest.notice': {
          const text = NOTICE_TEXT[String(p.code || '')];
          if (text) flash(text);
          break;
        }
      }
    });

    guestClient.start();
    return () => {
      offOpen();
      offMsg();
    };
  }, []);

  // Give the car a moment to recognise this phone before showing the "scan the QR code" screen
  useEffect(() => {
    if (!socketOpen || !hostOnline) return;
    setCheckDone(false);
    const t = window.setTimeout(() => setCheckDone(true), 3500);
    return () => window.clearTimeout(t);
  }, [socketOpen, hostOnline]);

  // Pair as soon as name + code + a live car are all there
  useEffect(() => {
    if (admitted || !pendingCode || !nameConfirmed || !socketOpen || !hostOnline || pairSentRef.current) return;
    pairSentRef.current = guestClient.send('guest.pair', { code: pendingCode, name: nameInput.trim() });
  }, [admitted, pendingCode, nameConfirmed, socketOpen, hostOnline, nameInput]);

  useEffect(() => {
    document.documentElement.setAttribute('data-theme', state?.theme || 'dark');
  }, [state?.theme]);

  useEffect(() => {
    if (!state?.nowPlaying.isPlaying) return;
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [state?.nowPlaying.isPlaying]);

  // ---------------------------------------------------------------- actions
  const runSearch = (q?: string) => {
    const text = (q ?? query[channel]).trim();
    if (!text) return;
    const requestId = `${Date.now()}`;
    lastReq.current[channel] = requestId;
    setQuery((s) => ({ ...s, [channel]: text }));
    setSearching((s) => ({ ...s, [channel]: true }));
    if (!guestClient.send('youtube.search', { requestId, source: channel, query: text })) {
      setSearching((s) => ({ ...s, [channel]: false }));
      flash('Sem conexão com o carro agora');
    }
  };

  const addToQueue = (item: SearchResultItem) => {
    const ok = guestClient.send('queue.add', {
      channel,
      item: {
        videoId: item.videoId,
        title: item.title,
        artist: item.artist,
        duration: item.duration,
        source: channel,
        thumbUrl: item.thumbUrl || '',
      },
    });
    if (!ok) {
      flash('Sem conexão com o carro agora');
      return;
    }
    const k = `${channel}_${item.videoId}`;
    setJustAdded((s) => ({ ...s, [k]: true }));
    window.setTimeout(() => setJustAdded((s) => ({ ...s, [k]: false })), 1800);
    if (navigator.vibrate) navigator.vibrate(8);
  };

  const removeOwn = (item: QueueItem) => {
    guestClient.send('queue.remove', { channel, id: item.id });
  };

  // ---------------------------------------------------------------- derived
  const isVideo = channel === 'youtube';
  const queue = (isVideo ? state?.videoQueue : state?.musicQueue) || [];
  const queueIdx = (isVideo ? state?.videoQueueIndex : state?.musicQueueIndex) ?? -1;
  const queueEnded = Boolean(isVideo ? state?.videoQueueEnded : state?.musicQueueEnded);
  const suggestions = (isVideo ? state?.videoSuggestions : state?.musicSuggestions) || [];
  const myPending = useMemo(
    () => queue.filter((q, i) => q.addedById === admitted?.deviceId && i > queueIdx).length,
    [queue, queueIdx, admitted?.deviceId]
  );

  const np = state?.nowPlaying;
  const live = socketOpen && hostOnline === true;
  const position = np
    ? Math.min(np.durationSec || 0, np.positionSec + (np.isPlaying && live ? Math.max(0, now - receivedAt) / 1000 : 0))
    : 0;
  const progressPct = np && np.durationSec > 0 ? Math.min(100, (position / np.durationSec) * 100) : 0;

  // ---------------------------------------------------------------- screens before admission
  if (!admitted) {
    let body: React.ReactNode;

    if (pendingCode && !nameConfirmed) {
      body = (
        <form
          className="guest-card apple-glass"
          onSubmit={(e) => {
            e.preventDefault();
            const n = nameInput.trim();
            if (!n) return;
            storageSet(NAME_KEY, n);
            setProblem(null);
            setNameConfirmed(true);
          }}
        >
          {ownerSetup ? (
            <>
              <h1 className="guest-title">Configurar o seu celular</h1>
              <p className="guest-text">
                Este celular vai virar o controle completo do Cardroid, pela internet. Faça isso só no{' '}
                <strong>seu</strong> celular — depois ele conecta sozinho em todas as viagens.
              </p>
            </>
          ) : (
            <>
              <h1 className="guest-title">Entrar no Cardroid</h1>
              <p className="guest-text">
                Escolha músicas e karaokês direto do seu celular. Você só precisa fazer isso uma vez neste
                aparelho.
              </p>
            </>
          )}
          <label className="guest-label" htmlFor="guest-name">
            Seu nome (aparece na fila)
          </label>
          <input
            id="guest-name"
            className="guest-input"
            value={nameInput}
            maxLength={24}
            autoComplete="nickname"
            placeholder="Ex.: Ana"
            onChange={(e) => setNameInput(e.target.value)}
          />
          {problem && <p className="guest-problem">{problem}</p>}
          <button type="submit" className="guest-primary pressable" disabled={!nameInput.trim()}>
            {ownerSetup ? 'Configurar' : 'Entrar'}
          </button>
        </form>
      );
    } else if (pendingCode && nameConfirmed) {
      body = (
        <div className="guest-card apple-glass">
          <div className="guest-spinner" />
          <h1 className="guest-title">Conectando ao carro…</h1>
          <p className="guest-text">
            {!socketOpen
              ? 'Procurando o servidor do Cardroid…'
              : hostOnline === false
                ? 'O carro está sem internet agora. Deixe esta página aberta: você entra sozinho assim que ele conectar.'
                : 'Quase lá…'}
          </p>
        </div>
      );
    } else if (!socketOpen || hostOnline === null || (hostOnline && !checkDone)) {
      body = (
        <div className="guest-card apple-glass">
          <div className="guest-spinner" />
          <h1 className="guest-title">Conectando…</h1>
        </div>
      );
    } else if (hostOnline === false) {
      body = (
        <div className="guest-card apple-glass">
          <h1 className="guest-title">O carro está offline</h1>
          <p className="guest-text">
            {wasPaired
              ? 'Este celular já está conectado. Quando o carro ligar a internet, a fila aparece aqui sozinha.'
              : 'Para entrar, escaneie o QR code na tela do carro quando ele estiver ligado.'}
          </p>
        </div>
      );
    } else {
      body = (
        <div className="guest-card apple-glass">
          <h1 className="guest-title">Escaneie o QR code</h1>
          <p className="guest-text">
            {problem ||
              'Aponte a câmera para o QR code na tela do carro (ou no celular do motorista). Depois disso este celular fica conectado.'}
          </p>
        </div>
      );
    }

    return (
      <div className="guest-root">
        <div className="ambient-backdrop">
          <div className="ambient-orb" style={{ width: 320, height: 320, top: -90, left: -70, background: '#ff2d55' }} />
          <div className="ambient-orb" style={{ width: 290, height: 290, bottom: -80, right: -80, background: '#0a84ff' }} />
        </div>
        <div className="guest-center">
          <div className="guest-brand">
            <span className="guest-logo">
              <IconMusic size={20} />
            </span>
            <span>Cardroid</span>
          </div>
          {body}
        </div>
      </div>
    );
  }

  // ---------------------------------------------------------------- main screen
  const offline = !socketOpen || hostOnline === false;

  return (
    <div className="guest-root">
      <div className="ambient-backdrop">
        {np?.videoId && <div className="ambient-art" style={{ backgroundImage: `url(${thumbFor(np)})` }} />}
        <div className="ambient-orb" style={{ width: 320, height: 320, top: -90, left: -70, background: isVideo ? '#ff3b30' : '#ff2d55' }} />
        <div className="ambient-orb" style={{ width: 290, height: 290, bottom: -80, right: -80, background: '#0a84ff' }} />
      </div>

      {toast && <div className="remote-toast apple-glass-strong">{toast}</div>}

      <div className="guest-shell">
        <header className="guest-header">
          <div className="guest-brand">
            <span className="guest-logo">
              <IconMusic size={18} />
            </span>
            <span>Cardroid</span>
          </div>
          <span className="guest-hello">
            <span className={`status-dot ${offline ? 'off' : 'usb'}`} />
            {admitted.name}
          </span>
        </header>

        {offline && (
          <div className="sugg-banner">
            <span>
              {!socketOpen
                ? 'Reconectando…'
                : 'O carro está sem internet. Assim que ele voltar, tudo atualiza sozinho.'}
            </span>
          </div>
        )}

        {/* Now playing in the car (read-only: the driver keeps the controls) */}
        <div className="np-card apple-glass">
          <div className="np-top">
            <div className="np-art">
              {np?.videoId ? <Thumb src={thumbFor(np)} video={np.source === 'youtube'} /> : <IconMusic size={26} />}
            </div>
            <div className="media-info">
              <div className="media-title" style={{ fontSize: 15.5 }}>
                {np?.title || 'Nada tocando agora'}
              </div>
              <div className="media-sub">
                {np?.title
                  ? `${np.isPlaying ? 'Tocando no carro' : 'Pausado'}${np.artist ? ` · ${np.artist}` : ''}`
                  : 'Adicione uma música para começar'}
              </div>
            </div>
          </div>
          {np?.title && (
            <div>
              <div className="guest-progress">
                <div style={{ width: `${progressPct}%` }} />
              </div>
              <div className="guest-times tabular">
                <span>{fmtTime(position)}</span>
                <span>{fmtTime(np.durationSec)}</span>
              </div>
            </div>
          )}
        </div>

        <div className="channel-switcher">
          <button
            className={`channel-pill pressable ${!isVideo ? 'active-music' : ''}`}
            onClick={() => setChannel('ytmusic')}
          >
            <IconMusic size={16} />
            <span>Músicas</span>
            <span className="channel-badge tabular">{(state?.musicQueue || []).length}</span>
          </button>
          <button
            className={`channel-pill pressable ${isVideo ? 'active-video' : ''}`}
            onClick={() => setChannel('youtube')}
          >
            <IconPlay size={14} />
            <span>Vídeos</span>
            <span className="channel-badge tabular">{(state?.videoQueue || []).length}</span>
          </button>
        </div>

        <div className="segmented">
          <button className={view === 'search' ? 'active' : ''} onClick={() => setView('search')}>
            Buscar
          </button>
          <button className={view === 'queue' ? 'active' : ''} onClick={() => setView('queue')}>
            Fila ({queue.length}){myPending > 0 ? ` · ${myPending} suas` : ''}
          </button>
        </div>

        {view === 'search' ? (
          <>
            <form
              className="search-bar apple-glass"
              onSubmit={(e) => {
                e.preventDefault();
                (document.activeElement as HTMLElement | null)?.blur();
                runSearch();
              }}
            >
              <IconSearch size={18} />
              <input
                type="search"
                enterKeyHint="search"
                value={query[channel]}
                onChange={(e) => setQuery((s) => ({ ...s, [channel]: e.target.value }))}
                placeholder={isVideo ? 'Buscar vídeo, clipe ou show…' : 'Buscar música, artista ou karaokê…'}
              />
              <button
                type="submit"
                className="search-go-btn pressable"
                style={{ background: isVideo ? '#ff3b30' : 'var(--apple-pink)' }}
              >
                Buscar
              </button>
            </form>

            <div className="chip-row scroll-x">
              {(isVideo ? VIDEO_CHIPS : MUSIC_CHIPS).map((c) => (
                <button key={c} className="chip pressable" onClick={() => runSearch(c)}>
                  {c}
                </button>
              ))}
            </div>

            <div className="guest-list">
              {searching[channel] && <div className="guest-empty">Buscando…</div>}
              {!searching[channel] && results[channel].length === 0 && (
                <div className="guest-empty">
                  {isVideo
                    ? 'Busque um vídeo e toque em + Fila para ele passar na tela do carro.'
                    : 'Busque uma música ou karaokê e toque em + Fila. Ela entra na fila do carro com o seu nome.'}
                </div>
              )}
              {!searching[channel] &&
                results[channel].map((item) => {
                  const k = `${channel}_${item.videoId}`;
                  const inQueue = queue.some((q, i) => q.videoId === item.videoId && i > queueIdx);
                  return (
                    <div key={item.videoId} className="media-row">
                      <div className="media-thumb">
                        <Thumb src={thumbFor(item)} video={isVideo} />
                      </div>
                      <div className="media-info">
                        <div className="media-title">{item.title}</div>
                        <div className="media-sub">
                          {item.artist} {item.duration ? `· ${item.duration}` : ''}
                        </div>
                      </div>
                      <button
                        className={`pill-btn pressable ${justAdded[k] || inQueue ? 'subtle' : 'primary'}`}
                        style={
                          justAdded[k] || inQueue
                            ? { background: 'var(--apple-green)', color: '#000' }
                            : isVideo
                              ? { background: '#ff3b30' }
                              : undefined
                        }
                        disabled={inQueue}
                        onClick={() => addToQueue(item)}
                      >
                        {justAdded[k] || inQueue ? '✓ Na fila' : <><IconPlus size={12} /> Fila</>}
                      </button>
                    </div>
                  );
                })}
            </div>
          </>
        ) : (
          <div className="guest-list">
            {queueEnded && <div className="sugg-banner"><span>A fila acabou — adicione a próxima!</span></div>}
            {queue.length === 0 && (
              <div className="guest-empty">A fila está vazia. Vá em Buscar e escolha a primeira!</div>
            )}
            {queue.map((q, idx) => {
              const isCur = idx === queueIdx && !queueEnded;
              const isMine = q.addedById === admitted.deviceId;
              const canRemove = isMine && idx > queueIdx;
              return (
                <div key={q.id} className={`media-row ${isCur ? 'playing' : ''}`} style={idx < queueIdx ? { opacity: 0.55 } : undefined}>
                  <div className="media-thumb">
                    <Thumb src={thumbFor(q)} video={isVideo} />
                  </div>
                  <div className="media-info">
                    <div className="media-title">{q.title}</div>
                    <div className="media-sub">
                      {isCur ? 'Tocando agora' : `#${idx + 1}`}
                      {q.artist ? ` · ${q.artist}` : ''}
                      {q.addedBy ? ` · ${isMine ? 'você' : q.addedBy}` : ''}
                    </div>
                  </div>
                  {canRemove && (
                    <button className="pill-btn danger pressable" aria-label="Remover da fila" onClick={() => removeOwn(q)}>
                      <IconTrash size={14} />
                    </button>
                  )}
                </div>
              );
            })}

            {suggestions.length > 0 && (
              <>
                <span className="settings-group-title" style={{ color: 'var(--apple-teal)', marginTop: 10 }}>
                  Sugestões
                </span>
                {suggestions.map((s) => {
                  const k = `${channel}_${s.videoId}`;
                  return (
                    <div key={s.videoId} className="media-row">
                      <div className="media-thumb">
                        <Thumb src={thumbFor(s)} video={isVideo} />
                      </div>
                      <div className="media-info">
                        <div className="media-title">{s.title}</div>
                        <div className="media-sub">{s.artist}</div>
                      </div>
                      <button
                        className="pill-btn subtle pressable"
                        style={justAdded[k] ? { background: 'var(--apple-green)', color: '#000' } : undefined}
                        onClick={() => addToQueue(s)}
                      >
                        {justAdded[k] ? '✓ Na fila' : <><IconPlus size={12} /> Fila</>}
                      </button>
                    </div>
                  );
                })}
              </>
            )}

            <button
              className="guest-leave pressable"
              onClick={() => {
                if (!leaveConfirm) {
                  setLeaveConfirm(true);
                  window.setTimeout(() => setLeaveConfirm(false), 4000);
                  return;
                }
                setLeaveConfirm(false);
                guestClient.send('guest.leave');
              }}
            >
              {leaveConfirm ? 'Toque de novo para sair deste carro' : 'Sair deste carro'}
            </button>
          </div>
        )}
      </div>
    </div>
  );
};
