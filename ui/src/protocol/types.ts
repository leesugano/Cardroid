export type AppMode =
  | 'home'
  | 'ytmusic'
  | 'youtube'
  | 'youtube_suggestions'
  | 'netflix'
  | 'prime'
  | 'disney'
  | 'games'
  | 'game_running'
  | 'settings';

export type MediaSource = 'ytmusic' | 'youtube' | 'netflix' | 'prime' | 'disney' | 'system' | '';

export interface QueueItem {
  id: string;
  videoId: string;
  title: string;
  artist: string;
  duration: string;
  source: 'ytmusic' | 'youtube';
  thumbKey: string;
  thumbUrl?: string;
  /** Passenger name when the item was added from a phone (cardroid.leesugano.space) */
  addedBy?: string;
  addedById?: string;
}

export interface NowPlayingState {
  title: string;
  artist: string;
  source: MediaSource;
  videoId: string;
  durationSec: number;
  positionSec: number;
  isPlaying: boolean;
  thumbKey: string;
  hasThumb: boolean;
  lyrics?: string;
}

export interface SystemState {
  volume: number;
  muted: boolean;
  brightness: number;
  nightDimmer: number;
  theme: 'dark' | 'light';
  pcName: string;
  wifiConnected: boolean;
  wifiSsid: string;
  btAudioName: string;
  btServerActive: boolean;
  btClientConnected: boolean;
  wsClientsCount: number;
  btGamepads: string[];
  batteryPct: number;
  acPowered: boolean;
  hostVersion: string;
}

export interface ActiveGameState {
  id: string;
  title: string;
  console: string;
  running: boolean;
  paused: boolean;
  fastForward: boolean;
  slot: number;
}

export interface StreamingState {
  service: string;
  url: string;
  canGoBack: boolean;
  isFullscreen: boolean;
  loginMode: boolean;
}

export interface ToastState {
  text: string;
  icon: string;
  ts: number;
}

export interface OtaState {
  githubRepo: string;
  status:
    | 'idle'
    | 'checking'
    | 'available'
    | 'downloading'
    | 'applying_host'
    | 'pushing_ui'
    | 'pushing_apk'
    | 'installing_remote'
    | 'up_to_date'
    | 'error';
  currentHostVersion: string;
  currentRemoteUiVersion: string;
  currentRemoteApkCode: number;
  latestVersion: string;
  latestUiVersion: string;
  latestApkCode: number;
  releaseNotes: string;
  progressPct: number;
  detail: string;
  updateAvailable: boolean;
  remoteUiNeedsUpdate: boolean;
  remoteApkNeedsUpdate: boolean;
  remoteDeviceOwner: boolean;
}

export interface CardroidState {
  mode: AppMode;
  activeChannel: 'ytmusic' | 'youtube';
  nowPlaying: NowPlayingState;
  queue: QueueItem[];
  queueIndex: number;
  musicQueue: QueueItem[];
  musicQueueIndex: number;
  musicQueueEnded: boolean;
  musicAutoplay: boolean;
  musicSuggestions: SearchResultItem[];
  videoQueue: QueueItem[];
  videoQueueIndex: number;
  videoQueueEnded: boolean;
  videoAutoplay: boolean;
  videoSuggestions: SearchResultItem[];
  system: SystemState;
  activeGame: ActiveGameState | null;
  streaming: StreamingState | null;
  toast: ToastState | null;
  ota: OtaState;
  /** Optional: older hosts don't send it */
  guests?: GuestAccessState;
}

export interface GuestDeviceInfo {
  id: string;
  name: string;
  createdUtc: number;
  lastSeenUtc: number;
  online: boolean;
  /** Owner phones are full remotes over the internet. */
  isOwner?: boolean;
}

export interface GuestAccessState {
  enabled: boolean;
  relayConfigured: boolean;
  relayConnected: boolean;
  publicUrl: string;
  pairingUrl: string;
  /** Only while no phone owns the car yet: the car screen shows it as the setup QR. */
  ownerSetupUrl?: string;
  onlineCount: number;
  devices: GuestDeviceInfo[];
}

export interface SearchResultItem {
  videoId: string;
  title: string;
  artist: string;
  duration: string;
  source: 'ytmusic' | 'youtube';
  thumbKey: string;
  thumbUrl?: string;
}

export interface ConsoleInfo {
  id: string;
  name: string;
  shortName: string;
  accent: string;
  count: number;
}

export interface GameEntry {
  id: string;
  title: string;
  console: string;
  consoleName: string;
  fileName: string;
  thumbKey: string;
  hasThumb: boolean;
  isDemo?: boolean;
}

export interface GamesLibrary {
  consoles: ConsoleInfo[];
  games: GameEntry[];
  retroArchFound: boolean;
  romsRoot: string;
}

export interface ProtocolMessage<T = any> {
  type: string;
  id?: string;
  payload?: T;
}

export interface PairedBluetoothDevice {
  name: string;
  address: string;
  connected: boolean;
}

export interface ConnectionStatus {
  connected: boolean;
  transport: 'bluetooth' | 'usb' | 'webview2' | 'internet' | 'disconnected';
  peerName: string;
  detail: string;
  kioskActive?: boolean;
}

export const INITIAL_STATE: CardroidState = {
  mode: 'home',
  activeChannel: 'ytmusic',
  nowPlaying: {
    title: '',
    artist: '',
    source: '',
    videoId: '',
    durationSec: 0,
    positionSec: 0,
    isPlaying: false,
    thumbKey: '',
    hasThumb: false,
  },
  queue: [],
  queueIndex: -1,
  musicQueue: [],
  musicQueueIndex: -1,
  musicQueueEnded: false,
  musicAutoplay: false,
  musicSuggestions: [],
  videoQueue: [],
  videoQueueIndex: -1,
  videoQueueEnded: false,
  videoAutoplay: false,
  videoSuggestions: [],
  system: {
    volume: 55,
    muted: false,
    brightness: 85,
    nightDimmer: 0,
    theme: 'dark',
    pcName: 'CHUWI CarPC',
    wifiConnected: true,
    wifiSsid: '',
    btAudioName: 'Som do Carro',
    btServerActive: false,
    btClientConnected: false,
    wsClientsCount: 0,
    btGamepads: [],
    batteryPct: 100,
    acPowered: true,
    hostVersion: '1.0.0',
  },
  activeGame: null,
  streaming: null,
  toast: null,
  ota: {
    githubRepo: '',
    status: 'idle',
    currentHostVersion: '1.0.0',
    currentRemoteUiVersion: '1.0.0',
    currentRemoteApkCode: 1,
    latestVersion: '',
    latestUiVersion: '',
    latestApkCode: 0,
    releaseNotes: '',
    progressPct: 0,
    detail: 'Configure seu repositório GitHub para atualizações OTA.',
    updateAvailable: false,
    remoteUiNeedsUpdate: false,
    remoteApkNeedsUpdate: false,
    remoteDeviceOwner: false,
  },
};
