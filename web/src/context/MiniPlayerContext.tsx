import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useAuth } from './AuthContext';
import type { MediaItemDetailDto } from '../types';

export type StreamMode = 'direct' | 'hls-1080p' | 'hls-720p' | 'hls-480p';

export interface MiniPlayerSession {
  item: MediaItemDetailDto;
  versionId: string;
  streamMode: StreamMode;
  audioTrack: number;
  activeSubIndex: number | null;
  subOffsetSec: number;
  playbackSpeed: number;
  currentTime: number;
  volume: number;
  muted: boolean;
  wasPlaying: boolean;
}

interface MiniPlayerContextValue {
  session: MiniPlayerSession | null;
  openMiniPlayer: (next: MiniPlayerSession) => void;
  updateMiniPlayerSession: (updater: (prev: MiniPlayerSession | null) => MiniPlayerSession | null) => void;
  closeMiniPlayer: () => void;
  handoffToFullPlayer: (snapshot: MiniPlayerSession) => void;
  consumeResumeState: (itemId: string) => MiniPlayerSession | null;
  getReturnPath: (fallbackItem?: MediaItemDetailDto) => string;
}

const MiniPlayerContext = createContext<MiniPlayerContextValue | null>(null);

export const MiniPlayerProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { user } = useAuth();
  const location = useLocation();

  const [session, setSession] = useState<MiniPlayerSession | null>(null);
  const lastNonPlayerPathRef = useRef<string>('/');
  const pendingReturnRef = useRef<MiniPlayerSession | null>(null);
  const clearPendingTimerRef = useRef<number | null>(null);

  // Track the last non-player route in a ref so route changes cause zero extra re-renders
  useEffect(() => {
    if (!location.pathname.startsWith('/play/')) {
      lastNonPlayerPathRef.current = `${location.pathname}${location.search}`;
    }
  }, [location.pathname, location.search]);

  // Clear any active session when signing out
  useEffect(() => {
    if (!user) {
      setSession(null);
      pendingReturnRef.current = null;
    }
  }, [user]);

  useEffect(() => {
    return () => {
      if (clearPendingTimerRef.current) window.clearTimeout(clearPendingTimerRef.current);
    };
  }, []);

  const openMiniPlayer = useCallback((next: MiniPlayerSession) => {
    pendingReturnRef.current = null;
    setSession(next);
  }, []);

  const updateMiniPlayerSession = useCallback(
    (updater: (prev: MiniPlayerSession | null) => MiniPlayerSession | null) => {
      setSession((prev) => updater(prev));
    },
    []
  );

  const closeMiniPlayer = useCallback(() => {
    setSession(null);
  }, []);

  const handoffToFullPlayer = useCallback((snapshot: MiniPlayerSession) => {
    if (clearPendingTimerRef.current) {
      window.clearTimeout(clearPendingTimerRef.current);
      clearPendingTimerRef.current = null;
    }
    pendingReturnRef.current = snapshot;
    setSession(null);
  }, []);

  const consumeResumeState = useCallback((itemId: string): MiniPlayerSession | null => {
    const pending = pendingReturnRef.current;
    if (!pending || pending.item.id !== itemId) return null;
    if (clearPendingTimerRef.current) window.clearTimeout(clearPendingTimerRef.current);
    // Delay clearing slightly so React 18 StrictMode double-effects still see the handoff snapshot
    clearPendingTimerRef.current = window.setTimeout(() => {
      pendingReturnRef.current = null;
      clearPendingTimerRef.current = null;
    }, 250);
    return pending;
  }, []);

  const getReturnPath = useCallback((fallbackItem?: MediaItemDetailDto): string => {
    const last = lastNonPlayerPathRef.current;
    if (last && !last.startsWith('/play/')) return last;
    if (fallbackItem?.seriesId) return `/series/${fallbackItem.seriesId}`;
    if (fallbackItem) return `/item/${fallbackItem.id}`;
    return '/';
  }, []);

  const value = useMemo<MiniPlayerContextValue>(
    () => ({
      session,
      openMiniPlayer,
      updateMiniPlayerSession,
      closeMiniPlayer,
      handoffToFullPlayer,
      consumeResumeState,
      getReturnPath
    }),
    [session, openMiniPlayer, updateMiniPlayerSession, closeMiniPlayer, handoffToFullPlayer, consumeResumeState, getReturnPath]
  );

  return <MiniPlayerContext.Provider value={value}>{children}</MiniPlayerContext.Provider>;
};

export function useMiniPlayer(): MiniPlayerContextValue {
  const ctx = useContext(MiniPlayerContext);
  if (!ctx) throw new Error('useMiniPlayer must be used inside MiniPlayerProvider');
  return ctx;
}
