import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { api, formatBytes } from '../api/client';
import type { BackgroundAssetItem, CanvasScriptItem, ThemeItem, UpsertThemePayload } from '../api/types';
import { DESIGN_TOKENS, applyTheme, normalizeColorInput } from '../theme/theme-engine';
import { shadowReset } from '../styles/shared';

const STARTER_TEMPLATE_TS = `// Custom Signet Canvas Animation (TypeScript)
// Export setup(api) and render(frame). Both receive live theme tokens & pointer coordinates!

export function setup(api: SignetCanvasSetupApi): void {
  // Runs on script load and window resize
}

export function render(frame: SignetCanvasFrame): void {
  const { ctx, width, height, time, theme } = frame;
  ctx.clearRect(0, 0, width, height);

  const waves = 4;
  for (let w = 0; w < waves; w++) {
    ctx.beginPath();
    const baseY = height * (0.35 + w * 0.14);
    for (let x = 0; x <= width; x += 24) {
      const y = baseY + Math.sin(x * 0.004 + time * (0.7 + w * 0.2) + w) * 34;
      if (x === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = theme.accent;
    ctx.globalAlpha = 0.18 - w * 0.03;
    ctx.lineWidth = 2;
    ctx.stroke();
  }
  ctx.globalAlpha = 1;
}
`;

@customElement('signet-themes-studio')
export class SignetThemesStudio extends LitElement {
  @property({ type: String }) tab: 'themes' | 'backgrounds' | 'canvas' = 'themes';

  @state() private themes: ThemeItem[] = [];
  @state() private backgrounds: BackgroundAssetItem[] = [];
  @state() private scripts: CanvasScriptItem[] = [];

  // Theme editor state
  @state() private editingThemeId: string | null = null;
  @state() private tName = '';
  @state() private tBaseMode: 'dark' | 'light' = 'dark';
  @state() private tTokens: Record<string, string> = {};
  @state() private tBgMode: 'none' | 'image' | 'canvas' = 'none';
  @state() private tBgImageId: string | null = null;
  @state() private tCanvasScriptId: string | null = null;
  @state() private tBgOpacity = 0.85;
  @state() private tBgBlur = 0;
  @state() private tSurfaceOpacity = 0.86;
  @state() private tSurfaceBlur = 14;
  @state() private tIsSystem = false;

  // Monaco script editor state
  @state() private editingScriptId: string | null = null;
  @state() private sName = '';
  @state() private sDescription = '';
  @state() private sSourceTs = STARTER_TEMPLATE_TS;
  @state() private sIsSystem = false;
  @state() private livePreviewScript = false;
  @state() private canvasError: string | null = null;

  @state() private busy = false;
  @state() private feedback = '';
  @state() private isError = false;

