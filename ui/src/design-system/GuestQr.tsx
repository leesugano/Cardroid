import React, { useMemo } from 'react';
import QRCode from 'qrcode';

interface GuestQrProps {
  value: string;
  size?: number;
  className?: string;
}

const QUIET_ZONE = 2; // modules

/** Crisp black-on-white QR code drawn as one SVG path (scans reliably even from the back seat). */
export const GuestQr: React.FC<GuestQrProps> = ({ value, size = 168, className }) => {
  const qr = useMemo(() => {
    if (!value) return null;
    try {
      const code = QRCode.create(value, { errorCorrectionLevel: 'M' });
      const n = code.modules.size;
      let d = '';
      for (let r = 0; r < n; r++) {
        let c = 0;
        while (c < n) {
          if (!code.modules.get(r, c)) {
            c++;
            continue;
          }
          const start = c;
          while (c < n && code.modules.get(r, c)) c++;
          d += `M${start + QUIET_ZONE} ${r + QUIET_ZONE}h${c - start}v1h-${c - start}z`;
        }
      }
      return { dim: n + QUIET_ZONE * 2, d };
    } catch {
      return null;
    }
  }, [value]);

  if (!qr) return null;
  return (
    <svg
      className={className}
      width={size}
      height={size}
      viewBox={`0 0 ${qr.dim} ${qr.dim}`}
      shapeRendering="crispEdges"
      role="img"
      aria-label="QR code para conectar o celular ao Cardroid"
    >
      <rect width={qr.dim} height={qr.dim} fill="#ffffff" />
      <path d={qr.d} fill="#000000" />
    </svg>
  );
};
