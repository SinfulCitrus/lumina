import React, { Suspense } from 'react';
import { useLocation } from 'react-router-dom';
import { useMiniPlayer } from '../context/MiniPlayerContext';

const FloatingMiniPlayer = React.lazy(() => import('./FloatingMiniPlayer'));

/**
 * Zero-overhead gate for the floating mini-player: renders nothing (and never loads
 * FloatingMiniPlayer.tsx or mounts a <video>) while no popup session is active.
 */
export const MiniPlayerHost: React.FC = () => {
  const { session } = useMiniPlayer();
  const location = useLocation();

  if (!session || location.pathname.startsWith('/play/')) {
    return null;
  }

  return (
    <Suspense fallback={null}>
      <FloatingMiniPlayer />
    </Suspense>
  );
};
