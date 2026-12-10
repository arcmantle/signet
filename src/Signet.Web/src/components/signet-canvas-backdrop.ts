import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { keyed } from 'lit/directives/keyed.js';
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
 * Renders the site-wide background image or animated TypeScript canvas.
 *
 * Security & abuse isolation:
 *  - Custom canvas scripts run inside a dedicated OffscreenCanvas Web Worker loaded from
 *    `/canvas-worker.js` with a strict browser-enforced HTTP Content-Security-Policy header
 *    (`default-src 'none'; script-src 'self' blob:; connect-src 'none'; img-src 'none';`).
 *  - Zero network access (fetch/XHR/WebSocket/EventSource blocked by CSP + shadowed globals).
 *  - Zero access to DOM, window, document.cookie, or localStorage (DedicatedWorkerGlobalScope).
 *  - Runs off the main UI thread with a 3.5s heartbeat watchdog that terminates hung/infinite-loop scripts.
 */
@customElement('signet-canvas-backdrop')
export class SignetCanvasBackdrop extends LitElement {
  @property({ type: Object }) theme: ThemeItem | null = null;
  @property({ type: String }) previewScriptSource: string | null = null;

  @state() private canvasGeneration = 0;

  private worker: Worker | null = null;
  private watchdogTimer: number | null = null;
  private lastWorkerBeat = 0;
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
    canvas.backdrop-canvas {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      display: block;
      pointer-events: none;
    }
  `;

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('resize', this.handleResize);
    window.addEventListener('pointermove', this.handlePointerMove, { passive: true });
    window.addEventListener('pointerleave', this.handlePointerLeave, { passive: true });
    document.addEventListener('visibilitychange', this.handleVisibility);
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('resize', this.handleResize);
    window.removeEventListener('pointermove', this.handlePointerMove);
    window.removeEventListener('pointerleave', this.handlePointerLeave);
    document.removeEventListener('visibilitychange', this.handleVisibility);
    if (this.pointerRaf !== null) {
      cancelAnimationFrame(this.pointerRaf);
      this.pointerRaf = null;
    }
    this.stopWorker();
  }

  private handlePointerMove = (e: PointerEvent) => {
    this.latestPointer = { x: e.clientX, y: e.clientY, active: true };
    this.flushPointerSoon();
  };

  private handlePointerLeave = () => {
    this.latestPointer = { ...this.latestPointer, active: false };
    this.flushPointerSoon();
  };

  private flushPointerSoon() {
    if (!this.worker || this.pointerRaf !== null) return;
    this.pointerRaf = requestAnimationFrame(() => {
      this.pointerRaf = null;
      this.worker?.postMessage({ type: 'pointer', pointer: this.latestPointer });
    });
  }

  private handleVisibility = () => {
    if (!this.worker) return;
    if (!document.hidden) {
      this.lastWorkerBeat = performance.now();
    }
    this.worker.postMessage({ type: 'visibility', hidden: document.hidden });
  };

  private handleResize = () => {
    if (!this.worker) return;
    this.worker.postMessage({
      type: 'resize',
      width: window.innerWidth,
      height: window.innerHeight,
      dpr: Math.min(window.devicePixelRatio || 1, 2),
    });
  };

  protected updated(changed: Map<string, unknown>) {
    const source = this.effectiveScriptSource();
    if (!source) {
      if (this.compiledSignature || this.worker) {
        this.compiledSignature = '';
        this.themeSignature = '';
        this.pendingCompiledJs = null;
        this.stopWorker();
      }
      return;
    }

    if (source !== this.compiledSignature) {
      this.compiledSignature = source;
      try {
        this.pendingCompiledJs = transpileCanvasTypeScript(source);
        this.reportError(null);
      } catch (err) {
        this.pendingCompiledJs = null;
        this.stopWorker();
        this.reportError(err);
        return;
      }

      // Bump generation so Lit mounts a fresh <canvas> element whose OffscreenCanvas can be transferred cleanly
      this.stopWorker();
      this.canvasGeneration++;
      return;
    }

    // Mount & start worker once the fresh <canvas> element is in the DOM
    if (changed.has('canvasGeneration') && this.pendingCompiledJs !== null) {
      const code = this.pendingCompiledJs;
      this.pendingCompiledJs = null;
      this.launchWorker(code);
      return;
    }

    // Live-update theme colors in the running worker without restarting the animation
    const nextThemeInfo = this.buildThemeInfo();
    const nextSig = JSON.stringify(nextThemeInfo);
    if (this.worker && nextSig !== this.themeSignature) {
      this.themeSignature = nextSig;
      this.worker.postMessage({ type: 'theme', theme: nextThemeInfo });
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

  private launchWorker(compiledJs: string) {
    this.stopWorker();

    const canvas = this.renderRoot.querySelector<HTMLCanvasElement>('canvas.backdrop-canvas');
    if (!canvas) return;

    if (typeof Worker === 'undefined' || typeof canvas.transferControlToOffscreen !== 'function') {
      this.reportError('This browser does not support OffscreenCanvas Web Workers.');
      return;
    }

    try {
      const offscreen = canvas.transferControlToOffscreen();
      const worker = new Worker('/canvas-worker.js', { type: 'module' });
      this.worker = worker;

      worker.onmessage = (e: MessageEvent) => {
        if (this.worker !== worker) return;
        const d = e.data;
        if (!d) return;
        if (d.type === 'heartbeat') {
          this.lastWorkerBeat = performance.now();
        } else if (d.type === 'ready') {
          this.lastWorkerBeat = performance.now();
          this.reportError(null);
        } else if (d.type === 'error') {
          this.clearWatchdog();
          this.reportError(d.message || 'Canvas execution error.');
        }
      };

      worker.onerror = (e: ErrorEvent) => {
        if (this.worker !== worker) return;
        this.stopWorker();
        this.reportError(e.message || 'Canvas background worker error.');
      };

      this.startWatchdog();
      const themeInfo = this.buildThemeInfo();
      this.themeSignature = JSON.stringify(themeInfo);

      worker.postMessage(
        {
          type: 'init',
          canvas: offscreen,
          compiledJs,
          width: window.innerWidth,
          height: window.innerHeight,
          dpr: Math.min(window.devicePixelRatio || 1, 2),
          theme: themeInfo,
          paused: document.hidden,
        },
        [offscreen]
      );
    } catch (err) {
      this.stopWorker();
      this.reportError(err);
    }
  }

  private clearWatchdog() {
    if (this.watchdogTimer !== null) {
      window.clearInterval(this.watchdogTimer);
      this.watchdogTimer = null;
    }
  }

  private startWatchdog() {
    this.clearWatchdog();
    this.lastWorkerBeat = performance.now();
    this.watchdogTimer = window.setInterval(() => {
      if (!this.worker || document.hidden) return;
      if (performance.now() - this.lastWorkerBeat > 3500) {
        this.stopWorker();
        this.reportError('Canvas script terminated: background worker unresponsive for >3.5s (possible infinite loop).');
      }
    }, 1000);
  }

  private stopWorker() {
    this.clearWatchdog();
    if (this.worker) {
      try {
        this.worker.postMessage({ type: 'stop' });
      } catch {
        // ignore
      }
      try {
        this.worker.terminate();
      } catch {
        // ignore
      }
      this.worker = null;
    }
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
      ${showCanvas
        ? keyed(
            this.canvasGeneration,
            html`
              <canvas
                class="backdrop-canvas"
                style="opacity:${opacity};filter:${blurPx > 0 ? `blur(${blurPx}px)` : 'none'}"
              ></canvas>
            `
          )
        : null}
    `;
  }
}