  static styles = [
    shadowReset,
    css`
      :host {
        display: block;
        height: 100%;
        min-height: 0;
        overflow-y: auto;
        padding: 24px;
        background: var(--bg-canvas);
      }
      .container {
        max-width: 1120px;
        margin: 0 auto;
        display: flex;
        flex-direction: column;
        gap: 18px;
      }
      .top-bar {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 12px;
        flex-wrap: wrap;
      }
      h1 {
        margin: 0;
        font-size: 20px;
        letter-spacing: -0.02em;
        display: flex;
        align-items: center;
        gap: 10px;
      }
      .tabs {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
      }
      .btn {
        padding: 7px 13px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 12px;
        cursor: pointer;
      }
      .btn:hover:not(:disabled) {
        background: var(--bg-hover);
      }
      .btn.active,
      .btn.primary {
        background: var(--accent);
        border-color: var(--accent);
        color: #fff;
        font-weight: 600;
      }
      .btn.danger {
        border-color: rgba(239, 68, 68, 0.45);
        color: var(--danger);
      }
      .card {
        background: var(--bg-surface);
        backdrop-filter: var(--surface-backdrop);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-lg);
        padding: 18px;
      }
      .card h2 {
        margin: 0 0 6px;
        font-size: 15px;
      }
      .sub {
        margin: 0 0 12px;
        font-size: 12px;
        color: var(--text-secondary);
      }
      .split {
        display: grid;
        grid-template-columns: 280px minmax(0, 1fr);
        gap: 18px;
        align-items: start;
      }
      .split > * {
        min-width: 0;
      }
      @media (max-width: 960px) {
        .split {
          grid-template-columns: 1fr;
        }
      }
      .list-item {
        padding: 10px 12px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-canvas);
        margin-bottom: 8px;
        cursor: pointer;
        display: flex;
        flex-direction: column;
        gap: 4px;
      }
      .list-item.selected {
        border-color: var(--accent);
        background: var(--bg-active);
      }
      .item-head {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 8px;
      }
      .pill {
        display: inline-block;
        padding: 1px 7px;
        border-radius: 999px;
        font-size: 10px;
        font-weight: 600;
        background: var(--bg-elevated);
        color: var(--text-secondary);
      }
      .pill.active-pill {
        background: var(--accent-soft);
        color: var(--accent);
      }
      .grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
        gap: 12px;
      }
      .grid > * {
        min-width: 0;
      }
      .token-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(210px, 1fr));
        gap: 10px;
      }
      .token-item {
        padding: 8px 10px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-canvas);
        display: flex;
        flex-direction: column;
        gap: 6px;
      }
      .token-row {
        display: flex;
        align-items: center;
        gap: 8px;
      }
      label {
        display: block;
        font-size: 11px;
        color: var(--text-secondary);
        margin-bottom: 4px;
      }
      input[type='text'],
      input[type='number'] {
        width: 100%;
        padding: 7px 10px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-strong);
        background: var(--bg-canvas);
        color: var(--text-primary);
        font-size: 12px;
      }
      input[type='color'] {
        width: 30px;
        height: 28px;
        padding: 0;
        border: 1px solid var(--border-strong);
        border-radius: 6px;
        background: transparent;
        cursor: pointer;
        flex-shrink: 0;
      }
      input[type='range'] {
        width: 100%;
        accent-color: var(--accent);
      }
      .section-sep {
        margin: 16px 0 10px;
        padding-top: 12px;
        border-top: 1px solid var(--border-subtle);
        font-size: 12px;
        font-weight: 700;
        color: var(--text-secondary);
        text-transform: uppercase;
        letter-spacing: 0.05em;
      }
      .gallery {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(210px, 1fr));
        gap: 14px;
        margin-top: 14px;
      }
      .img-card {
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-md);
        overflow: hidden;
        background: var(--bg-canvas);
        display: flex;
        flex-direction: column;
      }
      .img-card img {
        width: 100%;
        height: 130px;
        object-fit: cover;
        display: block;
      }
      .img-card-body {
        padding: 10px;
        display: flex;
        flex-direction: column;
        gap: 6px;
      }
      .feedback {
        padding: 10px 12px;
        border-radius: var(--radius-sm);
        font-size: 13px;
        background: rgba(16, 185, 129, 0.14);
        border: 1px solid rgba(16, 185, 129, 0.35);
        color: var(--success);
      }
      .feedback.error {
        background: rgba(239, 68, 68, 0.14);
        border-color: rgba(239, 68, 68, 0.35);
        color: var(--danger);
      }
      .editor-shell {
        height: 440px;
        margin-top: 10px;
      }
      .btn-row {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
        align-items: center;
        margin-top: 12px;
      }
      .swatch-bar {
        display: flex;
        gap: 4px;
        margin-top: 4px;
      }
      .swatch {
        width: 14px;
        height: 14px;
        border-radius: 4px;
        border: 1px solid var(--border-strong);
      }
    `,
  ];

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('signet:canvas-error', this.handleCanvasError as EventListener);
    void this.load();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('signet:canvas-error', this.handleCanvasError as EventListener);
    if (this.livePreviewScript) {
      this.emitPreviewScript(null);
    }
  }

  private handleCanvasError = (e: CustomEvent<{ error: string | null }>) => {
    this.canvasError = e.detail?.error ?? null;
  };

  private emitPreviewScript(source: string | null) {
    this.dispatchEvent(
      new CustomEvent<{ source: string | null }>('preview-canvas-script', {
        detail: { source },
        bubbles: true,
        composed: true,
      })
    );
  }

  private async load() {
    const [themes, backgrounds, scripts] = await Promise.all([
      api.getThemes(),
      api.getBackgrounds(),
      api.getCanvasScripts(),
    ]);
    this.themes = themes;
    this.backgrounds = backgrounds;
    this.scripts = scripts;

    if (!this.editingThemeId) {
      const active = themes.find((t) => t.isActive) ?? themes[0];
      if (active) this.selectTheme(active);
    }
    if (!this.editingScriptId && scripts.length > 0) {
      this.selectScript(scripts[0]);
    }
  }

  private showMsg(msg: string, err = false) {
    this.feedback = msg;
    this.isError = err;
  }

  private selectTheme(t: ThemeItem) {
    this.editingThemeId = t.id;
    this.tName = t.name;
    this.tBaseMode = t.baseMode;
    this.tTokens = { ...t.tokens };
    this.tBgMode = t.backgroundMode;
    this.tBgImageId = t.backgroundImageId;
    this.tCanvasScriptId = t.canvasScriptId;
    this.tBgOpacity = t.backgroundOpacity;
    this.tBgBlur = t.backgroundBlurPx;
    this.tSurfaceOpacity = t.surfaceOpacity;
    this.tSurfaceBlur = t.surfaceBlurPx;
    this.tIsSystem = t.isSystem;
  }

  private startDuplicateTheme() {
    this.editingThemeId = null;
    this.tName = `${this.tName || 'Custom'} Copy`;
    this.tIsSystem = false;
    this.showMsg('Editing a new custom theme copy—click Save Theme when ready.');
  }

  private buildThemePayload(): UpsertThemePayload {
    return {
      name: this.tName.trim() || 'Custom Theme',
      baseMode: this.tBaseMode,
      tokens: this.tTokens,
      backgroundMode: this.tBgMode,
      backgroundImageId: this.tBgImageId,
      canvasScriptId: this.tCanvasScriptId,
      backgroundOpacity: this.tBgOpacity,
      backgroundBlurPx: this.tBgBlur,
      surfaceOpacity: this.tSurfaceOpacity,
      surfaceBlurPx: this.tSurfaceBlur,
    };
  }

  private previewDraftThemeLocally() {
    const script = this.scripts.find((s) => s.id === this.tCanvasScriptId);
    const img = this.backgrounds.find((b) => b.id === this.tBgImageId);
    applyTheme(
      {
        id: this.editingThemeId ?? 'preview',
        name: this.tName,
        slug: 'preview',
        baseMode: this.tBaseMode,
        isSystem: this.tIsSystem,
        isActive: true,
        tokens: this.tTokens,
        backgroundMode: this.tBgMode,
        backgroundImageId: this.tBgImageId,
        backgroundImageUrl: img?.url ?? (this.tBgImageId ? `/api/themes/backgrounds/${this.tBgImageId}` : null),
        canvasScriptId: this.tCanvasScriptId,
        canvasScriptName: script?.name ?? null,
        canvasScriptSource: script?.sourceTs ?? null,
        backgroundOpacity: this.tBgOpacity,
        backgroundBlurPx: this.tBgBlur,
        surfaceOpacity: this.tSurfaceOpacity,
        surfaceBlurPx: this.tSurfaceBlur,
      },
      { persistCache: false }
    );
  }

  private async saveTheme(activateAfter = false) {
    this.busy = true;
    try {
      const payload = this.buildThemePayload();
      let saved: ThemeItem;
      if (this.editingThemeId) {
        saved = await api.updateTheme(this.editingThemeId, payload);
      } else {
        saved = await api.createTheme(payload);
        this.editingThemeId = saved.id;
      }

      if (activateAfter || saved.isActive) {
        const active = await api.activateTheme(saved.id);
        applyTheme(active);
      }

      await this.load();
      this.showMsg(activateAfter ? `Saved & activated "${saved.name}"!` : `Saved "${saved.name}".`);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async activateThemeById(id: string) {
    this.busy = true;
    try {
      const active = await api.activateTheme(id);
      applyTheme(active);
      await this.load();
      this.selectTheme(active);
      this.showMsg(`Switched active theme to "${active.name}".`);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async deleteSelectedTheme() {
    if (!this.editingThemeId || this.tIsSystem) return;
    if (!confirm(`Delete theme "${this.tName}"?`)) return;
    await api.deleteTheme(this.editingThemeId);
    this.editingThemeId = null;
    await this.load();
    const active = await api.getActiveTheme();
    applyTheme(active);
    this.showMsg('Theme deleted.');
  }

  // --- Background image uploads ---
  private async handleImageUpload(e: Event) {
    const input = e.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;
    this.busy = true;
    try {
      const uploaded = await api.uploadBackground(file);
      this.backgrounds = [uploaded, ...this.backgrounds];
      this.showMsg(`Uploaded "${uploaded.fileName}" (${formatBytes(uploaded.sizeBytes)}) to backend storage.`);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      input.value = '';
      this.busy = false;
    }
  }

  private async applyImageToActiveTheme(asset: BackgroundAssetItem) {
    this.tBgMode = 'image';
    this.tBgImageId = asset.id;
    await this.saveTheme(true);
  }

  private async deleteImage(asset: BackgroundAssetItem) {
    if (!confirm(`Delete uploaded image "${asset.fileName}"?`)) return;
    await api.deleteBackground(asset.id);
    if (this.tBgImageId === asset.id) {
      this.tBgImageId = null;
      if (this.tBgMode === 'image') this.tBgMode = 'none';
    }
    await this.load();
    const active = await api.getActiveTheme();
    applyTheme(active);
    this.showMsg(`Deleted "${asset.fileName}".`);
  }

  // --- Canvas TypeScript scripts ---
  private selectScript(s: CanvasScriptItem) {
    this.editingScriptId = s.id;
    this.sName = s.name;
    this.sDescription = s.description;
    this.sSourceTs = s.sourceTs;
    this.sIsSystem = s.isSystem;
    this.canvasError = null;
    if (this.livePreviewScript) {
      this.emitPreviewScript(this.sSourceTs);
    }
  }

  private startNewScript() {
    this.editingScriptId = null;
    this.sName = 'My Canvas Animation';
    this.sDescription = 'Custom TypeScript background script';
    this.sSourceTs = STARTER_TEMPLATE_TS;
    this.sIsSystem = false;
    this.canvasError = null;
    if (this.livePreviewScript) {
      this.emitPreviewScript(this.sSourceTs);
    }
  }

  private async saveScript(applyToActiveTheme = false) {
    if (!this.sName.trim()) {
      this.showMsg('Give your canvas script a name first.', true);
      return;
    }
    this.busy = true;
    try {
      let saved: CanvasScriptItem;
      if (this.editingScriptId) {
        saved = await api.updateCanvasScript(this.editingScriptId, {
          name: this.sName.trim(),
          description: this.sDescription.trim(),
          sourceTs: this.sSourceTs,
        });
      } else {
        saved = await api.createCanvasScript({
          name: this.sName.trim(),
          description: this.sDescription.trim(),
          sourceTs: this.sSourceTs,
        });
        this.editingScriptId = saved.id;
      }

      if (applyToActiveTheme) {
        this.livePreviewScript = false;
        this.emitPreviewScript(null);
        this.tBgMode = 'canvas';
        this.tCanvasScriptId = saved.id;
        await this.saveTheme(true);
      } else {
        await this.load();
        // Refresh live active theme if it already uses this script
        const active = await api.getActiveTheme();
        applyTheme(active);
        this.showMsg(`Saved TypeScript script "${saved.name}".`);
      }
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async handleScriptFileUpload(e: Event) {
    const input = e.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;
    this.busy = true;
    try {
      const created = await api.uploadCanvasScriptFile(file);
      await this.load();
      this.selectScript(created);
      this.showMsg(`Uploaded TypeScript script "${created.name}"!`);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      input.value = '';
      this.busy = false;
    }
  }

  private async deleteSelectedScript() {
    if (!this.editingScriptId || this.sIsSystem) return;
    if (!confirm(`Delete canvas script "${this.sName}"?`)) return;
    await api.deleteCanvasScript(this.editingScriptId);
    this.editingScriptId = null;
    await this.load();
    const active = await api.getActiveTheme();
    applyTheme(active);
    this.showMsg('Canvas script deleted.');
  }

  private toggleLivePreview() {
    this.livePreviewScript = !this.livePreviewScript;
    this.emitPreviewScript(this.livePreviewScript ? this.sSourceTs : null);
  }

  private setTab(next: 'themes' | 'backgrounds' | 'canvas') {
    this.tab = next;
    this.dispatchEvent(new CustomEvent('tab-change', { detail: { tab: next }, bubbles: true, composed: true }));
  }

  render() {
    const activeMode: 'dark' | 'light' =
      (document.documentElement.dataset.themeMode as 'dark' | 'light') === 'light' ? 'light' : 'dark';

    return html`
      <div class="container">
        <div class="top-bar">
          <h1>
            <span>🎨 Themes, Backgrounds &amp; Canvas</span>
            <signet-help-trigger topic="themes"></signet-help-trigger>
          </h1>
          <div class="tabs">
            <button class="btn ${this.tab === 'themes' ? 'active' : ''}" @click=${() => this.setTab('themes')}>
              Design Tokens (${this.themes.length})
            </button>
            <button class="btn ${this.tab === 'backgrounds' ? 'active' : ''}" @click=${() => this.setTab('backgrounds')}>
              Background Images (${this.backgrounds.length})
            </button>
            <button class="btn ${this.tab === 'canvas' ? 'active' : ''}" @click=${() => this.setTab('canvas')}>
              Canvas TS Editor (${this.scripts.length})
            </button>
            <button
              class="btn"
              @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
            >
              ← Back to Inbox
            </button>
          </div>
        </div>

        ${this.feedback
          ? html`<div class="feedback ${this.isError ? 'error' : ''}">${this.feedback}</div>`
          : null}

        ${this.tab === 'themes'
          ? this.renderThemesTab()
          : this.tab === 'backgrounds'
            ? this.renderBackgroundsTab()
            : this.renderCanvasTab(activeMode)}
      </div>
    `;
  }

  private renderThemesTab() {
    return html`
      <div class="split">
        <aside class="card">
          <div class="item-head" style="margin-bottom:10px">
            <h2 style="margin:0">Themes</h2>
            <button class="btn primary" @click=${this.startDuplicateTheme}>+ Clone New</button>
          </div>
          <p class="sub">Dark and Light themes are built in. Customize any token or clone to create your own.</p>

          ${this.themes.map(
            (t) => html`
              <div
                class="list-item ${this.editingThemeId === t.id ? 'selected' : ''}"
                @click=${() => this.selectTheme(t)}
              >
                <div class="item-head">
                  <strong style="font-size:13px">${t.name}</strong>
                  ${t.isActive
                    ? html`<span class="pill active-pill">Active</span>`
                    : html`
                        <button
                          class="btn"
                          style="padding:2px 8px;font-size:11px"
                          @click=${(e: Event) => {
                            e.stopPropagation();
                            void this.activateThemeById(t.id);
                          }}
                        >
                          Use
                        </button>
                      `}
                </div>
                <div style="font-size:11px;color:var(--text-muted)">
                  ${t.baseMode} · bg: ${t.backgroundMode}
                </div>
                <div class="swatch-bar">
                  <span class="swatch" style="background:${t.tokens['--bg-canvas'] || '#000'}"></span>
                  <span class="swatch" style="background:${t.tokens['--bg-surface'] || '#111'}"></span>
                  <span class="swatch" style="background:${t.tokens['--accent'] || '#9b1c2e'}"></span>
                  <span class="swatch" style="background:${t.tokens['--text-primary'] || '#fff'}"></span>
                </div>
              </div>
            `
          )}
        </aside>

        <section class="card">
          <h2>${this.editingThemeId ? `Edit Theme: ${this.tName}` : 'New Custom Theme'}</h2>
          <p class="sub">Changes preview live across the entire Signet UI as you edit tokens or backdrop settings.</p>

          <div class="grid">
            <div>
              <label>Theme Name</label>
              <input
                type="text"
                .value=${this.tName}
                @input=${(e: InputEvent) => (this.tName = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Base Color Scheme</label>
              <signet-select
                .value=${this.tBaseMode}
                .options=${[
                  { value: 'dark', label: 'Dark Mode' },
                  { value: 'light', label: 'Light Mode' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) => {
                  this.tBaseMode = e.detail.value as 'dark' | 'light';
                  this.previewDraftThemeLocally();
                }}
              ></signet-select>
            </div>
            <div>
              <label>Site-Wide Background Layer</label>
              <signet-select
                .value=${this.tBgMode}
                .options=${[
                  { value: 'none', label: 'Solid Color (No Backdrop)' },
                  { value: 'image', label: 'Uploaded Background Image' },
                  { value: 'canvas', label: 'Animated TypeScript Canvas' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) => {
                  const nextMode = e.detail.value as 'none' | 'image' | 'canvas';
                  this.tBgMode = nextMode;
                  if (nextMode === 'canvas' && !this.tCanvasScriptId && this.scripts.length > 0) {
                    this.tCanvasScriptId = this.scripts[0].id;
                  }
                  if (nextMode === 'image' && !this.tBgImageId && this.backgrounds.length > 0) {
                    this.tBgImageId = this.backgrounds[0].id;
                  }
                  this.previewDraftThemeLocally();
                }}
              ></signet-select>
            </div>
            ${this.tBgMode === 'image'
              ? html`
                  <div>
                    <label>Background Image</label>
                    <signet-select
                      .value=${this.tBgImageId ?? ''}
                      .options=${[
                        { value: '', label: '(Choose an uploaded image…)' },
                        ...this.backgrounds.map((b) => ({ value: b.id, label: b.fileName })),
                      ]}
                      @change=${(e: CustomEvent<{ value: string }>) => {
                        this.tBgImageId = e.detail.value || null;
                        this.previewDraftThemeLocally();
                      }}
                    ></signet-select>
                  </div>
                `
              : this.tBgMode === 'canvas'
                ? html`
                    <div>
                      <label>Canvas Animation Script</label>
                      <signet-select
                        .value=${this.tCanvasScriptId ?? ''}
                        .options=${[
                          { value: '', label: '(Choose a TypeScript script…)' },
                          ...this.scripts.map((s) => ({ value: s.id, label: s.name })),
                        ]}
                        @change=${(e: CustomEvent<{ value: string }>) => {
                          this.tCanvasScriptId = e.detail.value || null;
                          this.previewDraftThemeLocally();
                        }}
                      ></signet-select>
                    </div>
                  `
                : null}
          </div>

          ${this.tBgMode !== 'none'
            ? html`
                <div class="section-sep">Backdrop &amp; Glass Surface Controls</div>
                <div class="grid">
                  <div>
                    <label>Background Opacity (${Math.round(this.tBgOpacity * 100)}%)</label>
                    <input
                      type="range"
                      min="0.1"
                      max="1"
                      step="0.05"
                      .value=${String(this.tBgOpacity)}
                      @input=${(e: InputEvent) => {
                        this.tBgOpacity = Number((e.target as HTMLInputElement).value);
                        this.previewDraftThemeLocally();
                      }}
                    />
                  </div>
                  ${this.tBgMode === 'image'
                    ? html`
                        <div>
                          <label>Background Image Blur (${this.tBgBlur}px)</label>
                          <input
                            type="range"
                            min="0"
                            max="24"
                            step="1"
                            .value=${String(this.tBgBlur)}
                            @input=${(e: InputEvent) => {
                              this.tBgBlur = Number((e.target as HTMLInputElement).value);
                              this.previewDraftThemeLocally();
                            }}
                          />
                        </div>
                      `
                    : null}
                  <div>
                    <label>UI Surface Opacity (${Math.round(this.tSurfaceOpacity * 100)}%)</label>
                    <input
                      type="range"
                      min="0.4"
                      max="1"
                      step="0.02"
                      .value=${String(this.tSurfaceOpacity)}
                      @input=${(e: InputEvent) => {
                        this.tSurfaceOpacity = Number((e.target as HTMLInputElement).value);
                        this.previewDraftThemeLocally();
                      }}
                    />
                  </div>
                  <div>
                    <label>Surface Frosted Blur (${this.tSurfaceBlur}px)</label>
                    <input
                      type="range"
                      min="0"
                      max="28"
                      step="1"
                      .value=${String(this.tSurfaceBlur)}
                      @input=${(e: InputEvent) => {
                        this.tSurfaceBlur = Number((e.target as HTMLInputElement).value);
                        this.previewDraftThemeLocally();
                      }}
                    />
                  </div>
                </div>
              `
            : null}

          <div class="section-sep">Design Tokens (CSS Custom Properties)</div>
          <div class="token-grid">
            ${DESIGN_TOKENS.map((meta) => {
              const val = this.tTokens[meta.key] ?? '';
              return html`
                <div class="token-item">
                  <label style="margin:0">
                    <strong>${meta.label}</strong>
                    <span style="color:var(--text-muted);font-family:var(--font-mono);font-size:10px;display:block">
                      ${meta.key}
                    </span>
                  </label>
                  <div class="token-row">
                    ${meta.isColor
                      ? html`
                          <input
                            type="color"
                            .value=${normalizeColorInput(val)}
                            @input=${(e: InputEvent) => {
                              this.tTokens = { ...this.tTokens, [meta.key]: (e.target as HTMLInputElement).value };
                              this.previewDraftThemeLocally();
                            }}
                          />
                        `
                      : null}
                    <input
                      type="text"
                      .value=${val}
                      @input=${(e: InputEvent) => {
                        this.tTokens = { ...this.tTokens, [meta.key]: (e.target as HTMLInputElement).value };
                        this.previewDraftThemeLocally();
                      }}
                    />
                  </div>
                </div>
              `;
            })}
          </div>

          <div class="btn-row">
            <button class="btn primary" ?disabled=${this.busy} @click=${() => this.saveTheme(true)}>
              Save &amp; Activate
            </button>
            <button class="btn" ?disabled=${this.busy} @click=${() => this.saveTheme(false)}>Save Only</button>
            ${this.editingThemeId && !this.tIsSystem
              ? html`<button class="btn danger" @click=${this.deleteSelectedTheme}>Delete Theme</button>`
              : null}
          </div>
        </section>
      </div>
    `;
  }

  private renderBackgroundsTab() {
    return html`
      <section class="card">
        <h2>Uploaded Backend Background Images</h2>
        <p class="sub">
          Images are stored persistently on your server in <code>/data/backgrounds/</code> (PNG, JPEG, WebP, GIF, AVIF up to 15 MB).
        </p>

        <div class="btn-row" style="margin-top:0">
          <label class="btn primary" style="margin:0;cursor:pointer">
            ⬆ Upload Image
            <input
              type="file"
              accept="image/png,image/jpeg,image/webp,image/gif,image/avif"
              style="display:none"
              @change=${this.handleImageUpload}
            />
          </label>
        </div>

        ${this.backgrounds.length === 0
          ? html`<p class="sub" style="margin-top:16px">No background images uploaded yet. Upload your first wallpaper above!</p>`
          : html`
              <div class="gallery">
                ${this.backgrounds.map(
                  (img) => html`
                    <div class="img-card">
                      <img src=${img.url} alt=${img.fileName} loading="lazy" />
                      <div class="img-card-body">
                        <strong style="font-size:12px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">
                          ${img.fileName}
                        </strong>
                        <span style="font-size:11px;color:var(--text-muted)">${formatBytes(img.sizeBytes)}</span>
                        <div style="display:flex;gap:6px">
                          <button
                            class="btn primary"
                            style="flex:1;padding:5px 8px"
                            @click=${() => this.applyImageToActiveTheme(img)}
                          >
                            Use as Backdrop
                          </button>
                          <button
                            class="btn danger"
                            style="padding:5px 8px"
                            @click=${() => this.deleteImage(img)}
                          >
                            ×
                          </button>
                        </div>
                      </div>
                    </div>
                  `
                )}
              </div>
            `}
      </section>
    `;
  }

  private renderCanvasTab(activeMode: 'dark' | 'light') {
    return html`
      <div class="split">
        <aside class="card">
          <div class="item-head" style="margin-bottom:10px">
            <h2 style="margin:0">TS Scripts</h2>
            <button class="btn primary" @click=${this.startNewScript}>+ New</button>
          </div>
          <p class="sub">
            Edit in Monaco or upload <code>.ts</code> files directly via <code>POST /api/themes/scripts</code>.
          </p>

          <label class="btn" style="display:inline-block;margin-bottom:10px;cursor:pointer">
            ⬆ Upload .ts File
            <input
              type="file"
              accept=".ts,text/plain,text/typescript"
              style="display:none"
              @change=${this.handleScriptFileUpload}
            />
          </label>

          ${this.scripts.map(
            (s) => html`
              <div
                class="list-item ${this.editingScriptId === s.id ? 'selected' : ''}"
                @click=${() => this.selectScript(s)}
              >
                <div class="item-head">
                  <strong style="font-size:13px">${s.name}</strong>
                  ${s.isSystem ? html`<span class="pill">Built-in</span>` : null}
                </div>
                <div style="font-size:11px;color:var(--text-muted)">${s.description || s.slug}</div>
              </div>
            `
          )}
        </aside>

        <section class="card">
          <h2>Monaco TypeScript Canvas Editor</h2>
          <p class="sub">
            Full TypeScript IntelliSense for <code>SignetCanvasSetupApi</code> &amp; <code>SignetCanvasFrame</code> (<code>ctx</code>, <code>width</code>, <code>height</code>, <code>time</code>, <code>dt</code>, <code>theme</code>, <code>pointer</code>). Runs isolated inside a zero-network null-origin <strong>OffscreenCanvas Web Worker</strong> with automatic hang protection.
          </p>

          <div class="grid">
            <div>
              <label>Script Name</label>
              <input
                type="text"
                .value=${this.sName}
                @input=${(e: InputEvent) => (this.sName = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Description</label>
              <input
                type="text"
                .value=${this.sDescription}
                @input=${(e: InputEvent) => (this.sDescription = (e.target as HTMLInputElement).value)}
              />
            </div>
          </div>

          ${this.canvasError
            ? html`<div class="feedback error" style="margin-top:10px">Canvas Runtime / TS Error: ${this.canvasError}</div>`
            : null}

          <div class="editor-shell">
            <signet-monaco-editor
              .value=${this.sSourceTs}
              .themeMode=${activeMode}
              language="typescript"
              @value-change=${(e: CustomEvent<{ value: string }>) => {
                this.sSourceTs = e.detail.value;
                if (this.livePreviewScript) {
                  this.emitPreviewScript(this.sSourceTs);
                }
              }}
            ></signet-monaco-editor>
          </div>

          <div class="btn-row">
            <button
              class="btn ${this.livePreviewScript ? 'active' : ''}"
              @click=${this.toggleLivePreview}
            >
              ${this.livePreviewScript ? '■ Stop Live Preview' : '▶ Live Preview on Backdrop'}
            </button>
            <button class="btn primary" ?disabled=${this.busy} @click=${() => this.saveScript(true)}>
              Save &amp; Set as Site Backdrop
            </button>
            <button class="btn" ?disabled=${this.busy} @click=${() => this.saveScript(false)}>
              Save Script
            </button>
            ${this.editingScriptId && !this.sIsSystem
              ? html`<button class="btn danger" @click=${this.deleteSelectedScript}>Delete Script</button>`
              : null}
          </div>
        </section>
      </div>
    `;
  }
}
