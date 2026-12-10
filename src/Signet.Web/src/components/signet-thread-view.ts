import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { repeat } from 'lit/directives/repeat.js';
import type { InboxLayout, MessageDetail, TagItem, ThreadDetail, UserSettings } from '../api/types';
import { DEFAULT_USER_SETTINGS } from '../api/types';
import { formatBytes } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-thread-view')
export class SignetThreadView extends LitElement {
  @property({ type: Object }) thread: ThreadDetail | null = null;
  @property({ type: Array }) allTags: TagItem[] = [];
  @property({ type: Object }) userSettings: UserSettings = DEFAULT_USER_SETTINGS;
  @property({ type: String }) layout: InboxLayout = 'split-right';
  @property({ type: Boolean }) loading = false;
  @property({ type: Boolean }) triaging = false;
  @property({ type: Boolean }) drafting = false;

  @state() private showRemoteImagesMap: Record<string, boolean> = {};
  @state() private plainTextModeMap: Record<string, boolean> = {};
  @state() private showTagPicker = false;
  @state() private showSnoozePicker = false;
  @state() private customSnoozeLocal = '';

  // True A/B double-buffered panes: incoming threads render & size iframes invisibly before atomic swap
  @state() private slots: [ThreadDetail | null, ThreadDetail | null] = [null, null];
  @state() private activeSlot: 0 | 1 = 0;
  @state() private isStaging = false;

  private swapToken = 0;
  private stagingSlotIndex: 0 | 1 | null = null;
  private stagingExpectedIframes = 0;
  private stagingReadyIds = new Set<string>();
  private stagingFallbackTimer: number | null = null;

