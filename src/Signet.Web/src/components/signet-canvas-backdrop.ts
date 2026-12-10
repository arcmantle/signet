import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { transform } from 'sucrase';
import type { ThemeItem } from '../api/types';

export interface SignetCanvasThemeInfo {
  baseMode: 'dark' | 'light';
  accent: string;
  bgCanvas: string;
  bgSurface: string;
  textPrimary: string;
  tokens: Record<string, string>;
}

export interface SignetCanvasPointer {
  x: number;
  y: number;
  active: boolean;
}

export interface SignetCanvasSetupApi {
  canvas: OffscreenCanvas | HTMLCanvasElement;
  ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D;
  width: number;
  height: number;
  dpr: number;
  theme: SignetCanvasThemeInfo;
}

export interface SignetCanvasFrame extends SignetCanvasSetupApi {
  time: number;
  dt: number;
  pointer: SignetCanvasPointer;
}

export function transpileCanvasTypeScript(sourceTs: string): string {
  const transformed = transform(sourceTs, {
    transforms: ['typescript'],
    disableESTransforms: true,
  });
  return transformed.code;
}

/**
 * Builds the isolated null-origin iframe document that executes custom canvas code.
 *
 * Security & abuse protections:
 *  1. Rendered inside <iframe sandbox="allow-scripts"> (NO allow-same-origin) -> opaque `null` origin
 *     (zero access to Signet cookies, localStorage, IndexedDB, or parent DOM).
 *  2. Strict CSP: default-src 'none'; connect-src 'none'; img-src 'none'; script-src 'unsafe-inline' blob:; worker-src blob:
 *     -> zero network exfiltration (fetch/XHR/WebSocket/sendBeacon/images all blocked by browser engine) and NO eval/new Function.
 *  3. Dedicated OffscreenCanvas Web Worker -> runs completely off the main UI thread so heavy frames
 *     or infinite loops cannot freeze Signet; a heartbeat watchdog forcibly terminates hung workers (>3.5s).
 */
