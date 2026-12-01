import { useEffect, useState } from 'react';

const STORAGE_KEY = 'lumina_lightweight_ui';
const CHANGE_EVENT = 'lumina-lite-change';

export function getLightweightMode(): boolean {
  try {
    return localStorage.getItem(STORAGE_KEY) === 'true';
  } catch {
    return false;
  }
}

export function applyLightweightMode(enabled: boolean): void {
  if (typeof document === 'undefined') return;
  document.documentElement.classList.toggle('lumina-lite', enabled);
}

export function setLightweightMode(enabled: boolean): void {
  try {
    localStorage.setItem(STORAGE_KEY, String(enabled));
  } catch {
    // ignore storage quota errors
  }
  applyLightweightMode(enabled);
  if (typeof window !== 'undefined') {
    window.dispatchEvent(new CustomEvent<boolean>(CHANGE_EVENT, { detail: enabled }));
  }
}

export function useLightweightMode(): [boolean, (enabled: boolean) => void] {
  const [enabled, setEnabled] = useState<boolean>(() => getLightweightMode());

  useEffect(() => {
    const onChange = () => setEnabled(getLightweightMode());
    const onStorage = (e: StorageEvent) => {
      if (e.key === STORAGE_KEY) {
        const next = getLightweightMode();
        applyLightweightMode(next);
        setEnabled(next);
      }
    };
    window.addEventListener(CHANGE_EVENT, onChange);
    window.addEventListener('storage', onStorage);
    return () => {
      window.removeEventListener(CHANGE_EVENT, onChange);
      window.removeEventListener('storage', onStorage);
    };
  }, []);

  return [enabled, setLightweightMode];
}
