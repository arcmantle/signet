import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import type { BulkThreadActionPayload, InboxLayout, TagItem, ThreadSummary } from '../api/types';
import { formatRelativeDate } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-thread-list')
export class SignetThreadList extends LitElement {
  @property({ type: Array }) threads: ThreadSummary[] = [];
  @property({ type: Array }) allTags: TagItem[] = [];
  @property({ type: Number }) total = 0;
  @property({ type: String }) selectedThreadId = '';
  @property({ type: String }) searchQuery = '';
  @property({ type: String }) activeSender = '';
  @property({ type: String }) title = 'Inbox';
  @property({ type: Boolean }) loading = false;
  @property({ type: Boolean }) loadingMore = false;
  @property({ type: Boolean }) hasMore = false;
  @property({ type: Boolean }) showAiSummaries = true;
  @property({ type: Boolean, reflect: true }) compact = false;
  @property({ type: Boolean, reflect: true }) wide = false;
  @property({ type: String }) layout: InboxLayout = 'split-right';

  @state() private selectedIds: Set<string> = new Set();
  @state() private showBulkTagMenu = false;
  private lastClickedIdx = -1;
  private searchTimer: number | null = null;
  private sentinelObserver: IntersectionObserver | null = null;

  static styles = [
    shadowReset,
    css`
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
        gap: 9px;
      }
      .top-row {
        display: flex;
        align-items: center;
        gap: 8px;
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
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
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
      .layout-switcher {
        display: inline-flex;
        align-items: center;
        gap: 2px;
        padding: 2px;
        border-radius: var(--radius-sm);
        border: 1px solid var(--border-subtle);
        background: var(--bg-surface);
      }
      .layout-btn {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        width: 24px;
        height: 22px;
        padding: 0;
        border: none;
        border-radius: 4px;
        background: transparent;
        color: var(--text-muted);
        cursor: pointer;
      }
      .layout-btn:hover {
        color: var(--text-primary);
        background: var(--bg-hover);
      }
      .layout-btn.active {
        color: var(--accent-gold, #d4af5a);
        background: var(--accent-soft);
      }
      @media (max-width: 900px) {
        .layout-switcher {
          display: none;
        }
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
      .sender-filter-pill {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 8px;
        padding: 5px 9px;
        border-radius: var(--radius-sm);
        background: var(--accent-soft);
        border: 1px solid var(--accent);
        font-size: 11px;
        color: var(--text-primary);
      }
      .sender-filter-pill button {
        border: none;
        background: transparent;
        color: var(--text-primary);
        cursor: pointer;
        font-weight: 700;
      }
      .bulk-bar {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 5px;
        padding: 8px 12px;
        background: var(--bg-elevated);
        border-bottom: 1px solid var(--border-strong);
        position: relative;
      }
      .bulk-count {
        font-size: 11px;
        font-weight: 700;
        color: var(--text-primary);
        margin-right: 4px;
      }
      .bulk-btn {
        padding: 4px 8px;
        border-radius: var(--radius-sm);
        border: 1px solid var(--border-subtle);
        background: var(--bg-surface);
        color: var(--text-primary);
        font-size: 11px;
        cursor: pointer;
      }
      .bulk-btn:hover {
        background: var(--bg-hover);
        border-color: var(--border-strong);
      }
      .bulk-btn.danger:hover {
        border-color: var(--danger);
        color: #fca5a5;
      }
      .tag-menu {
        position: absolute;
        left: 12px;
        top: calc(100% + 4px);
        z-index: 25;
        background: var(--bg-elevated);
        border: 1px solid var(--border-strong);
        border-radius: var(--radius-md);
        padding: 6px;
        min-width: 170px;
        box-shadow: 0 12px 32px rgba(0, 0, 0, 0.5);
        display: flex;
        flex-direction: column;
        gap: 3px;
      }
      .tag-opt {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 6px 8px;
        border-radius: var(--radius-sm);
        border: none;
        background: transparent;
        color: var(--text-primary);
        font-size: 12px;
        cursor: pointer;
        text-align: left;
      }
      .tag-opt:hover {
        background: var(--bg-hover);
      }
      .list {
        flex: 1;
        min-height: 0;
        overflow-y: auto;
        overscroll-behavior: contain;
        container-type: inline-size;
        container-name: thread-list;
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
      :host([wide]) {
        border-right: none;
      }
      @container thread-list (min-width: 620px) {
        .row {
          flex-direction: row;
          align-items: center;
          gap: 12px;
          padding: 9px 16px;
        }
        .row.compact {
          padding: 6px 14px;
        }
        .row-head {
          width: 190px;
          flex-shrink: 0;
        }
        .row-head .time.date-col,
        .row-head .att-col {
          display: none;
        }
        .wide-content {
          flex: 1;
          min-width: 0;
          display: flex;
          align-items: center;
          gap: 8px;
          overflow: hidden;
        }
        .subject {
          flex-shrink: 0;
          max-width: 48%;
        }
        .snippet {
          flex: 1;
          min-width: 0;
        }
        .meta-row {
          margin-top: 0;
          flex-shrink: 0;
          max-width: 180px;
          flex-wrap: nowrap;
          overflow: hidden;
        }
        .wide-right {
          display: inline-flex;
          align-items: center;
          gap: 8px;
          flex-shrink: 0;
        }
      }
      @container thread-list (min-width: 820px) {
        .row-head {
          width: 220px;
        }
        .meta-row {
          max-width: 260px;
        }
      }
      .wide-right {
        display: none;
      }
      .wide-content {
        display: contents;
      }
      .row.selected {
        background: var(--bg-active);
        box-shadow: inset 3px 0 0 var(--accent);
      }
      .row.checked {
        background: color-mix(in srgb, var(--accent) 12%, transparent);
      }
      .row-head {
        display: flex;
        align-items: center;
        gap: 7px;
      }
      .row-check {
        width: 14px;
        height: 14px;
        margin: 0;
        accent-color: var(--accent);
        cursor: pointer;
        flex-shrink: 0;
        opacity: 0.35;
      }
      .row:hover .row-check,
      .row.checked .row-check,
      .list.selecting .row-check {
        opacity: 1;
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
      .snooze-chip {
        font-size: 10px;
        font-weight: 600;
        padding: 1px 6px;
        border-radius: 999px;
        background: rgba(245, 158, 11, 0.18);
        color: #fcd34d;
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
      .load-more-wrap {
        padding: 14px;
        text-align: center;
      }
      .load-more-btn {
        padding: 7px 14px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-surface);
        color: var(--text-secondary);
        font-size: 12px;
        cursor: pointer;
      }
      .load-more-btn:hover:not(:disabled) {
        color: var(--text-primary);
        border-color: var(--border-strong);
      }
    `,
  ];

