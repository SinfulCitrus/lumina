import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import Hls from 'hls.js';
import {
  GripHorizontal,
  Maximize2,
  Pause,
  PictureInPicture2,
  Play,
  RotateCcw,
  RotateCw,
  SkipForward,
  Volume2,
  VolumeX,
  X
} from 'lucide-react';
import { api } from '../api';
import { useMiniPlayer } from '../context/MiniPlayerContext';
import { getPlaybackPrefs, pickDefaultSubtitleIndex } from '../playbackPrefs';
import type { MediaVersionDto } from '../types';

const LAYOUT_STORAGE_KEY = 'lumina_mini_player_layout_v2';
const MIN_WIDTH = 280;
const MAX_WIDTH = 760;
const WIDTH_PRESETS = [
  { key: 'S', width: 320 },
  { key: 'M', width: 420 },
  { key: 'L', width: 540 }
] as const;

type ResizeCorner = 'nw' | 'ne' | 'sw' | 'se';

interface StoredLayout {
  width: number;
  x?: number;
  y?: number;
}

function getMaxWidthForViewport(): number {
  const byW = window.innerWidth - 32;
  const byH = Math.floor(((window.innerHeight - 44) * 16) / 9);
  return Math.max(MIN_WIDTH, Math.min(MAX_WIDTH, byW, byH));
}

function clampWidth(w: number): number {
  return Math.round(Math.min(getMaxWidthForViewport(), Math.max(MIN_WIDTH, w)));
}

function clampPosition(x: number, y: number, width: number): { x: number; y: number } {
  const height = Math.round((width * 9) / 16) + 2;
  const marginX = 16;
  const topMargin = 16;
  const bottomMargin = 28;
  const maxX = Math.max(marginX, window.innerWidth - width - marginX);
  const maxY = Math.max(topMargin, window.innerHeight - height - bottomMargin);
  return {
    x: Math.min(Math.max(marginX, x), maxX),
    y: Math.min(Math.max(topMargin, y), maxY)
  };
}

function loadInitialLayout(): { width: number; x: number; y: number } {
  const defaultWidth = clampWidth(420);
  try {
    const raw = localStorage.getItem(LAYOUT_STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as Partial<StoredLayout>;
      const validWidth = typeof parsed.width === 'number' && Number.isFinite(parsed.width)
        ? clampWidth(parsed.width)
        : defaultWidth;
      const defaultHeight = Math.round((validWidth * 9) / 16) + 2;
      const rawX = typeof parsed.x === 'number' ? parsed.x : window.innerWidth - validWidth - 24;
      const rawY = typeof parsed.y === 'number' ? parsed.y : window.innerHeight - defaultHeight - 36;
      const clamped = clampPosition(rawX, rawY, validWidth);
      return { width: validWidth, x: clamped.x, y: clamped.y };
    }
  } catch {
    // ignore storage errors
  }
  const defaultHeight = Math.round((defaultWidth * 9) / 16) + 2;
  const clamped = clampPosition(
    window.innerWidth - defaultWidth - 24,
    window.innerHeight - defaultHeight - 36,
    defaultWidth
  );
  return { width: defaultWidth, x: clamped.x, y: clamped.y };
}

function saveLayout(layout: { width: number; x: number; y: number }) {
  try {
    localStorage.setItem(LAYOUT_STORAGE_KEY, JSON.stringify(layout));
  } catch {
    // ignore storage quota errors
  }
}

