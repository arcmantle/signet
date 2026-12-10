import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import type { AccountItem, ArchiveStats, SavedViewItem, TagItem } from '../api/types';
import { api, formatBytes } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-sidebar')
export class SignetSidebar extends LitElement {
  @property({ type: Array }) views: SavedViewItem[] = [];
  @property({ type: Array }) tags: TagItem[] = [];
  @property({ type: Array }) accounts: AccountItem[] = [];
  @property({ type: Object }) stats: ArchiveStats | null = null;
  @property({ type: String }) activeView = 'inbox';
  @property({ type: String }) activeTag = '';
  @property({ type: String }) activeAccountId = '';
  @property({ type: String }) activeSection: 'mail' | 'drafts' | 'senders' | 'rules' | 'ai' | 'insights' | 'themes' | 'accounts' | 'settings' = 'mail';
  @property({ type: String }) themeMode: 'dark' | 'light' = 'dark';

  @state() private showNewView = false;
  @state() private newViewName = '';
  @state() private newViewCategory = '';
  @state() private newViewMinPriority = '';
  @state() private newViewTag = '';

  @state() private showNewTag = false;
  @state() private newTagName = '';
  @state() private newTagColor = '#6366f1';

  static styles = [shadowReset, css`
    :host {
      display: flex;
      flex-direction: column;
      height: 100%;
      min-height: 0;
      overflow: hidden;
      background: var(--bg-surface);
      backdrop-filter: var(--surface-backdrop);
      border-right: 1px solid var(--border-subtle);
      user-select: none;
    }
    .header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 16px 14px 12px;
    }
    .brand {
      display: flex;
      align-items: center;
      gap: 10px;
      font-weight: 700;
      font-size: 16px;
      letter-spacing: -0.01em;
    }
    .brand img {
      width: 28px;
      height: 28px;
      border-radius: 7px;
    }
    .brand span {
      background: linear-gradient(120deg, var(--text-primary) 35%, var(--accent-gold, #d4af5a) 100%);
      -webkit-background-clip: text;
      -webkit-text-fill-color: transparent;
    }
    .compose-wrap {
      padding: 0 12px 12px;
    }
    .compose-btn {
      width: 100%;
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 8px;
      padding: 10px 14px;
      border-radius: var(--radius-md);
      border: 1px solid color-mix(in srgb, var(--accent-gold, #d4af5a) 35%, transparent);
      background: linear-gradient(135deg, var(--accent), color-mix(in srgb, var(--accent) 70%, #2b040a));
      color: #fdf8ee;
      font-weight: 600;
      font-size: 13px;
      cursor: pointer;
      box-shadow: inset 0 1px 0 rgba(245, 223, 156, 0.25);
    }
    .compose-btn:hover {
      background: linear-gradient(135deg, var(--accent-hover), var(--accent));
      border-color: color-mix(in srgb, var(--accent-gold, #d4af5a) 55%, transparent);
    }
    .scroll {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      padding: 4px 8px 16px;
    }
    .section-title {
      font-size: 11px;
      font-weight: 600;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--text-muted);
      padding: 14px 10px 6px;
      display: flex;
      align-items: center;
      justify-content: space-between;
    }
    .nav-item {
      width: 100%;
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 8px 10px;
      border: none;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--text-secondary);
      font-size: 13px;
      cursor: pointer;
      text-align: left;
    }
    .nav-item:hover {
      background: var(--bg-hover);
      color: var(--text-primary);
    }
    .nav-item.active {
      background: var(--bg-active);
      color: var(--text-primary);
      font-weight: 600;
    }
    .nav-label {
      flex: 1;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .badge {
      font-size: 11px;
      font-weight: 600;
      padding: 1px 7px;
      border-radius: 999px;
      background: var(--bg-elevated);
      color: var(--text-secondary);
    }
    .nav-item.active .badge {
      background: var(--accent-soft);
      color: var(--accent-gold, #d4af5a);
      border: 1px solid color-mix(in srgb, var(--accent-gold, #d4af5a) 32%, transparent);
    }
    .dot {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      flex-shrink: 0;
    }
    .status-dot {
      width: 7px;
      height: 7px;
      border-radius: 50%;
      flex-shrink: 0;
      background: var(--text-muted);
    }
    .status-dot.listening { background: var(--success); }
    .status-dot.syncing { background: var(--warning); }
    .status-dot.error { background: var(--danger); }
    .footer {
      border-top: 1px solid var(--border-subtle);
      padding: 10px 12px;
      display: flex;
      flex-direction: column;
      gap: 6px;
    }
    .stats {
      font-size: 11px;
      color: var(--text-muted);
      display: flex;
      justify-content: space-between;
    }
    .footer-actions {
      display: flex;
      gap: 6px;
    }
    .ghost-btn {
      flex: 1;
      padding: 7px 8px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: transparent;
      color: var(--text-secondary);
      font-size: 12px;
      cursor: pointer;
      white-space: nowrap;
    }
    .ghost-btn.icon-only {
      flex: 0 0 auto;
      padding: 7px 10px;
    }
    .ghost-btn:hover,
    .ghost-btn.active {
      background: var(--bg-hover);
      color: var(--text-primary);
      border-color: var(--border-strong);
    }
    .mini-add {
      background: transparent;
      border: 1px solid var(--border-subtle);
      color: var(--text-muted);
      border-radius: 4px;
      width: 20px;
      height: 20px;
      line-height: 16px;
      text-align: center;
      cursor: pointer;
      font-size: 13px;
      padding: 0;
    }
    .mini-add:hover {
      color: var(--text-primary);
      border-color: var(--border-strong);
    }
    .inline-form {
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-sm);
      padding: 8px;
      margin: 4px 4px 8px;
      display: flex;
      flex-direction: column;
      gap: 6px;
    }
    .inline-form input,
    .inline-form select {
      width: 100%;
      padding: 5px 7px;
      border-radius: 4px;
      border: 1px solid var(--border-strong);
      background: var(--bg-surface);
      color: var(--text-primary);
      font-size: 12px;
    }
    .del-view {
      background: transparent;
      border: none;
      color: var(--text-muted);
      font-size: 12px;
      cursor: pointer;
      padding: 0 2px;
      opacity: 0;
    }
    .nav-item:hover .del-view {
      opacity: 1;
    }
    .del-view:hover {
      color: #fca5a5;
    }
  `];

