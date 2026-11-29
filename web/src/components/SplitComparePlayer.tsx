import React, { useEffect, useRef, useState } from 'react';
import { Maximize, Minimize, Pause, Play, ZoomIn, ZoomOut } from 'lucide-react';

interface SplitComparePlayerProps {
  originalUrl: string;
  upscaledUrl: string;
  originalLabel?: string;
  upscaledLabel?: string;
  initialTime?: number;
  loop?: boolean;
  className?: string;
}

/**
 * Interactive Split-Screen Before/After video comparison curtain.
 * Drag the divider left/right to compare Original vs AI/NVENC Upscaled in real time.
 */
export const SplitComparePlayer: React.FC<SplitComparePlayerProps> = ({
  originalUrl,
  upscaledUrl,
  originalLabel = 'Original',
  upscaledLabel = 'Upscaled',
  initialTime = 0,
  loop = true,
  className = 'aspect-video w-full'
}) => {
  const origRef = useRef<HTMLVideoElement | null>(null);
  const upRef = useRef<HTMLVideoElement | null>(null);
  const boxRef = useRef<HTMLDivElement | null>(null);
  const [splitPct, setSplitPct] = useState(50);
  const [playing, setPlaying] = useState(true);
  const [zoom2x, setZoom2x] = useState(false);
  const [isFullscreen, setIsFullscreen] = useState(false);

  useEffect(() => {
    const onFs = () => setIsFullscreen(document.fullscreenElement === boxRef.current);
    document.addEventListener('fullscreenchange', onFs);
    return () => document.removeEventListener('fullscreenchange', onFs);
  }, []);

  const toggleFullscreen = () => {
    if (document.fullscreenElement === boxRef.current) {
      document.exitFullscreen().catch(() => {});
    } else {
      boxRef.current?.requestFullscreen?.().catch(() => {});
    }
  };

  useEffect(() => {
    const a = origRef.current;
    const b = upRef.current;
    if (!a || !b) return;

    const syncStart = () => {
      if (initialTime > 0) {
        a.currentTime = initialTime;
        b.currentTime = initialTime;
      }
      a.play().catch(() => {});
      b.play().catch(() => {});
    };

    a.addEventListener('loadedmetadata', syncStart, { once: true });
    const driftTimer = window.setInterval(() => {
      if (!a.paused && Math.abs(a.currentTime - b.currentTime) > 0.12) {
        b.currentTime = a.currentTime;
      }
    }, 500);

    return () => {
      a.removeEventListener('loadedmetadata', syncStart);
      window.clearInterval(driftTimer);
    };
  }, [originalUrl, upscaledUrl, initialTime]);

  const togglePlay = () => {
    const a = origRef.current;
    const b = upRef.current;
    if (!a || !b) return;
    if (a.paused) {
      b.currentTime = a.currentTime;
      a.play().catch(() => {});
      b.play().catch(() => {});
      setPlaying(true);
    } else {
      a.pause();
      b.pause();
      setPlaying(false);
    }
  };

  const handlePointer = (clientX: number) => {
    const rect = boxRef.current?.getBoundingClientRect();
    if (!rect) return;
    const pct = Math.max(2, Math.min(98, ((clientX - rect.left) / rect.width) * 100));
    setSplitPct(pct);
  };

  const startDrag = (e: React.MouseEvent) => {
    e.preventDefault();
    handlePointer(e.clientX);
    const onMove = (ev: MouseEvent) => handlePointer(ev.clientX);
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  return (
    <div
      ref={boxRef}
      onMouseDown={startDrag}
      className={`relative overflow-hidden rounded-xl bg-black select-none cursor-ew-resize ${className}`}
    >
      {/* Bottom layer: Upscaled (right side) */}
      <video
        ref={upRef}
        src={upscaledUrl}
        loop={loop}
        muted
        playsInline
        className={`absolute inset-0 h-full w-full object-contain transition-transform duration-200 ${
          zoom2x ? 'scale-[2]' : 'scale-100'
        }`}
      />

      {/* Top clipped layer: Original (left side) */}
      <video
        ref={origRef}
        src={originalUrl}
        loop={loop}
        playsInline
        style={{ clipPath: `inset(0 ${100 - splitPct}% 0 0)` }}
        className={`absolute inset-0 h-full w-full object-contain transition-transform duration-200 ${
          zoom2x ? 'scale-[2]' : 'scale-100'
        }`}
      />

      {/* Labels */}
      <span className="pointer-events-none absolute top-3 left-3 rounded-lg bg-black/70 backdrop-blur px-2.5 py-1 text-xs font-semibold text-slate-200">
        {originalLabel}
      </span>
      <span className="pointer-events-none absolute top-3 right-3 rounded-lg bg-indigo-600/85 backdrop-blur px-2.5 py-1 text-xs font-semibold text-white">
        {upscaledLabel}
      </span>

      {/* Vertical Curtain Divider */}
      <div
        style={{ left: `${splitPct}%` }}
        className="pointer-events-none absolute top-0 bottom-0 w-0.5 bg-white shadow-[0_0_12px_rgba(255,255,255,0.9)]"
      >
        <div className="absolute top-1/2 -translate-x-1/2 -translate-y-1/2 h-9 w-9 rounded-full bg-white text-black font-bold text-xs flex items-center justify-center shadow-xl">
          ↔
        </div>
      </div>

      {/* Bottom Mini Controls */}
      <div
        onMouseDown={(e) => e.stopPropagation()}
        className="absolute bottom-3 left-1/2 -translate-x-1/2 flex items-center gap-2 rounded-full bg-black/75 backdrop-blur border border-white/15 px-3 py-1.5"
      >
        <button onClick={togglePlay} className="text-white hover:text-indigo-300 p-1" title="Play / Pause">
          {playing ? <Pause className="h-4 w-4" /> : <Play className="h-4 w-4" />}
        </button>
        <button
          onClick={() => setZoom2x((z) => !z)}
          className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-semibold ${
            zoom2x ? 'bg-indigo-600 text-white' : 'text-slate-300 hover:text-white'
          }`}
          title="Zoom 2x to inspect fine detail"
        >
          {zoom2x ? <ZoomOut className="h-3.5 w-3.5" /> : <ZoomIn className="h-3.5 w-3.5" />}
          {zoom2x ? '2×' : '1×'}
        </button>
        <button
          onClick={toggleFullscreen}
          className="inline-flex items-center gap-1 rounded-full bg-white/10 hover:bg-white/20 px-2.5 py-0.5 text-xs font-semibold text-white"
          title={isFullscreen ? 'Exit Fullscreen' : 'Fullscreen Compare'}
        >
          {isFullscreen ? <Minimize className="h-3.5 w-3.5" /> : <Maximize className="h-3.5 w-3.5" />}
          {isFullscreen ? 'Exit' : 'Fullscreen'}
        </button>
      </div>
    </div>
  );
};
