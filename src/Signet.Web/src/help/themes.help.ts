import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'themes',
  title: 'Themes, Backgrounds & Canvas Scripts',
  category: 'Core',
  summary: 'Customize design tokens, switch between Dark & Light themes, upload server-hosted wallpapers, or animate a site-wide TypeScript canvas.',
  sections: [
    {
      heading: 'Design Tokens (CSS Custom Properties)',
      body: 'Every surface, border, text color, and accent across Signet is powered by CSS custom properties (--bg-canvas, --bg-surface, --accent, etc.). Built-in Dark and Light themes can be toggled instantly from the sidebar or cloned into unlimited custom themes.',
    },
    {
      heading: 'Backend Background Images',
      body: 'Uploaded images (PNG, JPEG, WebP, GIF, AVIF up to 15 MB) are stored in /data/backgrounds/ on your Docker volume. Adjust Background Opacity, Image Blur, UI Surface Opacity, and Frosted Blur so email text always stays effortless to read.',
    },
    {
      heading: 'Isolated OffscreenCanvas Background Execution',
      body: 'Canvas scripts are written in TypeScript (via Monaco Editor or API upload) and execute inside a dedicated OffscreenCanvas Web Worker (/canvas-worker.js) locked down with a strict browser-enforced HTTP Content-Security-Policy:',
      bullets: [
        'Zero-network HTTP CSP (default-src none; script-src self blob:; connect-src none) + shadowed network/storage globals — scripts cannot access DOM, cookies, localStorage, or call Signet APIs',
        'Runs off the main UI thread via OffscreenCanvas + dedicated Web Worker with a 3.5s hang watchdog that terminates infinite loops',
        'export function setup(api: SignetCanvasSetupApi) — Runs on load & resize',
        'export function render(frame: SignetCanvasFrame) — Runs every requestAnimationFrame with ctx, width, height, time, dt, theme, and pointer',
        'export function cleanup() — Optional teardown hook',
      ],
      code: `curl -X POST https://your-signet-host/api/themes/scripts \\
  -H "Content-Type: application/json" \\
  -d '{"name":"My Wave","sourceTs":"export function render(f: SignetCanvasFrame) { ... }"}'`,
    },
  ],
  related: ['inbox'],
};
