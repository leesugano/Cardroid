import React from 'react';

interface IconProps {
  size?: number;
  className?: string;
  filled?: boolean;
}

const base = (size = 22) => ({
  width: size,
  height: size,
  viewBox: '0 0 24 24',
  fill: 'none',
  stroke: 'currentColor',
  strokeWidth: 1.9,
  strokeLinecap: 'round' as const,
  strokeLinejoin: 'round' as const,
});

export const IconHome: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M3 10.5L12 3l9 7.5" />
    <path d="M5.5 9.5V19a1.5 1.5 0 0 0 1.5 1.5h10A1.5 1.5 0 0 0 18.5 19V9.5" />
  </svg>
);

export const IconMusic: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M9 18V5l12-2v13" />
    <circle cx="6" cy="18" r="3" />
    <circle cx="18" cy="16" r="3" />
  </svg>
);

export const IconRemote: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <rect x="6" y="2.5" width="12" height="19" rx="4" />
    <circle cx="12" cy="9" r="3" />
    <line x1="9.5" y1="15.5" x2="11" y2="15.5" />
    <line x1="13" y1="15.5" x2="14.5" y2="15.5" />
    <line x1="10.5" y1="18.2" x2="13.5" y2="18.2" />
  </svg>
);

export const IconGamepad: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M6.5 8.5h11a4.5 4.5 0 0 1 4.4 5.4l-.8 3.6a2.5 2.5 0 0 1-4.3 1.1l-2-2.1H9.2l-2 2.1a2.5 2.5 0 0 1-4.3-1.1l-.8-3.6A4.5 4.5 0 0 1 6.5 8.5z" />
    <line x1="8" y1="11.5" x2="8" y2="14.5" />
    <line x1="6.5" y1="13" x2="9.5" y2="13" />
    <circle cx="15.5" cy="12" r="0.8" fill="currentColor" />
    <circle cx="17.5" cy="13.8" r="0.8" fill="currentColor" />
  </svg>
);

export const IconCar: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M5 13l1.6-4.5A2.5 2.5 0 0 1 9 6.8h6a2.5 2.5 0 0 1 2.4 1.7L19 13" />
    <rect x="3" y="13" width="18" height="5" rx="2" />
    <circle cx="7" cy="18.5" r="1.5" />
    <circle cx="17" cy="18.5" r="1.5" />
  </svg>
);

export const IconPlay: React.FC<IconProps> = ({ size = 22 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor">
    <path d="M7.5 4.8a1.4 1.4 0 0 1 2.1-1.2l11 6.6a1.4 1.4 0 0 1 0 2.4l-11 6.6a1.4 1.4 0 0 1-2.1-1.2V4.8z" />
  </svg>
);

export const IconPause: React.FC<IconProps> = ({ size = 22 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor">
    <rect x="6" y="4" width="4.5" height="16" rx="1.6" />
    <rect x="13.5" y="4" width="4.5" height="16" rx="1.6" />
  </svg>
);

export const IconNext: React.FC<IconProps> = ({ size = 22 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor">
    <path d="M5.2 5.6a1.1 1.1 0 0 1 1.7-.9l8.6 5.9a1.1 1.1 0 0 1 0 1.8l-8.6 5.9a1.1 1.1 0 0 1-1.7-.9V5.6z" />
    <rect x="16.8" y="5" width="2.4" height="14" rx="1.2" />
  </svg>
);

export const IconPrev: React.FC<IconProps> = ({ size = 22 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor">
    <path d="M18.8 5.6a1.1 1.1 0 0 0-1.7-.9l-8.6 5.9a1.1 1.1 0 0 0 0 1.8l8.6 5.9a1.1 1.1 0 0 0 1.7-.9V5.6z" />
    <rect x="4.8" y="5" width="2.4" height="14" rx="1.2" />
  </svg>
);

export const IconSearch: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <circle cx="11" cy="11" r="7" />
    <line x1="20" y1="20" x2="16.2" y2="16.2" />
  </svg>
);

export const IconQueue: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <line x1="4" y1="6" x2="20" y2="6" />
    <line x1="4" y1="12" x2="14" y2="12" />
    <line x1="4" y1="18" x2="14" y2="18" />
    <path d="M18 11v7M15 14.5h6" />
  </svg>
);

export const IconVolume: React.FC<IconProps & { muted?: boolean }> = ({ size, muted }) => (
  <svg {...base(size)}>
    <path d="M11 5L6 9H3v6h3l5 4V5z" />
    {muted ? (
      <>
        <line x1="16" y1="9" x2="22" y2="15" />
        <line x1="22" y1="9" x2="16" y2="15" />
      </>
    ) : (
      <>
        <path d="M15.5 8.5a5 5 0 0 1 0 7" />
        <path d="M18.8 5.8a9 9 0 0 1 0 12.4" />
      </>
    )}
  </svg>
);

export const IconBluetooth: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <polyline points="6.5 6.5 17.5 17.5 12 22 12 2 17.5 6.5 6.5 17.5" />
  </svg>
);

export const IconWifi: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M5 12.55a11 11 0 0 1 14.08 0" />
    <path d="M8.53 16.11a6 6 0 0 1 6.95 0" />
    <circle cx="12" cy="19.5" r="1" fill="currentColor" />
  </svg>
);

export const IconSun: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <circle cx="12" cy="12" r="4.2" />
    <path d="M12 2.5v2M12 19.5v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2.5 12h2M19.5 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
  </svg>
);

