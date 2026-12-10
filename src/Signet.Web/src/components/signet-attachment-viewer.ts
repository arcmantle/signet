import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { api, formatBytes } from '../api/client';
import type { AttachmentItem } from '../api/types';
import { shadowReset } from '../styles/shared';

type PreviewKind = 'pdf' | 'image' | 'csv' | 'json' | 'docx' | 'text' | 'audio' | 'video' | 'unsupported';

@customElement('signet-attachment-viewer')
export class SignetAttachmentViewer extends LitElement {
  @property({ type: String }) messageId = '';
  @property({ type: Array }) attachments: AttachmentItem[] = [];
  @property({ type: Number }) activeIndex = 0;

  @state() private previewText = '';
  @state() private loadingText = false;
  @state() private textError = '';
  @state() private imageZoom: 'fit' | number = 'fit';
  @state() private csvRawMode = false;
  @state() private copied = false;

  private lastLoadedKey = '';

  static styles = [
    shadowReset,
    css`
      :host {
        position: fixed;
        inset: 0;
        z-index: 55;
        background: rgba(0, 0, 0, 0.78);
        backdrop-filter: blur(6px);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 18px;
      }
      .modal {
        width: min(1140px, 100%);
        height: min(90dvh, 920px);
        background: var(--bg-surface);
        border: 1px solid var(--border-strong);
        border-radius: var(--radius-lg);
        box-shadow: 0 28px 80px rgba(0, 0, 0, 0.65);
        display: flex;
        flex-direction: column;
        overflow: hidden;
        min-height: 0;
      }
      .header {
        padding: 12px 16px;
        border-bottom: 1px solid var(--border-subtle);
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 12px;
        flex-wrap: wrap;
        background: var(--bg-surface);
      }
      .title-wrap {
        display: flex;
        align-items: center;
        gap: 10px;
        min-width: 0;
        flex: 1;
      }
      .filename {
        font-size: 14px;
        font-weight: 700;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .pill {
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 11px;
        background: var(--bg-elevated);
        color: var(--text-secondary);
        flex-shrink: 0;
      }
      .controls {
        display: flex;
        align-items: center;
        gap: 6px;
        flex-wrap: wrap;
      }
      .btn {
        padding: 6px 10px;
        border-radius: var(--radius-sm);
        border: 1px solid var(--border-subtle);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 12px;
        text-decoration: none;
        cursor: pointer;
        display: inline-flex;
        align-items: center;
        gap: 5px;
      }
      .btn:hover:not(:disabled) {
        background: var(--bg-hover);
        border-color: var(--border-strong);
      }
      .btn:disabled {
        opacity: 0.4;
        cursor: not-allowed;
      }
      .btn.primary {
        background: var(--accent);
        border-color: var(--accent);
        color: #fff;
        font-weight: 600;
      }
      .stage {
        flex: 1;
        min-height: 0;
        overflow: auto;
        background: var(--bg-canvas);
        display: flex;
        flex-direction: column;
        position: relative;
      }
      iframe.pdf-frame {
        width: 100%;
        height: 100%;
        border: none;
        background: #ffffff;
        flex: 1;
      }
      .image-stage {
        flex: 1;
        min-height: 0;
        overflow: auto;
        display: grid;
        place-items: center;
        padding: 24px;
        background-image:
          linear-gradient(45deg, rgba(128, 128, 128, 0.08) 25%, transparent 25%),
          linear-gradient(-45deg, rgba(128, 128, 128, 0.08) 25%, transparent 25%),
          linear-gradient(45deg, transparent 75%, rgba(128, 128, 128, 0.08) 75%),
          linear-gradient(-45deg, transparent 75%, rgba(128, 128, 128, 0.08) 75%);
        background-size: 20px 20px;
        background-position: 0 0, 0 10px, 10px -10px, -10px 0;
      }
      .image-stage img {
        display: block;
        border-radius: var(--radius-sm);
        box-shadow: 0 12px 36px rgba(0, 0, 0, 0.45);
        cursor: zoom-in;
      }
      .image-stage img.fit {
        max-width: 100%;
        max-height: 100%;
        object-fit: contain;
      }
      .image-stage img.zoomed {
        cursor: zoom-out;
      }
      .text-stage {
        padding: 18px 22px;
        flex: 1;
        overflow: auto;
      }
      .text-pre {
        margin: 0;
        white-space: pre-wrap;
        word-break: break-word;
        font-family: var(--font-mono);
        font-size: 13px;
        line-height: 1.6;
        color: var(--text-primary);
      }
      .docx-paper {
        max-width: 780px;
        margin: 0 auto;
        background: var(--bg-surface);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-md);
        padding: 24px 28px;
        white-space: pre-wrap;
        font-family: var(--font-sans);
        font-size: 14px;
        line-height: 1.7;
        color: var(--text-primary);
      }
      .csv-wrap {
        overflow: auto;
        flex: 1;
        padding: 14px;
      }
      table.csv-table {
        border-collapse: collapse;
        font-size: 12px;
        width: 100%;
        background: var(--bg-surface);
      }
      table.csv-table th,
      table.csv-table td {
        border: 1px solid var(--border-subtle);
        padding: 6px 10px;
        text-align: left;
        white-space: nowrap;
        max-width: 340px;
        overflow: hidden;
        text-overflow: ellipsis;
      }
      table.csv-table th {
        position: sticky;
        top: 0;
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-weight: 700;
      }
      .media-stage {
        flex: 1;
        display: grid;
        place-items: center;
        padding: 24px;
      }
      .media-stage video {
        max-width: 100%;
        max-height: 100%;
        border-radius: var(--radius-md);
      }
      .media-stage audio {
        width: min(460px, 100%);
      }
      .fallback {
        flex: 1;
        display: grid;
        place-items: center;
        padding: 36px;
        text-align: center;
        color: var(--text-secondary);
      }
      .strip {
        padding: 8px 14px;
        border-top: 1px solid var(--border-subtle);
        background: var(--bg-surface);
        display: flex;
        gap: 6px;
        overflow-x: auto;
      }
      .strip-item {
        padding: 5px 10px;
        border-radius: var(--radius-sm);
        border: 1px solid var(--border-subtle);
        background: var(--bg-canvas);
        color: var(--text-secondary);
        font-size: 12px;
        white-space: nowrap;
        cursor: pointer;
      }
      .strip-item.active {
        border-color: var(--accent);
        background: var(--accent-soft);
        color: var(--text-primary);
        font-weight: 600;
      }
    `,
  ];

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('keydown', this.handleKeyDown, true);
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('keydown', this.handleKeyDown, true);
  }

  private handleKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      this.close();
    } else if (e.key === 'ArrowLeft' && this.activeIndex > 0) {
      e.preventDefault();
      e.stopPropagation();
      this.setIndex(this.activeIndex - 1);
    } else if (e.key === 'ArrowRight' && this.activeIndex < this.attachments.length - 1) {
      e.preventDefault();
      e.stopPropagation();
      this.setIndex(this.activeIndex + 1);
    }
  };

  protected updated() {
    const att = this.currentAttachment;
    if (!att || !this.messageId) return;

    const kind = this.detectKind(att);
    if (kind === 'csv' || kind === 'json' || kind === 'docx' || kind === 'text') {
      const key = `${this.messageId}:${att.partIndex}`;
      if (key !== this.lastLoadedKey) {
        this.lastLoadedKey = key;
        void this.loadTextPreview(this.messageId, att.partIndex);
      }
    }
  }

  private get currentAttachment(): AttachmentItem | undefined {
    return this.attachments[this.activeIndex];
  }

  private setIndex(next: number) {
    if (next < 0 || next >= this.attachments.length) return;
    this.activeIndex = next;
    this.imageZoom = 'fit';
    this.csvRawMode = false;
    this.copied = false;
    this.previewText = '';
    this.textError = '';
  }

  private close() {
    this.dispatchEvent(new CustomEvent('close', { bubbles: true, composed: true }));
  }

  private inlineUrl(att: AttachmentItem): string {
    return `/api/messages/${this.messageId}/attachments/${att.partIndex}?inline=true`;
  }

  private downloadUrl(att: AttachmentItem): string {
    return `/api/messages/${this.messageId}/attachments/${att.partIndex}`;
  }

  private detectKind(att: AttachmentItem): PreviewKind {
    const name = (att.fileName || '').toLowerCase();
    const ct = (att.contentType || '').toLowerCase();

    if (ct === 'application/pdf' || name.endsWith('.pdf')) return 'pdf';
    if (
      ct.startsWith('image/') ||
      /\.(png|jpe?g|webp|gif|avif|svg|bmp)$/.test(name)
    ) {
      return 'image';
    }
    if (ct === 'text/csv' || ct === 'text/tab-separated-values' || name.endsWith('.csv') || name.endsWith('.tsv')) {
      return 'csv';
    }
    if (ct === 'application/json' || name.endsWith('.json')) return 'json';
    if (
      ct === 'application/vnd.openxmlformats-officedocument.wordprocessingml.document' ||
      name.endsWith('.docx')
    ) {
      return 'docx';
    }
    if (
      ct.startsWith('text/') ||
      ct === 'application/xml' ||
      /\.(txt|md|markdown|log|xml|yaml|yml|ini|conf|sh|cs|ts|js|py|html?|css|sql)$/.test(name)
    ) {
      return 'text';
    }
    if (ct.startsWith('video/') || /\.(mp4|webm|m4v|mov)$/.test(name)) return 'video';
    if (ct.startsWith('audio/') || /\.(mp3|wav|ogg|m4a|flac)$/.test(name)) return 'audio';
    return 'unsupported';
  }

  private async loadTextPreview(messageId: string, partIndex: number) {
    this.loadingText = true;
    this.textError = '';
    try {
      const res = await api.getAttachmentText(messageId, partIndex);
      if (this.lastLoadedKey === `${messageId}:${partIndex}`) {
        this.previewText = res.text ?? '';
      }
    } catch (err) {
      this.textError = (err as Error).message;
    } finally {
      this.loadingText = false;
    }
  }

  private async copyText() {
    if (!this.previewText) return;
    await navigator.clipboard.writeText(this.previewText);
    this.copied = true;
    window.setTimeout(() => (this.copied = false), 1800);
  }

  private parseCsv(raw: string, delimiter: string): string[][] {
    const rows: string[][] = [];
    let row: string[] = [];
    let cell = '';
    let inQuotes = false;

    for (let i = 0; i < raw.length && rows.length < 500; i++) {
      const ch = raw[i];
      if (inQuotes) {
        if (ch === '"' && raw[i + 1] === '"') {
          cell += '"';
          i++;
        } else if (ch === '"') {
          inQuotes = false;
        } else {
          cell += ch;
        }
      } else if (ch === '"') {
        inQuotes = true;
      } else if (ch === delimiter) {
        row.push(cell);
        cell = '';
      } else if (ch === '\r') {
        // skip
      } else if (ch === '\n') {
        row.push(cell);
        rows.push(row);
        row = [];
        cell = '';
      } else {
        cell += ch;
      }
    }
    if (cell.length > 0 || row.length > 0) {
      row.push(cell);
      rows.push(row);
    }
    return rows.filter((r) => r.some((c) => c.trim().length > 0));
  }

  private formatJson(raw: string): string {
    try {
      return JSON.stringify(JSON.parse(raw), null, 2);
    } catch {
      return raw;
    }
  }

  private renderStage(att: AttachmentItem, kind: PreviewKind) {
    switch (kind) {
      case 'pdf':
        return html`
          <iframe
            class="pdf-frame"
            src=${this.inlineUrl(att)}
            title=${att.fileName}
          ></iframe>
        `;

      case 'image':
        return html`
          <div class="image-stage">
            <img
              src=${this.inlineUrl(att)}
              alt=${att.fileName}
              class=${this.imageZoom === 'fit' ? 'fit' : 'zoomed'}
              style=${typeof this.imageZoom === 'number' ? `width:${this.imageZoom}%;max-width:none;` : ''}
              @click=${() => (this.imageZoom = this.imageZoom === 'fit' ? 100 : 'fit')}
            />
          </div>
        `;

      case 'video':
        return html`
          <div class="media-stage">
            <video controls src=${this.inlineUrl(att)}></video>
          </div>
        `;

      case 'audio':
        return html`
          <div class="media-stage">
            <audio controls src=${this.inlineUrl(att)}></audio>
          </div>
        `;

      case 'csv':
      case 'json':
      case 'docx':
      case 'text': {
        if (this.loadingText) {
          return html`<div class="fallback">Loading preview…</div>`;
        }
        if (this.textError) {
          return html`<div class="fallback">Could not render preview: ${this.textError}</div>`;
        }
        if (kind === 'csv' && !this.csvRawMode) {
          const delim = att.fileName.toLowerCase().endsWith('.tsv') ? '\t' : ',';
          const rows = this.parseCsv(this.previewText, delim);
          if (rows.length > 0) {
            const [head, ...body] = rows;
            return html`
              <div class="csv-wrap">
                <table class="csv-table">
                  <thead>
                    <tr>${head.map((c) => html`<th>${c}</th>`)}</tr>
                  </thead>
                  <tbody>
                    ${body.map((r) => html`<tr>${r.map((c) => html`<td title=${c}>${c}</td>`)}</tr>`)}
                  </tbody>
                </table>
              </div>
            `;
          }
        }
        if (kind === 'docx') {
          return html`
            <div class="text-stage">
              <div class="docx-paper">${this.previewText || '(empty Word document)'}</div>
            </div>
          `;
        }
        const display = kind === 'json' && !this.csvRawMode ? this.formatJson(this.previewText) : this.previewText;
        return html`
          <div class="text-stage">
            <pre class="text-pre">${display || '(empty file)'}</pre>
          </div>
        `;
      }

      default:
        return html`
          <div class="fallback">
            <div>
              <div style="font-size:36px;margin-bottom:10px">📎</div>
              <div style="font-size:16px;font-weight:600;color:var(--text-primary);margin-bottom:6px">
                ${att.fileName}
              </div>
              <div style="font-size:12px;margin-bottom:16px">
                ${att.contentType} · ${formatBytes(att.sizeBytes)}<br />
                Inline preview isn't available for this file type yet.
              </div>
              <a class="btn primary" href=${this.downloadUrl(att)} download>⬇ Download File</a>
            </div>
          </div>
        `;
    }
  }

  render() {
    const att = this.currentAttachment;
    if (!att) return null;

    const kind = this.detectKind(att);
    const hasMultiple = this.attachments.length > 1;

    return html`
      <div class="modal" @click=${(e: Event) => e.stopPropagation()}>
        <div class="header">
          <div class="title-wrap">
            <span class="filename" title=${att.fileName}>${att.fileName}</span>
            <span class="pill">${kind.toUpperCase()}</span>
            <span class="pill">${formatBytes(att.sizeBytes)}</span>
          </div>

          <div class="controls">
            ${hasMultiple
              ? html`
                  <button class="btn" ?disabled=${this.activeIndex <= 0} @click=${() => this.setIndex(this.activeIndex - 1)}>
                    ←
                  </button>
                  <span class="pill">${this.activeIndex + 1} / ${this.attachments.length}</span>
                  <button
                    class="btn"
                    ?disabled=${this.activeIndex >= this.attachments.length - 1}
                    @click=${() => this.setIndex(this.activeIndex + 1)}
                  >
                    →
                  </button>
                `
              : null}

            ${kind === 'image'
              ? html`
                  <button class="btn" @click=${() => (this.imageZoom = 'fit')}>Fit</button>
                  <button class="btn" @click=${() => (this.imageZoom = 100)}>100%</button>
                  <button class="btn" @click=${() => (this.imageZoom = 150)}>150%</button>
                `
              : null}

            ${kind === 'csv' || kind === 'json'
              ? html`
                  <button class="btn" @click=${() => (this.csvRawMode = !this.csvRawMode)}>
                    ${this.csvRawMode ? (kind === 'csv' ? 'Table View' : 'Pretty JSON') : 'Raw'}
                  </button>
                `
              : null}

            ${(kind === 'csv' || kind === 'json' || kind === 'docx' || kind === 'text') && this.previewText
              ? html`<button class="btn" @click=${this.copyText}>${this.copied ? '✓ Copied' : 'Copy'}</button>`
              : null}

            <a class="btn" href=${this.inlineUrl(att)} target="_blank" rel="noopener noreferrer" title="Open in new browser tab">
              ↗ Tab
            </a>
            <a class="btn primary" href=${this.downloadUrl(att)} download>
              ⬇ Download
            </a>
            <button class="btn" @click=${this.close}>×</button>
          </div>
        </div>

        <div class="stage">${this.renderStage(att, kind)}</div>

        ${hasMultiple
          ? html`
              <div class="strip">
                ${this.attachments.map(
                  (item, idx) => html`
                    <button
                      class="strip-item ${idx === this.activeIndex ? 'active' : ''}"
                      @click=${() => this.setIndex(idx)}
                    >
                      📎 ${item.fileName}
                    </button>
                  `
                )}
              </div>
            `
          : null}
      </div>
    `;
  }
}
