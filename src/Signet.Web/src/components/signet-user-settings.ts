import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { api } from '../api/client';
import { DEFAULT_USER_SETTINGS, type ApiTokenItem, type InboxLayout, type UserSettings } from '../api/types';
import { shadowReset } from '../styles/shared';

@customElement('signet-user-settings')
export class SignetUserSettings extends LitElement {
  @property({ type: Object }) settings: UserSettings = DEFAULT_USER_SETTINGS;

  @state() private draft: UserSettings = { ...DEFAULT_USER_SETTINGS };
  @state() private newDomain = '';
  @state() private saving = false;
  @state() private feedback = '';
  @state() private isError = false;
  @state() private tokens: ApiTokenItem[] = [];
  @state() private newTokenName = 'External AI Agent (MCP)';
  @state() private newlyCreatedToken = '';
  @state() private currentPassphrase = '';
  @state() private newPassphrase = '';
  @state() private confirmPassphrase = '';
  @state() private showPassphrases = false;
  @state() private passphraseSaving = false;
  @state() private passphraseFeedback = '';
  @state() private passphraseError = false;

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
        max-width: 820px;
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
      .card {
        background: var(--bg-surface);
        backdrop-filter: var(--surface-backdrop);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-lg);
        padding: 20px;
      }
      .card h2 {
        margin: 0 0 6px;
        font-size: 15px;
      }
      .sub {
        margin: 0 0 14px;
        font-size: 13px;
        color: var(--text-secondary);
      }
      .setting-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 16px;
        padding: 12px 0;
        border-top: 1px solid var(--border-subtle);
        flex-wrap: wrap;
      }
      .setting-row:first-of-type {
        border-top: none;
        padding-top: 4px;
      }
      .setting-info {
        flex: 1;
        min-width: 240px;
      }
      .setting-title {
        font-size: 13px;
        font-weight: 600;
        color: var(--text-primary);
      }
      .setting-desc {
        font-size: 12px;
        color: var(--text-secondary);
        margin-top: 2px;
      }
      .setting-control {
        min-width: 260px;
        display: flex;
        justify-content: flex-end;
      }
      .toggle-wrap {
        display: inline-flex;
        align-items: center;
        gap: 8px;
        cursor: pointer;
        font-size: 12px;
        color: var(--text-secondary);
      }
      input[type='checkbox'] {
        width: 17px;
        height: 17px;
        accent-color: var(--accent);
        cursor: pointer;
      }
      input[type='text'],
      input[type='password'] {
        flex: 1;
        width: 100%;
        padding: 8px 11px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-strong);
        background: var(--bg-canvas);
        color: var(--text-primary);
        font-size: 13px;
      }
      .passphrase-grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
        gap: 12px;
      }
      .field {
        display: flex;
        flex-direction: column;
        gap: 5px;
      }
      .field label {
        font-size: 12px;
        font-weight: 600;
        color: var(--text-secondary);
      }
      .passphrase-actions {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 12px;
        margin-top: 14px;
        flex-wrap: wrap;
      }
      .status-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 3px 10px;
        border-radius: 999px;
        font-size: 11px;
        font-weight: 600;
        border: 1px solid var(--border-strong);
        background: var(--bg-elevated);
        color: var(--text-secondary);
      }
      .status-pill.custom {
        border-color: rgba(16, 185, 129, 0.4);
        background: rgba(16, 185, 129, 0.12);
        color: var(--success);
      }
      .domain-box {
        margin-top: 10px;
        padding: 14px;
        border-radius: var(--radius-md);
        background: var(--bg-canvas);
        border: 1px solid var(--border-subtle);
      }
      .domain-add {
        display: flex;
        gap: 8px;
        margin-top: 8px;
      }
      .chips {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        margin-top: 10px;
      }
      .chip {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 4px 9px;
        border-radius: 999px;
        border: 1px solid var(--border-strong);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 12px;
      }
      .chip button {
        background: transparent;
        border: none;
        color: var(--text-muted);
        cursor: pointer;
        padding: 0;
        font-size: 13px;
        line-height: 1;
      }
      .chip button:hover {
        color: var(--danger);
      }
      .btn {
        padding: 8px 14px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-elevated);
        color: var(--text-primary);
        font-size: 13px;
        cursor: pointer;
      }
      .btn:hover:not(:disabled) {
        background: var(--bg-hover);
      }
      .btn.primary {
        background: var(--accent);
        border-color: var(--accent);
        color: #fff;
        font-weight: 600;
      }
      .quick-links {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
        gap: 10px;
      }
      .quick-card {
        padding: 12px 14px;
        border-radius: var(--radius-md);
        border: 1px solid var(--border-subtle);
        background: var(--bg-canvas);
        color: var(--text-primary);
        text-align: left;
        cursor: pointer;
      }
      .quick-card:hover {
        border-color: var(--accent);
        background: var(--bg-hover);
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
    `,
  ];

  connectedCallback() {
    super.connectedCallback();
    void this.loadTokens();
  }

  private async loadTokens() {
    try {
      this.tokens = await api.getApiTokens();
    } catch {
      this.tokens = [];
    }
  }

  private async handleCreateToken(e: Event) {
    e.preventDefault();
    this.saving = true;
    this.feedback = '';
    this.isError = false;
    try {
      const created = await api.createApiToken(this.newTokenName.trim() || 'MCP Agent Token');
      this.newlyCreatedToken = created.token;
      this.tokens = [created, ...this.tokens];
      this.feedback = 'Personal API token created — copy it now (it will only be shown once).';
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.saving = false;
    }
  }

  private async handleRevokeToken(id: string) {
    await api.revokeApiToken(id);
    this.tokens = this.tokens.filter((t) => t.id !== id);
    this.feedback = 'API token revoked.';
    this.isError = false;
  }

  private async copyText(text: string, label: string) {
    try {
      await navigator.clipboard.writeText(text);
      this.feedback = `${label} copied to clipboard.`;
      this.isError = false;
    } catch {
      this.feedback = 'Could not copy automatically — select and copy manually.';
    }
  }

  protected willUpdate(changed: Map<string, unknown>) {
    if (changed.has('settings') && this.settings) {
      this.draft = {
        ...this.settings,
        trustedImageDomains: [...(this.settings.trustedImageDomains ?? [])],
      };
    }
  }

  private async persist(next: UserSettings, message = 'Settings saved.') {
    this.draft = next;
    this.saving = true;
    this.feedback = '';
    this.isError = false;
    try {
      const saved = await api.updateUserSettings(next);
      this.draft = saved;
      this.feedback = message;
      this.dispatchEvent(new CustomEvent<UserSettings>('settings-updated', { detail: saved, bubbles: true, composed: true }));
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.saving = false;
    }
  }

  private async addTrustedDomain(e: Event) {
    e.preventDefault();
    const raw = this.newDomain.trim().toLowerCase();
    if (!raw) return;
    const domain = raw.includes('@') ? raw.split('@').pop()! : raw;
    if (!domain) return;
    const nextDomains = Array.from(new Set([...this.draft.trustedImageDomains, domain])).sort();
    this.newDomain = '';
    await this.persist({ ...this.draft, trustedImageDomains: nextDomains }, `Added ${domain} to trusted senders.`);
  }

  private async removeTrustedDomain(domain: string) {
    const nextDomains = this.draft.trustedImageDomains.filter((d) => d !== domain);
    await this.persist({ ...this.draft, trustedImageDomains: nextDomains }, `Removed ${domain}.`);
  }

  private async handleChangePassphrase(e: Event) {
    e.preventDefault();
    this.passphraseFeedback = '';
    this.passphraseError = false;

    if (!this.currentPassphrase) {
      this.passphraseFeedback = 'Enter your current passphrase.';
      this.passphraseError = true;
      return;
    }
    if (this.newPassphrase.length < 8) {
      this.passphraseFeedback = 'New passphrase must be at least 8 characters.';
      this.passphraseError = true;
      return;
    }
    if (this.newPassphrase !== this.confirmPassphrase) {
      this.passphraseFeedback = 'New passphrase and confirmation do not match.';
      this.passphraseError = true;
      return;
    }

    this.passphraseSaving = true;
    try {
      const res = await api.changePassphrase(this.currentPassphrase, this.newPassphrase);
      this.currentPassphrase = '';
      this.newPassphrase = '';
      this.confirmPassphrase = '';
      this.draft = { ...this.draft, hasCustomPassphrase: res.hasCustomPassphrase };
      this.dispatchEvent(
        new CustomEvent<UserSettings>('settings-updated', { detail: this.draft, bubbles: true, composed: true })
      );
      this.passphraseFeedback = 'Passphrase updated. Use your new passphrase the next time you sign in.';
    } catch (err) {
      this.passphraseFeedback = (err as Error).message;
      this.passphraseError = true;
    } finally {
      this.passphraseSaving = false;
    }
  }

  private navTo(path: string) {
    this.dispatchEvent(new CustomEvent<{ path: string }>('navigate', { detail: { path }, bubbles: true, composed: true }));
  }

  render() {
    const s = this.draft;

    return html`
      <div class="container">
        <div class="top-bar">
          <h1>
            <span>⚙ Settings</span>
            <signet-help-trigger topic="settings"></signet-help-trigger>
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

        <section class="card">
          <h2>Reading &amp; Image Privacy</h2>
          <p class="sub">Control how Signet displays emails and handles remote images &amp; tracking pixels.</p>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Remote Images &amp; Tracking Protection</div>
              <div class="setting-desc">
                Choose whether remote images load automatically, only for trustworthy senders, or stay blocked until clicked.
              </div>
            </div>
            <div class="setting-control">
              <signet-select
                .value=${s.remoteImagePolicy}
                .options=${[
                  { value: 'block', label: 'Block by default (Safest)' },
                  { value: 'trusted_only', label: 'Load if sender seems trustworthy' },
                  { value: 'always', label: 'Always load remote images' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  void this.persist({
                    ...s,
                    remoteImagePolicy: e.detail.value as UserSettings['remoteImagePolicy'],
                  })}
              ></signet-select>
            </div>
          </div>

          ${s.remoteImagePolicy !== 'always'
            ? html`
                <div class="domain-box">
                  <div class="setting-title">Trusted Senders &amp; Domains</div>
                  <div class="setting-desc">
                    ${s.remoteImagePolicy === 'trusted_only'
                      ? html`Remote images load automatically for: (1) domains listed below, (2) people you have previously emailed, and (3) high-trust AI-triaged messages (human, receipts, security &ge; P55).`
                      : html`Remote images stay blocked by default, except for domains you explicitly trust below (or via "Always trust" on any email banner).`}
                  </div>
                  <form class="domain-add" @submit=${this.addTrustedDomain}>
                    <input
                      type="text"
                      placeholder="Add domain or email (e.g. github.com, stripe.com)…"
                      .value=${this.newDomain}
                      @input=${(e: InputEvent) => (this.newDomain = (e.target as HTMLInputElement).value)}
                    />
                    <button class="btn primary" type="submit" ?disabled=${this.saving}>Add</button>
                  </form>
                  ${s.trustedImageDomains.length > 0
                    ? html`
                        <div class="chips">
                          ${s.trustedImageDomains.map(
                            (d) => html`
                              <span class="chip">
                                <span>${d}</span>
                                <button type="button" title="Remove" @click=${() => this.removeTrustedDomain(d)}>×</button>
                              </span>
                            `
                          )}
                        </div>
                      `
                    : html`<div class="setting-desc" style="margin-top:8px">No custom trusted domains added yet—you can also click "Trust domain" directly on any email banner.</div>`}
                </div>
              `
            : null}

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Default Email Format</div>
              <div class="setting-desc">Prefer rendered HTML emails or clean plain text by default (you can still toggle per message).</div>
            </div>
            <div class="setting-control">
              <signet-select
                .value=${s.defaultBodyFormat}
                .options=${[
                  { value: 'html', label: 'Rich HTML (Sandboxed)' },
                  { value: 'plain', label: 'Plain Text' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  void this.persist({
                    ...s,
                    defaultBodyFormat: e.detail.value as 'html' | 'plain',
                  })}
              ></signet-select>
            </div>
          </div>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Mark conversation as read when opened</div>
              <div class="setting-desc">Automatically clear unread status when you click a thread in Signet.</div>
            </div>
            <label class="toggle-wrap">
              <input
                type="checkbox"
                .checked=${s.markReadOnOpen}
                @change=${(e: Event) =>
                  void this.persist({ ...s, markReadOnOpen: (e.target as HTMLInputElement).checked })}
              />
              <span>${s.markReadOnOpen ? 'Enabled' : 'Disabled'}</span>
            </label>
          </div>
        </section>

        <section class="card">
          <h2>Inbox &amp; Workflow</h2>
          <p class="sub">Personalize reading layout, list density, AI previews, and keyboard navigation.</p>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Inbox Reading Layout</div>
              <div class="setting-desc">Switch between side-by-side split, top-bottom split, full-width single pane, or slide-over drawer.</div>
            </div>
            <div class="setting-control">
              <signet-select
                .value=${s.inboxLayout ?? 'split-right'}
                .options=${[
                  { value: 'split-right', label: 'Split Right (List + Right Reader)' },
                  { value: 'split-bottom', label: 'Split Bottom (Top List + Bottom Reader)' },
                  { value: 'list-only', label: 'Single Pane (Full-Width List / Reader)' },
                  { value: 'drawer', label: 'Slide-Over Drawer (Full List + Overlay Reader)' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  void this.persist({
                    ...s,
                    inboxLayout: e.detail.value as InboxLayout,
                  })}
              ></signet-select>
            </div>
          </div>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Show AI summaries in inbox list</div>
              <div class="setting-desc">Display 1–2 line AI triage summaries instead of raw email snippets when available.</div>
            </div>
            <label class="toggle-wrap">
              <input
                type="checkbox"
                .checked=${s.showAiSummariesInList}
                @change=${(e: Event) =>
                  void this.persist({ ...s, showAiSummariesInList: (e.target as HTMLInputElement).checked })}
              />
              <span>${s.showAiSummariesInList ? 'Enabled' : 'Disabled'}</span>
            </label>
          </div>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Compact inbox density</div>
              <div class="setting-desc">Tighter row padding so more conversations fit on screen at once.</div>
            </div>
            <label class="toggle-wrap">
              <input
                type="checkbox"
                .checked=${s.compactListDensity}
                @change=${(e: Event) =>
                  void this.persist({ ...s, compactListDensity: (e.target as HTMLInputElement).checked })}
              />
              <span>${s.compactListDensity ? 'Compact' : 'Comfortable'}</span>
            </label>
          </div>

          <div class="setting-row">
            <div class="setting-info">
              <div class="setting-title">Single-key keyboard shortcuts</div>
              <div class="setting-desc">Enable j/k navigation, e (archive), s (star), r (reply), c (compose), a (Ask My Email), and / (search).</div>
            </div>
            <label class="toggle-wrap">
              <input
                type="checkbox"
                .checked=${s.keyboardShortcutsEnabled}
                @change=${(e: Event) =>
                  void this.persist({ ...s, keyboardShortcutsEnabled: (e.target as HTMLInputElement).checked })}
              />
              <span>${s.keyboardShortcutsEnabled ? 'Enabled' : 'Disabled'}</span>
            </label>
          </div>
        </section>

        <section class="card">
          <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:6px;flex-wrap:wrap">
            <h2 style="margin:0">🔐 Security &amp; Passphrase</h2>
            <span class="status-pill ${s.hasCustomPassphrase ? 'custom' : ''}">
              ${s.hasCustomPassphrase ? '✓ Custom passphrase active' : 'Using SIGNET_PASSPHRASE env default'}
            </span>
          </div>
          <p class="sub">
            Change the passphrase used to sign in to Signet. Stored as a salted PBKDF2-SHA256 hash in PostgreSQL and overrides
            <code>SIGNET_PASSPHRASE</code> immediately without restarting the container.
          </p>

          ${this.passphraseFeedback
            ? html`<div class="feedback ${this.passphraseError ? 'error' : ''}" style="margin-bottom:12px">
                ${this.passphraseFeedback}
              </div>`
            : null}

          <form @submit=${this.handleChangePassphrase}>
            <div class="passphrase-grid">
              <div class="field">
                <label for="current-passphrase">Current Passphrase</label>
                <input
                  id="current-passphrase"
                  type=${this.showPassphrases ? 'text' : 'password'}
                  autocomplete="current-password"
                  placeholder="Current passphrase"
                  .value=${this.currentPassphrase}
                  @input=${(e: InputEvent) => (this.currentPassphrase = (e.target as HTMLInputElement).value)}
                />
              </div>
              <div class="field">
                <label for="new-passphrase">New Passphrase</label>
                <input
                  id="new-passphrase"
                  type=${this.showPassphrases ? 'text' : 'password'}
                  autocomplete="new-password"
                  placeholder="At least 8 characters"
                  .value=${this.newPassphrase}
                  @input=${(e: InputEvent) => (this.newPassphrase = (e.target as HTMLInputElement).value)}
                />
              </div>
              <div class="field">
                <label for="confirm-passphrase">Confirm New Passphrase</label>
                <input
                  id="confirm-passphrase"
                  type=${this.showPassphrases ? 'text' : 'password'}
                  autocomplete="new-password"
                  placeholder="Repeat new passphrase"
                  .value=${this.confirmPassphrase}
                  @input=${(e: InputEvent) => (this.confirmPassphrase = (e.target as HTMLInputElement).value)}
                />
              </div>
            </div>

            <div class="passphrase-actions">
              <label class="toggle-wrap">
                <input
                  type="checkbox"
                  .checked=${this.showPassphrases}
                  @change=${(e: Event) => (this.showPassphrases = (e.target as HTMLInputElement).checked)}
                />
                <span>Show passphrases</span>
              </label>
              <button class="btn primary" type="submit" ?disabled=${this.passphraseSaving}>
                ${this.passphraseSaving ? 'Updating…' : 'Update Passphrase'}
              </button>
            </div>
          </form>
        </section>

        <section class="card">
          <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:6px">
            <h2 style="margin:0">🤖 Personal API Tokens &amp; Built-in MCP Server</h2>
            <signet-help-trigger topic="mcp-automation"></signet-help-trigger>
          </div>
          <p class="sub">
            Connect external AI agents (Claude, Cursor, Antigravity, scripts) to Signet's MCP endpoint at
            <code>${window.location.origin}/mcp</code>. Tokens are strictly <strong>read, search &amp; draft only</strong> — agents can never send emails or delete data.
          </p>

          <form class="domain-add" @submit=${this.handleCreateToken}>
            <input
              type="text"
              placeholder="Token label (e.g. Claude Desktop MCP)"
              .value=${this.newTokenName}
              @input=${(e: InputEvent) => (this.newTokenName = (e.target as HTMLInputElement).value)}
            />
            <button class="btn primary" type="submit" ?disabled=${this.saving}>+ Generate Token</button>
          </form>

          ${this.newlyCreatedToken
            ? html`
                <div class="domain-box" style="border-color:var(--accent)">
                  <div class="setting-title">New Token (Copy Now — Shown Once)</div>
                  <div style="display:flex;gap:8px;align-items:center;margin-top:8px;flex-wrap:wrap">
                    <code style="flex:1;word-break:break-all;font-size:12px">${this.newlyCreatedToken}</code>
                    <button
                      type="button"
                      class="btn primary"
                      @click=${() => void this.copyText(this.newlyCreatedToken, 'API token')}
                    >
                      Copy Token
                    </button>
                  </div>
                </div>
              `
            : null}

          ${this.tokens.length > 0
            ? html`
                <div style="margin-top:12px;display:flex;flex-direction:column;gap:8px">
                  ${this.tokens.map(
                    (t) => html`
                      <div
                        style="display:flex;align-items:center;justify-content:space-between;gap:10px;padding:9px 12px;border-radius:var(--radius-md);background:var(--bg-canvas);border:1px solid var(--border-subtle)"
                      >
                        <div>
                          <strong>${t.name}</strong>
                          <code style="margin-left:8px;font-size:11px;color:var(--text-muted)">${t.tokenPrefix}…</code>
                          <div class="setting-desc">
                            Scopes: ${t.scopes} · Created ${new Date(t.createdAt).toLocaleDateString()}
                            ${t.lastUsedAt ? ` · Last used ${new Date(t.lastUsedAt).toLocaleString()}` : ' · Never used'}
                          </div>
                        </div>
                        <button
                          type="button"
                          class="btn"
                          style="color:#fca5a5"
                          @click=${() => void this.handleRevokeToken(t.id)}
                        >
                          Revoke
                        </button>
                      </div>
                    `
                  )}
                </div>
              `
            : html`<div class="setting-desc" style="margin-top:10px">No active API tokens yet.</div>`}

          <div class="domain-box" style="margin-top:14px">
            <div style="display:flex;align-items:center;justify-content:space-between;gap:8px">
              <div class="setting-title">MCP Client Config Snippet</div>
              <button
                type="button"
                class="btn"
                style="padding:4px 9px;font-size:11px"
                @click=${() =>
                  void this.copyText(
                    JSON.stringify(
                      {
                        mcpServers: {
                          signet: {
                            url: `${window.location.origin}/mcp`,
                            headers: {
                              Authorization: `Bearer ${this.newlyCreatedToken || 'YOUR_SIGNET_TOKEN'}`,
                            },
                          },
                        },
                      },
                      null,
                      2
                    ),
                    'MCP JSON config'
                  )}
              >
                Copy JSON
              </button>
            </div>
            <pre style="margin:8px 0 0;font-size:11px;font-family:var(--font-mono);color:var(--text-secondary);overflow-x:auto">${JSON.stringify(
              {
                mcpServers: {
                  signet: {
                    url: `${window.location.origin}/mcp`,
                    headers: {
                      Authorization: `Bearer ${this.newlyCreatedToken || 'YOUR_SIGNET_TOKEN'}`,
                    },
                  },
                },
              },
              null,
              2
            )}</pre>
          </div>
        </section>

        <section class="card">
          <h2>Related Configuration</h2>
          <div class="quick-links">
            <button class="quick-card" @click=${() => this.navTo('/accounts')}>
              <strong>📬 Email Accounts</strong>
              <div class="setting-desc">Gmail IMAP/SMTP &amp; Custom Domains</div>
            </button>
            <button class="quick-card" @click=${() => this.navTo('/ai')}>
              <strong>✨ AI &amp; Privacy Gate</strong>
              <div class="setting-desc">Local/cloud models &amp; pgvector indexing</div>
            </button>
            <button class="quick-card" @click=${() => this.navTo('/themes/themes')}>
              <strong>🎨 Themes &amp; Canvas</strong>
              <div class="setting-desc">Dark/Light tokens, wallpapers &amp; Monaco TS</div>
            </button>
          </div>
        </section>
      </div>
    `;
  }
}
