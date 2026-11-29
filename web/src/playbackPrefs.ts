import type { SubtitleTrackDto } from './types';

export type SubtitleSizePref = 'auto' | 'sm' | 'md' | 'lg';

export interface PlaybackPreferences {
  autoSubtitles: boolean;
  preferredSubtitleLang: string; // e.g. 'en', 'ja', 'es', 'any'
  subtitleSize: SubtitleSizePref;
}

const STORAGE_KEY = 'lumina_playback_prefs';

const DEFAULTS: PlaybackPreferences = {
  autoSubtitles: true,
  preferredSubtitleLang: 'en',
  subtitleSize: 'auto'
};

export function getPlaybackPrefs(): PlaybackPreferences {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return { ...DEFAULTS };
    const parsed = JSON.parse(raw) as Partial<PlaybackPreferences>;
    return {
      autoSubtitles: typeof parsed.autoSubtitles === 'boolean' ? parsed.autoSubtitles : DEFAULTS.autoSubtitles,
      preferredSubtitleLang:
        typeof parsed.preferredSubtitleLang === 'string' && parsed.preferredSubtitleLang.trim()
          ? parsed.preferredSubtitleLang.trim().toLowerCase()
          : DEFAULTS.preferredSubtitleLang,
      subtitleSize:
        parsed.subtitleSize === 'auto' || parsed.subtitleSize === 'sm' || parsed.subtitleSize === 'md' || parsed.subtitleSize === 'lg'
          ? parsed.subtitleSize
          : DEFAULTS.subtitleSize
    };
  } catch {
    return { ...DEFAULTS };
  }
}

export function savePlaybackPrefs(patch: Partial<PlaybackPreferences>): PlaybackPreferences {
  const next = { ...getPlaybackPrefs(), ...patch };
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
  } catch {
    // ignore storage quota errors
  }
  return next;
}

const LANG_ALIASES: Record<string, string[]> = {
  en: ['en', 'eng', 'english'],
  ja: ['ja', 'jpn', 'jp', 'japanese'],
  es: ['es', 'spa', 'spanish'],
  fr: ['fr', 'fre', 'fra', 'french'],
  de: ['de', 'ger', 'deu', 'german'],
  pl: ['pl', 'pol', 'polish'],
  pt: ['pt', 'por', 'portuguese'],
  it: ['it', 'ita', 'italian']
};

export function pickDefaultSubtitleIndex(
  subtitles: SubtitleTrackDto[],
  prefs: PlaybackPreferences
): number | null {
  if (!prefs.autoSubtitles || subtitles.length === 0) return null;

  const pref = prefs.preferredSubtitleLang.toLowerCase();
  if (pref && pref !== 'any') {
    const tokens = LANG_ALIASES[pref] ?? [pref];
    // Prefer external or non-signs/forced full dialogue tracks matching language
    const matches = subtitles.filter((s) => {
      const lang = (s.language || '').toLowerCase();
      const title = (s.title || '').toLowerCase();
      return tokens.some((t) => lang === t || lang.startsWith(`${t}-`) || title.includes(t));
    });
    if (matches.length > 0) {
      const nonSigns = matches.find((s) => !/signs|songs|forced/i.test(s.title || ''));
      return (nonSigns ?? matches[0]).index;
    }
  }

  return subtitles[0].index;
}
