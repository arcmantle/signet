import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import { api } from '../api/client';
import type {
  AccountItem,
  AiDraftReplyResult,
  ArchiveStats,
  AttachmentItem,
  BulkThreadActionPayload,
  DraftItem,
  InboxLayout,
  MessageDetail,
  SavedViewItem,
  TagItem,
  ThemeItem,
  ThreadDetail,
  ThreadSummary,
  UserSettings,
} from '../api/types';
import { DEFAULT_USER_SETTINGS } from '../api/types';
import { SignetRouter, type ActiveRoute, type RouteMatch } from '../router/signet-router';
import { applyTheme } from '../theme/theme-engine';
import { shadowReset } from '../styles/shared';
import type { SignetThreadList } from './signet-thread-list';

@customElement('signet-app')
export class SignetApp extends LitElement {
  @state() private authChecked = false;
  @state() private authenticated = false;
  @state() private activeSection: 'mail' | 'drafts' | 'senders' | 'rules' | 'ai' | 'insights' | 'themes' | 'accounts' | 'settings' = 'mail';
  @state() private sidebarOpenMobile = false;
  @state() private triagingThread = false;
  @state() private draftingReply = false;
  @state() private activeTheme: ThemeItem | null = null;
  @state() private previewCanvasSource: string | null = null;
  @state() private userSettings: UserSettings = DEFAULT_USER_SETTINGS;

  @state() private views: SavedViewItem[] = [];
  @state() private tags: TagItem[] = [];
  @state() private accounts: AccountItem[] = [];
  @state() private stats: ArchiveStats | null = null;

  @state() private activeView = 'inbox';
  @state() private activeTag = '';
  @state() private activeAccountId = '';
  @state() private activeSender = '';
  @state() private searchQuery = '';

  @state() private threads: ThreadSummary[] = [];
  @state() private threadsTotal = 0;
  @state() private threadsHasMore = false;
  @state() private loadingThreads = false;
  @state() private loadingMoreThreads = false;

  @state() private selectedThreadId = '';
  @state() private selectedThread: ThreadDetail | null = null;
  @state() private loadingThread = false;

  @state() private composerOpen = false;
  @state() private composeMode: 'new' | 'reply' | 'reply-all' | 'forward' = 'new';
  @state() private replyTarget: MessageDetail | null = null;
  @state() private aiDraftReply: AiDraftReplyResult | null = null;
  @state() private editingDraft: DraftItem | null = null;
  @state() private composeInitialTo = '';
  @state() private chatDrawerOpen = false;
  @state() private helpDrawerOpen = false;
  @state() private helpTopicId = '';
  @state() private attachmentPreview: { messageId: string; attachments: AttachmentItem[]; index: number } | null = null;

  private unsubscribeSse: (() => void) | null = null;
  private workspaceLoaded = false;
  private openThreadSeq = 0;
  private threadCache = new Map<string, ThreadDetail>();

