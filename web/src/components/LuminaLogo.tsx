import React, { useId } from 'react';

interface LuminaLogoProps {
  size?: number;
  className?: string;
}

/**
 * Custom Lumina Media + AI logo mark ("Circular Prism Play + AI Light Spark").
 */
export const LuminaLogo: React.FC<LuminaLogoProps> = ({ size = 38, className = '' }) => {
  const uid = useId().replace(/:/g, '');
  const bgId = `lumina-bg-${uid}`;
  const rimId = `lumina-rim-${uid}`;
  const prismId = `lumina-prism-${uid}`;
  const facetId = `lumina-facet-${uid}`;
  const sparkId = `lumina-spark-${uid}`;
  const auraId = `lumina-aura-${uid}`;

  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 64 64"
      fill="none"
      xmlns="http://www.w3.org/2000/svg"
      className={`shrink-0 drop-shadow-[0_6px_16px_rgba(99,102,241,0.35)] ${className}`}
      aria-hidden="true"
    >
      <defs>
        <linearGradient id={bgId} x1="6" y1="4" x2="58" y2="60" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stopColor="#171b2d" />
          <stop offset="55%" stopColor="#101322" />
          <stop offset="100%" stopColor="#090b12" />
        </linearGradient>
        <linearGradient id={rimId} x1="4" y1="4" x2="60" y2="60" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stopColor="#38bdf8" stopOpacity="0.75" />
          <stop offset="50%" stopColor="#818cf8" stopOpacity="0.7" />
          <stop offset="100%" stopColor="#e879f9" stopOpacity="0.75" />
        </linearGradient>
        <linearGradient id={prismId} x1="20" y1="16" x2="49" y2="47" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stopColor="#38bdf8" />
          <stop offset="52%" stopColor="#6366f1" />
          <stop offset="100%" stopColor="#d946ef" />
        </linearGradient>
        <linearGradient id={facetId} x1="22" y1="16" x2="38" y2="38" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stopColor="#ffffff" stopOpacity="0.36" />
          <stop offset="100%" stopColor="#ffffff" stopOpacity="0" />
        </linearGradient>
        <linearGradient id={sparkId} x1="39.5" y1="11.5" x2="51.5" y2="23.5" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stopColor="#fef08a" />
          <stop offset="55%" stopColor="#f0abfc" />
          <stop offset="100%" stopColor="#38bdf8" />
        </linearGradient>
        <radialGradient id={auraId} cx="0.4" cy="0.4" r="0.6">
          <stop offset="0%" stopColor="#6366f1" stopOpacity="0.35" />
          <stop offset="100%" stopColor="#6366f1" stopOpacity="0" />
        </radialGradient>
      </defs>

      <circle cx="32" cy="32" r="30" fill={`url(#${bgId})`} stroke={`url(#${rimId})`} strokeWidth="2" />
      <circle cx="32" cy="32" r="24" fill={`url(#${auraId})`} />

      <path
        d="M23 18.5C23 16.9 24.8 16.0 26.1 16.8L47.4 30.3C48.7 31.1 48.7 32.9 47.4 33.7L26.1 47.2C24.8 48.0 23 47.1 23 45.5V18.5Z"
        fill={`url(#${prismId})`}
      />
      <path
        d="M23 18.5C23 16.9 24.8 16.0 26.1 16.8L47.4 30.3C48.7 31.1 48.7 32.9 47.4 33.7L26.1 47.2C24.8 48.0 23 47.1 23 45.5V18.5Z"
        fill={`url(#${facetId})`}
      />
      <circle cx="32" cy="32" r="3.2" fill="#ffffff" fillOpacity="0.92" />

      <path
        d="M45.5 11.5L47.0 16.0L51.5 17.5L47.0 19.0L45.5 23.5L44.0 19.0L39.5 17.5L44.0 16.0L45.5 11.5Z"
        fill={`url(#${sparkId})`}
      />
      <circle cx="17" cy="45.5" r="1.5" fill="#38bdf8" fillOpacity="0.85" />
    </svg>
  );
};