  private async handleCreateView(e: Event) {
    e.preventDefault();
    if (!this.newViewName.trim()) return;
    const filter: Record<string, unknown> = { trashed: false };
    if (this.newViewCategory) filter.category = this.newViewCategory;
    if (this.newViewMinPriority) filter.minPriority = Number(this.newViewMinPriority);
    if (this.newViewTag) filter.tag = this.newViewTag;

    await api.createView(this.newViewName.trim(), JSON.stringify(filter));
    this.newViewName = '';
    this.newViewCategory = '';
    this.newViewMinPriority = '';
    this.newViewTag = '';
    this.showNewView = false;
    this.emit('meta-changed');
  }

  private async handleDeleteView(e: Event, id: string) {
    e.stopPropagation();
    await api.deleteView(id);
    this.emit('meta-changed');
  }

  private async handleCreateTag(e: Event) {
    e.preventDefault();
    if (!this.newTagName.trim()) return;
    await api.createTag(this.newTagName.trim(), this.newTagColor);
    this.newTagName = '';
    this.showNewTag = false;
    this.emit('meta-changed');
  }

  private emit(name: string, detail?: unknown) {
    this.dispatchEvent(new CustomEvent(name, { detail, bubbles: true, composed: true }));
  }

  private viewGlyph(slug: string): string {
    switch (slug) {
      case 'inbox': return '📥';
      case 'unread': return '●';
      case 'snoozed': return '⏰';
      case 'starred': return '★';
      case 'sent': return '↗';
      case 'archive': return '▣';
      case 'trash': return '⌫';
      default: return '◈';
    }
  }