function buildSandboxSrcDoc(sessionId: string, initialMode: 'dark' | 'light'): string {
  const safeSessionId = JSON.stringify(sessionId);

  // Worker bootstrap source (runs inside a null-origin blob: module Worker)
  const workerBootstrap = `
const BLOCKED_GLOBALS = ['fetch', 'XMLHttpRequest', 'WebSocket', 'EventSource', 'importScripts', 'BroadcastChannel', 'caches', 'indexedDB'];
for (const key of BLOCKED_GLOBALS) {
  try {
    Object.defineProperty(self, key, {
      value: undefined,
      writable: false,
      configurable: false,
    });
  } catch {}
}

let canvas = null;
let ctx = null;
let width = 1;
let height = 1;
let dpr = 1;
let theme = null;
let pointer = { x: 0, y: 0, active: false };
let paused = false;
let mod = null;
let rafId = null;
let startTime = 0;
let lastTimestamp = 0;
let userScriptUrl = null;

// Dedicated heartbeat interval on the Worker's event loop:
// keeps static setup()-only scripts alive, while immediately stalling if setup() or render() blocks the thread.
setInterval(() => {
  if (!paused) {
    self.postMessage({ type: 'heartbeat' });
  }
}, 800);

function stopLoop() {
  if (rafId !== null) {
    cancelAnimationFrame(rafId);
    rafId = null;
  }
}

function makeSetupApi() {
  return { canvas, ctx, width, height, dpr, theme };
}

function applySize(w, h, nextDpr) {
  width = Math.max(1, w);
  height = Math.max(1, h);
  dpr = Math.min(Math.max(1, nextDpr || 1), 2);
  if (canvas) {
    canvas.width = Math.max(1, Math.floor(width * dpr));
    canvas.height = Math.max(1, Math.floor(height * dpr));
  }
  if (ctx) {
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }
}

function scheduleNextFrame() {
  if (!mod || paused) return;
  rafId = requestAnimationFrame(tick);
}

function tick(now) {
  rafId = null;
  if (!mod || paused || !ctx) return;

  const dt = Math.min(0.1, Math.max(0.001, (now - lastTimestamp) / 1000));
  lastTimestamp = now;
  const time = (now - startTime) / 1000;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

  try {
    if (mod.render) {
      mod.render({
        canvas,
        ctx,
        width,
        height,
        dpr,
        time,
        dt,
        theme,
        pointer,
      });
    }
  } catch (err) {
    self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
    stopLoop();
    return;
  }

  scheduleNextFrame();
}

self.onmessage = async (event) => {
  const msg = event.data;
  if (!msg || typeof msg !== 'object') return;

  if (msg.type === 'init') {
    stopLoop();
    if (userScriptUrl) {
      try { URL.revokeObjectURL(userScriptUrl); } catch {}
      userScriptUrl = null;
    }

    canvas = msg.canvas;
    ctx = canvas.getContext('2d');
    theme = msg.theme;
    paused = Boolean(msg.paused);
    applySize(msg.width, msg.height, msg.dpr);

    try {
      const blob = new Blob([msg.compiledJs], { type: 'text/javascript' });
      userScriptUrl = URL.createObjectURL(blob);
      const loaded = await import(userScriptUrl);

      const setup = typeof loaded.setup === 'function' ? loaded.setup : undefined;
      const render = typeof loaded.render === 'function'
        ? loaded.render
        : (typeof loaded.default === 'function' ? loaded.default : undefined);
      const cleanup = typeof loaded.cleanup === 'function' ? loaded.cleanup : undefined;

      if (!setup && !render) {
        throw new Error('Script must export a render(frame) or setup(api) function.');
      }

      mod = { setup, render, cleanup };
      if (setup) {
        setup(makeSetupApi());
      }

      startTime = performance.now();
      lastTimestamp = startTime;
      self.postMessage({ type: 'ready', mode: 'offscreen-worker' });
      self.postMessage({ type: 'heartbeat' });
      if (render && !paused) {
        scheduleNextFrame();
      }
    } catch (err) {
      self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
    }
    return;
  }

  if (msg.type === 'resize') {
    applySize(msg.width, msg.height, msg.dpr);
    if (mod && mod.setup) {
      try {
        mod.setup(makeSetupApi());
      } catch (err) {
        self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
      }
    }
    return;
  }

  if (msg.type === 'pointer') {
    pointer = msg.pointer;
    return;
  }

  if (msg.type === 'theme') {
    theme = msg.theme;
    return;
  }

  if (msg.type === 'visibility') {
    paused = Boolean(msg.hidden);
    if (paused) {
      stopLoop();
    } else {
      lastTimestamp = performance.now();
      self.postMessage({ type: 'heartbeat' });
      scheduleNextFrame();
    }
    return;
  }

  if (msg.type === 'stop') {
    stopLoop();
    try { mod && mod.cleanup && mod.cleanup(); } catch {}
    mod = null;
    if (userScriptUrl) {
      try { URL.revokeObjectURL(userScriptUrl); } catch {}
      userScriptUrl = null;
    }
  }
};
`;

  const workerBootstrapJson = JSON.stringify(workerBootstrap);

  return `<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8" />
<meta name="color-scheme" content="${initialMode}" />
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' blob:; worker-src blob:; connect-src 'none'; img-src 'none'; media-src 'none'; font-src 'none'; frame-src 'none'; style-src 'unsafe-inline';" />
<style>
  :root {
    color-scheme: ${initialMode};
  }
  html, body, canvas {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    overflow: hidden;
    background: transparent;
    display: block;
  }
</style>
</head>
<body>
<canvas id="c"></canvas>
<script type="module">
const SESSION_ID = ${safeSessionId};
const WORKER_SRC = ${workerBootstrapJson};

const postToHost = (payload) => {
  window.parent.postMessage({ sessionId: SESSION_ID, ...payload }, '*');
};

let worker = null;
let workerUrl = null;
let fallbackRaf = null;
let fallbackMod = null;
let fallbackScriptUrl = null;
let fallbackPaused = false;
let fallbackTheme = null;
let fallbackPointer = { x: 0, y: 0, active: false };
let fallbackStart = 0;
let fallbackLast = 0;
let fallbackW = 1;
let fallbackH = 1;
let fallbackDpr = 1;

let watchdogTimer = null;
let lastWorkerBeat = 0;
let workerPaused = false;

function clearWatchdog() {
  if (watchdogTimer !== null) {
    clearInterval(watchdogTimer);
    watchdogTimer = null;
  }
}

function startWatchdog() {
  clearWatchdog();
  lastWorkerBeat = performance.now();
  watchdogTimer = setInterval(() => {
    if (!worker || workerPaused) return;
    if (performance.now() - lastWorkerBeat > 3500) {
      clearWatchdog();
      teardown();
      postToHost({
        type: 'error',
        message: 'Canvas script terminated: background worker unresponsive for >3.5s (possible infinite loop).',
      });
    }
  }, 1000);
}

function teardown() {
  clearWatchdog();
  if (worker) {
    try { worker.postMessage({ type: 'stop' }); } catch {}
    try { worker.terminate(); } catch {}
    worker = null;
  }
  if (workerUrl) {
    try { URL.revokeObjectURL(workerUrl); } catch {}
    workerUrl = null;
  }
  if (fallbackRaf !== null) {
    cancelAnimationFrame(fallbackRaf);
    fallbackRaf = null;
  }
  try { fallbackMod && fallbackMod.cleanup && fallbackMod.cleanup(); } catch {}
  fallbackMod = null;
  if (fallbackScriptUrl) {
    try { URL.revokeObjectURL(fallbackScriptUrl); } catch {}
    fallbackScriptUrl = null;
  }
}

function replaceCanvasElement() {
  const old = document.getElementById('c');
  const next = document.createElement('canvas');
  next.id = 'c';
  if (old && old.parentNode) old.parentNode.replaceChild(next, old);
  else document.body.appendChild(next);
  return next;
}

async function startFallbackInSandbox(msg) {
  const canvas = replaceCanvasElement();
  const ctx = canvas.getContext('2d');
  if (!ctx) throw new Error('Unable to acquire 2D canvas context.');

  fallbackTheme = msg.theme;
  fallbackPaused = Boolean(msg.paused);
  fallbackW = Math.max(1, msg.width);
  fallbackH = Math.max(1, msg.height);
  fallbackDpr = Math.min(Math.max(1, msg.dpr || 1), 2);
  canvas.width = Math.max(1, Math.floor(fallbackW * fallbackDpr));
  canvas.height = Math.max(1, Math.floor(fallbackH * fallbackDpr));
  ctx.setTransform(fallbackDpr, 0, 0, fallbackDpr, 0, 0);

  const blob = new Blob([msg.compiledJs], { type: 'text/javascript' });
  fallbackScriptUrl = URL.createObjectURL(blob);
  const loaded = await import(fallbackScriptUrl);

  const setup = typeof loaded.setup === 'function' ? loaded.setup : undefined;
  const render = typeof loaded.render === 'function'
    ? loaded.render
    : (typeof loaded.default === 'function' ? loaded.default : undefined);
  const cleanup = typeof loaded.cleanup === 'function' ? loaded.cleanup : undefined;
  if (!setup && !render) throw new Error('Script must export a render(frame) or setup(api) function.');

  fallbackMod = { setup, render, cleanup, canvas, ctx };
  if (setup) setup({ canvas, ctx, width: fallbackW, height: fallbackH, dpr: fallbackDpr, theme: fallbackTheme });

  fallbackStart = performance.now();
  fallbackLast = fallbackStart;
  postToHost({ type: 'ready', mode: 'sandbox-iframe' });

  const loop = (now) => {
    if (!fallbackMod) return;
    fallbackRaf = requestAnimationFrame(loop);
    if (fallbackPaused) return;
    const dt = Math.min(0.1, Math.max(0.001, (now - fallbackLast) / 1000));
    fallbackLast = now;
    const time = (now - fallbackStart) / 1000;
    ctx.setTransform(fallbackDpr, 0, 0, fallbackDpr, 0, 0);
    try {
      fallbackMod.render && fallbackMod.render({
        canvas, ctx, width: fallbackW, height: fallbackH, dpr: fallbackDpr,
        time, dt, theme: fallbackTheme, pointer: fallbackPointer,
      });
    } catch (err) {
      postToHost({ type: 'error', message: err instanceof Error ? err.message : String(err) });
      teardown();
    }
  };
  if (render) fallbackRaf = requestAnimationFrame(loop);
}

window.addEventListener('message', async (event) => {
  if (event.source !== window.parent) return;
  const msg = event.data;
  if (!msg || msg.sessionId !== SESSION_ID) return;

  if (msg.type === 'init') {
    teardown();
    if (msg.theme && msg.theme.baseMode) {
      document.documentElement.style.colorScheme = msg.theme.baseMode === 'light' ? 'light' : 'dark';
    }
    workerPaused = Boolean(msg.paused);
    const canvas = replaceCanvasElement();

    const canUseOffscreenWorker =
      typeof Worker !== 'undefined' &&
      typeof HTMLCanvasElement !== 'undefined' &&
      typeof canvas.transferControlToOffscreen === 'function';

    if (canUseOffscreenWorker) {
      try {
        const offscreen = canvas.transferControlToOffscreen();
        const blob = new Blob([WORKER_SRC], { type: 'text/javascript' });
        workerUrl = URL.createObjectURL(blob);
        worker = new Worker(workerUrl, { type: 'module' });

        worker.onmessage = (we) => {
          const d = we.data;
          if (!d) return;
          if (d.type === 'heartbeat') {
            lastWorkerBeat = performance.now();
          } else if (d.type === 'ready') {
            lastWorkerBeat = performance.now();
            postToHost({ type: 'ready', mode: d.mode });
          } else if (d.type === 'error') {
            clearWatchdog();
            postToHost({ type: 'error', message: d.message });
          }
        };

        worker.onerror = (we) => {
          clearWatchdog();
          postToHost({ type: 'error', message: we.message || 'Canvas background worker error.' });
        };

        startWatchdog();
        worker.postMessage(
          {
            type: 'init',
            canvas: offscreen,
            compiledJs: msg.compiledJs,
            width: msg.width,
            height: msg.height,
            dpr: msg.dpr,
            theme: msg.theme,
            paused: workerPaused,
          },
          [offscreen]
        );
        return;
      } catch {
        teardown();
      }
    }

    try {
      await startFallbackInSandbox(msg);
    } catch (err) {
      postToHost({ type: 'error', message: err instanceof Error ? err.message : String(err) });
    }
    return;
  }

  if (msg.type === 'resize') {
    if (worker) {
      worker.postMessage({ type: 'resize', width: msg.width, height: msg.height, dpr: msg.dpr });
    } else if (fallbackMod) {
      fallbackW = Math.max(1, msg.width);
      fallbackH = Math.max(1, msg.height);
      fallbackDpr = Math.min(Math.max(1, msg.dpr || 1), 2);
      fallbackMod.canvas.width = Math.max(1, Math.floor(fallbackW * fallbackDpr));
      fallbackMod.canvas.height = Math.max(1, Math.floor(fallbackH * fallbackDpr));
      fallbackMod.ctx.setTransform(fallbackDpr, 0, 0, fallbackDpr, 0, 0);
      try {
        fallbackMod.setup && fallbackMod.setup({
          canvas: fallbackMod.canvas, ctx: fallbackMod.ctx,
          width: fallbackW, height: fallbackH, dpr: fallbackDpr, theme: fallbackTheme,
        });
      } catch (err) {
        postToHost({ type: 'error', message: err instanceof Error ? err.message : String(err) });
      }
    }
    return;
  }

  if (msg.type === 'pointer') {
    if (worker) worker.postMessage({ type: 'pointer', pointer: msg.pointer });
    else fallbackPointer = msg.pointer;
    return;
  }

  if (msg.type === 'theme') {
    if (msg.theme && msg.theme.baseMode) {
      document.documentElement.style.colorScheme = msg.theme.baseMode === 'light' ? 'light' : 'dark';
    }
    if (worker) worker.postMessage({ type: 'theme', theme: msg.theme });
    else fallbackTheme = msg.theme;
    return;
  }

  if (msg.type === 'visibility') {
    workerPaused = Boolean(msg.hidden);
    if (!workerPaused) lastWorkerBeat = performance.now();
    if (worker) worker.postMessage({ type: 'visibility', hidden: workerPaused });
    else {
      fallbackPaused = workerPaused;
      if (!fallbackPaused) fallbackLast = performance.now();
    }
    return;
  }

  if (msg.type === 'stop') {
    teardown();
  }
});

postToHost({ type: 'sandbox-loaded' });
</script>
</body>
</html>`;
}

