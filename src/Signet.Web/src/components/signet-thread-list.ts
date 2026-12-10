import { LitElement, css, html } from 'lit';
import { customElement, property } from 'lit/decorators.js';
import type { ThreadSummary } from '../api/types';
import { formatRelativeDate } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-thread-list')
export class SignetThreadList extends LitElement {
  @property({ type: Array }) threads: ThreadSummary[] = [];
  @property({ type: Number }) total = 0;
  @property({ type: String }) selectedThreadId = '';
  @property({ type: String }) searchQuery = '';
  @property({ type: String }) title = 'Inbox';
  @property({ type: Boolean }) loading = false;
  @property({ type: Boolean }) showAiSummaries = true;
  @property({ type: Boolean, reflect: true }) compact = false;

  static styles = [shadowReset, css`
    :host {
      display: flex;
      flex-direction: column;
      height: 100%;
      min-height: 0;
      overflow: hidden;
      background: var(--bg-canvas);
      backdrop-filter: var(--surface-backdrop);
      border-right: 1px solid var(--border-subtle);
    }
    .toolbar {
      padding: 12px 14px;
      border-bottom: 1px solid var(--border-subtle);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }
    .top-row {
      display: flex;
      align-items: center;
      gap: 10px;
    }
    .menu-btn {
      display: none;
      background: var(--bg-elevated);
      border: 1px solid var(--border-subtle);
      color: var(--text-primary);
      border-radius: var(--radius-sm);
      padding: 5px 9px;
      cursor: pointer;
    }
    @media (max-width: 900px) {
      .menu-btn {
        display: inline-flex;
      }
    }
    h2 {
      margin: 0;
      font-size: 16px;
      font-weight: 700;
      letter-spacing: -0.02em;
      flex: 1;
      text-transform: capitalize;
    }
    .count {
      font-size: 12px;
      color: var(--text-muted);
    }
    .refresh-btn {
      border: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      color: var(--text-secondary);
      border-radius: var(--radius-sm);
      padding: 5px 9px;
      font-size: 12px;
      cursor: pointer;
    }
    .refresh-btn:hover {
      color: var(--text-primary);
      background: var(--bg-hover);
    }
    .search-box {
      width: 100%;
      padding: 8px 11px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      color: var(--text-primary);
      font-size: 13px;
      outline: none;
    }
    .search-box:focus {
      border-color: var(--accent);
      box-shadow: 0 0 0 2px var(--accent-soft);
    }
    .list {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overscroll-behavior: contain;
    }
    .row {
      padding: 12px 14px;
      border-bottom: 1px solid var(--border-subtle);
      cursor: pointer;
      display: flex;
      flex-direction: column;
      gap: 4px;
      transition: background 0.1s ease;
    }
    .row:hover {
      background: var(--bg-hover);
    }
    :host([compact]) .row {
      padding: 7px 12px;
      gap: 2px;
    }
    :host([compact]) .meta-row {
      margin-top: 1px;
    }
    .row.selected {
      background: var(--bg-active);
      box-shadow: inset 3px 0 0 var(--accent);
    }
    .row-head {
      display: flex;
      align-items: center;
      gap: 8px;
    }
    .unread-dot {
      width: 7px;
      height: 7px;
      border-radius: 50%;
      background: var(--accent);
      flex-shrink: 0;
    }
    .sender {
      flex: 1;
      font-size: 13px;
      color: var(--text-secondary);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .row.unread .sender,
    .row.unread .subject {
      color: var(--text-primary);
      font-weight: 600;
    }
    .msg-count {
      font-size: 11px;
      color: var(--text-muted);
      background: var(--bg-elevated);
      padding: 0 6px;
      border-radius: 999px;
    }
    .time {
      font-size: 11px;
      color: var(--text-muted);
      flex-shrink: 0;
    }
    .subject {
      font-size: 13px;
      color: var(--text-primary);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .snippet {
      font-size: 12px;
      color: var(--text-muted);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .meta-row {
      display: flex;
      align-items: center;
      gap: 6px;
      margin-top: 2px;
      flex-wrap: wrap;
    }
    .tag-chip {
      font-size: 10px;
      font-weight: 600;
      padding: 1px 6px;
      border-radius: 999px;
      border: 1px solid currentColor;
      opacity: 0.9;
    }
    .prio-pill {
      font-size: 10px;
      font-weight: 700;
      padding: 1px 6px;
      border-radius: 999px;
      background: var(--bg-elevated);
      color: var(--text-secondary);
    }
    .prio-pill.high {
      background: rgba(239, 68, 68, 0.18);
      color: #fca5a5;
    }
    .prio-pill.med {
      background: rgba(245, 158, 11, 0.18);
      color: #fcd34d;
    }
    .prio-pill.low {
      background: rgba(148, 163, 184, 0.14);
      color: #94a3b8;
    }
    .star {
      color: #f59e0b;
      font-size: 12px;
    }
    .empty {
      padding: 48px 24px;
      text-align: center;
      color: var(--text-muted);
      font-size: 13px;
    }
  `];