  static styles = [shadowReset, css`
    :host {
      display: flex;
      flex-direction: column;
      height: 100%;
      min-height: 0;
      background: var(--bg-canvas);
      overflow: hidden;
      position: relative;
    }
    .loading-bar {
      position: absolute;
      top: 0;
      left: 0;
      right: 0;
      height: 2px;
      z-index: 30;
      background: linear-gradient(90deg, transparent, var(--accent), var(--accent-gold, #d4af5a), transparent);
      background-size: 200% 100%;
      animation: signet-shimmer 1.1s linear infinite;
      pointer-events: none;
    }
    @keyframes signet-shimmer {
      0% { background-position: 200% 0; }
      100% { background-position: -200% 0; }
    }
    .stage {
      position: relative;
      flex: 1;
      min-height: 0;
      overflow: hidden;
    }
    .pane {
      position: absolute;
      inset: 0;
      display: flex;
      flex-direction: column;
      min-height: 0;
      overflow: hidden;
      background: var(--bg-canvas);
    }
    .pane.active {
      z-index: 2;
      visibility: visible;
      pointer-events: auto;
    }
    .pane.staging {
      z-index: 1;
      visibility: hidden;
      pointer-events: none;
    }
    .empty {
      flex: 1;
      display: grid;
      place-items: center;
      color: var(--text-muted);
      padding: 32px;
      text-align: center;
    }
    .empty-inner {
      max-width: 340px;
    }
    .empty-inner h3 {
      margin: 0 0 8px;
      color: var(--text-secondary);
      font-size: 16px;
    }
    .kbd-hints {
      display: flex;
      flex-wrap: wrap;
      justify-content: center;
      gap: 8px;
      margin-top: 14px;
      font-size: 12px;
    }
    kbd {
      background: var(--bg-elevated);
      border: 1px solid var(--border-strong);
      border-radius: 4px;
      padding: 1px 6px;
      font-family: var(--font-mono);
      font-size: 11px;
      color: var(--text-primary);
    }
    .header {
      padding: 14px 20px;
      border-bottom: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      backdrop-filter: var(--surface-backdrop);
      display: flex;
      flex-direction: column;
      gap: 10px;
    }
    .header-top {
      display: flex;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
    }
    .back-btn {
      display: none;
      border: 1px solid var(--border-subtle);
      background: var(--bg-elevated);
      color: var(--text-primary);
      border-radius: var(--radius-sm);
      padding: 5px 10px;
      font-size: 12px;
      cursor: pointer;
    }
    .back-btn.always-show {
      display: inline-flex;
      align-items: center;
      gap: 4px;
    }
    .back-btn:hover {
      background: var(--bg-hover);
      border-color: var(--border-strong);
    }
    @media (max-width: 900px) {
      .back-btn {
        display: inline-flex;
      }
    }
    .close-email-btn {
      padding: 6px 10px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: var(--bg-elevated);
      color: var(--text-secondary);
      font-size: 13px;
      line-height: 1;
      cursor: pointer;
    }
    .close-email-btn:hover {
      background: var(--bg-hover);
      border-color: var(--border-strong);
      color: var(--text-primary);
    }
    h1 {
      margin: 0;
      font-size: 18px;
      font-weight: 700;
      letter-spacing: -0.02em;
      flex: 1;
      min-width: 180px;
    }
    .actions {
      display: flex;
      align-items: center;
      gap: 6px;
      flex-wrap: wrap;
      position: relative;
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
    .btn:hover {
      background: var(--bg-hover);
      border-color: var(--border-strong);
    }
    .btn.primary {
      background: var(--accent);
      border-color: var(--accent);
      color: white;
      font-weight: 600;
    }
    .btn.primary:hover {
      background: var(--accent-hover);
    }
    .tag-popover {
      position: absolute;
      right: 0;
      top: calc(100% + 6px);
      z-index: 20;
      background: var(--bg-elevated);
      border: 1px solid var(--border-strong);
      border-radius: var(--radius-md);
      padding: 8px;
      min-width: 180px;
      box-shadow: 0 12px 32px rgba(0, 0, 0, 0.5);
      display: flex;
      flex-direction: column;
      gap: 4px;
    }
    .tag-option {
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
    .tag-option:hover {
      background: var(--bg-hover);
    }
    .messages {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overscroll-behavior: contain;
      padding: 18px 20px 48px;
      display: flex;
      flex-direction: column;
      gap: 16px;
    }
    .msg-card {
      flex-shrink: 0;
      background: var(--bg-surface);
      backdrop-filter: var(--surface-backdrop);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      overflow: hidden;
    }
    .msg-head {
      padding: 14px 18px;
      border-bottom: 1px solid var(--border-subtle);
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
    }
    .from {
      font-weight: 600;
      font-size: 14px;
    }
    .addr {
      color: var(--text-muted);
      font-weight: 400;
      font-size: 12px;
      margin-left: 6px;
    }
    .recipients {
      font-size: 12px;
      color: var(--text-secondary);
      margin-top: 3px;
    }
    .msg-meta {
      display: flex;
      align-items: center;
      gap: 8px;
      font-size: 12px;
      color: var(--text-muted);
    }
    .mini-link {
      color: var(--text-secondary);
      text-decoration: none;
      border: 1px solid var(--border-subtle);
      padding: 3px 8px;
      border-radius: var(--radius-sm);
      background: transparent;
      font-size: 11px;
      cursor: pointer;
    }
    .mini-link:hover {
      color: var(--text-primary);
      border-color: var(--border-strong);
    }
    .privacy-banner {
      padding: 8px 18px;
      background: rgba(245, 158, 11, 0.1);
      border-bottom: 1px solid rgba(245, 158, 11, 0.25);
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
      font-size: 12px;
      color: #fcd34d;
    }
    .privacy-actions {
      display: flex;
      align-items: center;
      gap: 6px;
      flex-wrap: wrap;
    }
    .ai-banner {
      padding: 10px 14px;
      border-radius: var(--radius-md);
      background: rgba(99, 102, 241, 0.1);
      border: 1px solid rgba(99, 102, 241, 0.28);
      font-size: 12px;
      color: var(--text-primary);
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
    }
    .ai-meta {
      display: flex;
      gap: 8px;
      align-items: center;
      color: var(--text-secondary);
      font-size: 11px;
    }
    .body-wrap {
      padding: 18px;
      overflow-x: auto;
    }
    .plain-body {
      margin: 0;
      white-space: pre-wrap;
      word-break: break-word;
      font-family: var(--font-sans);
      font-size: 14px;
      line-height: 1.65;
      color: var(--text-primary);
    }
    iframe.html-frame {
      display: block;
      width: 100%;
      min-height: 160px;
      border: none;
      border-radius: var(--radius-sm);
      background: #ffffff;
    }
    .attachments {
      padding: 12px 18px;
      border-top: 1px solid var(--border-subtle);
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
    }
    .att-chip {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 6px 10px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text-primary);
      text-decoration: none;
      font-size: 12px;
      cursor: pointer;
    }
    .att-chip:hover {
      border-color: var(--accent);
      background: var(--bg-hover);
    }
    .att-dl {
      padding: 6px 8px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: var(--bg-canvas);
      color: var(--text-secondary);
      text-decoration: none;
      font-size: 11px;
    }
    .att-dl:hover {
      border-color: var(--border-strong);
      color: var(--text-primary);
    }
    .att-size {
      color: var(--text-muted);
      font-size: 11px;
    }
  `];

