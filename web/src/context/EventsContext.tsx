import React, { createContext, useContext, useEffect, useMemo, useState } from 'react';
import * as signalR from '@microsoft/signalr';
import { getToken } from '../api';
import { useAuth } from './AuthContext';
import type { DownloadStatus, UpscaleJobStatus, VpnStatusDto } from '../types';

export interface LiveDownloadProgress {
  id: string;
  name: string;
  status: DownloadStatus;
  progressPercent: number;
  downloadedBytes: number;
  totalBytes: number;
  uploadedBytes: number;
  downloadSpeedBytesPerSec: number;
  uploadSpeedBytesPerSec: number;
  seeders: number;
  leechers: number;
  etaSeconds?: number;
  ratio: number;
  statusMessage?: string;
  errorMessage?: string;
}

export interface LiveUpscaleProgress {
  id: string;
  mediaItemId: string;
  status: UpscaleJobStatus;
  progressPercent: number;
  currentStage: string;
  currentFps: number;
  etaSeconds?: number;
  errorMessage?: string;
  resultVersionId?: string;
  assignedNodeName?: string;
}

export interface LiveScanProgress {
  libraryId: string;
  libraryName: string;
  current: number;
  total: number;
  file: string;
}

interface EventsContextValue {
  connected: boolean;
  reconnectCount: number;
  offline: boolean;
  upscaleProgress: Record<string, LiveUpscaleProgress>;
  downloadProgress: Record<string, LiveDownloadProgress>;
  vpnStatusEvent: VpnStatusDto | null;
  scanProgress: LiveScanProgress | null;
  lastLibraryUpdate: number;
  lastUpscaleComplete: number;
  lastDownloadUpdate: number;
}

const EventsContext = createContext<EventsContextValue>({
  connected: false,
  reconnectCount: 0,
  offline: false,
  upscaleProgress: {},
  downloadProgress: {},
  vpnStatusEvent: null,
  scanProgress: null,
  lastLibraryUpdate: 0,
  lastUpscaleComplete: 0,
  lastDownloadUpdate: 0
});

const TERMINAL_UPSCALE: Set<UpscaleJobStatus> = new Set(['Completed', 'Failed', 'Cancelled']);
const TERMINAL_DOWNLOAD: Set<DownloadStatus> = new Set(['Completed', 'Failed', 'Cancelled']);

function pruneProgressMap<T extends { status: string }>(
  next: Record<string, T>,
  terminalSet: Set<string>,
  maxEntries = 20
): Record<string, T> {
  const keys = Object.keys(next);
  if (keys.length <= maxEntries) return next;
  for (const k of keys) {
    if (Object.keys(next).length <= maxEntries) break;
    if (terminalSet.has(next[k].status)) delete next[k];
  }
  return next;
}

export const EventsProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { user } = useAuth();
  const [connected, setConnected] = useState(false);
  const [reconnectCount, setReconnectCount] = useState(0);
  const [offline, setOffline] = useState(typeof navigator !== 'undefined' ? !navigator.onLine : false);
  const [upscaleProgress, setUpscaleProgress] = useState<Record<string, LiveUpscaleProgress>>({});
  const [downloadProgress, setDownloadProgress] = useState<Record<string, LiveDownloadProgress>>({});
  const [vpnStatusEvent, setVpnStatusEvent] = useState<VpnStatusDto | null>(null);
  const [scanProgress, setScanProgress] = useState<LiveScanProgress | null>(null);
  const [lastLibraryUpdate, setLastLibraryUpdate] = useState(0);
  const [lastUpscaleComplete, setLastUpscaleComplete] = useState(0);
  const [lastDownloadUpdate, setLastDownloadUpdate] = useState(0);

  useEffect(() => {
    if (!user) return;
    const token = getToken();
    if (!token) return;

    const conn = new signalR.HubConnectionBuilder()
      .withUrl(`/hubs/events?access_token=${encodeURIComponent(token)}`)
      .withAutomaticReconnect()
      .build();

    conn.on('UpscaleProgress', (p: LiveUpscaleProgress) => {
      setUpscaleProgress((prev) => {
        const next = { ...prev };
        if (TERMINAL_UPSCALE.has(p.status)) {
          delete next[p.id];
          return next;
        }
        next[p.id] = p;
        return pruneProgressMap(next, TERMINAL_UPSCALE);
      });
    });

    conn.on('UpscaleCompleted', (ev?: { id?: string }) => {
      if (ev?.id) {
        setUpscaleProgress((prev) => {
          if (!(ev.id! in prev)) return prev;
          const next = { ...prev };
          delete next[ev.id!];
          return next;
        });
      }
      setLastUpscaleComplete(Date.now());
    });

    conn.on('DownloadProgress', (d: LiveDownloadProgress) => {
      setDownloadProgress((prev) => {
        const next = { ...prev };
        if (TERMINAL_DOWNLOAD.has(d.status)) {
          delete next[d.id];
          return next;
        }
        next[d.id] = d;
        return pruneProgressMap(next, TERMINAL_DOWNLOAD);
      });
    });

    conn.on('DownloadUpdated', (ev?: { id?: string; status?: DownloadStatus }) => {
      if (ev?.id && (!ev.status || TERMINAL_DOWNLOAD.has(ev.status) || (ev.status as string) === 'Deleted')) {
        setDownloadProgress((prev) => {
          if (!(ev.id! in prev)) return prev;
          const next = { ...prev };
          delete next[ev.id!];
          return next;
        });
      }
      setLastDownloadUpdate(Date.now());
    });

    conn.on('VpnStatusChanged', (v: VpnStatusDto) => {
      setVpnStatusEvent(v);
    });

    conn.on('ScanProgress', (s: LiveScanProgress) => {
      setScanProgress(s);
    });

    conn.on('LibraryUpdated', () => {
      setScanProgress(null);
      setLastLibraryUpdate(Date.now());
    });

    conn
      .start()
      .then(() => {
        setConnected(true);
        setOffline(false);
      })
      .catch(() => {
        setConnected(false);
        setOffline(true);
      });

    conn.onreconnecting(() => {
      setConnected(false);
      setOffline(true);
    });
    conn.onreconnected(() => {
      setConnected(true);
      setOffline(false);
      setReconnectCount((n) => n + 1);
    });
    conn.onclose(() => {
      setConnected(false);
      setOffline(true);
    });

    const onBrowserOffline = () => setOffline(true);
    const onBrowserOnline = () => {
      if (conn.state === signalR.HubConnectionState.Connected) setOffline(false);
    };
    window.addEventListener('offline', onBrowserOffline);
    window.addEventListener('online', onBrowserOnline);

    return () => {
      window.removeEventListener('offline', onBrowserOffline);
      window.removeEventListener('online', onBrowserOnline);
      conn.stop();
    };
  }, [user]);

  const value = useMemo<EventsContextValue>(
    () => ({
      connected,
      reconnectCount,
      offline,
      upscaleProgress,
      downloadProgress,
      vpnStatusEvent,
      scanProgress,
      lastLibraryUpdate,
      lastUpscaleComplete,
      lastDownloadUpdate
    }),
    [
      connected,
      reconnectCount,
      offline,
      upscaleProgress,
      downloadProgress,
      vpnStatusEvent,
      scanProgress,
      lastLibraryUpdate,
      lastUpscaleComplete,
      lastDownloadUpdate
    ]
  );

  return <EventsContext.Provider value={value}>{children}</EventsContext.Provider>;
};

export function useEvents() {
  return useContext(EventsContext);
}