  private readonly router = new SignetRouter(
    this,
    [
      {
        name: 'drafts',
        pattern: '/drafts',
        title: 'Drafts · Signet',
        render: () => html`
          <signet-drafts
            @back-to-mail=${() => this.navigateToMail()}
            @compose=${() => this.openComposer({ mode: 'new' })}
            @open-draft=${(e: CustomEvent<{ draft: DraftItem }>) =>
              this.openComposer({ mode: 'new', draft: e.detail.draft })}
            @draft-changed=${() => void this.loadMeta()}
          ></signet-drafts>
        `,
      },
      {
        name: 'senders',
        pattern: '/senders',
        title: 'Senders & Lists · Signet',
        render: () => html`
          <signet-senders
            @back-to-mail=${() => this.navigateToMail()}
            @filter-sender=${(e: CustomEvent<{ sender: string }>) => {
              const qs = new URLSearchParams();
              if (this.activeAccountId) qs.set('account', this.activeAccountId);
              qs.set('sender', e.detail.sender);
              this.router.goto(`/mail/all?${qs.toString()}`);
            }}
            @compose-to=${(e: CustomEvent<{ to: string }>) =>
              this.openComposer({ mode: 'new', initialTo: e.detail.to })}
            @settings-updated=${(e: CustomEvent<UserSettings>) => {
              this.userSettings = e.detail;
            }}
            @data-changed=${async () => {
              await this.loadMeta();
              await this.loadThreads();
            }}
          ></signet-senders>
        `,
      },
      {
        name: 'settings',
        pattern: '/settings',
        title: 'Settings · Signet',
        render: () => html`
          <signet-user-settings
            .settings=${this.userSettings}
            @settings-updated=${(e: CustomEvent<UserSettings>) => {
              this.userSettings = e.detail;
            }}
            @navigate=${(e: CustomEvent<{ path: string }>) => this.router.goto(e.detail.path)}
            @back-to-mail=${() => this.navigateToMail()}
          ></signet-user-settings>
        `,
      },
      {
        name: 'accounts',
        pattern: '/accounts',
        title: 'Accounts · Signet',
        render: () => html`
          <signet-settings
            .accounts=${this.accounts}
            .stats=${this.stats}
            @back-to-mail=${() => this.navigateToMail()}
            @accounts-changed=${async () => {
              await this.loadMeta();
              await this.loadThreads();
            }}
          ></signet-settings>
        `,
      },
      {
        name: 'ai',
        pattern: '/ai',
        title: 'AI & Models · Signet',
        render: () => html`
          <signet-ai-settings
            @back-to-mail=${() => this.navigateToMail()}
            @data-changed=${async () => {
              await this.loadMeta();
              await this.loadThreads();
            }}
          ></signet-ai-settings>
        `,
      },
      {
        name: 'rules',
        pattern: '/rules',
        title: 'Rules Studio · Signet',
        render: () => html`
          <signet-rules-studio
            @back-to-mail=${() => this.navigateToMail()}
            @data-changed=${async () => {
              await this.loadMeta();
              await this.loadThreads();
            }}
          ></signet-rules-studio>
        `,
      },
      {
        name: 'themes',
        pattern: '/themes/:tab?',
        title: 'Themes & Canvas · Signet',
        render: (match: RouteMatch) => {
          const rawTab = match.params.tab;
          const tab = rawTab === 'backgrounds' || rawTab === 'canvas' ? rawTab : 'themes';
          return html`
            <signet-themes-studio
              .tab=${tab}
              @tab-change=${(e: CustomEvent<{ tab: 'themes' | 'backgrounds' | 'canvas' }>) =>
                this.router.goto(`/themes/${e.detail.tab}`)}
              @preview-canvas-script=${(e: CustomEvent<{ source: string | null }>) =>
                this.handlePreviewCanvasScript(e.detail.source)}
              @back-to-mail=${() => {
                this.handlePreviewCanvasScript(null);
                this.navigateToMail();
              }}
            ></signet-themes-studio>
          `;
        },
      },
      {
        name: 'insights',
        pattern: '/insights/:tab?',
        title: 'Insights & Digests · Signet',
        render: (match: RouteMatch) => {
          const tab = match.params.tab === 'digests' ? 'digests' : 'records';
          return html`
            <signet-insights
              .tab=${tab}
              @tab-change=${(e: CustomEvent<{ tab: 'records' | 'digests' }>) =>
                this.router.goto(`/insights/${e.detail.tab}`)}
              @back-to-mail=${() => this.navigateToMail()}
              @open-thread=${(e: CustomEvent<{ threadId: string }>) =>
                this.navigateToThread(e.detail.threadId)}
            ></signet-insights>
          `;
        },
      },
      {
        name: 'tag-thread',
        pattern: '/tag/:tag/thread/:threadId',
        title: (m: RouteMatch) => `#${m.params.tag ?? 'Tag'} · Signet`,
        render: () => this.renderMailSplitView(),
      },
      {
        name: 'tag',
        pattern: '/tag/:tag',
        title: (m: RouteMatch) => `#${m.params.tag ?? 'Tag'} · Signet`,
        render: () => this.renderMailSplitView(),
      },
      {
        name: 'mail-thread',
        pattern: '/mail/:view/thread/:threadId',
        title: (m: RouteMatch) => `${capitalize(m.params.view ?? 'Inbox')} · Signet`,
        render: () => this.renderMailSplitView(),
      },
      {
        name: 'mail',
        pattern: '/mail/:view',
        title: (m: RouteMatch) => `${capitalize(m.params.view ?? 'Inbox')} · Signet`,
        render: () => this.renderMailSplitView(),
      },
      {
        name: 'root',
        pattern: '/',
        title: 'Inbox · Signet',
        onEnter: () => queueMicrotask(() => this.router.replace('/mail/inbox')),
        render: () => this.renderMailSplitView(),
      },
      {
        name: 'fallback',
        pattern: '/*',
        title: 'Inbox · Signet',
        onEnter: () => queueMicrotask(() => this.router.replace('/mail/inbox')),
        render: () => this.renderMailSplitView(),
      },
    ],
    {
      onRouteChange: (active) => this.syncStateFromRoute(active),
    }
  );