  render() {
    return html`
      <div class="header">
        <div class="brand">
          <img src="/icon.svg?v=2" alt="Signet" />
          <span>Signet</span>
        </div>
        <div style="display:flex;align-items:center;gap:6px">
          <button
            class="mini-add"
            style="width:24px;height:22px;font-size:12px"
            title="Switch to ${this.themeMode === 'dark' ? 'Light' : 'Dark'} theme"
            @click=${() => this.emit('toggle-theme-mode')}
          >
            ${this.themeMode === 'dark' ? '☀' : '☾'}
          </button>
          <signet-help-trigger topic="inbox" label="Signet Guide & Shortcuts"></signet-help-trigger>
        </div>
      </div>

      <div class="compose-wrap">
        <button class="compose-btn" @click=${() => this.emit('compose')}>
          <span>✎</span>
          <span>Compose</span>
        </button>
      </div>

      <div class="scroll">
        <div class="section-title">
          <span>Views</span>
          <button class="mini-add" title="Create custom view" @click=${() => (this.showNewView = !this.showNewView)}>+</button>
        </div>

        ${this.showNewView
          ? html`
              <form class="inline-form" @submit=${this.handleCreateView}>
                <input
                  type="text"
                  required
                  placeholder="View name (e.g. Priority Humans)"
                  .value=${this.newViewName}
                  @input=${(e: InputEvent) => (this.newViewName = (e.target as HTMLInputElement).value)}
                />
                <signet-select
                  compact
                  .value=${this.newViewCategory}
                  .options=${[
                    { value: '', label: 'Any AI category' },
                    { value: 'human', label: 'human' },
                    { value: 'newsletter', label: 'newsletter' },
                    { value: 'receipt', label: 'receipt' },
                    { value: 'notification', label: 'notification' },
                    { value: 'security', label: 'security' },
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) => (this.newViewCategory = e.detail.value)}
                ></signet-select>
                <input
                  type="number"
                  min="0"
                  max="100"
                  placeholder="Min priority (e.g. 70)"
                  .value=${this.newViewMinPriority}
                  @input=${(e: InputEvent) => (this.newViewMinPriority = (e.target as HTMLInputElement).value)}
                />
                <signet-select
                  compact
                  .value=${this.newViewTag}
                  .options=${[
                    { value: '', label: 'Any tag' },
                    ...this.tags.map((t) => ({ value: t.slug, label: `#${t.name}` })),
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) => (this.newViewTag = e.detail.value)}
                ></signet-select>
                <button class="ghost-btn active" type="submit">Save View</button>
              </form>
            `
          : null}

        ${this.views.map(
          (v) => html`
            <button
              class="nav-item ${this.activeSection === 'mail' && !this.activeTag && this.activeView === v.slug ? 'active' : ''}"
              @click=${() => this.emit('select-view', { view: v.slug })}
            >
              <span>${this.viewGlyph(v.slug)}</span>
              <span class="nav-label">${v.name}</span>
              ${!v.isSystem
                ? html`<span class="del-view" title="Delete view" @click=${(e: Event) => this.handleDeleteView(e, v.id)}>×</span>`
                : null}
              ${v.badgeCount > 0 ? html`<span class="badge">${v.badgeCount}</span>` : null}
            </button>
          `
        )}

        <button
          class="nav-item ${this.activeSection === 'drafts' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'drafts' })}
        >
          <span>📝</span>
          <span class="nav-label">Drafts</span>
          ${(this.stats?.draftCount ?? 0) > 0 ? html`<span class="badge">${this.stats?.draftCount}</span>` : null}
        </button>

        <div class="section-title">Automation &amp; AI</div>
        <button
          class="nav-item"
          @click=${() => this.emit('open-chat')}
        >
          <span>💬</span>
          <span class="nav-label">Ask My Email</span>
          <span class="badge">a</span>
        </button>
        <button
          class="nav-item ${this.activeSection === 'senders' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'senders' })}
        >
          <span>📣</span>
          <span class="nav-label">Senders &amp; Lists</span>
        </button>
        <button
          class="nav-item ${this.activeSection === 'insights' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'insights' })}
        >
          <span>📊</span>
          <span class="nav-label">Insights &amp; Digests</span>
        </button>
        <button
          class="nav-item ${this.activeSection === 'rules' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'rules' })}
        >
          <span>⚡</span>
          <span class="nav-label">Rules Studio</span>
        </button>
        <button
          class="nav-item ${this.activeSection === 'ai' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'ai' })}
        >
          <span>✨</span>
          <span class="nav-label">AI &amp; Models</span>
        </button>
        <button
          class="nav-item ${this.activeSection === 'themes' ? 'active' : ''}"
          @click=${() => this.emit('open-section', { section: 'themes' })}
        >
          <span>🎨</span>
          <span class="nav-label">Themes &amp; Canvas</span>
        </button>

        <div class="section-title">
          <span>Tags</span>
          <button class="mini-add" title="Create tag" @click=${() => (this.showNewTag = !this.showNewTag)}>+</button>
        </div>

        ${this.showNewTag
          ? html`
              <form class="inline-form" @submit=${this.handleCreateTag}>
                <input
                  type="text"
                  required
                  placeholder="Tag name"
                  .value=${this.newTagName}
                  @input=${(e: InputEvent) => (this.newTagName = (e.target as HTMLInputElement).value)}
                />
                <div style="display:flex;gap:6px;align-items:center">
                  <input
                    type="color"
                    style="width:36px;padding:1px;height:26px"
                    .value=${this.newTagColor}
                    @input=${(e: InputEvent) => (this.newTagColor = (e.target as HTMLInputElement).value)}
                  />
                  <button class="ghost-btn active" type="submit">Add Tag</button>
                </div>
              </form>
            `
          : null}
        ${this.tags.map(
          (t) => html`
            <button
              class="nav-item ${this.activeSection === 'mail' && this.activeTag === t.slug ? 'active' : ''}"
              @click=${() => this.emit('select-tag', { tag: t.slug })}
            >
              <span class="dot" style="background:${t.color}"></span>
              <span class="nav-label">${t.name}</span>
              ${(t.threadCount ?? 0) > 0 ? html`<span class="badge">${t.threadCount}</span>` : null}
            </button>
          `
        )}

        <div class="section-title">
          <span>Accounts</span>
        </div>
        ${this.accounts.length === 0
          ? html`
              <button class="nav-item" @click=${() => this.emit('open-section', { section: 'accounts' })}>
                <span>+</span>
                <span class="nav-label">Connect Gmail…</span>
              </button>
            `
          : html`
              <button
                class="nav-item ${this.activeAccountId === '' && this.activeSection === 'mail' ? 'active' : ''}"
                @click=${() => this.emit('select-account', { accountId: '' })}
              >
                <span class="status-dot listening"></span>
                <span class="nav-label">All Accounts</span>
              </button>
              ${this.accounts.map(
                (a) => html`
                  <button
                    class="nav-item ${this.activeAccountId === a.id && this.activeSection === 'mail' ? 'active' : ''}"
                    @click=${() => this.emit('select-account', { accountId: a.id })}
                    title="${a.emailAddress} (${a.syncStatus})"
                  >
                    <span class="status-dot ${a.syncStatus}"></span>
                    <span class="nav-label">${a.emailAddress}</span>
                  </button>
                `
              )}
            `}
      </div>

      <div class="footer">
        ${this.stats
          ? html`
              <div class="stats">
                <span>${this.stats.totalMessages.toLocaleString()} msgs</span>
                <span>${formatBytes(this.stats.totalEmlBytes)} .eml</span>
              </div>
            `
          : null}
        <div class="footer-actions">
          <button
            class="ghost-btn ${this.activeSection === 'accounts' ? 'active' : ''}"
            @click=${() => this.emit('open-section', { section: 'accounts' })}
          >
            📬 Accounts
          </button>
          <button
            class="ghost-btn ${this.activeSection === 'settings' ? 'active' : ''}"
            @click=${() => this.emit('open-section', { section: 'settings' })}
          >
            ⚙ Settings
          </button>
          <button class="ghost-btn icon-only" title="Lock Signet" @click=${() => this.emit('logout')}>
            🔒
          </button>
        </div>
      </div>
    `;
  }
}