  private emit(name: string, detail?: unknown) {
    this.dispatchEvent(new CustomEvent(name, { detail, bubbles: true, composed: true }));
  }

  private iframeObservers = new WeakMap<HTMLIFrameElement, ResizeObserver>();

  disconnectedCallback() {
    super.disconnectedCallback();
    this.clearStagingTimer();
  }

  private clearStagingTimer() {
    if (this.stagingFallbackTimer !== null) {
      window.clearTimeout(this.stagingFallbackTimer);
      this.stagingFallbackTimer = null;
    }
  }

  private countHtmlIframes(t: ThreadDetail): number {
    let count = 0;
    for (const m of t.messages) {
      const hasHtml = Boolean(m.bodyHtmlSanitized && m.bodyHtmlSanitized.trim().length > 0);
      const explicitPlain = this.plainTextModeMap[m.id];
      const usePlain = !hasHtml
        ? true
        : explicitPlain !== undefined
          ? explicitPlain
          : this.userSettings.defaultBodyFormat === 'plain';
      if (!usePlain) count++;
    }
    return count;
  }

  protected willUpdate(changed: Map<string, unknown>) {
    if (!changed.has('thread')) return;

    const incoming = this.thread;
    const currentActive = this.slots[this.activeSlot];

    if (!incoming) {
      this.clearStagingTimer();
      this.swapToken++;
      this.stagingSlotIndex = null;
      this.isStaging = false;
      this.slots = [null, null];
      return;
    }

    // Same thread refreshed in place (tags/star/trust update) -> update active slot directly, no swap
    if (currentActive && currentActive.id === incoming.id) {
      this.slots = this.activeSlot === 0 ? [incoming, this.slots[1]] : [this.slots[0], incoming];
      return;
    }

    // New thread (either initial open or switching from Thread A -> Thread B):
    // Stage it invisibly in the inactive slot until all HTML iframes load & measure exact height!
    this.clearStagingTimer();
    const token = ++this.swapToken;
    const targetSlot: 0 | 1 = currentActive ? (this.activeSlot === 0 ? 1 : 0) : this.activeSlot;

    this.stagingSlotIndex = targetSlot;
    this.stagingExpectedIframes = this.countHtmlIframes(incoming);
    this.stagingReadyIds.clear();
    this.isStaging = true;
    this.slots = targetSlot === 0 ? [incoming, this.slots[1]] : [this.slots[0], incoming];

    if (this.stagingExpectedIframes === 0) {
      void this.updateComplete.then(() => {
        requestAnimationFrame(() => this.commitSwap(token));
      });
    } else {
      // Safety timeout so slow external images never block switching past 450ms
      this.stagingFallbackTimer = window.setTimeout(() => {
        this.resizeAllInSlot(targetSlot);
        this.commitSwap(token);
      }, 450);
    }
  }

