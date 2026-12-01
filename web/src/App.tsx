import React, { Suspense } from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthProvider, useAuth } from './context/AuthContext';
import { EventsProvider } from './context/EventsContext';
import { MiniPlayerProvider } from './context/MiniPlayerContext';
import { MiniPlayerHost } from './components/MiniPlayerHost';
import { ServerOfflineState } from './components/ServerOfflineState';
import { Layout } from './components/Layout';
import { LoginPage } from './pages/LoginPage';
import { HomePage } from './pages/HomePage';
import { LibraryPage } from './pages/LibraryPage';

const MediaDetailPage = React.lazy(() => import('./pages/MediaDetailPage').then((m) => ({ default: m.MediaDetailPage })));
const SeriesDetailPage = React.lazy(() => import('./pages/SeriesDetailPage').then((m) => ({ default: m.SeriesDetailPage })));
const PlayerPage = React.lazy(() => import('./pages/PlayerPage').then((m) => ({ default: m.PlayerPage })));
const UpscalePage = React.lazy(() => import('./pages/UpscalePage').then((m) => ({ default: m.UpscalePage })));
const DownloadsPage = React.lazy(() => import('./pages/DownloadsPage').then((m) => ({ default: m.DownloadsPage })));
const SettingsPage = React.lazy(() => import('./pages/SettingsPage').then((m) => ({ default: m.SettingsPage })));
const CollectionsPage = React.lazy(() => import('./pages/CollectionsPage').then((m) => ({ default: m.CollectionsPage })));

const AppRoutes: React.FC = () => {
  const { user, loading, serverOffline, retryAuth } = useAuth();

  if (serverOffline && !user) {
    return <ServerOfflineState fullScreen onRetry={retryAuth} />;
  }

  if (loading) {
    return (
      <div className="min-h-screen bg-obsidian flex items-center justify-center text-slate-400">
        Loading Lumina...
      </div>
    );
  }

  if (!user) return <LoginPage />;

  return (
    <EventsProvider>
      <MiniPlayerProvider>
        <Suspense fallback={<div className="min-h-screen bg-obsidian flex items-center justify-center text-slate-400 text-sm">Loading...</div>}>
          <Routes>
            <Route path="/play/:id" element={<PlayerPage />} />
            <Route element={<Layout />}>
              <Route path="/" element={<HomePage />} />
              <Route path="/library/movies" element={<LibraryPage mode="movies" />} />
              <Route path="/library/shows" element={<LibraryPage mode="shows" />} />
              <Route path="/search" element={<LibraryPage mode="search" />} />
              <Route path="/collections" element={<CollectionsPage />} />
              <Route path="/item/:id" element={<MediaDetailPage />} />
              <Route path="/series/:id" element={<SeriesDetailPage />} />
              <Route path="/upscale" element={<UpscalePage />} />
              {user.isAdmin && <Route path="/downloads" element={<DownloadsPage />} />}
              <Route path="/settings" element={<SettingsPage />} />
              <Route path="*" element={<Navigate to="/" replace />} />
            </Route>
          </Routes>
        </Suspense>
        <MiniPlayerHost />
      </MiniPlayerProvider>
    </EventsProvider>
  );
};

export const App: React.FC = () => (
  <BrowserRouter>
    <AuthProvider>
      <AppRoutes />
    </AuthProvider>
  </BrowserRouter>
);

export default App;
