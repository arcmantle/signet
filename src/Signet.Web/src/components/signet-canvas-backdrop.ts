import { LitElement, css, html } from 'lit';
import { customElement, property } from 'lit/decorators.js';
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
  canvas: HTMLCanvasElement;
  ctx: CanvasRenderingContext2D;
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

interface CompiledCanvasModule {
  setup?: (api: SignetCanvasSetupApi) => void;
  render?: (frame: SignetCanvasFrame) => void;
  cleanup?: () => void;
}

export function compileTypeScriptCanvasModule(sourceTs: string): CompiledCanvasModule {
  const transformed = transform(sourceTs, {
    transforms: ['typescript', 'imports'],
    disableESTransforms: true,
  });

  const exportsObj: Record<string, unknown> = {};
  const factory = new Function('exports', `"use strict";\n${transformed.code}`);
  factory(exportsObj);

  const setup = typeof exportsObj.setup === 'function' ? (exportsObj.setup as CompiledCanvasModule['setup']) : undefined;
  const render =
    typeof exportsObj.render === 'function'
      ? (exportsObj.render as CompiledCanvasModule['render'])
      : typeof exportsObj.default === 'function'
        ? (exportsObj.default as CompiledCanvasModule['render'])
        : undefined;
  const cleanup = typeof exportsObj.cleanup === 'function' ? (exportsObj.cleanup as () => void) : undefined;

  if (!render && !setup) {
    throw new Error('Script must export a `render(frame)` or `setup(api)` function.');
  }

  return { setup, render, cleanup };
}

@customElement('signet-canvas-backdrop')
export class SignetCanvasBackdrop extends LitElement {
  @property({ type: Object }) theme: ThemeItem | null = null;
  @property({ type: String }) previewScriptSource: string | null = null;

  private rafId: number | null = null;
  private activeModule: CompiledCanvasModule | null = null;
  private lastTimestamp = 0;
  private startTime = 0;
  private pointer: SignetCanvasPointer = { x: 0, y: 0, active: false };
  private compiledSignature = '';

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
    canvas {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      display: block;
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
    this.stopCanvas();
  }

  private handlePointerMove = (e: PointerEvent) => {
    this.pointer = { x: e.clientX, y: e.clientY, active: true };
  };

  private handlePointerLeave = () => {
    this.pointer = { ...this.pointer, active: false };
  };

  private handleVisibility = () => {
    if (!document.hidden) {
      this.lastTimestamp = performance.now();
    }
  };

  private handleResize = () => {
    const canvas = this.renderRoot.querySelector<HTMLCanvasElement>('canvas');
    if (!canvas || !this.activeModule) return;
    const api = this.prepareCanvas(canvas);
    if (!api) return;
    try {
      this.activeModule.setup?.(api);
    } catch (err) {
      this.reportError(err);
    }
  };

  protected updated() {
    const source = this.effectiveScriptSource();
    if (!source) {
      this.compiledSignature = '';
      this.stopCanvas();
      return;
    }

    if (source !== this.compiledSignature) {
      this.compiledSignature = source;
      this.startCanvas(source);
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
      accent: tokens['--accent'] || '#e11d48',
      bgCanvas: tokens['--bg-canvas'] || '#0b0e14',
      bgSurface: tokens['--bg-surface'] || '#121721',
      textPrimary: tokens['--text-primary'] || '#f1f5f9',
      tokens,
    };
  }

  private prepareCanvas(canvas: HTMLCanvasElement): SignetCanvasSetupApi | null {
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const width = window.innerWidth;
    const height = window.innerHeight;
    canvas.width = Math.max(1, Math.floor(width * dpr));
    canvas.height = Math.max(1, Math.floor(height * dpr));

    const ctx = canvas.getContext('2d');
    if (!ctx) return null;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

    return {
      canvas,
      ctx,
      width,
      height,
      dpr,
      theme: this.buildThemeInfo(),
    };
  }

  private startCanvas(sourceTs: string) {
    this.stopCanvas();

    const canvas = this.renderRoot.querySelector<HTMLCanvasElement>('canvas');
    if (!canvas) return;

    try {
      const mod = compileTypeScriptCanvasModule(sourceTs);
      const setupApi = this.prepareCanvas(canvas);
      if (!setupApi) return;

      mod.setup?.(setupApi);
      this.activeModule = mod;
      this.startTime = performance.now();
      this.lastTimestamp = this.startTime;
      this.reportError(null);

      const loop = (now: number) => {
        if (!this.activeModule) return;
        this.rafId = requestAnimationFrame(loop);
        if (document.hidden) return;

        const dt = Math.min(0.1, Math.max(0.001, (now - this.lastTimestamp) / 1000));
        this.lastTimestamp = now;
        const time = (now - this.startTime) / 1000;

        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const ctx = canvas.getContext('2d');
        if (!ctx) return;
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

        try {
          this.activeModule.render?.({
            canvas,
            ctx,
            width: window.innerWidth,
            height: window.innerHeight,
            dpr,
            time,
            dt,
            theme: this.buildThemeInfo(),
            pointer: this.pointer,
          });
        } catch (err) {
          this.reportError(err);
          this.stopCanvas();
        }
      };

      this.rafId = requestAnimationFrame(loop);
    } catch (err) {
      this.reportError(err);
    }
  }

  private stopCanvas() {
    if (this.rafId !== null) {
      cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
    try {
      this.activeModule?.cleanup?.();
    } catch {
      // ignore cleanup errors
    }
    this.activeModule = null;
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
      <canvas style="display:${showCanvas ? 'block' : 'none'};opacity:${opacity}"></canvas>
    `;
  }
}
