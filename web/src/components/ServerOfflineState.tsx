import React from 'react';
import { RefreshCw, WifiOff } from 'lucide-react';

interface ServerOfflineStateProps {
  onRetry: () => void;
  fullScreen?: boolean;
}

export const ServerOfflineState: React.FC<ServerOfflineStateProps> = ({ onRetry, fullScreen = false }) => {
  const body = (
    <div className="text-center flex flex-col items-center">
      <div className="mb-4 flex h-12 w-12 items-center justify-center rounded-2xl bg-red-500/15 border border-red-500/30">
        <WifiOff className="h-6 w-6 text-red-400" />
      </div>
      <h2 className="text-xl font-bold text-white">Lumina Server is Offline</h2>
      <p className="mt-2 max-w-md text-sm text-slate-400">
        Unable to reach the Lumina Media Server. Make sure <code className="text-slate-200">Lumina.Server.exe</code> is running and check your network connection.
      </p>
      <button
        type="button"
        onClick={onRetry}
        className="mt-6 inline-flex items-center gap-2 rounded-xl bg-indigo-600 hover:bg-indigo-500 px-5 py-2.5 text-sm font-semibold text-white"
      >
        <RefreshCw className="h-4 w-4" /> Retry Connection
      </button>
    </div>
  );

  if (fullScreen) {
    return (
      <div className="min-h-screen bg-obsidian flex items-center justify-center p-6">
        <div className="max-w-md w-full rounded-2xl bg-surface border border-white/10 p-8 shadow-2xl">
          {body}
        </div>
      </div>
    );
  }

  return <div className="flex flex-col items-center justify-center py-24 px-6">{body}</div>;
};