  private resizeAllInSlot(slotIndex: 0 | 1) {
    const pane = this.renderRoot.querySelector<HTMLElement>(`.pane[data-slot="${slotIndex}"]`);
    if (!pane) return;
    for (const iframe of Array.from(pane.querySelectorAll<HTMLIFrameElement>('iframe.html-frame'))) {
      this.resizeIframe(iframe);
    }
  }

  private commitSwap(token: number) {
    if (token !== this.swapToken || this.stagingSlotIndex === null) return;
    this.clearStagingTimer();

    const nextSlot = this.stagingSlotIndex;
    const pane = this.renderRoot.querySelector<HTMLElement>(`.pane[data-slot="${nextSlot}"] .messages`);
    if (pane) pane.scrollTop = 0;

    this.activeSlot = nextSlot;
    this.stagingSlotIndex = null;
    this.isStaging = false;
    this.showTagPicker = false;
    this.showSnoozePicker = false;

    // Clear the old slot cleanly so we don't retain stale iframes
    const nextThread = this.slots[nextSlot];
    this.slots = nextSlot === 0 ? [nextThread, null] : [null, nextThread];
  }

  private buildIframeSrcDoc(msg: MessageDetail, loadImages: boolean): string {
    let body = msg.bodyHtmlSanitized || '';
    if (loadImages) {
      body = body.replaceAll('data-signet-src="', 'src="');
    }
    return `<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8" />
<base target="_blank" />
<style>
  html, body {
    margin: 0;
    padding: 0;
    overflow-y: hidden;
    background: #ffffff;
    color: #111827;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
    font-size: 14px;
    line-height: 1.55;
    word-wrap: break-word;
  }
  body { padding: 14px; }
  img { max-width: 100%; height: auto; }
  table { max-width: 100%; }
  pre { overflow-x: auto; }
  blockquote { border-left: 3px solid #d1d5db; margin-left: 0; padding-left: 12px; color: #4b5563; }
</style>
</head>
<body>${body}</body>
</html>`;
  }

  private resizeIframe(iframe: HTMLIFrameElement) {
    try {
      const doc = iframe.contentDocument;
      if (!doc || !doc.body) return;
      const measured = Math.ceil(
        Math.max(doc.body.scrollHeight, doc.body.offsetHeight, doc.documentElement.scrollHeight)
      );
      const target = Math.max(160, measured + 16);
      if (Math.abs(target - iframe.clientHeight) > 2) {
        iframe.style.height = `${target}px`;
      }
    } catch {
      iframe.style.height = '600px';
    }
  }

  private handleIframeLoad(e: Event, slotIndex: 0 | 1, msgId: string) {
    const iframe = e.target as HTMLIFrameElement;
    this.resizeIframe(iframe);

    try {
      const doc = iframe.contentDocument;
      if (!doc || !doc.body) return;

      this.iframeObservers.get(iframe)?.disconnect();
      const ro = new ResizeObserver(() => this.resizeIframe(iframe));
      ro.observe(doc.body);
      this.iframeObservers.set(iframe, ro);

      for (const img of Array.from(doc.querySelectorAll('img'))) {
        if (!img.complete) {
          img.addEventListener('load', () => this.resizeIframe(iframe), { once: true });
          img.addEventListener('error', () => this.resizeIframe(iframe), { once: true });
        }
      }
    } catch {
      // ignore cross-origin fallback
    }

    // If this iframe belongs to the currently staging slot, track readiness & swap once all iframes are painted!
    if (this.stagingSlotIndex === slotIndex) {
      this.stagingReadyIds.add(msgId);
      if (this.stagingReadyIds.size >= this.stagingExpectedIframes) {
        const token = this.swapToken;
        // Two rAFs let the resized iframe height lay out and rasterize before becoming visible (zero flash!)
        requestAnimationFrame(() => {
          requestAnimationFrame(() => this.commitSwap(token));
        });
      }
    }
  }

