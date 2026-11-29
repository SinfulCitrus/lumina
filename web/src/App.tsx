import React from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthProvider, useAuth } from './context/AuthContext';
import { EventsProvider } from './context/EventsContext';
import { Layout } from './components/Layout';
import { LoginPage } from './pages/LoginPage';
import { HomePage } from './pages/HomePage';
import { LibraryPage } from './pages/LibraryPage';
import { MediaDetailPage } from './pages/MediaDetailPage';
import { SeriesDetailPage } from './pages/SeriesDetailPage';
import { PlayerPage } from './pages/PlayerPage';
import { UpscalePage } from './pages/UpscalePage';
import { DownloadsPage } from './pages/DownloadsPage';
import { SettingsPage } from './pages/SettingsPage';
import { CollectionsPage } from './pages/CollectionsPage';

const AppRoutes: React.FC = () => {
  const { user, loading } = useAuth();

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
