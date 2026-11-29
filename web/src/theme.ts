export type CinemaThemeId = 'indigo' | 'oled' | 'crimson' | 'emerald';

export const CINEMA_THEMES: { id: CinemaThemeId; label: string; bg: string; accent: string }[] = [
  { id: 'indigo', label: 'Obsidian Indigo', bg: '#0B0D12', accent: '#6366F1' },
  { id: 'oled', label: 'OLED Pure Black', bg: '#000000', accent: '#818CF8' },
  { id: 'crimson', label: 'Crimson Cinema', bg: '#0F090C', accent: '#E11D48' },
  { id: 'emerald', label: 'Emerald Matrix', bg: '#070E0C', accent: '#10B981' }
];

const THEME_CLASSES: CinemaThemeId[] = ['indigo', 'oled', 'crimson', 'emerald'];

export function getUserTheme(userId?: string): CinemaThemeId {
  const key = userId ? `lumina_theme_${userId}` : 'lumina_theme_default';
  const saved = localStorage.getItem(key) as CinemaThemeId | null;
  return saved && THEME_CLASSES.includes(saved) ? saved : 'indigo';
}

export function applyUserTheme(theme: CinemaThemeId, userId?: string) {
  const root = document.documentElement;
  for (const t of THEME_CLASSES) root.classList.remove(`theme-${t}`);
  root.classList.add(`theme-${theme}`);
  const key = userId ? `lumina_theme_${userId}` : 'lumina_theme_default';
  localStorage.setItem(key, theme);
}