  private computeSnoozePreset(kind: 'later' | 'tomorrow' | 'nextweek'): string {
    const d = new Date();
    if (kind === 'later') {
      d.setHours(d.getHours() + 3);
    } else if (kind === 'tomorrow') {
      d.setDate(d.getDate() + 1);
      d.setHours(9, 0, 0, 0);
    } else {
      const daysUntilMon = ((8 - d.getDay()) % 7) || 7;
      d.setDate(d.getDate() + daysUntilMon);
      d.setHours(9, 0, 0, 0);
    }
    return d.toISOString();
  }

  private extractDomain(address: string): string {
    const clean = (address || '').trim().toLowerCase();
    const idx = clean.lastIndexOf('@');
    return idx >= 0 ? clean.slice(idx + 1) : '';
  }

  private threadTagIds(t: ThreadDetail): Set<string> {
    const set = new Set<string>();
    for (const m of t.messages) {
      for (const tag of m.tags) set.add(tag.id);
    }
    return set;
  }

  render() {
    const hasAnySlot = Boolean(this.slots[0] || this.slots[1]);
    const activeThread = this.slots[this.activeSlot];
    const showEmpty = !hasAnySlot || (!activeThread && !this.isStaging);

    if (showEmpty) {
      if (this.loading) {
        return html`<div class="empty"><div class="empty-inner">Loading conversation…</div></div>`;
      }
      return html`
        <div class="empty">
          <div class="empty-inner">
            <h3>Select a conversation</h3>
            <div>Signet keeps your raw <code>.eml</code> archive local and never mutates Gmail.</div>
            <div class="kbd-hints">
              <span><kbd>j</kbd>/<kbd>k</kbd> move</span>
              <span><kbd>e</kbd> archive</span>
              <span><kbd>s</kbd> star</span>
              <span><kbd>r</kbd> reply</span>
              <span><kbd>c</kbd> compose</span>
              <span><kbd>/</kbd> search</span>
              <span><kbd>Esc</kbd> close</span>
            </div>
          </div>
        </div>
      `;
    }

    const showLoadingBar = this.loading || this.isStaging;

    return html`
      ${showLoadingBar ? html`<div class="loading-bar"></div>` : null}
      <div class="stage">
        ${([0, 1] as const).map((slotIdx) => {
          const slotThread = this.slots[slotIdx];
          const isVisible = Boolean(slotThread) && slotIdx === this.activeSlot && this.stagingSlotIndex !== slotIdx;
          return html`
            <div class="pane ${isVisible ? 'active' : 'staging'}" data-slot=${slotIdx}>
              ${slotThread ? this.renderThreadPane(slotThread, slotIdx) : null}
            </div>
          `;
        })}
      </div>
    `;
  }