  static styles = [
    shadowReset,
    css`
      :host {
        display: block;
        height: 100dvh;
        overflow: hidden;
      }
      .loading-screen {
        height: 100dvh;
        display: grid;
        place-items: center;
        color: var(--text-muted);
      }
      .shell {
        position: relative;
        z-index: 1;
        display: grid;
        grid-template-columns: 240px minmax(0, 1fr);
        grid-template-rows: minmax(0, 1fr);
        height: 100dvh;
        overflow: hidden;
      }
      .shell > * {
        min-height: 0;
        min-width: 0;
      }
      .mail-workspace {
        position: relative;
        display: grid;
        height: 100%;
        min-height: 0;
        min-width: 0;
        overflow: hidden;
      }
      .mail-workspace > * {
        min-height: 0;
        min-width: 0;
      }
      /* 1. Classic Split Right */
      .mail-workspace.layout-split-right {
        grid-template-columns: 360px minmax(0, 1fr);
        grid-template-rows: minmax(0, 1fr);
      }
      /* 2. Top-Bottom Split */
      .mail-workspace.layout-split-bottom {
        grid-template-columns: minmax(0, 1fr);
        grid-template-rows: minmax(0, 1fr);
      }
      .mail-workspace.layout-split-bottom.has-thread {
        grid-template-rows: 40% minmax(0, 1fr);
      }
      .mail-workspace.layout-split-bottom:not(.has-thread) signet-thread-view {
        display: none;
      }
      .mail-workspace.layout-split-bottom.has-thread signet-thread-list {
        border-bottom: 1px solid var(--border-strong);
      }
      /* 3. Single Pane (Full-Width List / Full-Width Reader) */
      .mail-workspace.layout-list-only {
        grid-template-columns: minmax(0, 1fr);
        grid-template-rows: minmax(0, 1fr);
      }
      .mail-workspace.layout-list-only:not(.has-thread) signet-thread-view {
        display: none;
      }
      .mail-workspace.layout-list-only.has-thread signet-thread-list {
        display: none;
      }
      /* 4. Slide-Over Reading Drawer */
      .mail-workspace.layout-drawer {
        grid-template-columns: minmax(0, 1fr);
        grid-template-rows: minmax(0, 1fr);
      }
      .mail-workspace.layout-drawer signet-thread-view {
        display: none;
      }
      .mail-workspace.layout-drawer.has-thread signet-thread-view {
        display: flex;
        position: absolute;
        top: 0;
        right: 0;
        bottom: 0;
        width: min(940px, 74%);
        z-index: 15;
        background: var(--bg-surface);
        --bg-canvas: var(--bg-surface);
        backdrop-filter: blur(20px);
        border-left: 1px solid var(--border-strong);
        box-shadow: -18px 0 56px rgba(0, 0, 0, 0.55);
      }
      .drawer-scrim {
        display: none;
      }
      .mail-workspace.layout-drawer.has-thread .drawer-scrim {
        display: block;
        position: absolute;
        inset: 0;
        z-index: 12;
        background: rgba(0, 0, 0, 0.35);
      }
      .mobile-backdrop {
        display: none;
      }
      @media (max-width: 1120px) {
        .shell {
          grid-template-columns: 220px minmax(0, 1fr);
        }
        .mail-workspace.layout-split-right {
          grid-template-columns: 310px minmax(0, 1fr);
        }
      }
      @media (max-width: 900px) {
        .shell {
          grid-template-columns: 1fr;
        }
        signet-sidebar {
          position: fixed;
          inset: 0 auto 0 0;
          width: 260px;
          z-index: 40;
          transform: translateX(-100%);
          transition: transform 0.2s ease;
        }
        .shell.sidebar-open signet-sidebar {
          transform: translateX(0);
        }
        .shell.sidebar-open .mobile-backdrop {
          display: block;
          position: fixed;
          inset: 0;
          background: rgba(0, 0, 0, 0.55);
          z-index: 35;
        }
        .mail-workspace.layout-split-right,
        .mail-workspace.layout-split-bottom,
        .mail-workspace.layout-split-bottom.has-thread,
        .mail-workspace.layout-list-only,
        .mail-workspace.layout-drawer {
          grid-template-columns: 1fr;
          grid-template-rows: minmax(0, 1fr);
        }
        .mail-workspace.has-thread signet-thread-list {
          display: none;
        }
        .mail-workspace:not(.has-thread) signet-thread-view {
          display: none;
        }
        .mail-workspace.layout-drawer.has-thread signet-thread-view {
          position: static;
          width: 100%;
          border-left: none;
          box-shadow: none;
        }
        .mail-workspace.layout-drawer.has-thread .drawer-scrim {
          display: none;
        }
      }
    `,
  ];

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('keydown', this.handleKeyDown);
    window.addEventListener('signet:open-help', this.handleOpenHelp as EventListener);
    window.addEventListener('signet:theme-changed', this.handleThemeChanged as EventListener);
    void this.bootstrap();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('keydown', this.handleKeyDown);
    window.removeEventListener('signet:open-help', this.handleOpenHelp as EventListener);
    window.removeEventListener('signet:theme-changed', this.handleThemeChanged as EventListener);
    this.unsubscribeSse?.();
  }

  private handleThemeChanged = (e: CustomEvent<ThemeItem>) => {
    this.activeTheme = e.detail;
  };

  private savedThemeBeforePreview: ThemeItem | null = null;

  private handlePreviewCanvasScript(source: string | null) {
    this.previewCanvasSource = source;
    if (source !== null) {
      if (!this.savedThemeBeforePreview && this.activeTheme) {
        this.savedThemeBeforePreview = this.activeTheme;
      }
      const base = this.savedThemeBeforePreview ?? this.activeTheme;
      if (base) {
        applyTheme(
          {
            ...base,
            backgroundMode: 'canvas',
            canvasScriptSource: source,
            backgroundOpacity: Math.max(0.8, base.backgroundOpacity || 0.85),
            surfaceOpacity: Math.min(0.78, base.surfaceOpacity || 0.78),
          },
          { persistCache: false }
        );
      }
    } else if (this.savedThemeBeforePreview) {
      const restore = this.savedThemeBeforePreview;
      this.savedThemeBeforePreview = null;
      applyTheme(restore, { persistCache: false });
    }
  }

  private async handleToggleThemeMode() {
    try {
      const themes = await api.getThemes();
      const targetSlug = this.activeTheme?.baseMode === 'light' ? 'dark' : 'light';
      const target =
        themes.find((t) => t.slug === targetSlug) ??
        themes.find((t) => t.baseMode === targetSlug);
      if (target) {
        const activated = await api.activateTheme(target.id);
        applyTheme(activated);
      }
    } catch {
      // ignore toggle failure
    }
  }

  private handleOpenHelp = (e: CustomEvent<{ topicId?: string }>) => {
    this.helpTopicId = e.detail?.topicId ?? '';
    this.helpDrawerOpen = true;
  };

  private buildMailQuery(includeSender = true): string {
    const qs = new URLSearchParams();
    if (this.activeAccountId) qs.set('account', this.activeAccountId);
    if (includeSender && this.activeSender) qs.set('sender', this.activeSender);
    const s = qs.toString();
    return s ? `?${s}` : '';
  }

  private openComposer(opts: {
    mode?: 'new' | 'reply' | 'reply-all' | 'forward';
    replyTo?: MessageDetail | null;
    aiDraft?: AiDraftReplyResult | null;
    draft?: DraftItem | null;
    initialTo?: string;
  }) {
    this.sidebarOpenMobile = false;
    this.composeMode = opts.mode ?? 'new';
    this.replyTarget = opts.replyTo ?? null;
    this.aiDraftReply = opts.aiDraft ?? null;
    this.editingDraft = opts.draft ?? null;
    this.composeInitialTo = opts.initialTo ?? '';
    this.composerOpen = true;
  }

  private closeComposer() {
    this.composerOpen = false;
    this.composeMode = 'new';
    this.replyTarget = null;
    this.aiDraftReply = null;
    this.editingDraft = null;
    this.composeInitialTo = '';
  }

  private navigateToMail(view?: string, clearSender = false) {
    const targetView = view ?? (this.activeView || 'inbox');
    if (clearSender) this.activeSender = '';
    this.router.goto(`/mail/${encodeURIComponent(targetView)}${this.buildMailQuery(!clearSender)}`);
  }

  private navigateToTag(tag: string) {
    this.router.goto(`/tag/${encodeURIComponent(tag)}${this.buildMailQuery(false)}`);
  }

  private navigateToThread(threadId: string) {
    const base = this.activeTag
      ? `/tag/${encodeURIComponent(this.activeTag)}`
      : `/mail/${encodeURIComponent(this.activeView || 'inbox')}`;
    this.router.goto(`${base}/thread/${encodeURIComponent(threadId)}${this.buildMailQuery(true)}`);
  }

  private syncStateFromRoute(active: ActiveRoute) {
    const { route, match } = active;
    const prevView = this.activeView;
    const prevTag = this.activeTag;
    const prevAccount = this.activeAccountId;
    const prevSender = this.activeSender;
    const prevThread = this.selectedThreadId;

    this.sidebarOpenMobile = false;

    const queryAccount = match.query.get('account') ?? '';
    const querySender = match.query.get('sender') ?? '';
    if (route.name === 'mail' || route.name === 'mail-thread' || route.name === 'tag' || route.name === 'tag-thread') {
      this.activeAccountId = queryAccount;
      this.activeSender = querySender;
    }

    switch (route.name) {
      case 'drafts':
        this.activeSection = 'drafts';
        return;
      case 'senders':
        this.activeSection = 'senders';
        return;
      case 'accounts':
        this.activeSection = 'accounts';
        return;
      case 'settings':
        this.activeSection = 'settings';
        return;
      case 'ai':
        this.activeSection = 'ai';
        return;
      case 'rules':
        this.activeSection = 'rules';
        return;
      case 'insights':
        this.activeSection = 'insights';
        return;
      case 'themes':
        this.activeSection = 'themes';
        return;
      case 'tag':
      case 'tag-thread':
        this.activeSection = 'mail';
        this.activeTag = match.params.tag ?? '';
        this.selectedThreadId = match.params.threadId ?? '';
        break;
      case 'mail':
      case 'mail-thread':
        this.activeSection = 'mail';
        this.activeView = match.params.view ?? 'inbox';
        this.activeTag = '';
        this.selectedThreadId = match.params.threadId ?? '';
        break;
      default:
        this.activeSection = 'mail';
        return;
    }

    if (!this.authenticated || !this.workspaceLoaded) return;

    const listChanged =
      prevView !== this.activeView ||
      prevTag !== this.activeTag ||
      prevAccount !== this.activeAccountId ||
      prevSender !== this.activeSender;

    if (listChanged) {
      void this.loadThreads();
    }

    if (this.selectedThreadId) {
      if (this.selectedThreadId !== prevThread || this.selectedThread?.id !== this.selectedThreadId) {
        void this.openThread(this.selectedThreadId, true);
      }
    } else {
      this.selectedThread = null;
    }
  }

  private async bootstrap() {
    try {
      const [status, activeTheme] = await Promise.all([
        api.authStatus(),
        api.getActiveTheme().catch(() => null),
      ]);
      if (activeTheme) {
        applyTheme(activeTheme);
        this.activeTheme = activeTheme;
      }
      this.authenticated = status.authenticated;
    } catch {
      this.authenticated = false;
    } finally {
      this.authChecked = true;
    }

    if (this.authenticated) {
      await this.loadWorkspace();
    }
  }

  private async loadWorkspace() {
    this.workspaceLoaded = true;
    await Promise.all([this.loadMeta(), this.loadThreads(), this.loadUserSettings()]);
    if (this.selectedThreadId) {
      await this.openThread(this.selectedThreadId, true);
    }

    this.unsubscribeSse?.();
    this.unsubscribeSse = api.subscribeEvents((evt) => {
      if (
        evt.type === 'message.ingested' ||
        evt.type === 'message.sent' ||
        evt.type === 'message.triaged' ||
        evt.type === 'rule.applied'
      ) {
        void this.loadMeta();
        void this.loadThreads();
        if (typeof evt.payload.threadId === 'string') {
          this.threadCache.delete(evt.payload.threadId);
        }
        if (this.selectedThreadId && evt.payload.threadId === this.selectedThreadId) {
          void this.openThread(this.selectedThreadId, false, true);
        }
      } else if (evt.type === 'account.sync') {
        void this.loadMeta();
      }
    });
  }

  private async loadUserSettings() {
    try {
      this.userSettings = await api.getUserSettings();
    } catch {
      this.userSettings = DEFAULT_USER_SETTINGS;
    }
  }

  private closeCurrentThread() {
    this.openThreadSeq++;
    this.selectedThreadId = '';
    this.selectedThread = null;
    this.loadingThread = false;
    if (this.activeTag) {
      this.navigateToTag(this.activeTag);
    } else {
      this.navigateToMail(this.activeView);
    }
  }

  private async handleLayoutChange(e: CustomEvent<{ layout: InboxLayout }>) {
    const nextSettings: UserSettings = {
      ...this.userSettings,
      inboxLayout: e.detail.layout,
    };
    this.userSettings = nextSettings;
    try {
      this.userSettings = await api.updateUserSettings(nextSettings);
    } catch {
      // keep optimistic layout choice
    }
  }

  private async handleTrustSenderDomain(e: CustomEvent<{ domain: string }>) {
    try {
      this.userSettings = await api.trustImageDomain(e.detail.domain);
      this.threadCache.clear();
      if (this.selectedThreadId) {
        await this.openThread(this.selectedThreadId, false, true);
      }
    } catch {
      // ignore failure; user already saw images in current session
    }
  }

  private async loadMeta() {
    const [views, tags, accounts, stats] = await Promise.all([
      api.getViews(),
      api.getTags(),
      api.getAccounts(),
      api.getStats(),
    ]);
    this.views = views;
    this.tags = tags;
    this.accounts = accounts;
    this.stats = stats;
  }

  private async loadThreads(append = false) {
    if (append) {
      if (this.loadingMoreThreads || !this.threadsHasMore) return;
      this.loadingMoreThreads = true;
    } else {
      this.loadingThreads = true;
    }
    try {
      const offset = append ? this.threads.length : 0;
      const res = await api.getThreads({
        view: this.activeTag ? 'all' : this.activeView,
        tag: this.activeTag || undefined,
        accountId: this.activeAccountId || undefined,
        sender: this.activeSender || undefined,
        q: this.searchQuery || undefined,
        limit: 75,
        offset,
      });
      this.threads = append ? [...this.threads, ...res.items] : res.items;
      this.threadsTotal = res.total;
      this.threadsHasMore = Boolean(res.hasMore ?? offset + res.items.length < res.total);
    } finally {
      this.loadingThreads = false;
      this.loadingMoreThreads = false;
    }
  }

  private async handleBulkAction(e: CustomEvent<BulkThreadActionPayload>) {
    for (const id of e.detail.threadIds) this.threadCache.delete(id);
    await api.bulkThreadAction(e.detail);
    await Promise.all([this.loadThreads(), this.loadMeta()]);
    if (this.selectedThreadId && e.detail.threadIds.includes(this.selectedThreadId)) {
      if (e.detail.isArchived || e.detail.isTrashed || e.detail.snoozedUntil) {
        this.selectedThread = null;
        if (this.activeTag) this.navigateToTag(this.activeTag);
        else this.navigateToMail(this.activeView);
      } else {
        await this.openThread(this.selectedThreadId, false, true);
      }
    }
  }

  private async handleSnoozeThread(e: CustomEvent<{ threadId: string; until: string | null }>) {
    this.threadCache.delete(e.detail.threadId);
    await api.snoozeThread(e.detail.threadId, e.detail.until);
    await Promise.all([this.loadThreads(), this.loadMeta()]);
    if (this.selectedThreadId === e.detail.threadId) {
      if (e.detail.until && this.activeView === 'inbox') {
        this.selectedThread = null;
        this.navigateToMail(this.activeView);
      } else {
        await this.openThread(e.detail.threadId, false, true);
      }
    }
  }

  private cacheThread(detail: ThreadDetail) {
    this.threadCache.delete(detail.id);
    this.threadCache.set(detail.id, detail);
    if (this.threadCache.size > 25) {
      const oldestKey = this.threadCache.keys().next().value;
      if (oldestKey) this.threadCache.delete(oldestKey);
    }
  }

  private async openThread(threadId: string, markRead = true, bypassCache = false) {
    const seq = ++this.openThreadSeq;
    this.selectedThreadId = threadId;

    // Instant 0ms swap from in-memory LRU cache if recently viewed, while refreshing silently if needed
    const cached = !bypassCache ? this.threadCache.get(threadId) : undefined;
    if (cached) {
      this.selectedThread = cached;
      this.loadingThread = false;
    } else {
      this.loadingThread = true;
    }

    try {
      const detail = await api.getThread(threadId);
      if (seq !== this.openThreadSeq) return; // stale request from fast j/k navigation

      const shouldMarkRead = markRead && this.userSettings.markReadOnOpen && detail.unreadCount > 0;
      const effectiveDetail = shouldMarkRead ? { ...detail, unreadCount: 0 } : detail;

      this.cacheThread(effectiveDetail);
      this.selectedThread = effectiveDetail;
      this.loadingThread = false;

      if (shouldMarkRead) {
        // Optimistically clear unread badge in the visible list immediately without waiting for network
        this.threads = this.threads.map((t) => (t.id === threadId ? { ...t, unreadCount: 0 } : t));
        void api
          .updateThreadState(threadId, { isRead: true })
          .then(() => {
            void this.loadMeta();
          })
          .catch(() => undefined);
      }
    } catch {
      if (seq !== this.openThreadSeq) return;
      if (!cached) this.selectedThread = null;
      this.loadingThread = false;
    }
  }

  private async handleThreadState(
    e: CustomEvent<{ threadId: string; isRead?: boolean; isArchived?: boolean; isStarred?: boolean; isTrashed?: boolean }>
  ) {
    const { threadId, ...state } = e.detail;
    this.threadCache.delete(threadId);
    await api.updateThreadState(threadId, state);
    await Promise.all([this.loadThreads(), this.loadMeta()]);
    if (this.selectedThreadId === threadId) {
      if (state.isArchived || state.isTrashed) {
        this.selectedThread = null;
        if (this.activeTag) {
          this.navigateToTag(this.activeTag);
        } else {
          this.navigateToMail(this.activeView);
        }
      } else {
        await this.openThread(threadId, false, true);
      }
    }
  }

  private async handleToggleTag(e: CustomEvent<{ threadId: string; tagId: string; active: boolean }>) {
    const { threadId, tagId, active } = e.detail;
    this.threadCache.delete(threadId);
    if (active) {
      await api.removeThreadTag(threadId, tagId);
    } else {
      await api.addThreadTag(threadId, tagId);
    }
    await Promise.all([this.loadThreads(), this.loadMeta(), this.openThread(threadId, false, true)]);
  }

  private async handleTriageThread(e: CustomEvent<{ threadId: string }>) {
    const { threadId } = e.detail;
    this.threadCache.delete(threadId);
    this.triagingThread = true;
    try {
      await api.triageThread(threadId);
      await Promise.all([this.loadThreads(), this.loadMeta(), this.openThread(threadId, false, true)]);
    } finally {
      this.triagingThread = false;
    }
  }

  private async handleAiDraftReply(e: CustomEvent<{ message: MessageDetail }>) {
    const msg = e.detail.message;
    const guidance = window.prompt('Optional guidance for AI draft (leave blank for a polite default reply):') ?? undefined;
    this.draftingReply = true;
    try {
      const draft = await api.draftAiReply(msg.id, guidance);
      this.openComposer({ mode: 'reply', replyTo: msg, aiDraft: draft });
    } catch (err) {
      window.alert((err as Error).message);
    } finally {
      this.draftingReply = false;
    }
  }

  private isTypingEvent(e: KeyboardEvent): boolean {
    for (const node of e.composedPath()) {
      if (!(node instanceof HTMLElement)) continue;
      const tag = node.tagName;
      if (
        tag === 'INPUT' ||
        tag === 'TEXTAREA' ||
        tag === 'SELECT' ||
        tag === 'SIGNET-SELECT' ||
        node.isContentEditable ||
        node.classList.contains('monaco-editor')
      ) {
        return true;
      }
    }
    return false;
  }

  private handleKeyDown = (e: KeyboardEvent) => {
    if (!this.authenticated || e.isComposing) return;
    if (e.ctrlKey || e.metaKey || e.altKey) return;

    if (e.key === 'Escape') {
      if (this.attachmentPreview) {
        this.attachmentPreview = null;
        return;
      }
      if (this.helpDrawerOpen) {
        this.helpDrawerOpen = false;
        return;
      }
      if (this.composerOpen) {
        this.closeComposer();
        return;
      }
      if (this.chatDrawerOpen) {
        this.chatDrawerOpen = false;
        return;
      }
      if (this.activeSection === 'mail' && this.selectedThreadId) {
        this.closeCurrentThread();
        return;
      }
    }

    if (this.isTypingEvent(e)) return;
    if (!this.userSettings.keyboardShortcutsEnabled) return;

    if (e.key === '?') {
      e.preventDefault();
      this.helpTopicId = '';
      this.helpDrawerOpen = !this.helpDrawerOpen;
      return;
    }

    if (
      this.attachmentPreview ||
      this.helpDrawerOpen ||
      this.composerOpen ||
      this.chatDrawerOpen ||
      this.activeSection !== 'mail'
    )
      return;

    if (e.key === '/') {
      e.preventDefault();
      const list = this.renderRoot.querySelector<SignetThreadList>('signet-thread-list');
      list?.focusSearch();
    } else if (e.key === 'a') {
      e.preventDefault();
      this.chatDrawerOpen = !this.chatDrawerOpen;
    } else if (e.key === 'c') {
      e.preventDefault();
      this.openComposer({ mode: 'new' });
    } else if (e.key === 'j' || e.key === 'k') {
      if (this.threads.length === 0) return;
      const idx = this.threads.findIndex((t) => t.id === this.selectedThreadId);
      const nextIdx =
        e.key === 'j'
          ? Math.min(this.threads.length - 1, idx + 1)
          : Math.max(0, idx <= 0 ? 0 : idx - 1);
      this.navigateToThread(this.threads[nextIdx].id);
    } else if (e.key === 'e' && this.selectedThread) {
      e.preventDefault();
      void this.handleThreadState(
        new CustomEvent('thread-state', {
          detail: { threadId: this.selectedThread.id, isArchived: !this.selectedThread.isArchived },
        })
      );
    } else if (e.key === 's' && this.selectedThread) {
      e.preventDefault();
      void this.handleThreadState(
        new CustomEvent('thread-state', {
          detail: { threadId: this.selectedThread.id, isStarred: !this.selectedThread.isStarred },
        })
      );
    } else if (e.key === 'r' && this.selectedThread && this.selectedThread.messages.length > 0) {
      e.preventDefault();
      this.openComposer({
        mode: 'reply',
        replyTo: this.selectedThread.messages[this.selectedThread.messages.length - 1],
      });
    }
  };

  private currentListTitle(): string {
    if (this.activeTag) {
      const t = this.tags.find((x) => x.slug === this.activeTag);
      return t ? `# ${t.name}` : this.activeTag;
    }
    const v = this.views.find((x) => x.slug === this.activeView);
    return v ? v.name : this.activeView;
  }

  private async handleRefresh() {
    for (const acc of this.accounts) {
      void api.triggerSync(acc.id);
    }
    await Promise.all([this.loadMeta(), this.loadThreads()]);
  }

  private async handleLogout() {
    await api.logout();
    this.unsubscribeSse?.();
    this.authenticated = false;
    this.workspaceLoaded = false;
  }

  private renderMailSplitView() {
    const layout: InboxLayout = this.userSettings.inboxLayout ?? 'split-right';
    const isWideList = layout !== 'split-right';
    const hasThread = Boolean(this.selectedThreadId || this.selectedThread);

    return html`
      <div class="mail-workspace layout-${layout} ${hasThread ? 'has-thread' : ''}">
        <signet-thread-list
          .threads=${this.threads}
          .allTags=${this.tags}
          .total=${this.threadsTotal}
          .selectedThreadId=${this.selectedThreadId}
          .searchQuery=${this.searchQuery}
          .activeSender=${this.activeSender}
          .title=${this.currentListTitle()}
          .loading=${this.loadingThreads}
          .loadingMore=${this.loadingMoreThreads}
          .hasMore=${this.threadsHasMore}
          .showAiSummaries=${this.userSettings.showAiSummariesInList}
          .layout=${layout}
          ?wide=${isWideList}
          ?compact=${this.userSettings.compactListDensity}
          @toggle-sidebar=${() => (this.sidebarOpenMobile = !this.sidebarOpenMobile)}
          @refresh=${this.handleRefresh}
          @layout-change=${this.handleLayoutChange}
          @load-more=${() => void this.loadThreads(true)}
          @bulk-action=${this.handleBulkAction}
          @clear-sender-filter=${() => this.navigateToMail('inbox', true)}
          @search-change=${(e: CustomEvent<{ q: string }>) => {
            this.searchQuery = e.detail.q;
            void this.loadThreads();
          }}
          @select-thread=${(e: CustomEvent<{ threadId: string }>) =>
            this.navigateToThread(e.detail.threadId)}
        ></signet-thread-list>

        <div class="drawer-scrim" @click=${() => this.closeCurrentThread()}></div>

        <signet-thread-view
          .thread=${this.selectedThread}
          .allTags=${this.tags}
          .userSettings=${this.userSettings}
          .layout=${layout}
          .loading=${this.loadingThread}
          .triaging=${this.triagingThread}
          .drafting=${this.draftingReply}
          @trust-sender-domain=${this.handleTrustSenderDomain}
          @snooze-thread=${this.handleSnoozeThread}
          @close-thread=${() => this.closeCurrentThread()}
          @thread-state=${this.handleThreadState}
          @toggle-tag=${this.handleToggleTag}
          @triage-thread=${this.handleTriageThread}
          @ai-draft-reply=${this.handleAiDraftReply}
          @preview-attachment=${(e: CustomEvent<{ messageId: string; attachments: AttachmentItem[]; index: number }>) => {
            this.attachmentPreview = e.detail;
          }}
          @reply=${(e: CustomEvent<{ message: MessageDetail; mode?: 'reply' | 'reply-all' | 'forward' }>) => {
            this.openComposer({ mode: e.detail.mode ?? 'reply', replyTo: e.detail.message });
          }}
        ></signet-thread-view>
      </div>
    `;
  }

  render() {
    if (!this.authChecked) {
      return html`<div class="loading-screen">Loading Signet…</div>`;
    }

    if (!this.authenticated) {
      return html`
        <signet-canvas-backdrop
          .theme=${this.activeTheme}
          .previewScriptSource=${this.previewCanvasSource}
        ></signet-canvas-backdrop>
        <signet-login
          style="position:relative;z-index:1"
          @authenticated=${async () => {
            this.authenticated = true;
            await this.loadWorkspace();
          }}
        ></signet-login>
      `;
    }

    const shellClasses = [
      'shell',
      this.activeSection !== 'mail' ? 'settings-mode' : '',
      this.sidebarOpenMobile ? 'sidebar-open' : '',
      this.selectedThreadId ? 'has-thread' : '',
    ]
      .filter(Boolean)
      .join(' ');

    return html`
      <signet-canvas-backdrop
        .theme=${this.activeTheme}
        .previewScriptSource=${this.previewCanvasSource}
      ></signet-canvas-backdrop>

      <div class=${shellClasses}>
        <div class="mobile-backdrop" @click=${() => (this.sidebarOpenMobile = false)}></div>

        <signet-sidebar
          .views=${this.views}
          .tags=${this.tags}
          .accounts=${this.accounts}
          .stats=${this.stats}
          .activeView=${this.activeView}
          .activeTag=${this.activeTag}
          .activeAccountId=${this.activeAccountId}
          .activeSection=${this.activeSection}
          .themeMode=${this.activeTheme?.baseMode ?? 'dark'}
          @toggle-theme-mode=${this.handleToggleThemeMode}
          @compose=${() => this.openComposer({ mode: 'new' })}
          @select-view=${(e: CustomEvent<{ view: string }>) => {
            this.navigateToMail(e.detail.view, true);
          }}
          @select-tag=${(e: CustomEvent<{ tag: string }>) => {
            this.navigateToTag(e.detail.tag);
          }}
          @select-account=${(e: CustomEvent<{ accountId: string }>) => {
            this.activeAccountId = e.detail.accountId;
            if (this.activeTag) {
              this.navigateToTag(this.activeTag);
            } else {
              this.navigateToMail(this.activeView);
            }
          }}
          @open-chat=${() => {
            this.sidebarOpenMobile = false;
            this.chatDrawerOpen = true;
          }}
          @open-settings=${() => this.router.goto('/settings')}
          @open-section=${(e: CustomEvent<{ section: 'mail' | 'drafts' | 'senders' | 'rules' | 'ai' | 'insights' | 'themes' | 'accounts' | 'settings' }>) => {
            const map: Record<string, string> = {
              drafts: '/drafts',
              senders: '/senders',
              rules: '/rules',
              ai: '/ai',
              insights: '/insights/records',
              themes: '/themes/themes',
              accounts: '/accounts',
              settings: '/settings',
              mail: `/mail/${encodeURIComponent(this.activeView || 'inbox')}`,
            };
            this.router.goto(map[e.detail.section] ?? '/mail/inbox');
          }}
          @meta-changed=${() => void this.loadMeta()}
          @logout=${this.handleLogout}
        ></signet-sidebar>

        ${this.router.outlet()}
      </div>

      ${this.chatDrawerOpen
        ? html`
            <signet-chat-drawer
              .accountId=${this.activeAccountId}
              @click=${() => (this.chatDrawerOpen = false)}
              @close=${() => (this.chatDrawerOpen = false)}
              @open-thread=${(e: CustomEvent<{ threadId: string }>) => {
                this.chatDrawerOpen = false;
                this.navigateToThread(e.detail.threadId);
              }}
            ></signet-chat-drawer>
          `
        : null}

      ${this.helpDrawerOpen
        ? html`
            <signet-help-drawer
              .topicId=${this.helpTopicId}
              @click=${() => (this.helpDrawerOpen = false)}
              @close=${() => (this.helpDrawerOpen = false)}
              @select-topic=${(e: CustomEvent<{ topicId: string }>) => (this.helpTopicId = e.detail.topicId)}
            ></signet-help-drawer>
          `
        : null}

      ${this.attachmentPreview
        ? html`
            <signet-attachment-viewer
              .messageId=${this.attachmentPreview.messageId}
              .attachments=${this.attachmentPreview.attachments}
              .activeIndex=${this.attachmentPreview.index}
              @click=${() => (this.attachmentPreview = null)}
              @close=${() => (this.attachmentPreview = null)}
            ></signet-attachment-viewer>
          `
        : null}

      ${this.composerOpen
        ? html`
            <signet-composer
              .accounts=${this.accounts}
              .composeMode=${this.composeMode}
              .replyTo=${this.replyTarget}
              .aiDraft=${this.aiDraftReply}
              .initialDraft=${this.editingDraft}
              .initialTo=${this.composeInitialTo}
              @draft-changed=${() => void this.loadMeta()}
              @close=${() => this.closeComposer()}
              @sent=${async (e: CustomEvent<{ threadId: string }>) => {
                this.closeComposer();
                await Promise.all([this.loadMeta(), this.loadThreads()]);
                if (e.detail?.threadId) {
                  this.navigateToThread(e.detail.threadId);
                }
              }}
            ></signet-composer>
          `
        : null}
    `;
  }
}

function capitalize(str: string): string {
  return str ? str.charAt(0).toUpperCase() + str.slice(1) : '';
}