@customElement('signet-canvas-backdrop')
export class SignetCanvasBackdrop extends LitElement {
  @property({ type: Object }) theme: ThemeItem | null = null;
  @property({ type: String }) previewScriptSource: string | null = null;

  @state() private sandboxReady = false;
  @state() private sessionId = '';
  @state() private sandboxSrcDoc = '';

  private compiledSignature = '';
  private themeSignature = '';
  private pendingCompiledJs: string | null = null;
  private pointerRaf: number | null = null;
  private latestPointer: SignetCanvasPointer = { x: 0, y: 0, active: false };

  static styles = css`
    :host {
      position: fixed;
      inset: 0;
      z-index: 0;
      pointer-events: none;
      overflow: hidden;
      background: var(--bg-base);
    }
    .bg-image {
      position: absolute;
      inset: -24px;
      width: calc(100% + 48px);
      height: calc(100% + 48px);
      object-fit: cover;
      transition: opacity 0.25s ease, filter 0.25s ease;
    }
    iframe.canvas-sandbox {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      border: none;
      display: block;
      pointer-events: none;
      background: transparent;
    }
  `;

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('resize', this.handleResize);
    window.addEventListener('pointermove', this.handlePointerMove, { passive: true });
    window.addEventListener('pointerleave', this.handlePointerLeave, { passive: true });
    window.addEventListener('message', this.handleSandboxMessage);
    document.addEventListener('visibilitychange', this.handleVisibility);
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('resize', this.handleResize);
    window.removeEventListener('pointermove', this.handlePointerMove);
    window.removeEventListener('pointerleave', this.handlePointerLeave);
    window.removeEventListener('message', this.handleSandboxMessage);
    document.removeEventListener('visibilitychange', this.handleVisibility);
    if (this.pointerRaf !== null) {
      cancelAnimationFrame(this.pointerRaf);
      this.pointerRaf = null;
    }
    this.stopSandbox();
  }

  private getSandboxWindow(): Window | null {
    return this.renderRoot.querySelector<HTMLIFrameElement>('iframe.canvas-sandbox')?.contentWindow ?? null;
  }

  private postToSandbox(payload: Record<string, unknown>) {
    const win = this.getSandboxWindow();
    if (!win || !this.sessionId) return;
    win.postMessage({ sessionId: this.sessionId, ...payload }, '*');
  }

  private handleSandboxMessage = (e: MessageEvent) => {
    const sandboxWin = this.getSandboxWindow();
    if (!sandboxWin || e.source !== sandboxWin) return;
    const data = e.data;
    if (!data || data.sessionId !== this.sessionId) return;

    if (data.type === 'sandbox-loaded') {
      this.sandboxReady = true;
      if (this.pendingCompiledJs !== null) {
        const code = this.pendingCompiledJs;
        this.pendingCompiledJs = null;
        this.sendInitToSandbox(code);
      }
    } else if (data.type === 'ready') {
      this.reportError(null);
    } else if (data.type === 'error') {
      this.reportError(data.message || 'Canvas execution error.');
    }
  };

  private handlePointerMove = (e: PointerEvent) => {
    this.latestPointer = { x: e.clientX, y: e.clientY, active: true };
    this.flushPointerSoon();
  };

  private handlePointerLeave = () => {
    this.latestPointer = { ...this.latestPointer, active: false };
    this.flushPointerSoon();
  };

  private flushPointerSoon() {
    if (!this.sandboxReady || this.pointerRaf !== null) return;
    this.pointerRaf = requestAnimationFrame(() => {
      this.pointerRaf = null;
      this.postToSandbox({ type: 'pointer', pointer: this.latestPointer });
    });
  }

  private handleVisibility = () => {
    if (!this.sandboxReady) return;
    this.postToSandbox({ type: 'visibility', hidden: document.hidden });
  };

  private handleResize = () => {
    if (!this.sandboxReady) return;
    this.postToSandbox({
      type: 'resize',
      width: window.innerWidth,
      height: window.innerHeight,
      dpr: Math.min(window.devicePixelRatio || 1, 2),
    });
  };

  protected updated() {
    const source = this.effectiveScriptSource();
    if (!source) {
      if (this.compiledSignature || this.sandboxSrcDoc) {
        this.compiledSignature = '';
        this.themeSignature = '';
        this.stopSandbox();
      }
      return;
    }

    if (source !== this.compiledSignature) {
      this.compiledSignature = source;
      this.startScript(source);
      return;
    }

    // Live-update theme colors in the running worker without restarting the animation
    const nextThemeInfo = this.buildThemeInfo();
    const nextSig = JSON.stringify(nextThemeInfo);
    if (this.sandboxReady && nextSig !== this.themeSignature) {
      this.themeSignature = nextSig;
      this.postToSandbox({ type: 'theme', theme: nextThemeInfo });
    }
  }

  private effectiveScriptSource(): string | null {
    if (this.previewScriptSource !== null) {
      return this.previewScriptSource;
    }
    if (this.theme?.backgroundMode === 'canvas' && this.theme.canvasScriptSource) {
      return this.theme.canvasScriptSource;
    }
    return null;
  }

  private buildThemeInfo(): SignetCanvasThemeInfo {
    const tokens = this.theme?.tokens ?? {};
    return {
      baseMode: this.theme?.baseMode === 'light' ? 'light' : 'dark',
      accent: tokens['--accent'] || '#9b1c2e',
      bgCanvas: tokens['--bg-canvas'] || '#0b0e14',
      bgSurface: tokens['--bg-surface'] || '#121721',
      textPrimary: tokens['--text-primary'] || '#f1f5f9',
      tokens,
    };
  }

  private startScript(sourceTs: string) {
    let compiledJs: string;
    try {
      compiledJs = transpileCanvasTypeScript(sourceTs);
      this.reportError(null);
    } catch (err) {
      this.stopSandbox();
      this.reportError(err);
      return;
    }

    if (!this.sandboxSrcDoc) {
      this.sandboxReady = false;
      this.pendingCompiledJs = compiledJs;
      this.sessionId =
        typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
          ? crypto.randomUUID()
          : `${Date.now()}-${Math.random().toString(36).slice(2)}`;
      this.sandboxSrcDoc = buildSandboxSrcDoc(
        this.sessionId,
        this.theme?.baseMode === 'light' ? 'light' : 'dark'
      );
    } else if (this.sandboxReady) {
      this.sendInitToSandbox(compiledJs);
    } else {
      this.pendingCompiledJs = compiledJs;
    }
  }

  private sendInitToSandbox(compiledJs: string) {
    const themeInfo = this.buildThemeInfo();
    this.themeSignature = JSON.stringify(themeInfo);
    this.postToSandbox({
      type: 'init',
      compiledJs,
      width: window.innerWidth,
      height: window.innerHeight,
      dpr: Math.min(window.devicePixelRatio || 1, 2),
      theme: themeInfo,
      paused: document.hidden,
    });
  }

  private stopSandbox() {
    this.postToSandbox({ type: 'stop' });
    this.pendingCompiledJs = null;
    this.sandboxReady = false;
    this.sandboxSrcDoc = '';
    this.sessionId = '';
  }

  private reportError(err: unknown) {
    const message = err ? (err instanceof Error ? err.message : String(err)) : null;
    window.dispatchEvent(new CustomEvent<{ error: string | null }>('signet:canvas-error', { detail: { error: message } }));
  }

  render() {
    const showCanvas = this.effectiveScriptSource() !== null;
    const showImage =
      !showCanvas &&
      this.theme?.backgroundMode === 'image' &&
      Boolean(this.theme.backgroundImageUrl);

    const opacity = this.theme?.backgroundOpacity ?? 0.85;
    const blurPx = this.theme?.backgroundBlurPx ?? 0;
    const mode = this.theme?.baseMode === 'light' ? 'light' : 'dark';

    return html`
      ${showImage
        ? html`
            <img
              class="bg-image"
              src=${this.theme!.backgroundImageUrl!}
              alt=""
              style="opacity:${opacity};filter:${blurPx > 0 ? `blur(${blurPx}px)` : 'none'}"
            />
          `
        : null}
      ${showCanvas && this.sandboxSrcDoc
        ? html`
            <iframe
              class="canvas-sandbox"
              sandbox="allow-scripts"
              referrerpolicy="no-referrer"
              tabindex="-1"
              aria-hidden="true"
              style="color-scheme:${mode};opacity:${opacity};filter:${blurPx > 0 ? `blur(${blurPx}px)` : 'none'}"
              .srcdoc=${this.sandboxSrcDoc}
            ></iframe>
          `
        : null}
    `;
  }
}