function formatClock(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) return '0:00';
  const total = Math.floor(seconds);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  if (h > 0) return `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
  return `${m}:${String(s).padStart(2, '0')}`;
}

const FloatingMiniPlayer: React.FC = () => {
  const { session, closeMiniPlayer, handoffToFullPlayer, updateMiniPlayerSession } = useMiniPlayer();
  const navigate = useNavigate();

  const cardRef = useRef<HTMLDivElement | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const hlsRef = useRef<Hls | null>(null);
  const clickTimerRef = useRef<number | null>(null);

  const initialLayout = useRef(loadInitialLayout());
  const [width, setWidth] = useState<number>(initialLayout.current.width);
  const [pos, setPos] = useState<{ x: number; y: number }>({
    x: initialLayout.current.x,
    y: initialLayout.current.y
  });

  const dragRef = useRef<{
    active: boolean;
    pointerId: number;
    startX: number;
    startY: number;
    origX: number;
    origY: number;
    latestX: number;
    latestY: number;
  } | null>(null);

  const resizeRef = useRef<{
    active: boolean;
    corner: ResizeCorner;
    pointerId: number;
    startX: number;
    startY: number;
    origW: number;
    origH: number;
    origX: number;
    origY: number;
    latestW: number;
    latestX: number;
    latestY: number;
  } | null>(null);

  const [paused, setPaused] = useState(session ? !session.wasPlaying : true);
  const [muted, setMuted] = useState(session ? session.muted : false);
  const [currentTime, setCurrentTime] = useState(session ? session.currentTime : 0);
  const [duration, setDuration] = useState(session?.item.durationSeconds ?? 0);
  const [inPip, setInPip] = useState(false);

  const pipSupported =
    typeof document !== 'undefined' && 'pictureInPictureEnabled' in document && document.pictureInPictureEnabled;

  const currentVersion: MediaVersionDto | undefined = session
    ? session.item.versions.find((v) => v.id === session.versionId) || session.item.versions[0]
    : undefined;

  // Keep mini-player within bounds if browser window resizes (only active while mounted)
  useEffect(() => {
    const onResize = () => {
      const nextW = clampWidth(width);
      if (nextW !== width) setWidth(nextW);
      setPos((prev) => clampPosition(prev.x, prev.y, nextW));
    };
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, [width]);

  // Attach video source (Direct Play or HLS.js) and ensure clean teardown
  useEffect(() => {
    const video = videoRef.current;
    if (!video || !session || !currentVersion) return;

    if (hlsRef.current) {
      hlsRef.current.destroy();
      hlsRef.current = null;
    }

    const seekAndApply = () => {
      if (session.currentTime > 0) {
        video.currentTime = session.currentTime;
      }
      video.volume = session.volume;
      video.muted = session.muted;
      video.playbackRate = session.playbackSpeed;
      setMuted(session.muted);
      if (session.wasPlaying) {
        video.play().catch(() => setPaused(true));
        setPaused(false);
      } else {
        setPaused(true);
      }
    };

    if (session.streamMode === 'direct' && session.audioTrack === 0) {
      video.src = api.directStreamUrl(currentVersion.id);
      video.addEventListener('loadedmetadata', seekAndApply, { once: true });
    } else {
      const quality = session.streamMode === 'direct' ? '1080p' : session.streamMode.replace('hls-', '');
      const hlsUrl = api.hlsStreamUrl(currentVersion.id, quality, session.audioTrack);
      if (Hls.isSupported()) {
        const hls = new Hls({ enableWorker: true });
        hlsRef.current = hls;
        hls.loadSource(hlsUrl);
        hls.attachMedia(video);
        hls.on(Hls.Events.MANIFEST_PARSED, seekAndApply);
      } else if (video.canPlayType('application/vnd.apple.mpegurl')) {
        video.src = hlsUrl;
        video.addEventListener('loadedmetadata', seekAndApply, { once: true });
      }
    }

    return () => {
      video.removeEventListener('loadedmetadata', seekAndApply);
      if (hlsRef.current) {
        hlsRef.current.destroy();
        hlsRef.current = null;
      }
      if (document.pictureInPictureElement === video) {
        document.exitPictureInPicture().catch(() => {});
      }
      video.pause();
      video.removeAttribute('src');
      video.load();
    };
  }, [
    session?.item.id,
    currentVersion?.id,
    session?.streamMode,
    session?.audioTrack
  ]);

  // Ensure dynamically attached subtitle track is actively shown
  useEffect(() => {
    const video = videoRef.current;
    if (!video || !session || session.activeSubIndex === null) return;
    const enableTrack = () => {
      for (let i = 0; i < video.textTracks.length; i++) {
        video.textTracks[i].mode = i === 0 ? 'showing' : 'disabled';
      }
    };
    enableTrack();
    const t = window.setTimeout(enableTrack, 250);
    return () => window.clearTimeout(t);
  }, [session?.activeSubIndex, currentVersion?.id]);

  // Apply subtitle timing offset dynamically
  useEffect(() => {
    const video = videoRef.current;
    if (!video || !session || session.activeSubIndex === null) return;
    const offsetSec = session.subOffsetSec;
    const applyOffset = () => {
      const track = video.textTracks[0];
      if (!track || !track.cues) return;
      for (let i = 0; i < track.cues.length; i++) {
        const cue = track.cues[i] as VTTCue & { _origStart?: number; _origEnd?: number };
        if (cue._origStart === undefined) {
          if (offsetSec === 0) continue;
          cue._origStart = cue.startTime;
          cue._origEnd = cue.endTime;
        }
        cue.startTime = Math.max(0, cue._origStart + offsetSec);
        cue.endTime = Math.max(0.1, (cue._origEnd ?? cue._origStart + 2) + offsetSec);
      }
    };
    const t = window.setTimeout(applyOffset, 400);
    return () => window.clearTimeout(t);
  }, [session?.activeSubIndex, session?.subOffsetSec, currentVersion?.id]);

  // Track native Picture-in-Picture events on this <video>
  useEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    const onEnter = () => setInPip(true);
    const onLeave = () => setInPip(false);
    video.addEventListener('enterpictureinpicture', onEnter);
    video.addEventListener('leavepictureinpicture', onLeave);
    return () => {
      video.removeEventListener('enterpictureinpicture', onEnter);
      video.removeEventListener('leavepictureinpicture', onLeave);
    };
  }, []);

  // Periodic watch progress sync + final sync on unmount (skips redundant writes when paused)
  useEffect(() => {
    if (!session || !currentVersion) return;
    const itemId = session.item.id;
    const verId = currentVersion.id;
    let lastSyncedPos = -1;
    const sync = (force = false) => {
      const video = videoRef.current;
      if (!video || !video.duration || Number.isNaN(video.duration)) return;
      if (!force && video.paused && Math.abs(video.currentTime - lastSyncedPos) < 0.5) return;
      lastSyncedPos = video.currentTime;
      api
        .updateProgress(itemId, {
          positionSeconds: video.currentTime,
          durationSeconds: video.duration,
          preferredVersionId: verId
        })
        .catch(() => {});
    };
    const timer = window.setInterval(() => sync(false), 10000);
    return () => {
      window.clearInterval(timer);
      sync(true);
    };
  }, [session?.item.id, currentVersion?.id]);

  // Media Session metadata while active
  useEffect(() => {
    if (!session || !('mediaSession' in navigator) || typeof MediaMetadata === 'undefined') return;
    const titleText = session.item.seriesTitle
      ? `S${session.item.seasonNumber ?? 1}E${session.item.episodeNumber ?? 1} · ${session.item.title}`
      : session.item.title;
    navigator.mediaSession.metadata = new MediaMetadata({
      title: titleText,
      artist: session.item.seriesTitle || 'Lumina Media',
      artwork: session.item.posterUrl ? [{ src: session.item.posterUrl }] : []
    });
    return () => {
      if ('mediaSession' in navigator) {
        navigator.mediaSession.metadata = null;
      }
    };
  }, [session?.item.id, session?.item.title, session?.item.seriesTitle, session?.item.posterUrl]);

  useEffect(() => {
    return () => {
      if (clickTimerRef.current) window.clearTimeout(clickTimerRef.current);
    };
  }, []);

  const handleNextEpisode = useCallback(async () => {
    const nextId = session?.item.nextEpisodeId;
    if (!nextId) return;
    try {
      const nextItem = await api.getItemDetail(nextId);
      const nextVer = nextItem.versions.find((v) => !v.isOriginal) || nextItem.versions[0];
      if (!nextVer) return;
      const v = videoRef.current;
      const nextSub = pickDefaultSubtitleIndex(nextVer.subtitles, getPlaybackPrefs());
      updateMiniPlayerSession((prev) =>
        prev
          ? {
              item: nextItem,
              versionId: nextVer.id,
              streamMode: prev.streamMode,
              audioTrack: 0,
              activeSubIndex: nextSub,
              subOffsetSec: 0,
              playbackSpeed: v?.playbackRate ?? prev.playbackSpeed,
              currentTime: 0,
              volume: v?.volume ?? prev.volume,
              muted: v?.muted ?? prev.muted,
              wasPlaying: true
            }
          : null
      );
    } catch {
      // ignore transient error
    }
  }, [session?.item.nextEpisodeId, updateMiniPlayerSession]);

  if (!session || !currentVersion) return null;

  const displayTitle = session.item.seriesTitle
    ? `${session.item.seriesTitle} · S${session.item.seasonNumber ?? 1}E${session.item.episodeNumber ?? 1} · ${session.item.title}`
    : session.item.title;

  const togglePlay = () => {
    const v = videoRef.current;
    if (!v) return;
    if (v.paused) {
      v.play().catch(() => {});
    } else {
      v.pause();
    }
  };

  const seekBy = (delta: number) => {
    const v = videoRef.current;
    if (!v) return;
    const maxTime = v.duration && Number.isFinite(v.duration) ? v.duration : v.currentTime + Math.max(0, delta);
    v.currentTime = Math.min(maxTime, Math.max(0, v.currentTime + delta));
  };

  const toggleMute = () => {
    const v = videoRef.current;
    if (!v) return;
    v.muted = !v.muted;
    setMuted(v.muted);
  };

  const togglePip = () => {
    const v = videoRef.current;
    if (!pipSupported || !v) return;
    if (document.pictureInPictureElement === v) {
      document.exitPictureInPicture().catch(() => {});
    } else {
      v.requestPictureInPicture().catch(() => {});
    }
  };

  const handleExpand = () => {
    const v = videoRef.current;
    const snapshot = {
      ...session,
      versionId: currentVersion.id,
      currentTime: v ? v.currentTime : currentTime,
      volume: v ? v.volume : session.volume,
      muted: v ? v.muted : muted,
      playbackSpeed: v ? v.playbackRate : session.playbackSpeed,
      wasPlaying: v ? !v.paused : !paused
    };
    if (v && document.pictureInPictureElement === v) {
      document.exitPictureInPicture().catch(() => {});
    }
    handoffToFullPlayer(snapshot);
    navigate(`/play/${session.item.id}?version=${encodeURIComponent(currentVersion.id)}`);
  };

  const handleClose = () => {
    if (videoRef.current && document.pictureInPictureElement === videoRef.current) {
      document.exitPictureInPicture().catch(() => {});
    }
    closeMiniPlayer();
  };

  const cycleSize = () => {
    const idx = WIDTH_PRESETS.findIndex((p) => p.width === width);
    const next = WIDTH_PRESETS[idx >= 0 ? (idx + 1) % WIDTH_PRESETS.length : 1];
    const nextW = clampWidth(next.width);
    const nextPos = clampPosition(pos.x, pos.y, nextW);
    setWidth(nextW);
    setPos(nextPos);
    saveLayout({ width: nextW, x: nextPos.x, y: nextPos.y });
  };

  const matchedPreset = WIDTH_PRESETS.find((p) => p.width === width);
  const currentPresetLabel = matchedPreset ? matchedPreset.key : `${Math.round(width)}px`;

  // Pointer-capture drag directly updates DOM transform at 60/120fps with zero per-frame React re-renders
  const onDragPointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    dragRef.current = {
      active: true,
      pointerId: e.pointerId,
      startX: e.clientX,
      startY: e.clientY,
      origX: pos.x,
      origY: pos.y,
      latestX: pos.x,
      latestY: pos.y
    };
  };

  const onDragPointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    const drag = dragRef.current;
    if (!drag || !drag.active || drag.pointerId !== e.pointerId) return;
    const next = clampPosition(drag.origX + (e.clientX - drag.startX), drag.origY + (e.clientY - drag.startY), width);
    drag.latestX = next.x;
    drag.latestY = next.y;
    if (cardRef.current) {
      cardRef.current.style.transform = `translate3d(${next.x}px, ${next.y}px, 0)`;
    }
  };

  const onDragPointerUp = (e: React.PointerEvent<HTMLDivElement>) => {
    const drag = dragRef.current;
    if (!drag || drag.pointerId !== e.pointerId) return;
    drag.active = false;
    dragRef.current = null;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    const committed = clampPosition(drag.latestX, drag.latestY, width);
    setPos(committed);
    saveLayout({ width, x: committed.x, y: committed.y });
  };

  // Pointer-capture 4-corner resize updates DOM width & transform directly with zero per-frame React re-renders
  const onResizePointerDown = (corner: ResizeCorner) => (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    e.stopPropagation();
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    const origH = Math.round((width * 9) / 16) + 2;
    resizeRef.current = {
      active: true,
      corner,
      pointerId: e.pointerId,
      startX: e.clientX,
      startY: e.clientY,
      origW: width,
      origH,
      origX: pos.x,
      origY: pos.y,
      latestW: width,
      latestX: pos.x,
      latestY: pos.y
    };
  };

  const onResizePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    const rs = resizeRef.current;
    if (!rs || !rs.active || rs.pointerId !== e.pointerId) return;

    const dx = e.clientX - rs.startX;
    const dy = e.clientY - rs.startY;
    const signedDx = rs.corner === 'nw' || rs.corner === 'sw' ? -dx : dx;
    const signedDyAsW = (rs.corner === 'nw' || rs.corner === 'ne' ? -dy : dy) * (16 / 9);
    const deltaW = Math.abs(signedDx) >= Math.abs(signedDyAsW) ? signedDx : signedDyAsW;

    let maxW = getMaxWidthForViewport();
    if (rs.corner === 'nw' || rs.corner === 'sw') {
      maxW = Math.min(maxW, rs.origX + rs.origW - 16);
    } else {
      maxW = Math.min(maxW, window.innerWidth - 16 - rs.origX);
    }
    if (rs.corner === 'nw' || rs.corner === 'ne') {
      const maxH = rs.origY + rs.origH - 16;
      maxW = Math.min(maxW, Math.floor(((maxH - 2) * 16) / 9));
    } else {
      const maxH = window.innerHeight - 28 - rs.origY;
      maxW = Math.min(maxW, Math.floor(((maxH - 2) * 16) / 9));
    }

    const nextW = Math.round(Math.min(Math.max(MIN_WIDTH, maxW), Math.max(MIN_WIDTH, rs.origW + deltaW)));
    const nextH = Math.round((nextW * 9) / 16) + 2;

    const rawX = rs.corner === 'nw' || rs.corner === 'sw' ? rs.origX + (rs.origW - nextW) : rs.origX;
    const rawY = rs.corner === 'nw' || rs.corner === 'ne' ? rs.origY + (rs.origH - nextH) : rs.origY;
    const clamped = clampPosition(rawX, rawY, nextW);

    rs.latestW = nextW;
    rs.latestX = clamped.x;
    rs.latestY = clamped.y;

    if (cardRef.current) {
      cardRef.current.style.width = `${nextW}px`;
      cardRef.current.style.transform = `translate3d(${clamped.x}px, ${clamped.y}px, 0)`;
    }
  };

  const onResizePointerUp = (e: React.PointerEvent<HTMLDivElement>) => {
    const rs = resizeRef.current;
    if (!rs || rs.pointerId !== e.pointerId) return;
    rs.active = false;
    resizeRef.current = null;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    const committedW = clampWidth(rs.latestW);
    const committedPos = clampPosition(rs.latestX, rs.latestY, committedW);
    setWidth(committedW);
    setPos(committedPos);
    saveLayout({ width: committedW, x: committedPos.x, y: committedPos.y });
  };

  const pct = duration > 0 ? Math.min(100, Math.max(0, (currentTime / duration) * 100)) : 0;

  return (
    <div
      ref={cardRef}
      style={{ width, transform: `translate3d(${pos.x}px, ${pos.y}px, 0)` }}
      className="fixed top-0 left-0 z-40 rounded-2xl overflow-hidden bg-black border border-white/15 shadow-2xl shadow-black/85 group select-none"
    >
      <style>{`.lumina-mini-video::cue { font-size: 0.9rem; }`}</style>

      {/* 4 Corner Drag-to-Resize Handles */}
      <div
        onPointerDown={onResizePointerDown('nw')}
        onPointerMove={onResizePointerMove}
        onPointerUp={onResizePointerUp}
        onPointerCancel={onResizePointerUp}
        title="Drag to resize"
        className="absolute top-0 left-0 z-30 h-4 w-4 cursor-nwse-resize"
      >
        <span className="pointer-events-none absolute top-1 left-1 h-2 w-2 border-t-2 border-l-2 border-white/60 rounded-tl-sm opacity-0 group-hover:opacity-100 transition-opacity" />
      </div>
      <div
        onPointerDown={onResizePointerDown('ne')}
        onPointerMove={onResizePointerMove}
        onPointerUp={onResizePointerUp}
        onPointerCancel={onResizePointerUp}
        title="Drag to resize"
        className="absolute top-0 right-0 z-30 h-4 w-4 cursor-nesw-resize"
      />
      <div
        onPointerDown={onResizePointerDown('sw')}
        onPointerMove={onResizePointerMove}
        onPointerUp={onResizePointerUp}
        onPointerCancel={onResizePointerUp}
        title="Drag to resize"
        className="absolute bottom-0 left-0 z-30 h-4 w-4 cursor-nesw-resize"
      />
      <div
        onPointerDown={onResizePointerDown('se')}
        onPointerMove={onResizePointerMove}
        onPointerUp={onResizePointerUp}
        onPointerCancel={onResizePointerUp}
        title="Drag to resize"
        className="absolute bottom-0 right-0 z-30 h-4 w-4 cursor-nwse-resize"
      >
        <span className="pointer-events-none absolute bottom-1 right-1 h-2 w-2 border-b-2 border-r-2 border-white/60 rounded-br-sm opacity-0 group-hover:opacity-100 transition-opacity" />
      </div>

      {/* Video Surface + Overlaid Top & Bottom Controls */}
      <div className="relative aspect-video w-full bg-black">
        <video
          ref={videoRef}
          crossOrigin="anonymous"
          playsInline
          onClick={() => {
            if (clickTimerRef.current) window.clearTimeout(clickTimerRef.current);
            clickTimerRef.current = window.setTimeout(() => {
              clickTimerRef.current = null;
              togglePlay();
            }, 160);
          }}
          onDoubleClick={() => {
            if (clickTimerRef.current) {
              window.clearTimeout(clickTimerRef.current);
              clickTimerRef.current = null;
            }
            handleExpand();
          }}
          onTimeUpdate={(e) => {
            const t = e.currentTarget.currentTime;
            if (Math.abs(t - currentTime) >= 0.5 || t === 0) setCurrentTime(t);
          }}
          onDurationChange={(e) => {
            if (e.currentTarget.duration && Number.isFinite(e.currentTarget.duration)) {
              setDuration(e.currentTarget.duration);
            }
          }}
          onPlay={() => setPaused(false)}
          onPause={() => setPaused(true)}
          onEnded={() => {
            setPaused(true);
            if (session.item.nextEpisodeId) {
              handleNextEpisode();
            }
          }}
          className="lumina-mini-video h-full w-full object-contain bg-black cursor-pointer"
        >
          {session.activeSubIndex !== null && (
            <track
              key={`${currentVersion.id}-${session.activeSubIndex}`}
              kind="subtitles"
              default
              src={api.subtitleUrl(currentVersion.id, session.activeSubIndex)}
              label="Subtitles"
            />
          )}
        </video>

        {/* Top Drag Header & Quick Actions */}
        <div
          onPointerDown={onDragPointerDown}
          onPointerMove={onDragPointerMove}
          onPointerUp={onDragPointerUp}
          onPointerCancel={onDragPointerUp}
          onClick={(e) => e.stopPropagation()}
          onDoubleClick={(e) => e.stopPropagation()}
          className="absolute top-0 left-0 right-0 z-20 flex items-center justify-between gap-2 bg-gradient-to-b from-black/90 via-black/60 to-transparent px-3 py-2 cursor-grab active:cursor-grabbing opacity-0 group-hover:opacity-100 focus-within:opacity-100 transition-opacity"
        >
          <div className="flex items-center gap-1.5 min-w-0">
            <GripHorizontal className="h-3.5 w-3.5 text-slate-400 shrink-0" />
            <span className="truncate text-xs font-semibold text-white" title={displayTitle}>
              {displayTitle}
            </span>
          </div>

          <div
            onPointerDown={(e) => e.stopPropagation()}
            className="flex items-center gap-1 shrink-0"
          >
            {pipSupported && (
              <button
                type="button"
                onClick={togglePip}
                title={inPip ? 'Exit Picture-in-Picture' : 'Pop out Picture-in-Picture'}
                className={`rounded-lg p-1.5 transition-colors ${
                  inPip ? 'bg-indigo-600 text-white' : 'bg-black/60 hover:bg-white/20 text-slate-200'
                }`}
              >
                <PictureInPicture2 className="h-3.5 w-3.5" />
              </button>
            )}
            <button
              type="button"
              onClick={handleExpand}
              title="Expand to full player"
              className="rounded-lg bg-black/60 hover:bg-indigo-600 p-1.5 text-slate-200 hover:text-white transition-colors"
            >
              <Maximize2 className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={handleClose}
              title="Close mini-player"
              className="rounded-lg bg-black/60 hover:bg-red-600 p-1.5 text-slate-200 hover:text-white transition-colors"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>

        {inPip && (
          <div
            onClick={(e) => e.stopPropagation()}
            onDoubleClick={(e) => e.stopPropagation()}
            className="absolute inset-0 z-10 flex flex-col items-center justify-center gap-2 bg-obsidian/90 px-4 text-center"
          >
            <PictureInPicture2 className="h-6 w-6 text-indigo-400" />
            <span className="text-xs font-semibold text-white">Playing in Picture-in-Picture</span>
            <button
              type="button"
              onClick={togglePip}
              className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3 py-1 text-[11px] font-semibold text-white"
            >
              Return here
            </button>
          </div>
        )}

        {/* Bottom Controls & Scrub Bar (overlaid cleanly inside video frame) */}
        <div
          onClick={(e) => e.stopPropagation()}
          onDoubleClick={(e) => e.stopPropagation()}
          className="absolute bottom-0 left-0 right-0 z-20 bg-gradient-to-t from-black/95 via-black/75 to-transparent px-3 pt-4 pb-2 opacity-0 group-hover:opacity-100 focus-within:opacity-100 transition-opacity"
        >
          <div
            onClick={(e) => {
              const rect = e.currentTarget.getBoundingClientRect();
              const ratio = Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width));
              if (videoRef.current && duration > 0) {
                videoRef.current.currentTime = ratio * duration;
              }
            }}
            title="Click to seek"
            className="mb-1.5 h-1.5 w-full rounded-full bg-white/20 hover:h-2 transition-all cursor-pointer overflow-hidden"
          >
            <div className="h-full bg-indigo-400" style={{ width: `${pct}%` }} />
          </div>

          <div className="flex items-center justify-between gap-2 text-xs text-slate-200">
            <div className="flex items-center gap-1">
              <button
                type="button"
                onClick={togglePlay}
                title={paused ? 'Play' : 'Pause'}
                className="rounded-lg p-1 hover:bg-white/15 text-white"
              >
                {paused ? <Play className="h-4 w-4 fill-current" /> : <Pause className="h-4 w-4 fill-current" />}
              </button>
              <button
                type="button"
                onClick={() => seekBy(-10)}
                title="Back 10s"
                className="rounded-lg p-1 hover:bg-white/15 text-slate-300 hover:text-white"
              >
                <RotateCcw className="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                onClick={() => seekBy(10)}
                title="Forward 10s"
                className="rounded-lg p-1 hover:bg-white/15 text-slate-300 hover:text-white"
              >
                <RotateCw className="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                onClick={toggleMute}
                title={muted ? 'Unmute' : 'Mute'}
                className="rounded-lg p-1 hover:bg-white/15 text-slate-300 hover:text-white"
              >
                {muted ? <VolumeX className="h-3.5 w-3.5 text-red-400" /> : <Volume2 className="h-3.5 w-3.5" />}
              </button>
              <span className="ml-1 font-mono text-[10px] text-slate-300">
                {formatClock(currentTime)} / {formatClock(duration)}
              </span>
            </div>

            <div className="flex items-center gap-1">
              {session.item.nextEpisodeId && (
                <button
                  type="button"
                  onClick={handleNextEpisode}
                  title="Next Episode"
                  className="inline-flex items-center gap-1 rounded-lg bg-white/10 hover:bg-white/20 px-2 py-0.5 text-[10px] font-semibold text-white"
                >
                  Next <SkipForward className="h-3 w-3" />
                </button>
              )}
              <button
                type="button"
                onClick={cycleSize}
                title="Cycle size (S / M / L) or drag any corner"
                className="rounded-lg bg-white/10 hover:bg-white/20 px-2 py-0.5 font-mono text-[10px] font-semibold text-slate-200"
              >
                {currentPresetLabel}
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
};

export default FloatingMiniPlayer;
