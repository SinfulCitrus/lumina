import React, { useEffect, useRef, useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import Hls from 'hls.js';
import * as signalR from '@microsoft/signalr';
import {
  ArrowLeft,
  Columns2,
  FastForward,
  ListVideo,
  Minimize2,
  Moon,
  PictureInPicture2,
  Repeat,
  Sliders,
  SkipForward,
  Sparkles,
  Subtitles,
  Upload,
  Users,
  Volume2,
  X
} from 'lucide-react';
import { api, getToken, isOfflineError } from '../api';
import { getPlaybackPrefs, pickDefaultSubtitleIndex, savePlaybackPrefs } from '../playbackPrefs';
import { LiveEnhanceCanvas } from '../components/LiveEnhanceCanvas';
import { ServerOfflineState } from '../components/ServerOfflineState';
import { SplitComparePlayer } from '../components/SplitComparePlayer';
import { useAuth } from '../context/AuthContext';
import { useEvents } from '../context/EventsContext';
import { useMiniPlayer } from '../context/MiniPlayerContext';
import { useLightweightMode } from '../lightweightMode';
import type { ChapterDto, MediaItemDetailDto, MediaVersionDto } from '../types';

const INTRO_REGEX = /\b(op|opening|intro|recap)\b/i;

export const PlayerPage: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const { user } = useAuth();
  const { offline: eventsOffline } = useEvents();
  const { openMiniPlayer, closeMiniPlayer, consumeResumeState, getReturnPath } = useMiniPlayer();
  const [lightweightUi] = useLightweightMode();
  const [offlineError, setOfflineError] = useState(false);

  const videoRef = useRef<HTMLVideoElement | null>(null);
  const hlsRef = useRef<Hls | null>(null);
  const resumeTimeRef = useRef<number>(0);
  const restoredPlaybackRef = useRef<{ volume: number; muted: boolean; wasPlaying: boolean } | null>(null);
  const [inPip, setInPip] = useState(false);
  const pipSupported =
    typeof document !== 'undefined' && 'pictureInPictureEnabled' in document && document.pictureInPictureEnabled;

  const [item, setItem] = useState<MediaItemDetailDto | null>(null);
  const [versionId, setVersionId] = useState<string>('');
  const [streamMode, setStreamMode] = useState<'direct' | 'hls-1080p' | 'hls-720p' | 'hls-480p'>('direct');
  const [audioTrack, setAudioTrack] = useState<number>(0);
  const [splitCompare, setSplitCompare] = useState(false);

  // Live WebGL Enhance, Playback Speed & Sleep Timer
  const [optionsOpen, setOptionsOpen] = useState(false);
  const [liveEnhance, setLiveEnhance] = useState<0 | 0.45 | 0.85>(0);
  const [playbackSpeed, setPlaybackSpeed] = useState(1);
  const [sleepMode, setSleepMode] = useState<'off' | 'episode' | '30' | '60'>('off');
  const [sleepEndsAt, setSleepEndsAt] = useState<number | null>(null);

  // Drag-and-drop subtitles
  const [dragSubOver, setDragSubOver] = useState(false);

  // Trickplay hover storyboard
  const [storyboard, setStoryboard] = useState<{
    imageUrl: string;
    columns: number;
    rows: number;
    tileWidth: number;
    tileHeight: number;
    intervalSeconds: number;
    totalTiles: number;
    durationSeconds: number;
  } | null>(null);
  const [hoverPct, setHoverPct] = useState<number | null>(null);

  // Subtitles & styling/sync offset
  const [activeSubIndex, setActiveSubIndex] = useState<number | null>(null);
  const [subMenuOpen, setSubMenuOpen] = useState(false);
  const [subOffsetSec, setSubOffsetSec] = useState(0);
  const [subFontSize, setSubFontSize] = useState<'auto' | 'sm' | 'md' | 'lg'>(() => getPlaybackPrefs().subtitleSize);

  // Chapters & Skip Intro
  const [currentTime, setCurrentTime] = useState(0);
  const [chaptersOpen, setChaptersOpen] = useState(false);

  // Auto-play Next Episode countdown
  const [upNextCountdown, setUpNextCountdown] = useState<number | null>(null);
  const [upNextCancelled, setUpNextCancelled] = useState(false);

  // Shortcuts cheat sheet + brief HUD feedback
  const [showShortcuts, setShowShortcuts] = useState(false);
  const [hudText, setHudText] = useState<string | null>(null);
  const hudTimerRef = useRef<number | null>(null);

  const flashHud = (text: string) => {
    setHudText(text);
    if (hudTimerRef.current) window.clearTimeout(hudTimerRef.current);
    hudTimerRef.current = window.setTimeout(() => setHudText(null), 900);
  };

  // Watch Together (LAN Sync Party via SignalR)
  const [partyOpen, setPartyOpen] = useState(false);
  const [roomCode, setRoomCode] = useState(() => searchParams.get('room') || '');
  const [joinedRoom, setJoinedRoom] = useState<string | null>(null);
  const [partyStatus, setPartyStatus] = useState<string | null>(null);
  const partyConnRef = useRef<signalR.HubConnection | null>(null);
  const suppressSyncRef = useRef(false);

  useEffect(() => {
    if (!id) return;
    setUpNextCountdown(null);
    setUpNextCancelled(false);
    setSplitCompare(false);

    const restored = consumeResumeState(id);
    if (restored) {
      setItem(restored.item);
      setVersionId(restored.versionId);
      setStreamMode(restored.streamMode);
      setAudioTrack(restored.audioTrack);
      setActiveSubIndex(restored.activeSubIndex);
      setSubOffsetSec(restored.subOffsetSec);
      setPlaybackSpeed(restored.playbackSpeed);
      resumeTimeRef.current = restored.currentTime;
      restoredPlaybackRef.current = {
        volume: restored.volume,
        muted: restored.muted,
        wasPlaying: restored.wasPlaying
      };
      return;
    }

    // Ensure no background mini-player stays active when launching another full player
    closeMiniPlayer();
    restoredPlaybackRef.current = null;
    resumeTimeRef.current = 0;

    api
      .getItemDetail(id)
      .then((data) => {
        setItem(data);
        setOfflineError(false);
        const fromUrl = searchParams.get('version');
        const initial =
          (fromUrl && data.versions.some((v) => v.id === fromUrl) ? fromUrl : null) ||
          data.progress?.preferredVersionId ||
          data.versions.find((v) => !v.isOriginal)?.id ||
          data.versions[0]?.id ||
          '';
        setVersionId(initial);
        const initialVer = data.versions.find((v) => v.id === initial) || data.versions[0];
        setActiveSubIndex(
          initialVer ? pickDefaultSubtitleIndex(initialVer.subtitles, getPlaybackPrefs()) : null
        );
        setSubOffsetSec(0);
        if (data.progress && !data.progress.isCompleted && data.progress.positionSeconds > 5) {
          resumeTimeRef.current = data.progress.positionSeconds;
        }
      })
      .catch((err) => {
        if (isOfflineError(err)) setOfflineError(true);
      });
  }, [id, searchParams, consumeResumeState, closeMiniPlayer]);

  const currentVersion: MediaVersionDto | undefined =
    item?.versions.find((v) => v.id === versionId) || item?.versions[0];

  const originalVersion = item?.versions.find((v) => v.isOriginal);
  const upscaledVersion = item?.versions.find((v) => !v.isOriginal);

  // Attach video source (Direct Play or HLS.js)
  useEffect(() => {
    if (splitCompare) return;
    const video = videoRef.current;
    if (!video || !currentVersion) return;

    if (hlsRef.current) {
      hlsRef.current.destroy();
      hlsRef.current = null;
    }

    const seekOnLoad = () => {
      if (resumeTimeRef.current > 0) {
        video.currentTime = resumeTimeRef.current;
      }
      const restored = restoredPlaybackRef.current;
      if (restored) {
        video.volume = restored.volume;
        video.muted = restored.muted;
        video.playbackRate = playbackSpeed;
        restoredPlaybackRef.current = null;
        if (restored.wasPlaying) {
          video.play().catch(() => {});
        }
      } else {
        video.play().catch(() => {});
      }
    };

    if (streamMode === 'direct' && audioTrack === 0) {
      video.src = api.directStreamUrl(currentVersion.id);
      video.addEventListener('loadedmetadata', seekOnLoad, { once: true });
    } else {
      const quality = streamMode === 'direct' ? '1080p' : streamMode.replace('hls-', '');
      const hlsUrl = api.hlsStreamUrl(currentVersion.id, quality, audioTrack);
      if (Hls.isSupported()) {
        const hls = new Hls({ enableWorker: true });
        hlsRef.current = hls;
        hls.loadSource(hlsUrl);
        hls.attachMedia(video);
        hls.on(Hls.Events.MANIFEST_PARSED, seekOnLoad);
      } else if (video.canPlayType('application/vnd.apple.mpegurl')) {
        video.src = hlsUrl;
        video.addEventListener('loadedmetadata', seekOnLoad, { once: true });
      }
    }

    return () => {
      video.removeEventListener('loadedmetadata', seekOnLoad);
      if (hlsRef.current) {
        hlsRef.current.destroy();
        hlsRef.current = null;
      }
    };
  }, [currentVersion?.id, streamMode, audioTrack, splitCompare]);

  // Track native Picture-in-Picture state & exit cleanly when leaving PlayerPage
  useEffect(() => {
    const video = videoRef.current;
    if (!video || splitCompare) {
      setInPip(false);
      return;
    }
    const onEnterPip = () => setInPip(true);
    const onLeavePip = () => setInPip(false);
    video.addEventListener('enterpictureinpicture', onEnterPip);
    video.addEventListener('leavepictureinpicture', onLeavePip);
    return () => {
      video.removeEventListener('enterpictureinpicture', onEnterPip);
      video.removeEventListener('leavepictureinpicture', onLeavePip);
    };
  }, [item?.id, currentVersion?.id, splitCompare]);

  useEffect(() => {
    return () => {
      if (videoRef.current && document.pictureInPictureElement === videoRef.current) {
        document.exitPictureInPicture().catch(() => {});
      }
    };
  }, []);

  // Apply playback speed
  useEffect(() => {
    if (videoRef.current) videoRef.current.playbackRate = playbackSpeed;
  }, [playbackSpeed, currentVersion?.id]);

  // Sleep timer countdown (30m / 60m)
  useEffect(() => {
    if (!sleepEndsAt) return;
    const t = window.setInterval(() => {
      if (Date.now() >= sleepEndsAt) {
        videoRef.current?.pause();
        setSleepMode('off');
        setSleepEndsAt(null);
        flashHud('Sleep timer paused playback');
      }
    }, 3000);
    return () => window.clearInterval(t);
  }, [sleepEndsAt]);

  // Load Trickplay storyboard sprite sheet lazily in background (skipped in Lightweight UI Mode)
  useEffect(() => {
    if (!currentVersion?.id || lightweightUi) {
      setStoryboard(null);
      return;
    }
    setStoryboard(null);
    api.getStoryboard(currentVersion.id).then(setStoryboard).catch(() => {});
  }, [currentVersion?.id, lightweightUi]);

  const handleSubtitleDrop = async (e: React.DragEvent) => {
    e.preventDefault();
    setDragSubOver(false);
    if (!currentVersion) return;
    const file = Array.from(e.dataTransfer.files).find((f) => /\.(srt|vtt)$/i.test(f.name));
    if (!file) {
      flashHud('Drop a .srt or .vtt subtitle file');
      return;
    }
    try {
      const added = await api.uploadSubtitle(currentVersion.id, file);
      if (item) {
        const refreshed = await api.getItemDetail(item.id);
        setItem(refreshed);
      }
      setActiveSubIndex(added.index);
      flashHud(`Loaded ${file.name}`);
    } catch {
      flashHud('Subtitle upload failed');
    }
  };

  // Ensure dynamically attached subtitle track is actively shown in Chromium/Edge
  useEffect(() => {
    const video = videoRef.current;
    if (!video || activeSubIndex === null) return;
    const enableTrack = () => {
      for (let i = 0; i < video.textTracks.length; i++) {
        video.textTracks[i].mode = i === 0 ? 'showing' : 'disabled';
      }
    };
    enableTrack();
    const t = window.setTimeout(enableTrack, 250);
    return () => window.clearTimeout(t);
  }, [activeSubIndex, currentVersion?.id, splitCompare]);

  // Apply subtitle timing offset dynamically to loaded WebVTT cues
  useEffect(() => {
    const video = videoRef.current;
    if (!video || activeSubIndex === null) return;
    const applyOffset = () => {
      const track = video.textTracks[0];
      if (!track || !track.cues) return;
      for (let i = 0; i < track.cues.length; i++) {
        const cue = track.cues[i] as VTTCue & { _origStart?: number; _origEnd?: number };
        if (cue._origStart === undefined) {
          if (subOffsetSec === 0) continue;
          cue._origStart = cue.startTime;
          cue._origEnd = cue.endTime;
        }
        cue.startTime = Math.max(0, cue._origStart + subOffsetSec);
        cue.endTime = Math.max(0.1, (cue._origEnd ?? cue._origStart + 2) + subOffsetSec);
      }
    };
    const t = window.setTimeout(applyOffset, 400);
    return () => window.clearTimeout(t);
  }, [activeSubIndex, subOffsetSec]);

  // Periodic watch progress sync (skips redundant SQLite writes while paused)
  useEffect(() => {
    if (!item || !currentVersion) return;
    let lastSyncedPos = -1;
    const sync = (force = false) => {
      const video = videoRef.current;
      if (!video || !video.duration || Number.isNaN(video.duration)) return;
      if (!force && video.paused && Math.abs(video.currentTime - lastSyncedPos) < 0.5) return;
      lastSyncedPos = video.currentTime;
      api
        .updateProgress(item.id, {
          positionSeconds: video.currentTime,
          durationSeconds: video.duration,
          preferredVersionId: currentVersion.id
        })
        .catch(() => {});
    };
    const timer = window.setInterval(() => sync(false), 10000);
    return () => {
      window.clearInterval(timer);
      sync(true);
    };
  }, [item?.id, currentVersion?.id]);

  // Auto-play Next Episode countdown tick
  useEffect(() => {
    if (upNextCountdown === null || !item?.nextEpisodeId) return;
    if (upNextCountdown <= 0) {
      navigate(`/play/${item.nextEpisodeId}`);
      return;
    }
    const t = window.setTimeout(() => setUpNextCountdown((c) => (c !== null ? c - 1 : null)), 1000);
    return () => window.clearTimeout(t);
  }, [upNextCountdown, item?.nextEpisodeId, navigate]);

  // Watch Together LAN Sync connection
  const joinWatchParty = async (code: string) => {
    const clean = code.trim().toUpperCase();
    if (!clean) return;
    const token = getToken() || '';
    const conn = new signalR.HubConnectionBuilder()
      .withUrl(`/hubs/events?access_token=${encodeURIComponent(token)}`)
      .withAutomaticReconnect()
      .build();

    conn.on('WatchRoomEvent', (ev: { type: string; displayName: string }) => {
      setPartyStatus(`${ev.displayName} ${ev.type} the room`);
    });

    conn.on('WatchRoomSync', (sync: { mediaItemId: string; positionSeconds: number; isPlaying: boolean; senderName: string }) => {
      const v = videoRef.current;
      if (!v) return;
      suppressSyncRef.current = true;
      if (Math.abs(v.currentTime - sync.positionSeconds) > 1.2) {
        v.currentTime = sync.positionSeconds;
      }
      if (sync.isPlaying && v.paused) v.play().catch(() => {});
      else if (!sync.isPlaying && !v.paused) v.pause();
      setPartyStatus(`Synced with ${sync.senderName}`);
      window.setTimeout(() => (suppressSyncRef.current = false), 300);
    });

    await conn.start();
    await conn.invoke('JoinWatchRoom', clean, user?.displayName || 'Guest');
    partyConnRef.current = conn;
    setJoinedRoom(clean);
    setRoomCode(clean);
    setPartyStatus(`Connected to room ${clean}`);
  };

  const leaveWatchParty = async () => {
    if (partyConnRef.current && joinedRoom) {
      try {
        await partyConnRef.current.invoke('LeaveWatchRoom', joinedRoom, user?.displayName || 'Guest');
        await partyConnRef.current.stop();
      } catch { }
    }
    partyConnRef.current = null;
    setJoinedRoom(null);
    setPartyStatus(null);
  };

  useEffect(() => {
    return () => {
      if (partyConnRef.current) partyConnRef.current.stop();
    };
  }, []);

  const broadcastPartySync = (isPlaying: boolean) => {
    if (!joinedRoom || !partyConnRef.current || !item || suppressSyncRef.current) return;
    const pos = videoRef.current?.currentTime ?? 0;
    partyConnRef.current.invoke('SyncPlayback', joinedRoom, item.id, pos, isPlaying, user?.displayName || 'Host').catch(() => {});
  };

  const switchVersion = (newVersionId: string) => {
    if (videoRef.current) resumeTimeRef.current = videoRef.current.currentTime;
    setVersionId(newVersionId);
  };

  const toggleOriginalVsUpscaled = () => {
    if (!originalVersion || !upscaledVersion) return;
    switchVersion(currentVersion?.id === upscaledVersion.id ? originalVersion.id : upscaledVersion.id);
  };

  const chapters: ChapterDto[] = currentVersion?.chapters ?? [];
  const activeIntroChapter = chapters.find(
    (c) => INTRO_REGEX.test(c.title) && currentTime >= c.startSeconds && currentTime < c.endSeconds - 1
  );

  const skipIntro = () => {
    const v = videoRef.current;
    if (!v) return;
    if (activeIntroChapter) {
      v.currentTime = activeIntroChapter.endSeconds;
    } else {
      v.currentTime = Math.min(v.duration || v.currentTime + 85, v.currentTime + 85);
    }
  };

  const enterMiniPlayer = () => {
    if (!item || !currentVersion || splitCompare) return;
    const v = videoRef.current;
    const snapshot = {
      item,
      versionId: currentVersion.id,
      streamMode,
      audioTrack,
      activeSubIndex,
      subOffsetSec,
      playbackSpeed,
      currentTime: v ? v.currentTime : currentTime,
      volume: v ? v.volume : 1,
      muted: v ? v.muted : false,
      wasPlaying: v ? !v.paused : false
    };
    if (v && document.pictureInPictureElement === v) {
      document.exitPictureInPicture().catch(() => {});
    }
    if (document.fullscreenElement) {
      document.exitFullscreen().catch(() => {});
    }
    if (joinedRoom) {
      void leaveWatchParty();
    }
    openMiniPlayer(snapshot);
    navigate(getReturnPath(item));
  };

  const togglePip = () => {
    const v = videoRef.current;
    if (!pipSupported || splitCompare || !v) return;
    if (document.pictureInPictureElement === v) {
      document.exitPictureInPicture().catch(() => {});
      flashHud('Exited Picture-in-Picture');
    } else {
      v.requestPictureInPicture()
        .then(() => flashHud('Picture-in-Picture'))
        .catch(() => flashHud('Picture-in-Picture unavailable'));
    }
  };

  const keyHandlerRef = useRef<(e: KeyboardEvent) => void>(() => {});
  keyHandlerRef.current = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement)?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
      if (e.ctrlKey || e.metaKey || e.altKey) return;

      const v = videoRef.current;
      const key = e.key.toLowerCase();

      if (e.key === '?') {
        e.preventDefault();
        setShowShortcuts((s) => !s);
        return;
      }
      if (e.key === 'Escape') {
        if (showShortcuts) {
          setShowShortcuts(false);
          return;
        }
        navigate(-1);
        return;
      }
      if (key === 'i' && !splitCompare) {
        e.preventDefault();
        enterMiniPlayer();
        return;
      }
      if (key === 'p' && !splitCompare && pipSupported) {
        e.preventDefault();
        togglePip();
        return;
      }
      if (key === 'v') {
        toggleOriginalVsUpscaled();
        flashHud('Switched version');
        return;
      }
      if (key === 'c' && originalVersion && upscaledVersion) {
        if (v) resumeTimeRef.current = v.currentTime;
        setSplitCompare((s) => !s);
        return;
      }
      if (key === 's') {
        skipIntro();
        flashHud(activeIntroChapter ? `Skipped ${activeIntroChapter.title}` : '+85s');
        return;
      }
      if (key === 'n' && item?.nextEpisodeId) {
        navigate(`/play/${item.nextEpisodeId}`);
        return;
      }

      if (!v || splitCompare) return;

      if (e.key === ' ' || key === 'k') {
        e.preventDefault();
        if (v.paused) {
          v.play().catch(() => {});
          flashHud('Play');
        } else {
          v.pause();
          flashHud('Paused');
        }
      } else if (key === 'j') {
        v.currentTime = Math.max(0, v.currentTime - 10);
        flashHud('-10s');
      } else if (key === 'l') {
        v.currentTime = Math.min(v.duration || v.currentTime + 10, v.currentTime + 10);
        flashHud('+10s');
      } else if (e.key === 'ArrowLeft') {
        e.preventDefault();
        v.currentTime = Math.max(0, v.currentTime - 5);
        flashHud('-5s');
      } else if (e.key === 'ArrowRight') {
        e.preventDefault();
        v.currentTime = Math.min(v.duration || v.currentTime + 5, v.currentTime + 5);
        flashHud('+5s');
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        v.volume = Math.min(1, +(v.volume + 0.1).toFixed(2));
        v.muted = false;
        flashHud(`Volume ${Math.round(v.volume * 100)}%`);
      } else if (e.key === 'ArrowDown') {
        e.preventDefault();
        v.volume = Math.max(0, +(v.volume - 0.1).toFixed(2));
        flashHud(`Volume ${Math.round(v.volume * 100)}%`);
      } else if (key === 'm') {
        v.muted = !v.muted;
        flashHud(v.muted ? 'Muted' : `Volume ${Math.round(v.volume * 100)}%`);
      } else if (key === 'f') {
        e.preventDefault();
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        else document.documentElement.requestFullscreen?.().catch(() => {});
      } else if (/^[0-9]$/.test(e.key) && v.duration > 0) {
        const pct = Number(e.key) * 10;
        v.currentTime = (v.duration * pct) / 100;
        flashHud(`${pct}%`);
      }
  };

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => keyHandlerRef.current(e);
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  if ((!item || !currentVersion) && (offlineError || eventsOffline)) {
    return <ServerOfflineState fullScreen onRetry={() => navigate(0)} />;
  }

  if (!item || !currentVersion) {
    return <div className="min-h-screen bg-black flex items-center justify-center text-slate-400">Loading player...</div>;
  }

  const hasComparison = Boolean(originalVersion && upscaledVersion);

  return (
    <div
      onDragOver={(e) => {
        e.preventDefault();
        if (!dragSubOver) setDragSubOver(true);
      }}
      onDragLeave={() => setDragSubOver(false)}
      onDrop={handleSubtitleDrop}
      className="fixed inset-0 bg-black flex flex-col select-none"
    >
      {dragSubOver && (
        <div className="pointer-events-none fixed inset-0 z-50 flex items-center justify-center bg-indigo-950/75 backdrop-blur-sm border-4 border-dashed border-indigo-400">
          <div className="flex flex-col items-center gap-2 text-white">
            <Upload className="h-10 w-10 text-indigo-300" />
            <span className="text-lg font-bold">Drop .srt or .vtt subtitle file to attach</span>
          </div>
        </div>
      )}
      {/* Top Bar */}
      <div className="absolute top-0 left-0 right-0 z-20 flex flex-wrap items-center justify-between gap-3 bg-gradient-to-b from-black/85 via-black/45 to-transparent px-5 py-4">
        <div className="flex items-center gap-3">
          <button
            onClick={() => navigate(-1)}
            className="rounded-xl bg-white/10 hover:bg-white/20 p-2 text-white backdrop-blur"
          >
            <ArrowLeft className="h-5 w-5" />
          </button>
          <div>
            <div className="text-sm font-bold text-white flex items-center gap-2">
              {item.seriesTitle ? `${item.seriesTitle} · S${item.seasonNumber}E${item.episodeNumber} · ` : ''}
              {item.title}
              {!currentVersion.isOriginal && (
                <span className="inline-flex items-center gap-1 rounded-full bg-indigo-600/90 px-2 py-0.5 text-[10px] font-semibold">
                  <Sparkles className="h-3 w-3" /> {currentVersion.label}
                </span>
              )}
            </div>
            <div className="text-xs text-slate-300">
              {currentVersion.width}×{currentVersion.height} · {currentVersion.videoCodec.toUpperCase()}
              {partyStatus && <span className="ml-2 text-emerald-400">· {partyStatus}</span>}
            </div>
          </div>
        </div>

        {/* Controls */}
        <div className="flex flex-wrap items-center gap-2">
          {hasComparison && (
            <>
              <button
                onClick={() => {
                  if (videoRef.current) resumeTimeRef.current = videoRef.current.currentTime;
                  setSplitCompare((s) => !s);
                }}
                className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-semibold ${
                  splitCompare ? 'bg-indigo-600 text-white' : 'bg-white/15 hover:bg-white/25 text-white'
                }`}
              >
                <Columns2 className="h-3.5 w-3.5" /> Split Compare
              </button>
              {!splitCompare && (
                <button
                  onClick={toggleOriginalVsUpscaled}
                  title="Toggle Original vs Upscaled (V)"
                  className="inline-flex items-center gap-1.5 rounded-lg bg-fuchsia-600/80 hover:bg-fuchsia-500 px-3 py-1.5 text-xs font-semibold text-white"
                >
                  <Repeat className="h-3.5 w-3.5" />
                  {currentVersion.isOriginal ? 'Upscaled (V)' : 'Original (V)'}
                </button>
              )}
            </>
          )}

          {!splitCompare && item.versions.length > 1 && (
            <select
              value={currentVersion.id}
              onChange={(e) => switchVersion(e.target.value)}
              className="rounded-lg bg-black/70 border border-white/20 px-2.5 py-1.5 text-xs text-white"
            >
              {item.versions.map((v) => (
                <option key={v.id} value={v.id}>
                  {v.label} ({v.height}p)
                </option>
              ))}
            </select>
          )}

          {!splitCompare && (
            <select
              value={streamMode}
              onChange={(e) => {
                if (videoRef.current) resumeTimeRef.current = videoRef.current.currentTime;
                setStreamMode(e.target.value as typeof streamMode);
              }}
              className="rounded-lg bg-black/70 border border-white/20 px-2.5 py-1.5 text-xs text-white"
            >
              <option value="direct">Direct Play</option>
              <option value="hls-1080p">Transcode 1080p</option>
              <option value="hls-720p">Transcode 720p</option>
              <option value="hls-480p">Transcode 480p</option>
            </select>
          )}

          {/* Dual-Audio Track Switcher (Sub / Dub) */}
          {!splitCompare && currentVersion.audioTracks.length > 1 && (
            <div className="inline-flex items-center gap-1 rounded-lg bg-black/70 border border-white/20 px-2 py-1">
              <Volume2 className="h-3.5 w-3.5 text-indigo-300" />
              <select
                value={audioTrack}
                onChange={(e) => {
                  if (videoRef.current) resumeTimeRef.current = videoRef.current.currentTime;
                  setAudioTrack(Number(e.target.value));
                  flashHud('Switching audio track...');
                }}
                className="bg-transparent text-xs text-white focus:outline-none"
              >
                {currentVersion.audioTracks.map((a) => (
                  <option key={a.index} value={a.index} className="bg-black">
                    {a.title} ({a.codec.toUpperCase()})
                  </option>
                ))}
              </select>
            </div>
          )}

          {/* Compact Options Popover: Live WebGL Enhance, Playback Speed, Sleep Timer */}
          {!splitCompare && (
            <div className="relative">
              <button
                onClick={() => setOptionsOpen((o) => !o)}
                className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-semibold border ${
                  liveEnhance > 0 || sleepMode !== 'off' || playbackSpeed !== 1
                    ? 'bg-indigo-600/80 border-indigo-400 text-white'
                    : 'bg-black/70 border-white/20 text-white hover:bg-white/15'
                }`}
              >
                <Sliders className="h-3.5 w-3.5" />
                {liveEnhance > 0 ? 'Enhanced' : sleepMode !== 'off' ? 'Sleep' : 'Options'}
              </button>
              {optionsOpen && (
                <div className="absolute right-0 mt-2 w-64 rounded-xl bg-surface border border-white/15 shadow-2xl p-3.5 space-y-3.5 text-xs">
                  <div>
                    <div className="flex items-center gap-1.5 font-semibold text-indigo-300 mb-1.5">
                      <Sparkles className="h-3.5 w-3.5" /> Live WebGL Enhance
                    </div>
                    <div className="grid grid-cols-3 gap-1">
                      {([
                        [0, 'Off'],
                        [0.45, 'Film'],
                        [0.85, 'Anime']
                      ] as const).map(([val, lbl]) => (
                        <button
                          key={lbl}
                          disabled={lightweightUi}
                          onClick={() => {
                            setLiveEnhance(val);
                            flashHud(val === 0 ? 'Live Enhance Off' : `Live Enhance: ${lbl}`);
                          }}
                          className={`rounded-lg py-1 font-semibold disabled:opacity-40 disabled:cursor-not-allowed ${
                            liveEnhance === val && !lightweightUi ? 'bg-indigo-600 text-white' : 'bg-white/10 text-slate-300 hover:bg-white/15'
                          }`}
                        >
                          {lbl}
                        </button>
                      ))}
                    </div>
                    {lightweightUi && (
                      <div className="mt-1 text-[10px] text-slate-400">Disabled while Lightweight UI Mode is enabled</div>
                    )}
                  </div>

                  <div>
                    <div className="font-semibold text-slate-300 mb-1.5">Playback Speed</div>
                    <div className="grid grid-cols-5 gap-1">
                      {[0.75, 1, 1.25, 1.5, 2].map((spd) => (
                        <button
                          key={spd}
                          onClick={() => {
                            setPlaybackSpeed(spd);
                            flashHud(`${spd}× speed`);
                          }}
                          className={`rounded-lg py-1 font-semibold ${
                            playbackSpeed === spd ? 'bg-indigo-600 text-white' : 'bg-white/10 text-slate-300 hover:bg-white/15'
                          }`}
                        >
                          {spd}×
                        </button>
                      ))}
                    </div>
                  </div>

                  <div>
                    <div className="flex items-center gap-1.5 font-semibold text-slate-300 mb-1.5">
                      <Moon className="h-3.5 w-3.5 text-amber-300" /> Sleep Timer
                    </div>
                    <div className="grid grid-cols-2 gap-1">
                      {([
                        ['off', 'Off'],
                        ['episode', 'After Episode'],
                        ['30', '30 min'],
                        ['60', '60 min']
                      ] as const).map(([m, lbl]) => (
                        <button
                          key={m}
                          onClick={() => {
                            setSleepMode(m);
                            setSleepEndsAt(m === '30' ? Date.now() + 30 * 60000 : m === '60' ? Date.now() + 60 * 60000 : null);
                            flashHud(`Sleep timer: ${lbl}`);
                          }}
                          className={`rounded-lg py-1 font-semibold ${
                            sleepMode === m ? 'bg-amber-500/80 text-black' : 'bg-white/10 text-slate-300 hover:bg-white/15'
                          }`}
                        >
                          {lbl}
                        </button>
                      ))}
                    </div>
                  </div>
                </div>
              )}
            </div>
          )}

          {/* Chapters Dropdown */}
          {!splitCompare && chapters.length > 0 && (
            <div className="relative">
              <button
                onClick={() => setChaptersOpen((o) => !o)}
                className="inline-flex items-center gap-1 rounded-lg bg-black/70 border border-white/20 px-2.5 py-1.5 text-xs text-white hover:bg-white/15"
              >
                <ListVideo className="h-3.5 w-3.5" /> Chapters
              </button>
              {chaptersOpen && (
                <div className="absolute right-0 mt-2 w-60 max-h-64 overflow-y-auto rounded-xl bg-surface border border-white/15 shadow-2xl py-1 text-xs">
                  {chapters.map((ch, idx) => (
                    <button
                      key={idx}
                      onClick={() => {
                        if (videoRef.current) videoRef.current.currentTime = ch.startSeconds;
                        setChaptersOpen(false);
                      }}
                      className="w-full flex items-center justify-between px-3 py-2 text-left text-slate-200 hover:bg-white/10"
                    >
                      <span className="truncate">{ch.title}</span>
                      <span className="text-slate-400 font-mono text-[10px]">
                        {Math.floor(ch.startSeconds / 60)}:{String(Math.floor(ch.startSeconds % 60)).padStart(2, '0')}
                      </span>
                    </button>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* Subtitles + Sync Offset Popover */}
          {!splitCompare && currentVersion.subtitles.length > 0 && (
            <div className="relative">
              <button
                onClick={() => setSubMenuOpen((o) => !o)}
                className="inline-flex items-center gap-1 rounded-lg bg-black/70 border border-white/20 px-2.5 py-1.5 text-xs text-white hover:bg-white/15"
              >
                <Subtitles className="h-3.5 w-3.5" /> Subtitles
              </button>
              {subMenuOpen && (
                <div className="absolute right-0 mt-2 w-64 rounded-xl bg-surface border border-white/15 shadow-2xl p-3 space-y-3 text-xs">
                  <select
                    value={activeSubIndex ?? ''}
                    onChange={(e) => setActiveSubIndex(e.target.value === '' ? null : Number(e.target.value))}
                    className="w-full rounded-lg bg-obsidian border border-white/15 px-2.5 py-1.5 text-white"
                  >
                    <option value="">Off</option>
                    {currentVersion.subtitles.map((s) => (
                      <option key={s.index} value={s.index}>
                        {s.title}
                      </option>
                    ))}
                  </select>
                  <div className="flex items-center justify-between">
                    <span className="text-slate-400">Sync Offset</span>
                    <div className="flex items-center gap-1">
                      <button onClick={() => setSubOffsetSec((v) => +(v - 0.25).toFixed(2))} className="rounded bg-white/10 px-2 py-0.5">-</button>
                      <span className="w-12 text-center font-mono text-white">{subOffsetSec >= 0 ? `+${subOffsetSec}s` : `${subOffsetSec}s`}</span>
                      <button onClick={() => setSubOffsetSec((v) => +(v + 0.25).toFixed(2))} className="rounded bg-white/10 px-2 py-0.5">+</button>
                    </div>
                  </div>
                  <div className="flex items-center justify-between">
                    <span className="text-slate-400">Size</span>
                    <div className="flex gap-1">
                      {(['auto', 'sm', 'md', 'lg'] as const).map((sz) => (
                        <button
                          key={sz}
                          onClick={() => {
                            setSubFontSize(sz);
                            savePlaybackPrefs({ subtitleSize: sz });
                          }}
                          className={`rounded px-2 py-0.5 uppercase ${subFontSize === sz ? 'bg-indigo-600 text-white' : 'bg-white/10 text-slate-300'}`}
                        >
                          {sz}
                        </button>
                      ))}
                    </div>
                  </div>
                </div>
              )}
            </div>
          )}

          {/* Watch Together LAN Sync */}
          {!splitCompare && (
            <div className="relative">
              <button
                onClick={() => setPartyOpen((o) => !o)}
                className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-semibold border ${
                  joinedRoom ? 'bg-emerald-600/80 border-emerald-400 text-white' : 'bg-black/70 border-white/20 text-white hover:bg-white/15'
                }`}
              >
                <Users className="h-3.5 w-3.5" /> {joinedRoom ? `Room ${joinedRoom}` : 'Watch Together'}
              </button>
              {partyOpen && (
                <div className="absolute right-0 mt-2 w-64 rounded-xl bg-surface border border-white/15 shadow-2xl p-3 space-y-2.5 text-xs">
                  <div className="font-semibold text-white">LAN Watch Party</div>
                  <p className="text-[11px] text-slate-400">
                    Join the same 4-letter code on another device on your Wi-Fi to sync play/pause & seeking.
                  </p>
                  {joinedRoom ? (
                    <button
                      onClick={leaveWatchParty}
                      className="w-full rounded-lg bg-red-500/20 hover:bg-red-500/30 py-1.5 font-semibold text-red-200"
                    >
                      Leave Room {joinedRoom}
                    </button>
                  ) : (
                    <div className="flex gap-1.5">
                      <input
                        value={roomCode}
                        onChange={(e) => setRoomCode(e.target.value.toUpperCase())}
                        placeholder="e.g. LUNA"
                        maxLength={8}
                        className="flex-1 rounded-lg bg-obsidian border border-white/15 px-2.5 py-1.5 text-white font-mono uppercase"
                      />
                      <button
                        onClick={() => joinWatchParty(roomCode || Math.random().toString(36).slice(2, 6).toUpperCase())}
                        className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3 py-1.5 font-semibold text-white"
                      >
                        Join
                      </button>
                    </div>
                  )}
                </div>
              )}
            </div>
          )}

          {!splitCompare && (
            <>
              <button
                onClick={enterMiniPlayer}
                title="Minimize to Mini-Player (I)"
                className="inline-flex items-center gap-1 rounded-lg bg-black/70 border border-white/20 px-2.5 py-1.5 text-xs text-white hover:bg-white/15"
              >
                <Minimize2 className="h-3.5 w-3.5" /> Mini-Player
              </button>
              {pipSupported && (
                <button
                  onClick={togglePip}
                  title="Pop out Picture-in-Picture (P)"
                  className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs border ${
                    inPip
                      ? 'bg-indigo-600/80 border-indigo-400 text-white'
                      : 'bg-black/70 border-white/20 text-white hover:bg-white/15'
                  }`}
                >
                  <PictureInPicture2 className="h-3.5 w-3.5" /> PiP
                </button>
              )}
            </>
          )}

          {item.nextEpisodeId && (
            <button
              onClick={() => navigate(`/play/${item.nextEpisodeId}`)}
              className="inline-flex items-center gap-1.5 rounded-lg bg-white/15 hover:bg-white/25 px-3 py-1.5 text-xs font-semibold text-white"
            >
              Next <SkipForward className="h-3.5 w-3.5" />
            </button>
          )}
        </div>
      </div>

      {/* Main Viewport: Either Split-Screen Before/After OR Standard Cinema Player */}
      {splitCompare && originalVersion && upscaledVersion ? (
        <div className="flex-1 flex items-center justify-center p-4 pt-20">
          <SplitComparePlayer
            originalUrl={api.directStreamUrl(originalVersion.id)}
            upscaledUrl={api.directStreamUrl(upscaledVersion.id)}
            originalLabel={originalVersion.label}
            upscaledLabel={upscaledVersion.label}
            initialTime={resumeTimeRef.current}
            loop={false}
            className="h-full w-full max-h-[85vh]"
          />
        </div>
      ) : (
        <>
          {subFontSize !== 'auto' && (
            <style>{`video::cue { font-size: ${
              subFontSize === 'sm'
                ? 'clamp(1.1rem, 3vh, 2rem)'
                : subFontSize === 'lg'
                  ? 'clamp(1.9rem, 5.5vh, 3.8rem)'
                  : 'clamp(1.5rem, 4.2vh, 2.8rem)'
            }; }`}</style>
          )}
          <video
            ref={videoRef}
            controls
            crossOrigin="anonymous"
            onTimeUpdate={(e) => {
              const v = e.currentTarget;
              if (Math.abs(v.currentTime - currentTime) >= 0.5 || v.currentTime === 0) {
                setCurrentTime(v.currentTime);
              }
              if (
                item.nextEpisodeId &&
                !upNextCancelled &&
                upNextCountdown === null &&
                v.duration > 30 &&
                v.duration - v.currentTime <= 10
              ) {
                setUpNextCountdown(8);
              }
            }}
            onPlay={() => broadcastPartySync(true)}
            onPause={() => broadcastPartySync(false)}
            onSeeked={() => broadcastPartySync(!(videoRef.current?.paused ?? true))}
            onEnded={() => {
              if (sleepMode === 'episode') {
                setSleepMode('off');
                flashHud('Sleep timer: stopped after episode');
                return;
              }
              if (item.nextEpisodeId && !upNextCancelled && upNextCountdown === null) {
                setUpNextCountdown(5);
              }
            }}
            className="h-full w-full object-contain bg-black"
          >
            {activeSubIndex !== null && (
              <track
                kind="subtitles"
                default
                src={api.subtitleUrl(currentVersion.id, activeSubIndex)}
                label="Subtitles"
              />
            )}
          </video>

          {/* Optional WebGL2 Real-Time Enhance Overlay */}
          <LiveEnhanceCanvas videoRef={videoRef} enabled={liveEnhance > 0 && !inPip && !lightweightUi} strength={liveEnhance || 0.75} />

          {/* Native Picture-in-Picture Active Placeholder */}
          {inPip && (
            <div className="pointer-events-auto fixed inset-0 z-10 flex items-center justify-center bg-black/70">
              <div className="flex flex-col items-center gap-3 rounded-2xl bg-surface/95 border border-white/15 px-6 py-5 shadow-2xl text-center">
                <PictureInPicture2 className="h-8 w-8 text-indigo-400" />
                <div>
                  <div className="text-sm font-semibold text-white">Playing in Picture-in-Picture</div>
                  <div className="text-xs text-slate-400 mt-0.5">Video is floating in a separate window</div>
                </div>
                <button
                  onClick={togglePip}
                  className="rounded-xl bg-indigo-600 hover:bg-indigo-500 px-4 py-2 text-xs font-semibold text-white"
                >
                  Return to Player
                </button>
              </div>
            </div>
          )}

          {/* Trickplay Hover Storyboard Scrub Strip */}
          {storyboard && (
            <div
              onMouseMove={(e) => {
                const rect = e.currentTarget.getBoundingClientRect();
                setHoverPct(Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width)));
              }}
              onMouseLeave={() => setHoverPct(null)}
              onClick={(e) => {
                const rect = e.currentTarget.getBoundingClientRect();
                const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
                if (videoRef.current && videoRef.current.duration > 0) {
                  videoRef.current.currentTime = pct * videoRef.current.duration;
                }
              }}
              className="absolute bottom-14 left-6 right-6 z-20 h-3 flex items-center cursor-pointer group"
              title="Hover for scene preview · click to seek"
            >
              <div className="w-full h-1 rounded-full bg-white/15 group-hover:h-1.5 transition-all overflow-hidden">
                <div
                  className="h-full bg-indigo-400"
                  style={{ width: `${storyboard.durationSeconds > 0 ? Math.min(100, (currentTime / storyboard.durationSeconds) * 100) : 0}%` }}
                />
              </div>

              {hoverPct !== null && (() => {
                const hoverTime = hoverPct * storyboard.durationSeconds;
                const tileIdx = Math.min(storyboard.totalTiles - 1, Math.floor(hoverTime / storyboard.intervalSeconds));
                const col = tileIdx % storyboard.columns;
                const row = Math.floor(tileIdx / storyboard.columns);
                return (
                  <div
                    style={{ left: `${Math.max(8, Math.min(92, hoverPct * 100))}%` }}
                    className="pointer-events-none absolute bottom-5 -translate-x-1/2 rounded-lg overflow-hidden border border-white/25 shadow-2xl bg-black"
                  >
                    <div
                      style={{
                        width: storyboard.tileWidth,
                        height: storyboard.tileHeight,
                        backgroundImage: `url(${storyboard.imageUrl})`,
                        backgroundPosition: `-${col * storyboard.tileWidth}px -${row * storyboard.tileHeight}px`,
                        backgroundSize: `${storyboard.columns * storyboard.tileWidth}px ${storyboard.rows * storyboard.tileHeight}px`
                      }}
                    />
                    <div className="bg-black/85 text-center text-[10px] font-mono text-white py-0.5">
                      {Math.floor(hoverTime / 60)}:{String(Math.floor(hoverTime % 60)).padStart(2, '0')}
                    </div>
                  </div>
                );
              })()}
            </div>
          )}

          {/* Skip Intro / +85s Anime OP Floating Pill */}
          <button
            onClick={skipIntro}
            title="Skip Intro / +85s (Shortcut: S)"
            className={`absolute bottom-20 right-6 z-20 inline-flex items-center gap-1.5 rounded-xl px-4 py-2 text-xs font-bold shadow-xl backdrop-blur transition-all ${
              activeIntroChapter
                ? 'bg-indigo-600 hover:bg-indigo-500 text-white scale-105 ring-2 ring-indigo-300/60'
                : 'bg-black/60 hover:bg-black/85 border border-white/15 text-slate-200'
            }`}
          >
            <FastForward className="h-4 w-4" />
            {activeIntroChapter ? `Skip ${activeIntroChapter.title}` : '+85s Skip OP'}
          </button>

          {/* Auto-Play Next Episode Countdown Overlay */}
          {upNextCountdown !== null && item.nextEpisodeId && (
            <div className="absolute bottom-20 left-6 z-30 w-72 rounded-2xl bg-surface/95 backdrop-blur-xl border border-indigo-400/40 p-4 shadow-2xl space-y-3">
              <div className="flex items-center justify-between">
                <span className="text-xs font-semibold uppercase tracking-wider text-indigo-300">
                  Up Next in {upNextCountdown}s
                </span>
                <button
                  onClick={() => {
                    setUpNextCountdown(null);
                    setUpNextCancelled(true);
                  }}
                  className="text-slate-400 hover:text-white"
                >
                  <X className="h-4 w-4" />
                </button>
              </div>
              <div className="flex gap-2">
                <button
                  onClick={() => navigate(`/play/${item.nextEpisodeId}`)}
                  className="flex-1 rounded-xl bg-indigo-600 hover:bg-indigo-500 py-2 text-xs font-semibold text-white"
                >
                  Play Next Now
                </button>
                <button
                  onClick={() => {
                    setUpNextCountdown(null);
                    setUpNextCancelled(true);
                  }}
                  className="rounded-xl bg-white/10 hover:bg-white/20 px-3 py-2 text-xs text-slate-200"
                >
                  Cancel
                </button>
              </div>
            </div>
          )}
        </>
      )}

      {/* Brief Keyboard HUD Pill */}
      {hudText && (
        <div className="pointer-events-none fixed top-20 left-1/2 -translate-x-1/2 z-40 rounded-full bg-black/80 backdrop-blur border border-white/15 px-4 py-1.5 text-sm font-semibold text-white shadow-2xl">
          {hudText}
        </div>
      )}

      {/* Keyboard Shortcuts Cheat Sheet (?) */}
      {showShortcuts && (
        <div
          onClick={() => setShowShortcuts(false)}
          className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 backdrop-blur-sm p-4"
        >
          <div
            onClick={(e) => e.stopPropagation()}
            className="w-full max-w-md rounded-2xl bg-surface border border-white/15 p-6 shadow-2xl space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="font-semibold text-white">Player Keyboard Shortcuts</h3>
              <button onClick={() => setShowShortcuts(false)} className="text-slate-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="grid grid-cols-2 gap-y-2 gap-x-4 text-xs">
              {[
                ['Space / K', 'Play / Pause'],
                ['← / →', 'Seek -5s / +5s'],
                ['J / L', 'Seek -10s / +10s'],
                ['↑ / ↓', 'Volume ±10%'],
                ['M', 'Mute / Unmute'],
                ['F', 'Fullscreen'],
                ['0 – 9', 'Jump to 0%–90%'],
                ['S', 'Skip Intro / +85s'],
                ['V', 'Original ↔ Upscaled'],
                ['C', 'Split-Screen Compare'],
                ['I', 'Mini-Player'],
                ['P', 'Picture-in-Picture'],
                ['N', 'Next Episode'],
                ['Esc', 'Exit Player']
              ].map(([k, desc]) => (
                <div key={k} className="flex items-center justify-between gap-2">
                  <kbd className="rounded bg-obsidian border border-white/15 px-1.5 py-0.5 font-mono text-[11px] text-indigo-300">
                    {k}
                  </kbd>
                  <span className="text-slate-300 text-right">{desc}</span>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