export const IconMoon: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M20.5 14.5A8.5 8.5 0 1 1 9.5 3.5a6.8 6.8 0 0 0 11 11z" />
  </svg>
);

export const IconKeyboard: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <rect x="2.5" y="5.5" width="19" height="13" rx="2.5" />
    <path d="M6.5 9.5h1M10 9.5h1M13.5 9.5h1M17 9.5h1M6.5 12.5h1M10 12.5h1M13.5 12.5h1M17 12.5h1M8 15.5h8" />
  </svg>
);

export const IconBack: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <polyline points="15 18 9 12 15 6" />
  </svg>
);

export const IconPlus: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <line x1="12" y1="5" x2="12" y2="19" />
    <line x1="5" y1="12" x2="19" y2="12" />
  </svg>
);

export const IconTrash: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <polyline points="3 6 5 6 21 6" />
    <path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6" />
    <path d="M10 11v6M14 11v6" />
  </svg>
);

export const IconSave: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z" />
    <polyline points="17 21 17 13 7 13 7 21" />
    <polyline points="7 3 7 8 15 8" />
  </svg>
);

export const IconLoad: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M3 12a9 9 0 1 0 3-6.7L3 8" />
    <polyline points="3 3 3 8 8 8" />
  </svg>
);

export const IconPower: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M18.36 6.64a9 9 0 1 1-12.73 0" />
    <line x1="12" y1="2" x2="12" y2="12" />
  </svg>
);

export const IconFullscreen: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <polyline points="15 3 21 3 21 9" />
    <polyline points="9 21 3 21 3 15" />
    <line x1="21" y1="3" x2="14" y2="10" />
    <line x1="3" y1="21" x2="10" y2="14" />
  </svg>
);

export const IconCaptions: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <rect x="2.5" y="5" width="19" height="14" rx="2.5" />
    <path d="M10 10.2a2 2 0 1 0 0 3.6M16.5 10.2a2 2 0 1 0 0 3.6" />
  </svg>
);

export const IconSkipBack10: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M3 12a9 9 0 1 0 3-6.7L3 8" />
    <polyline points="3 3 3 8 8 8" />
    <text x="8.5" y="15.5" fontSize="6.5" fill="currentColor" stroke="none" fontWeight="700">10</text>
  </svg>
);

export const IconSkipFwd10: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <path d="M21 12a9 9 0 1 1-3-6.7L21 8" />
    <polyline points="21 3 21 8 16 8" />
    <text x="8.5" y="15.5" fontSize="6.5" fill="currentColor" stroke="none" fontWeight="700">10</text>
  </svg>
);

export const IconMic: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <rect x="9" y="2.5" width="6" height="11" rx="3" />
    <path d="M5 10.5a7 7 0 0 0 14 0" />
    <line x1="12" y1="17.5" x2="12" y2="21.5" />
  </svg>
);

export const IconFastForward: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <polygon points="13 19 22 12 13 5 13 19" />
    <polygon points="2 19 11 12 2 5 2 19" />
  </svg>
);

export const IconSettings: React.FC<IconProps> = ({ size }) => (
  <svg {...base(size)}>
    <circle cx="12" cy="12" r="3" />
    <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z" />
  </svg>
);

export const BrandLogo: React.FC<{ service: string; size?: number }> = ({ service, size = 32 }) => {
  switch (service) {
    case 'ytmusic':
      return (
        <svg width={size} height={size} viewBox="0 0 36 36">
          <circle cx="18" cy="18" r="16" fill="rgba(255,255,255,0.16)" />
          <circle cx="18" cy="18" r="11" fill="none" stroke="#fff" strokeWidth="1.8" opacity="0.85" />
          <path d="M15 12.8l9 5.2-9 5.2v-10.4z" fill="#fff" />
        </svg>
      );
    case 'youtube':
      return (
        <svg width={size} height={size} viewBox="0 0 36 36">
          <rect x="3" y="8" width="30" height="20" rx="6.5" fill="rgba(255,255,255,0.22)" />
          <path d="M15 13l9 5-9 5v-10z" fill="#fff" />
        </svg>
      );
    case 'netflix':
      return (
        <svg width={size} height={size} viewBox="0 0 36 36">
          <path d="M10 6h4.6l6.8 17.5V6H26v24h-4.6L14.6 12.5V30H10V6z" fill="#fff" />
        </svg>
      );
    case 'prime':
      return (
        <svg width={size} height={size} viewBox="0 0 36 36">
          <text x="18" y="20" textAnchor="middle" fill="#fff" fontSize="12" fontWeight="800" fontFamily="-apple-system,sans-serif">prime</text>
          <path d="M8 24.5c5.5 3.6 14.5 3.6 20 0" stroke="#fff" strokeWidth="2.4" fill="none" strokeLinecap="round" />
          <path d="M25.5 22.8l3.1 1.4-1.2 3.1" stroke="#fff" strokeWidth="2.1" fill="none" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      );
    case 'disney':
      return (
        <svg width={size} height={size} viewBox="0 0 36 36">
          <path d="M6 16.5C11 9.5 25 9.5 30 16.5" stroke="#fff" strokeWidth="2.2" fill="none" strokeLinecap="round" />
          <text x="18" y="25.5" textAnchor="middle" fill="#fff" fontSize="11.5" fontWeight="800" fontFamily="-apple-system,sans-serif">Disney+</text>
        </svg>
      );
    case 'games':
      return <IconGamepad size={size} />;
    default:
      return <IconSettings size={size} />;
  }
};