  private renderThreadPane(t: ThreadDetail, slotIdx: 0 | 1) {
    const latestMessage = t.messages[t.messages.length - 1];
    const activeTags = this.threadTagIds(t);

    return html`
      <div class="header">
        <div class="header-top">
          <button
            class="back-btn ${this.layout === 'list-only' ? 'always-show' : ''}"
            @click=${() => this.emit('close-thread')}
          >
            ← Back
          </button>
          <h1>${t.subject}</h1>
          <div class="actions">
            <button
              class="btn primary"
              @click=${() => this.emit('reply', { thread: t, message: latestMessage, mode: 'reply' })}
            >
              ↩ Reply
            </button>
            <button
              class="btn"
              @click=${() => this.emit('reply', { thread: t, message: latestMessage, mode: 'reply-all' })}
            >
              ↩↩ Reply All
            </button>
            <button
              class="btn"
              @click=${() => this.emit('reply', { thread: t, message: latestMessage, mode: 'forward' })}
            >
              ↪ Forward
            </button>
            <button
              class="btn"
              ?disabled=${this.drafting}
              @click=${() => this.emit('ai-draft-reply', { thread: t, message: latestMessage })}
            >
              ${this.drafting ? '✨ Drafting…' : '✨ AI Draft'}
            </button>
            <button
              class="btn"
              @click=${() => this.emit('thread-state', { threadId: t.id, isArchived: !t.isArchived })}
            >
              ${t.isArchived ? 'Move to Inbox' : 'Archive'}
            </button>
            <button
              class="btn"
              @click=${() => {
                this.showSnoozePicker = !this.showSnoozePicker;
                this.showTagPicker = false;
              }}
            >
              ${t.snoozedUntil ? '⏰ Snoozed' : '⏰ Snooze'}
            </button>
            <button
              class="btn"
              @click=${() => this.emit('thread-state', { threadId: t.id, isStarred: !t.isStarred })}
            >
              ${t.isStarred ? '★ Starred' : '☆ Star'}
            </button>
            <button
              class="btn"
              @click=${() => this.emit('thread-state', { threadId: t.id, isRead: t.unreadCount > 0 })}
            >
              ${t.unreadCount > 0 ? 'Mark Read' : 'Mark Unread'}
            </button>
            <button
              class="btn"
              @click=${() => this.emit('thread-state', { threadId: t.id, isTrashed: !t.isTrashed })}
            >
              ${t.isTrashed ? 'Restore' : 'Trash'}
            </button>
            <button
              class="btn"
              ?disabled=${this.triaging}
              @click=${() => this.emit('triage-thread', { threadId: t.id })}
            >
              ${this.triaging ? '✨ Running…' : '✨ AI Triage'}
            </button>
            <button
              class="btn"
              @click=${() => {
                this.showTagPicker = !this.showTagPicker;
                this.showSnoozePicker = false;
              }}
            >
              🏷 Tags
            </button>
            <signet-help-trigger topic="inbox"></signet-help-trigger>
            <button
              class="close-email-btn"
              title="Close conversation (Esc)"
              aria-label="Close conversation"
              @click=${() => this.emit('close-thread')}
            >
              ✕
            </button>
            ${this.showSnoozePicker
              ? html`
                  <div class="tag-popover" style="min-width:230px">
                    <button
                      class="tag-option"
                      @click=${() => {
                        this.emit('snooze-thread', { threadId: t.id, until: this.computeSnoozePreset('later') });
                        this.showSnoozePicker = false;
                      }}
                    >
                      <span>🌤 Later today (+3h)</span>
                    </button>
                    <button
                      class="tag-option"
                      @click=${() => {
                        this.emit('snooze-thread', { threadId: t.id, until: this.computeSnoozePreset('tomorrow') });
                        this.showSnoozePicker = false;
                      }}
                    >
                      <span>☀ Tomorrow 9:00 AM</span>
                    </button>
                    <button
                      class="tag-option"
                      @click=${() => {
                        this.emit('snooze-thread', { threadId: t.id, until: this.computeSnoozePreset('nextweek') });
                        this.showSnoozePicker = false;
                      }}
                    >
                      <span>📅 Next Monday 9:00 AM</span>
                    </button>
                    <div style="border-top:1px solid var(--border-subtle);margin:4px 0;padding-top:6px;display:flex;flex-direction:column;gap:5px">
                      <input
                        type="datetime-local"
                        style="width:100%;padding:5px;border-radius:4px;border:1px solid var(--border-strong);background:var(--bg-canvas);color:var(--text-primary);font-size:11px"
                        .value=${this.customSnoozeLocal}
                        @input=${(e: InputEvent) => (this.customSnoozeLocal = (e.target as HTMLInputElement).value)}
                      />
                      <button
                        class="btn primary"
                        ?disabled=${!this.customSnoozeLocal}
                        @click=${() => {
                          if (!this.customSnoozeLocal) return;
                          this.emit('snooze-thread', {
                            threadId: t.id,
                            until: new Date(this.customSnoozeLocal).toISOString(),
                          });
                          this.showSnoozePicker = false;
                        }}
                      >
                        Set Custom Snooze
                      </button>
                    </div>
                    ${t.snoozedUntil
                      ? html`
                          <button
                            class="tag-option"
                            style="color:#fca5a5"
                            @click=${() => {
                              this.emit('snooze-thread', { threadId: t.id, until: null });
                              this.showSnoozePicker = false;
                            }}
                          >
                            <span>✕ Unsnooze (Return to Inbox)</span>
                          </button>
                        `
                      : null}
                  </div>
                `
              : null}
            ${this.showTagPicker
              ? html`
                  <div class="tag-popover">
                    ${this.allTags.map((tag) => {
                      const has = activeTags.has(tag.id);
                      return html`
                        <button
                          class="tag-option"
                          @click=${() => {
                            this.emit('toggle-tag', { threadId: t.id, tagId: tag.id, active: has });
                            this.showTagPicker = false;
                          }}
                        >
                          <span style="color:${tag.color}">●</span>
                          <span style="flex:1">${tag.name}</span>
                          <span>${has ? '✓' : ''}</span>
                        </button>
                      `;
                    })}
                  </div>
                `
              : null}
          </div>
        </div>
        ${t.aiSummary || t.aiCategory
          ? html`
              <div class="ai-banner">
                <div>
                  <strong>✨ AI Summary:</strong> ${t.aiSummary || '(no summary)'}
                </div>
                <div class="ai-meta">
                  ${t.aiCategory ? html`<span>Category: <strong>${t.aiCategory}</strong></span>` : null}
                  ${t.aiPriority != null ? html`<span>Priority: <strong>P${t.aiPriority}</strong></span>` : null}
                </div>
              </div>
            `
          : null}
      </div>

      <div class="messages">
        ${repeat(
          t.messages,
          (m) => m.id,
          (m) => {
          const hasHtml = Boolean(m.bodyHtmlSanitized && m.bodyHtmlSanitized.trim().length > 0);
          const explicitPlain = this.plainTextModeMap[m.id];
          const usePlain = !hasHtml
            ? true
            : explicitPlain !== undefined
              ? explicitPlain
              : this.userSettings.defaultBodyFormat === 'plain';

          const senderDomain = this.extractDomain(m.fromAddress);
          const domainExplicitlyTrusted =
            Boolean(senderDomain) &&
            (this.userSettings.trustedImageDomains ?? []).some(
              (d) => d.toLowerCase() === senderDomain
            );
          const autoLoadImages =
            this.userSettings.remoteImagePolicy === 'always' ||
            domainExplicitlyTrusted ||
            (this.userSettings.remoteImagePolicy === 'trusted_only' && Boolean(m.senderIsTrusted));
          const loadRemote = autoLoadImages || Boolean(this.showRemoteImagesMap[m.id]);

          return html`
            <article class="msg-card">
              <div class="msg-head">
                <div>
                  <div class="from">
                    ${m.fromName || m.fromAddress}
                    <span class="addr">&lt;${m.fromAddress}&gt;</span>
                  </div>
                  <div class="recipients">
                    To: ${m.to.map((r) => r.name || r.address).join(', ') || '(none)'}
                    ${m.cc.length > 0 ? html` · Cc: ${m.cc.map((r) => r.name || r.address).join(', ')}` : null}
                  </div>
                </div>
                <div class="msg-meta">
                  <span>${new Date(m.sentAt).toLocaleString()}</span>
                  ${hasHtml
                    ? html`
                        <button
                          class="mini-link"
                          @click=${() =>
                            (this.plainTextModeMap = { ...this.plainTextModeMap, [m.id]: !usePlain })}
                        >
                          ${usePlain ? 'HTML' : 'Plain text'}
                        </button>
                      `
                    : null}
                  <a class="mini-link" href="/api/messages/${m.id}/raw" download>
                    .eml (${formatBytes(m.emlSizeBytes)})
                  </a>
                  <button
                    class="mini-link"
                    @click=${() => this.emit('reply', { thread: t, message: m, mode: 'reply' })}
                  >
                    Reply
                  </button>
                  <button
                    class="mini-link"
                    @click=${() => this.emit('reply', { thread: t, message: m, mode: 'reply-all' })}
                  >
                    Reply All
                  </button>
                  <button
                    class="mini-link"
                    @click=${() => this.emit('reply', { thread: t, message: m, mode: 'forward' })}
                  >
                    Forward
                  </button>
                </div>
              </div>

              ${!usePlain && m.hasRemoteImages && !loadRemote
                ? html`
                    <div class="privacy-banner">
                      <span>
                        ${this.userSettings.remoteImagePolicy === 'trusted_only'
                          ? 'Remote images blocked — sender not yet marked trustworthy.'
                          : 'Remote images & tracking pixels are blocked.'}
                      </span>
                      <div class="privacy-actions">
                        <button
                          class="mini-link"
                          @click=${() =>
                            (this.showRemoteImagesMap = { ...this.showRemoteImagesMap, [m.id]: true })}
                        >
                          Load remote images
                        </button>
                        ${senderDomain
                          ? html`
                              <button
                                class="mini-link"
                                title="Always load remote images from ${senderDomain}"
                                @click=${() => {
                                  this.showRemoteImagesMap = { ...this.showRemoteImagesMap, [m.id]: true };
                                  this.emit('trust-sender-domain', { domain: senderDomain });
                                }}
                              >
                                Always trust ${senderDomain}
                              </button>
                            `
                          : null}
                      </div>
                    </div>
                  `
                : null}

              <div class="body-wrap">
                ${usePlain
                  ? html`<pre class="plain-body">${m.bodyText || '(no body text)'}</pre>`
                  : html`
                      <iframe
                        class="html-frame"
                        sandbox="allow-same-origin allow-popups allow-popups-to-escape-sandbox"
                        .srcdoc=${this.buildIframeSrcDoc(m, loadRemote)}
                        @load=${(e: Event) => this.handleIframeLoad(e, slotIdx, m.id)}
                      ></iframe>
                    `}
              </div>

              ${m.attachments.length > 0
                ? html`
                    <div class="attachments">
                      ${m.attachments.map(
                        (att, idx) => html`
                          <div style="display:flex;flex-direction:column;gap:6px;max-width:100%">
                            <div style="display:flex;align-items:center;gap:4px">
                              <button
                                type="button"
                                class="att-chip"
                                title="Preview ${att.fileName}"
                                @click=${() =>
                                  this.emit('preview-attachment', {
                                    messageId: m.id,
                                    attachments: m.attachments,
                                    index: idx,
                                  })}
                              >
                                <span>👁 ${att.fileName}</span>
                                <span class="att-size">${formatBytes(att.sizeBytes)}</span>
                                ${att.extractionStatus === 'done'
                                  ? html`<span style="color:#6ee7b7;font-size:10px">✓ indexed</span>`
                                  : null}
                              </button>
                              <a
                                class="att-dl"
                                href="/api/messages/${m.id}/attachments/${att.partIndex}"
                                download
                                title="Download ${att.fileName}"
                              >
                                ⬇
                              </a>
                            </div>
                            ${att.extractedPreview
                              ? html`
                                  <details style="font-size:11px;color:var(--text-secondary)">
                                    <summary style="cursor:pointer;color:var(--text-muted)">Extracted text preview</summary>
                                    <pre style="white-space:pre-wrap;background:var(--bg-canvas);padding:8px;border-radius:6px;margin:4px 0 0;max-height:180px;overflow-y:auto;font-family:var(--font-mono)">${att.extractedPreview}</pre>
                                  </details>
                                `
                              : null}
                          </div>
                        `
                      )}
                    </div>
                  `
                : null}
            </article>
          `;
        })}
      </div>
    `;
  }
}
