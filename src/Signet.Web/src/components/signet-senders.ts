import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import type { SenderSummary } from '../api/types';
import { api, formatBytes, formatRelativeDate } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-senders')
export class SignetSenders extends LitElement {
  @state() private senders: SenderSummary[] = [];
  @state() private total = 0;
  @state() private hasMore = false;
  @state() private query = '';
  @state() private sort: 'count' | 'size' | 'recent' | 'unread' = 'count';
  @state() private onlyNewsletters = false;
  @state() private loading = false;
  @state() private busySender = '';
  @state() private feedback = '';
  @state() private isError = false;

  private searchTimer: number | null = null;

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
        max-width: 1080px;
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
        display: flex;
        align-items: center;
        gap: 10px;
      }
      .controls {
        display: flex;
        flex-wrap: wrap;
        gap: 10px;
        align-items: center;
        background: var(--bg-surface);
        backdrop-filter: var(--surface-backdrop);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-lg);
        padding: 14px 16px;
      }
      input[type='search'] {
        flex: 1;
        min-width: 200px;
        padding: 8px 11px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-strong);
        background: var(--bg-canvas);
        color: var(--text-primary);
        font-size: 13px;
      }
      .toggle-label {
        display: inline-flex;
        align-items: center;
        gap: 7px;
        font-size: 12px;
        color: var(--text-secondary);
        cursor: pointer;
        user-select: none;
      }
      input[type='checkbox'] {
        width: 16px;
        height: 16px;
        accent-color: var(--accent);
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
        gap: 16px;
        flex-wrap: wrap;
      }
      .row:last-child {
        border-bottom: none;
      }
      .row:hover {
        background: var(--bg-hover);
      }
      .info {
        flex: 1;
        min-width: 240px;
      }
      .name {
        font-size: 14px;
        font-weight: 600;
        color: var(--text-primary);
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
      }
      .addr {
        font-size: 12px;
        color: var(--text-secondary);
        margin-top: 2px;
      }
      .stats {
        display: flex;
        flex-wrap: wrap;
        gap: 10px;
        margin-top: 6px;
        font-size: 11px;
        color: var(--text-muted);
      }
      .pill {
        display: inline-flex;
        align-items: center;
        gap: 4px;
        padding: 2px 7px;
        border-radius: 999px;
        font-size: 10px;
        font-weight: 600;
        background: var(--bg-elevated);
        color: var(--text-secondary);
      }
      .pill.news {
        background: rgba(245, 158, 11, 0.18);
        color: #fcd34d;
      }
      .pill.trusted {
        background: rgba(16, 185, 129, 0.16);
        color: #6ee7b7;
      }
      .actions {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
      }
      .btn {
        padding: 6px 11px;
        border-radius: var(--radius-sm);
        border: 1px solid var(--border-subtle);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 12px;
        cursor: pointer;
      }
      .btn:hover:not(:disabled) {
        background: var(--bg-hover);
        border-color: var(--border-strong);
      }
      .btn.primary {
        background: var(--accent);
        border-color: var(--accent);
        color: #fff;
        font-weight: 600;
      }
      .btn.warn {
        border-color: rgba(245, 158, 11, 0.45);
        color: #fcd34d;
      }
      .btn:disabled {
        opacity: 0.55;
      }
      .feedback {
        padding: 10px 14px;
        border-radius: var(--radius-md);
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
    void this.load(true);
  }

  private async load(reset = true) {
    this.loading = true;
    try {
      const offset = reset ? 0 : this.senders.length;
      const res = await api.getSenders({
        q: this.query || undefined,
        sort: this.sort,
        onlyNewsletters: this.onlyNewsletters,
        limit: 50,
        offset,
      });
      this.total = res.total;
      this.hasMore = res.hasMore;
      this.senders = reset ? res.items : [...this.senders, ...res.items];
    } finally {
      this.loading = false;
    }
  }

  private onSearchInput(e: InputEvent) {
    this.query = (e.target as HTMLInputElement).value;
    if (this.searchTimer) window.clearTimeout(this.searchTimer);
    this.searchTimer = window.setTimeout(() => void this.load(true), 250);
  }

  private async handleUnsubscribe(s: SenderSummary) {
    this.busySender = s.fromAddress;
    this.feedback = '';
    this.isError = false;
    try {
      const res = await api.unsubscribeSender(s.fromAddress);
      this.feedback = res.message;
      if (!res.executed && res.method === 'manual_link' && res.url) {
        window.open(res.url, '_blank', 'noopener,noreferrer');
      } else if (!res.executed && res.method === 'mailto' && res.mailto) {
        const cleanAddr = res.mailto.replace(/^mailto:/i, '').split('?')[0];
        this.dispatchEvent(
          new CustomEvent('compose-to', { detail: { to: cleanAddr }, bubbles: true, composed: true })
        );
      }
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.busySender = '';
    }
  }

  private async handleBulk(s: SenderSummary, action: 'archive_all' | 'mark_read_all' | 'trash_all') {
    if (action === 'trash_all' && !window.confirm(`Move all ${s.messageCount} messages from ${s.fromAddress} to Trash?`)) {
      return;
    }
    this.busySender = s.fromAddress;
    this.feedback = '';
    this.isError = false;
    try {
      const res = await api.senderBulkAction(s.fromAddress, action);
      this.feedback = `Updated ${res.updatedMessages.toLocaleString()} message(s) across ${res.updatedThreads.toLocaleString()} thread(s) from ${s.fromAddress}.`;
      this.dispatchEvent(new CustomEvent('data-changed', { bubbles: true, composed: true }));
      await this.load(true);
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.busySender = '';
    }
  }

  private async handleTrustDomain(s: SenderSummary) {
    if (!s.domain) return;
    this.busySender = s.fromAddress;
    try {
      const updated = await api.trustImageDomain(s.domain);
      this.feedback = `Added ${s.domain} to trusted image domains.`;
      this.isError = false;
      this.dispatchEvent(new CustomEvent('settings-updated', { detail: updated, bubbles: true, composed: true }));
      this.senders = this.senders.map((x) => (x.domain === s.domain ? { ...x, isImageTrusted: true } : x));
    } finally {
      this.busySender = '';
    }
  }

  render() {
    return html`
      <div class="container">
        <div class="top-bar">
          <h1>
            <span>📣 Senders &amp; Newsletters (${this.total.toLocaleString()})</span>
            <signet-help-trigger topic="senders"></signet-help-trigger>
          </h1>
          <button
            class="btn"
            @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
          >
            ← Back to Inbox
          </button>
        </div>

        ${this.feedback
          ? html`<div class="feedback ${this.isError ? 'error' : ''}">${this.feedback}</div>`
          : null}

        <div class="controls">
          <input
            type="search"
            placeholder="Filter by sender name, email, or domain…"
            .value=${this.query}
            @input=${this.onSearchInput}
          />
          <signet-select
            compact
            style="width:190px"
            .value=${this.sort}
            .options=${[
              { value: 'count', label: 'Sort: Most emails' },
              { value: 'size', label: 'Sort: Most storage (MB)' },
              { value: 'unread', label: 'Sort: Most unread' },
              { value: 'recent', label: 'Sort: Most recent' },
            ]}
            @change=${(e: CustomEvent<{ value: string }>) => {
              this.sort = e.detail.value as typeof this.sort;
              void this.load(true);
            }}
          ></signet-select>
          <label class="toggle-label">
            <input
              type="checkbox"
              .checked=${this.onlyNewsletters}
              @change=${(e: Event) => {
                this.onlyNewsletters = (e.target as HTMLInputElement).checked;
                void this.load(true);
              }}
            />
            <span>Newsletters only (List-Unsubscribe)</span>
          </label>
        </div>

        <div class="card">
          ${this.loading && this.senders.length === 0
            ? html`<div class="empty">Aggregating sender intelligence…</div>`
            : this.senders.length === 0
              ? html`<div class="empty">No matching senders found.</div>`
              : this.senders.map(
                  (s) => html`
                    <div class="row">
                      <div class="info">
                        <div class="name">
                          <span>${s.fromName}</span>
                          ${s.hasUnsubscribe
                            ? html`<span class="pill news">${s.supportsOneClickPost ? '⚡ 1-Click Unsub' : '📰 Mailing List'}</span>`
                            : null}
                          ${s.isImageTrusted ? html`<span class="pill trusted">✓ Trusted Images</span>` : null}
                        </div>
                        <div class="addr">${s.fromAddress}</div>
                        <div class="stats">
                          <span><strong>${s.messageCount.toLocaleString()}</strong> emails</span>
                          <span><strong>${s.unreadCount.toLocaleString()}</strong> unread</span>
                          <span><strong>${formatBytes(s.totalSizeBytes)}</strong> archive size</span>
                          <span>Last: ${formatRelativeDate(s.lastSentAt)}</span>
                        </div>
                      </div>

                      <div class="actions">
                        <button
                          class="btn"
                          @click=${() =>
                            this.dispatchEvent(
                              new CustomEvent('filter-sender', {
                                detail: { sender: s.fromAddress },
                                bubbles: true,
                                composed: true,
                              })
                            )}
                        >
                          View Mail
                        </button>
                        ${s.hasUnsubscribe
                          ? html`
                              <button
                                class="btn warn"
                                ?disabled=${this.busySender === s.fromAddress}
                                @click=${() => this.handleUnsubscribe(s)}
                              >
                                ${s.supportsOneClickPost ? '⚡ 1-Click Unsubscribe' : 'Unsubscribe'}
                              </button>
                            `
                          : null}
                        ${!s.isImageTrusted && s.domain
                          ? html`
                              <button
                                class="btn"
                                ?disabled=${this.busySender === s.fromAddress}
                                @click=${() => this.handleTrustDomain(s)}
                              >
                                Trust Images
                              </button>
                            `
                          : null}
                        <button
                          class="btn"
                          ?disabled=${this.busySender === s.fromAddress}
                          @click=${() => this.handleBulk(s, 'archive_all')}
                        >
                          Archive All
                        </button>
                        <button
                          class="btn"
                          ?disabled=${this.busySender === s.fromAddress}
                          @click=${() => this.handleBulk(s, 'mark_read_all')}
                        >
                          Mark Read
                        </button>
                      </div>
                    </div>
                  `
                )}
        </div>

        ${this.hasMore
          ? html`
              <div style="text-align:center">
                <button class="btn" ?disabled=${this.loading} @click=${() => void this.load(false)}>
                  ${this.loading ? 'Loading…' : `Load more senders (${this.senders.length} of ${this.total})`}
                </button>
              </div>
            `
          : null}
      </div>
    `;
  }
}
