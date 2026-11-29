import React, { createContext, useContext, useEffect, useState } from 'react';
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
  upscaleProgress: {},
  downloadProgress: {},
  vpnStatusEvent: null,
  scanProgress: null,
  lastLibraryUpdate: 0,
  lastUpscaleComplete: 0,
  lastDownloadUpdate: 0
});

export const EventsProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { user } = useAuth();
  const [connected, setConnected] = useState(false);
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
      setUpscaleProgress((prev) => ({ ...prev, [p.id]: p }));
    });

    conn.on('UpscaleCompleted', () => {
      setLastUpscaleComplete(Date.now());
    });

    conn.on('DownloadProgress', (d: LiveDownloadProgress) => {
      setDownloadProgress((prev) => ({ ...prev, [d.id]: d }));
    });

    conn.on('DownloadUpdated', () => {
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
      .then(() => setConnected(true))
      .catch(() => setConnected(false));

    conn.onreconnected(() => setConnected(true));
    conn.onclose(() => setConnected(false));

    return () => {
      conn.stop();
    };
  }, [user]);

  return (
    <EventsContext.Provider
      value={{
        connected,
        upscaleProgress,
        downloadProgress,
        vpnStatusEvent,
        scanProgress,
        lastLibraryUpdate,
        lastUpscaleComplete,
        lastDownloadUpdate
      }}
    >
      {children}
    </EventsContext.Provider>
  );
};

export function useEvents() {
  return useContext(EventsContext);
}
