import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import type { DraftItem } from '../api/types';
import { api, formatRelativeDate } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-drafts')
export class SignetDrafts extends LitElement {
  @state() private drafts: DraftItem[] = [];
  @state() private loading = true;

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
        max-width: 860px;
        margin: 0 auto;
        display: flex;
        flex-direction: column;
        gap: 16px;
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
      }
      .btn {
        padding: 7px 12px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 13px;
        cursor: pointer;
      }
      .btn:hover {
        background: var(--bg-hover);
      }
      .btn.primary {
        background: var(--accent);
        border-color: var(--accent);
        color: #fff;
        font-weight: 600;
      }
      .card {
        background: var(--bg-surface);
        backdrop-filter: var(--surface-backdrop);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-lg);
        overflow: hidden;
      }
      .row {
        padding: 14px 18px;
        border-bottom: 1px solid var(--border-subtle);
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 14px;
        cursor: pointer;
      }
      .row:last-child {
        border-bottom: none;
      }
      .row:hover {
        background: var(--bg-hover);
      }
      .meta {
        flex: 1;
        min-width: 0;
      }
      .subj {
        font-size: 14px;
        font-weight: 600;
        color: var(--text-primary);
        display: flex;
        align-items: center;
        gap: 8px;
      }
      .to {
        font-size: 12px;
        color: var(--text-secondary);
        margin-top: 2px;
      }
      .preview {
        font-size: 12px;
        color: var(--text-muted);
        margin-top: 4px;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .badge {
        font-size: 10px;
        padding: 2px 7px;
        border-radius: 999px;
        background: var(--accent-soft);
        color: var(--accent-gold, #d4af5a);
        font-weight: 600;
      }
      .empty {
        padding: 40px 24px;
        text-align: center;
        color: var(--text-muted);
        font-size: 13px;
      }
    `,
  ];

  connectedCallback() {
    super.connectedCallback();
    void this.load();
  }

  public async load() {
    this.loading = true;
    try {
      this.drafts = await api.getDrafts();
    } finally {
      this.loading = false;
    }
  }

  private async deleteDraft(e: Event, id: string) {
    e.stopPropagation();
    await api.deleteDraft(id);
    this.drafts = this.drafts.filter((d) => d.id !== id);
    this.dispatchEvent(new CustomEvent('draft-changed', { bubbles: true, composed: true }));
  }

  render() {
    return html`
      <div class="container">
        <div class="top-bar">
          <h1>📝 Drafts (${this.drafts.length})</h1>
          <div style="display:flex;gap:8px">
            <button
              class="btn primary"
              @click=${() => this.dispatchEvent(new CustomEvent('compose', { bubbles: true, composed: true }))}
            >
              ✎ New Message
            </button>
            <button
              class="btn"
              @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
            >
              ← Back to Inbox
            </button>
          </div>
        </div>

        <div class="card">
          ${this.loading
            ? html`<div class="empty">Loading drafts…</div>`
            : this.drafts.length === 0
              ? html`<div class="empty">No saved drafts. Compose a message or let an AI/MCP agent draft one for your review.</div>`
              : this.drafts.map(
                  (d) => html`
                    <div
                      class="row"
                      @click=${() =>
                        this.dispatchEvent(
                          new CustomEvent('open-draft', { detail: { draft: d }, bubbles: true, composed: true })
                        )}
                    >
                      <div class="meta">
                        <div class="subj">
                          <span>${d.subject || '(no subject)'}</span>
                          ${d.source === 'ai_draft' ? html`<span class="badge">✨ AI Draft</span>` : null}
                          ${d.source === 'mcp_draft' ? html`<span class="badge">🤖 MCP Draft</span>` : null}
                        </div>
                        <div class="to">
                          To: ${d.to.length > 0 ? d.to.join(', ') : '(no recipients yet)'} · Updated ${formatRelativeDate(d.updatedAt)}
                        </div>
                        <div class="preview">${d.bodyText || '(empty body)'}</div>
                      </div>
                      <div style="display:flex;gap:6px">
                        <button class="btn" @click=${(e: Event) => this.deleteDraft(e, d.id)}>Delete</button>
                      </div>
                    </div>
                  `
                )}
        </div>
      </div>
    `;
  }
}