  disconnectedCallback() {
    super.disconnectedCallback();
    this.sentinelObserver?.disconnect();
    this.sentinelObserver = null;
  }

  protected updated(changed: Map<string, unknown>) {
    if (changed.has('threads')) {
      // Prune selected IDs that are no longer in the current list
      const valid = new Set(this.threads.map((t) => t.id));
      let pruned = false;
      const next = new Set<string>();
      for (const id of this.selectedIds) {
        if (valid.has(id)) next.add(id);
        else pruned = true;
      }
      if (pruned) this.selectedIds = next;
    }

    this.setupSentinelObserver();
  }

  private setupSentinelObserver() {
    this.sentinelObserver?.disconnect();
    const sentinel = this.renderRoot.querySelector<HTMLElement>('.scroll-sentinel');
    const root = this.renderRoot.querySelector<HTMLElement>('.list');
    if (!sentinel || !root || !this.hasMore) return;

    this.sentinelObserver = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting) && this.hasMore && !this.loading && !this.loadingMore) {
          this.dispatchEvent(new CustomEvent('load-more', { bubbles: true, composed: true }));
        }
      },
      { root, rootMargin: '220px' }
    );
    this.sentinelObserver.observe(sentinel);
  }

  public focusSearch() {
    this.renderRoot.querySelector<HTMLInputElement>('.search-box')?.focus();
  }

  public clearSelection() {
    this.selectedIds = new Set();
    this.showBulkTagMenu = false;
  }

  private onSearchInput(e: InputEvent) {
    const val = (e.target as HTMLInputElement).value;
    if (this.searchTimer) window.clearTimeout(this.searchTimer);
    this.searchTimer = window.setTimeout(() => {
      this.dispatchEvent(new CustomEvent('search-change', { detail: { q: val }, bubbles: true, composed: true }));
    }, 220);
  }

  private toggleRowSelection(e: MouseEvent, threadId: string, idx: number) {
    e.stopPropagation();
    const next = new Set(this.selectedIds);
    if (e.shiftKey && this.lastClickedIdx >= 0) {
      const start = Math.min(this.lastClickedIdx, idx);
      const end = Math.max(this.lastClickedIdx, idx);
      for (let i = start; i <= end; i++) {
        next.add(this.threads[i].id);
      }
    } else if (next.has(threadId)) {
      next.delete(threadId);
    } else {
      next.add(threadId);
    }
    this.lastClickedIdx = idx;
    this.selectedIds = next;
  }

  private emitBulk(action: Omit<BulkThreadActionPayload, 'threadIds'>) {
    const threadIds = Array.from(this.selectedIds);
    if (threadIds.length === 0) return;
    this.showBulkTagMenu = false;
    this.dispatchEvent(
      new CustomEvent<BulkThreadActionPayload>('bulk-action', {
        detail: { threadIds, ...action },
        bubbles: true,
        composed: true,
      })
    );
    this.selectedIds = new Set();
  }

  private tomorrowMorningIso(): string {
    const d = new Date();
    d.setDate(d.getDate() + 1);
    d.setHours(9, 0, 0, 0);
    return d.toISOString();
  }

  private setLayout(next: InboxLayout) {
    if (next === this.layout) return;
    this.dispatchEvent(new CustomEvent<{ layout: InboxLayout }>('layout-change', { detail: { layout: next }, bubbles: true, composed: true }));
  }

  private renderLayoutSwitcher() {
    const items: Array<{ id: InboxLayout; title: string; icon: unknown }> = [
      {
        id: 'split-right',
        title: 'Split Right (List + Right Reader)',
        icon: html`<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="1.5" y="2.5" width="13" height="11" rx="1.5"/><line x1="6.5" y1="2.5" x2="6.5" y2="13.5"/></svg>`,
      },
      {
        id: 'split-bottom',
        title: 'Split Bottom (Top List + Bottom Reader)',
        icon: html`<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="1.5" y="2.5" width="13" height="11" rx="1.5"/><line x1="1.5" y1="7.5" x2="14.5" y2="7.5"/></svg>`,
      },
      {
        id: 'list-only',
        title: 'Single Pane (Full-Width List / Reader)',
        icon: html`<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="1.5" y="2.5" width="13" height="11" rx="1.5"/><line x1="4" y1="6" x2="12" y2="6"/><line x1="4" y1="9" x2="12" y2="9"/></svg>`,
      },
      {
        id: 'drawer',
        title: 'Slide-Over Drawer (Full List + Overlay Reader)',
        icon: html`<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="1.5" y="2.5" width="13" height="11" rx="1.5"/><rect x="7" y="2.5" width="7.5" height="11" rx="1" fill="currentColor" fill-opacity="0.22"/></svg>`,
      },
    ];

    return html`
      <div class="layout-switcher" role="group" aria-label="Inbox layout">
        ${items.map(
          (item) => html`
            <button
              type="button"
              class="layout-btn ${this.layout === item.id ? 'active' : ''}"
              title=${item.title}
              aria-label=${item.title}
              @click=${() => this.setLayout(item.id)}
            >
              ${item.icon}
            </button>
          `
        )}
      </div>
    `;
  }

  private formatParticipants(t: ThreadSummary): string {
    if (!t.participants || t.participants.length === 0) return '(unknown)';
    return t.participants.map((p) => p.name || p.address).slice(0, 3).join(', ');
  }

  render() {
    const selCount = this.selectedIds.size;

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
          ${this.renderLayoutSwitcher()}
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

        ${this.activeSender
          ? html`
              <div class="sender-filter-pill">
                <span>Sender: <strong>${this.activeSender}</strong></span>
                <button
                  type="button"
                  title="Clear sender filter"
                  @click=${() => this.dispatchEvent(new CustomEvent('clear-sender-filter', { bubbles: true, composed: true }))}
                >
                  ×
                </button>
              </div>
            `
          : null}
      </div>

      ${selCount > 0
        ? html`
            <div class="bulk-bar">
              <span class="bulk-count">${selCount} selected</span>
              <button class="bulk-btn" @click=${() => this.emitBulk({ isRead: true })}>✓ Read</button>
              <button class="bulk-btn" @click=${() => this.emitBulk({ isArchived: true })}>▣ Archive</button>
              <button class="bulk-btn" @click=${() => this.emitBulk({ isStarred: true })}>★ Star</button>
              <button
                class="bulk-btn"
                title="Snooze until tomorrow 9:00 AM"
                @click=${() => this.emitBulk({ snoozedUntil: this.tomorrowMorningIso() })}
              >
                ⏰ Snooze
              </button>
              <button class="bulk-btn" @click=${() => (this.showBulkTagMenu = !this.showBulkTagMenu)}>🏷 Tag</button>
              <button class="bulk-btn danger" @click=${() => this.emitBulk({ isTrashed: true })}>⌫ Trash</button>
              <button
                class="bulk-btn"
                @click=${() =>
                  (this.selectedIds =
                    selCount === this.threads.length ? new Set() : new Set(this.threads.map((t) => t.id)))}
              >
                ${selCount === this.threads.length ? 'None' : 'All'}
              </button>
              <button class="bulk-btn" @click=${() => this.clearSelection()}>✕</button>

              ${this.showBulkTagMenu
                ? html`
                    <div class="tag-menu">
                      ${this.allTags.map(
                        (tag) => html`
                          <button class="tag-opt" @click=${() => this.emitBulk({ addTagId: tag.id })}>
                            <span style="color:${tag.color}">●</span>
                            <span>${tag.name}</span>
                          </button>
                        `
                      )}
                    </div>
                  `
                : null}
            </div>
          `
        : null}

      <div class="list ${selCount > 0 ? 'selecting' : ''}">
        ${this.loading && this.threads.length === 0
          ? html`<div class="empty">Loading messages…</div>`
          : this.threads.length === 0
            ? html`<div class="empty">No conversations here yet.</div>`
            : html`
                ${this.threads.map((t, idx) => {
                  const isChecked = this.selectedIds.has(t.id);
                  return html`
                    <div
                      class="row ${t.unreadCount > 0 ? 'unread' : ''} ${t.id === this.selectedThreadId ? 'selected' : ''} ${isChecked ? 'checked' : ''} ${this.compact ? 'compact' : ''}"
                      @click=${() =>
                        this.dispatchEvent(
                          new CustomEvent('select-thread', { detail: { threadId: t.id }, bubbles: true, composed: true })
                        )}
                    >
                      <div class="row-head">
                        <input
                          type="checkbox"
                          class="row-check"
                          .checked=${isChecked}
                          @click=${(e: MouseEvent) => this.toggleRowSelection(e, t.id, idx)}
                        />
                        ${t.unreadCount > 0 ? html`<span class="unread-dot"></span>` : null}
                        <span class="sender">${this.formatParticipants(t)}</span>
                        ${t.messageCount > 1 ? html`<span class="msg-count">${t.messageCount}</span>` : null}
                        ${t.isStarred ? html`<span class="star">★</span>` : null}
                        ${t.hasAttachments ? html`<span class="time att-col">📎</span>` : null}
                        <span class="time date-col">${formatRelativeDate(t.lastMessageAt)}</span>
                      </div>
                      <div class="wide-content">
                        <div class="subject">${t.subject}</div>
                        <div class="snippet">${(this.showAiSummaries ? t.aiSummary : null) || t.snippet || '(empty message)'}</div>
                      </div>
                      ${t.tags.length > 0 || t.aiCategory || t.aiPriority != null || t.snoozedUntil
                        ? html`
                            <div class="meta-row">
                              ${t.snoozedUntil
                                ? html`<span class="snooze-chip">⏰ ${new Date(t.snoozedUntil).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}</span>`
                                : null}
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
                      <div class="wide-right">
                        ${t.hasAttachments ? html`<span class="time">📎</span>` : null}
                        <span class="time">${formatRelativeDate(t.lastMessageAt)}</span>
                      </div>
                    </div>
                  `;
                })}

                ${this.hasMore
                  ? html`
                      <div class="load-more-wrap scroll-sentinel">
                        <button
                          class="load-more-btn"
                          ?disabled=${this.loadingMore}
                          @click=${() => this.dispatchEvent(new CustomEvent('load-more', { bubbles: true, composed: true }))}
                        >
                          ${this.loadingMore
                            ? 'Loading more…'
                            : `Load more (${this.threads.length.toLocaleString()} of ${this.total.toLocaleString()})`}
                        </button>
                      </div>
                    `
                  : null}
              `}
      </div>
    `;
  }
}