  private searchTimer: number | null = null;

  public focusSearch() {
    this.renderRoot.querySelector<HTMLInputElement>('.search-box')?.focus();
  }

  private onSearchInput(e: InputEvent) {
    const val = (e.target as HTMLInputElement).value;
    if (this.searchTimer) window.clearTimeout(this.searchTimer);
    this.searchTimer = window.setTimeout(() => {
      this.dispatchEvent(new CustomEvent('search-change', { detail: { q: val }, bubbles: true, composed: true }));
    }, 220);
  }

  private formatParticipants(t: ThreadSummary): string {
    if (!t.participants || t.participants.length === 0) return '(unknown)';
    return t.participants.map((p) => p.name || p.address).slice(0, 3).join(', ');
  }

  render() {
    return html`
      <div class="toolbar">
        <div class="top-row">
          <button
            class="menu-btn"
            @click=${() => this.dispatchEvent(new CustomEvent('toggle-sidebar', { bubbles: true, composed: true }))}
          >
            ☰
          </button>
          <h2>${this.title}</h2>
          <span class="count">${this.total.toLocaleString()}</span>
          <button
            class="refresh-btn"
            title="Refresh & sync"
            @click=${() => this.dispatchEvent(new CustomEvent('refresh', { bubbles: true, composed: true }))}
          >
            ↻
          </button>
        </div>

        <input
          class="search-box"
          type="search"
          placeholder="Search mail (press /)…"
          .value=${this.searchQuery}
          @input=${this.onSearchInput}
        />
      </div>

      <div class="list">
        ${this.loading && this.threads.length === 0
          ? html`<div class="empty">Loading messages…</div>`
          : this.threads.length === 0
            ? html`<div class="empty">No conversations here yet.</div>`
            : this.threads.map(
                (t) => html`
                  <div
                    class="row ${t.unreadCount > 0 ? 'unread' : ''} ${t.id === this.selectedThreadId ? 'selected' : ''}"
                    @click=${() =>
                      this.dispatchEvent(
                        new CustomEvent('select-thread', { detail: { threadId: t.id }, bubbles: true, composed: true })
                      )}
                  >
                    <div class="row-head">
                      ${t.unreadCount > 0 ? html`<span class="unread-dot"></span>` : null}
                      <span class="sender">${this.formatParticipants(t)}</span>
                      ${t.messageCount > 1 ? html`<span class="msg-count">${t.messageCount}</span>` : null}
                      ${t.isStarred ? html`<span class="star">★</span>` : null}
                      ${t.hasAttachments ? html`<span class="time">📎</span>` : null}
                      <span class="time">${formatRelativeDate(t.lastMessageAt)}</span>
                    </div>
                    <div class="subject">${t.subject}</div>
                    <div class="snippet">${(this.showAiSummaries ? t.aiSummary : null) || t.snippet || '(empty message)'}</div>
                    ${t.tags.length > 0 || t.aiCategory || t.aiPriority != null
                      ? html`
                          <div class="meta-row">
                            ${t.aiPriority != null
                              ? html`<span class="prio-pill ${t.aiPriority >= 75 ? 'high' : t.aiPriority >= 45 ? 'med' : 'low'}">P${t.aiPriority}</span>`
                              : null}
                            ${t.aiCategory
                              ? html`<span class="tag-chip" style="color:#94a3b8">${t.aiCategory}</span>`
                              : null}
                            ${t.tags.map(
                              (tag) =>
                                html`<span class="tag-chip" style="color:${tag.color}">${tag.name}</span>`
                            )}
                          </div>
                        `
                      : null}
                  </div>
                `
              )}
      </div>
    `;
  }
}
