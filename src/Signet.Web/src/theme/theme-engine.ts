import type { ThemeItem } from '../api/types';

export interface DesignTokenMeta {
  key: string;
  label: string;
  group: 'Surfaces' | 'Text' | 'Accent & Status' | 'Borders';
  isColor: boolean;
}

export const DESIGN_TOKENS: DesignTokenMeta[] = [
  { key: '--bg-canvas', label: 'Canvas Background', group: 'Surfaces', isColor: true },
  { key: '--bg-surface', label: 'Surface / Sidebar', group: 'Surfaces', isColor: true },
  { key: '--bg-elevated', label: 'Elevated Controls', group: 'Surfaces', isColor: true },
  { key: '--bg-hover', label: 'Hover Fill', group: 'Surfaces', isColor: true },
  { key: '--bg-active', label: 'Active / Selected', group: 'Surfaces', isColor: true },

  { key: '--text-primary', label: 'Primary Text', group: 'Text', isColor: true },
  { key: '--text-secondary', label: 'Secondary Text', group: 'Text', isColor: true },
  { key: '--text-muted', label: 'Muted Text', group: 'Text', isColor: true },

  { key: '--accent', label: 'Primary Accent (Burgundy)', group: 'Accent & Status', isColor: true },
  { key: '--accent-hover', label: 'Accent Hover', group: 'Accent & Status', isColor: true },
  { key: '--accent-soft', label: 'Accent Soft Tint', group: 'Accent & Status', isColor: false },
  { key: '--accent-gold', label: 'Secondary Gold Accent', group: 'Accent & Status', isColor: true },
  { key: '--success', label: 'Success', group: 'Accent & Status', isColor: true },
  { key: '--warning', label: 'Warning', group: 'Accent & Status', isColor: true },
  { key: '--danger', label: 'Danger', group: 'Accent & Status', isColor: true },

  { key: '--border-subtle', label: 'Subtle Border', group: 'Borders', isColor: false },
  { key: '--border-strong', label: 'Strong Border', group: 'Borders', isColor: false },
];

const CACHE_KEY = 'signet.activeTheme.v3';

let currentTheme: ThemeItem | null = null;

export function getCurrentTheme(): ThemeItem | null {
  return currentTheme;
}

export function applyTheme(theme: ThemeItem, options?: { persistCache?: boolean }) {
  currentTheme = theme;
  const root = document.documentElement;
  const mode = theme.baseMode === 'light' ? 'light' : 'dark';
  root.dataset.themeMode = mode;
  root.style.colorScheme = mode;

  const hasBackdrop =
    (theme.backgroundMode === 'image' && Boolean(theme.backgroundImageUrl)) ||
    (theme.backgroundMode === 'canvas' && Boolean(theme.canvasScriptSource));

  const surfacePct = Math.round(Math.min(1, Math.max(0.35, theme.surfaceOpacity ?? 0.78)) * 100);
  // Keep open page/pane canvas areas very transparent so animated canvas & wallpapers shine through,
  // while cards/sidebar (--bg-surface) stay comfortably readable with frosted blur.
  const canvasPct = Math.max(8, Math.min(45, Math.round((surfacePct - 35) * 0.55)));

  const tokens = theme.tokens ?? {};
  const rawCanvas = tokens['--bg-canvas'] || (mode === 'light' ? '#f6f5f2' : '#0b0e14');
  root.style.setProperty('--bg-base', rawCanvas);

  for (const [key, rawVal] of Object.entries(tokens)) {
    if (!key.startsWith('--')) continue;

    if (hasBackdrop && key === '--bg-canvas') {
      root.style.setProperty(key, `color-mix(in srgb, ${rawVal} ${canvasPct}%, transparent)`);
    } else if (hasBackdrop && key === '--bg-surface') {
      root.style.setProperty(key, `color-mix(in srgb, ${rawVal} ${surfacePct}%, transparent)`);
    } else if (hasBackdrop && key === '--bg-elevated') {
      const elevPct = Math.min(94, surfacePct + 6);
      root.style.setProperty(key, `color-mix(in srgb, ${rawVal} ${elevPct}%, transparent)`);
    } else {
      root.style.setProperty(key, rawVal);
    }
  }

  root.style.setProperty(
    '--surface-backdrop',
    hasBackdrop && (theme.surfaceBlurPx ?? 0) > 0 ? `blur(${theme.surfaceBlurPx}px)` : 'none'
  );

  // Sync theme-color meta tag for mobile PWA status bar
  const metaTheme = document.querySelector<HTMLMetaElement>('meta[name="theme-color"]');
  if (metaTheme) {
    metaTheme.content = rawCanvas;
  }

  if (options?.persistCache !== false) {
    try {
      localStorage.setItem(CACHE_KEY, JSON.stringify(theme));
    } catch {
      // ignore storage quota errors
    }
  }

  window.dispatchEvent(new CustomEvent<ThemeItem>('signet:theme-changed', { detail: theme }));
}

export function applyCachedThemeSync(): ThemeItem | null {
  try {
    const raw = localStorage.getItem(CACHE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as ThemeItem;
    applyTheme(parsed, { persistCache: false });
    return parsed;
  } catch {
    return null;
  }
}

export function normalizeColorInput(value: string, fallback = '#000000'): string {
  const v = (value ?? '').trim();
  if (/^#[0-9a-fA-F]{6}$/.test(v)) return v;
  if (/^#[0-9a-fA-F]{3}$/.test(v)) {
    return `#${v[1]}${v[1]}${v[2]}${v[2]}${v[3]}${v[3]}`;
  }
  return fallback;
}
