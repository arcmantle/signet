import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import type { AccountItem, ArchiveStats, CustomDomainWebhookInfo } from '../api/types';
import { api, formatBytes } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-settings')
export class SignetSettings extends LitElement {
  @property({ type: Array }) accounts: AccountItem[] = [];
  @property({ type: Object }) stats: ArchiveStats | null = null;

  @state() private displayName = '';
  @state() private emailAddress = '';
  @state() private appPassword = '';
  @state() private initialSyncDays = 90;
  @state() private testing = false;
  @state() private saving = false;
  @state() private feedback = '';
  @state() private isError = false;

  // Custom Domain form
  @state() private cdDisplayName = '';
  @state() private cdEmail = '';
  @state() private cdOutboundMode: 'resend' | 'smtp' | 'inbound_only' = 'resend';
  @state() private cdResendKey = '';
  @state() private cdSmtpHost = '';
  @state() private cdSmtpPort = 587;
  @state() private cdSmtpUser = '';
  @state() private cdSmtpPass = '';
  @state() private activeWebhookInfo: CustomDomainWebhookInfo | null = null;

  static styles = [shadowReset, css`
    :host {
      display: block;
      height: 100%;
      min-height: 0;
      overflow-y: auto;
      padding: 24px;
      background: var(--bg-canvas);
    }
    .container {
      max-width: 780px;
      margin: 0 auto;
      display: flex;
      flex-direction: column;
      gap: 20px;
    }
    .top-bar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
    }
    h1 {
      margin: 0;
      font-size: 20px;
      letter-spacing: -0.02em;
    }
    .card {
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: 20px;
    }
    .card h2 {
      margin: 0 0 6px;
      font-size: 15px;
    }
    .sub {
      margin: 0 0 16px;
      font-size: 13px;
      color: var(--text-secondary);
    }
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
      gap: 14px;
    }
    .grid > * {
      min-width: 0;
    }
    label {
      display: block;
      font-size: 12px;
      color: var(--text-secondary);
      margin-bottom: 5px;
    }
    input,
    select {
      width: 100%;
      padding: 9px 11px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 13px;
    }
    pre.code-box {
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-md);
      padding: 12px;
      font-family: var(--font-mono);
      font-size: 11px;
      overflow-x: auto;
      color: #cbd5e1;
      margin: 8px 0 0;
    }
    .actions {
      display: flex;
      gap: 8px;
      margin-top: 14px;
      flex-wrap: wrap;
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
      color: white;
      font-weight: 600;
    }
    .btn.danger {
      border-color: rgba(239, 68, 68, 0.4);
      color: #fca5a5;
    }
    .feedback {
      margin-top: 12px;
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      font-size: 13px;
      background: rgba(16, 185, 129, 0.12);
      border: 1px solid rgba(16, 185, 129, 0.35);
      color: #6ee7b7;
    }
    .feedback.error {
      background: rgba(239, 68, 68, 0.14);
      border-color: rgba(239, 68, 68, 0.35);
      color: #fca5a5;
    }
    .account-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      padding: 12px 0;
      border-top: 1px solid var(--border-subtle);
      flex-wrap: wrap;
    }
    .account-row:first-of-type {
      border-top: none;
    }
    .acc-meta {
      font-size: 12px;
      color: var(--text-secondary);
      margin-top: 3px;
    }
    .pill {
      display: inline-block;
      padding: 1px 8px;
      border-radius: 999px;
      font-size: 11px;
      background: var(--bg-elevated);
      color: var(--text-secondary);
      margin-left: 6px;
    }
    .stat-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
      gap: 12px;
    }
    .stat {
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-md);
      padding: 12px;
    }
    .stat-val {
      font-size: 20px;
      font-weight: 700;
    }
    .stat-label {
      font-size: 12px;
      color: var(--text-muted);
    }
  `];

  private emitRefresh() {
    this.dispatchEvent(new CustomEvent('accounts-changed', { bubbles: true, composed: true }));
  }

  private async testConnection() {
    this.testing = true;
    this.feedback = '';
    this.isError = false;
    try {
      const res = await api.testGmailAccount({
        displayName: this.displayName || this.emailAddress,
        emailAddress: this.emailAddress,
        appPassword: this.appPassword,
        initialSyncDays: this.initialSyncDays,
      });
      this.feedback = res.message;
      this.isError = !res.success;
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.testing = false;
    }
  }

  private async addAccount(e: Event) {
    e.preventDefault();
    this.saving = true;
    this.feedback = '';
    this.isError = false;
    try {
      const created = await api.createGmailAccount({
        displayName: this.displayName || this.emailAddress,
        emailAddress: this.emailAddress,
        appPassword: this.appPassword,
        initialSyncDays: this.initialSyncDays,
      });
      const syncDays = created.initialSyncDays || this.initialSyncDays;
      this.displayName = '';
      this.emailAddress = '';
      this.appPassword = '';
      this.feedback = `Account connected! Initial ${syncDays}-day read-only IMAP sync has started.`;
      this.emitRefresh();
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.saving = false;
    }
  }

  private async triggerSync(id: string) {
    await api.triggerSync(id);
    this.emitRefresh();
  }

  private async toggleBackfill(acc: AccountItem) {
    await api.setBackfill(acc.id, !acc.backfillRequested);
    this.emitRefresh();
  }

  private async removeAccount(acc: AccountItem) {
    if (!confirm(`Remove ${acc.emailAddress} and its indexed messages from Signet? (Gmail is never touched.)`)) {
      return;
    }
    await api.deleteAccount(acc.id);
    this.emitRefresh();
  }

  private async showWebhook(accId: string) {
    try {
      this.activeWebhookInfo = await api.getWebhookInfo(accId);
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    }
  }

  private async testCustomDomain() {
    this.testing = true;
    this.feedback = '';
    this.isError = false;
    try {
      const res = await api.testCustomDomain({
        displayName: this.cdDisplayName || this.cdEmail,
        emailAddress: this.cdEmail,
        outboundMode: this.cdOutboundMode,
        resendApiKey: this.cdResendKey || undefined,
        smtpHost: this.cdSmtpHost || undefined,
        smtpPort: this.cdSmtpPort,
        smtpUsername: this.cdSmtpUser || undefined,
        smtpPassword: this.cdSmtpPass || undefined,
      });
      this.feedback = res.message;
      this.isError = !res.success;
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.testing = false;
    }
  }

  private async addCustomDomain(e: Event) {
    e.preventDefault();
    this.saving = true;
    this.feedback = '';
    this.isError = false;
    try {
      const created = await api.createCustomDomain({
        displayName: this.cdDisplayName || this.cdEmail,
        emailAddress: this.cdEmail,
        outboundMode: this.cdOutboundMode,
        resendApiKey: this.cdResendKey || undefined,
        smtpHost: this.cdSmtpHost || undefined,
        smtpPort: this.cdSmtpPort,
        smtpUsername: this.cdSmtpUser || undefined,
        smtpPassword: this.cdSmtpPass || undefined,
      });
      this.activeWebhookInfo = created;
      this.cdDisplayName = '';
      this.cdEmail = '';
      this.cdResendKey = '';
      this.cdSmtpPass = '';
      this.feedback = `Custom domain ${created.emailAddress} added! Copy the inbound webhook & Cloudflare Worker snippet below.`;
      this.emitRefresh();
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.saving = false;
    }
  }

  private buildCloudflareWorkerSnippet(info: CustomDomainWebhookInfo): string {
    const fullUrl = `${window.location.origin}${info.webhookPath}`;
    return `export default {
  async email(message, env, ctx) {
    const raw = await new Response(message.raw).arrayBuffer();
    await fetch("${fullUrl}", {
      method: "POST",
      headers: {
        "Content-Type": "message/rfc822",
        "X-Signet-Webhook-Secret": "${info.webhookSecret}"
      },
      body: raw
    });
  }
};`;
  }

  render() {
    return html`
      <div class="container">
        <div class="top-bar">
          <h1>Accounts &amp; Archive</h1>
          <button
            class="btn"
            @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
          >
            ← Back to Inbox
          </button>
        </div>

        ${this.stats
          ? html`
              <div class="stat-grid">
                <div class="stat">
                  <div class="stat-val">${this.stats.totalMessages.toLocaleString()}</div>
                  <div class="stat-label">Archived Messages</div>
                </div>
                <div class="stat">
                  <div class="stat-val">${this.stats.totalThreads.toLocaleString()}</div>
                  <div class="stat-label">Threads</div>
                </div>
                <div class="stat">
                  <div class="stat-val">${formatBytes(this.stats.totalEmlBytes)}</div>
                  <div class="stat-label">Raw .eml Archive</div>
                </div>
                <div class="stat">
                  <div class="stat-val">${this.stats.pendingJobs}</div>
                  <div class="stat-label">Queued Jobs</div>
                </div>
              </div>
            `
          : null}

        <section class="card">
          <h2>Connected Accounts</h2>
          <p class="sub">
            Signet connects read-only via IMAP (<code>BODY.PEEK</code> + <code>IDLE</code>) so Gmail is never modified.
            Credentials are encrypted at rest with ASP.NET Core Data Protection.
          </p>

          ${this.accounts.length === 0
            ? html`<div class="sub">No accounts connected yet. Add your Gmail account below to start syncing.</div>`
            : this.accounts.map(
                (acc) => html`
                  <div class="account-row">
                    <div>
                      <strong>${acc.displayName}</strong>
                      <span class="sub">&lt;${acc.emailAddress}&gt;</span>
                      <span class="pill">${acc.syncStatus}</span>
                      <div class="acc-meta">
                        ${acc.messageCount.toLocaleString()} messages · ${acc.threadCount.toLocaleString()} threads · ${acc.initialSyncDays}-day window
                        ${acc.lastSyncedAt ? `· Last synced ${new Date(acc.lastSyncedAt).toLocaleString()}` : ''}
                        ${acc.fullBackfillCompleted ? '· Full archive synced' : ''}
                      </div>
                      ${acc.lastSyncError
                        ? html`<div style="color:#fca5a5;font-size:12px;margin-top:4px">${acc.lastSyncError}</div>`
                        : null}
                    </div>
                    <div class="actions" style="margin-top:0">
                      ${acc.providerType === 'custom_domain'
                        ? html`<button class="btn" @click=${() => this.showWebhook(acc.id)}>Webhook Setup</button>`
                        : html`
                            <button class="btn" @click=${() => this.triggerSync(acc.id)}>Sync Now</button>
                            ${!acc.fullBackfillCompleted
                              ? html`
                                  <button class="btn" @click=${() => this.toggleBackfill(acc)}>
                                    ${acc.backfillRequested ? 'Pause Backfill' : 'Backfill Full History'}
                                  </button>
                                `
                              : null}
                          `}
                      <button class="btn danger" @click=${() => this.removeAccount(acc)}>Remove</button>
                    </div>
                  </div>
                `
              )}
        </section>

        <form class="card" @submit=${this.addAccount}>
          <h2 style="display:flex;align-items:center;gap:8px">
            <span>Connect Gmail (IMAP + SMTP App Password)</span>
            <signet-help-trigger topic="accounts-gmail"></signet-help-trigger>
          </h2>
          <p class="sub">
            Generate a 16-character App Password under Google Account → Security → 2-Step Verification → App passwords.
          </p>

          <div class="grid">
            <div>
              <label>Your Name (for outgoing mail)</label>
              <input
                type="text"
                placeholder="Jane Doe"
                .value=${this.displayName}
                @input=${(e: InputEvent) => (this.displayName = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Gmail Address</label>
              <input
                type="email"
                required
                placeholder="you@gmail.com"
                .value=${this.emailAddress}
                @input=${(e: InputEvent) => (this.emailAddress = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Google App Password</label>
              <input
                type="password"
                required
                placeholder="xxxx xxxx xxxx xxxx"
                .value=${this.appPassword}
                @input=${(e: InputEvent) => (this.appPassword = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Initial Sync Window (days)</label>
              <input
                type="number"
                min="1"
                max="3650"
                .value=${String(this.initialSyncDays)}
                @input=${(e: InputEvent) =>
                  (this.initialSyncDays = Number((e.target as HTMLInputElement).value) || 90)}
              />
            </div>
          </div>

          ${this.feedback
            ? html`<div class="feedback ${this.isError ? 'error' : ''}">${this.feedback}</div>`
            : null}

          <div class="actions">
            <button type="button" class="btn" ?disabled=${this.testing} @click=${this.testConnection}>
              ${this.testing ? 'Testing…' : 'Test Connection'}
            </button>
            <button type="submit" class="btn primary" ?disabled=${this.saving}>
              ${this.saving ? 'Connecting…' : 'Connect & Start Sync'}
            </button>
          </div>
        </form>

        <form class="card" @submit=${this.addCustomDomain}>
          <h2 style="display:flex;align-items:center;gap:8px">
            <span>Connect Custom Domain (Cloudflare Email Routing + Resend / SMTP)</span>
            <signet-help-trigger topic="accounts-custom-domain"></signet-help-trigger>
          </h2>
          <p class="sub">
            Receive mail via Signet's authenticated inbound webhook (raw <code>.eml</code> or JSON) and send from your own domain via Resend API or custom SMTP.
          </p>

          <div class="grid">
            <div>
              <label>Display Name</label>
              <input
                type="text"
                placeholder="Jane Doe"
                .value=${this.cdDisplayName}
                @input=${(e: InputEvent) => (this.cdDisplayName = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Custom Domain Email</label>
              <input
                type="email"
                required
                placeholder="you@yourdomain.com"
                .value=${this.cdEmail}
                @input=${(e: InputEvent) => (this.cdEmail = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Outbound Send Provider</label>
              <signet-select
                .value=${this.cdOutboundMode}
                .options=${[
                  { value: 'resend', label: 'Resend API (Recommended)' },
                  { value: 'smtp', label: 'Custom SMTP (SES / Postmark / Fastmail)' },
                  { value: 'inbound_only', label: 'Inbound Webhook Only' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  (this.cdOutboundMode = e.detail.value as 'resend' | 'smtp' | 'inbound_only')}
              ></signet-select>
            </div>
            ${this.cdOutboundMode === 'resend'
              ? html`
                  <div>
                    <label>Resend API Key</label>
                    <input
                      type="password"
                      placeholder="re_..."
                      .value=${this.cdResendKey}
                      @input=${(e: InputEvent) => (this.cdResendKey = (e.target as HTMLInputElement).value)}
                    />
                  </div>
                `
              : this.cdOutboundMode === 'smtp'
                ? html`
                    <div>
                      <label>SMTP Host</label>
                      <input
                        type="text"
                        placeholder="email-smtp.eu-north-1.amazonaws.com"
                        .value=${this.cdSmtpHost}
                        @input=${(e: InputEvent) => (this.cdSmtpHost = (e.target as HTMLInputElement).value)}
                      />
                    </div>
                    <div>
                      <label>SMTP Port</label>
                      <input
                        type="number"
                        .value=${String(this.cdSmtpPort)}
                        @input=${(e: InputEvent) => (this.cdSmtpPort = Number((e.target as HTMLInputElement).value) || 587)}
                      />
                    </div>
                    <div>
                      <label>SMTP Username</label>
                      <input
                        type="text"
                        .value=${this.cdSmtpUser}
                        @input=${(e: InputEvent) => (this.cdSmtpUser = (e.target as HTMLInputElement).value)}
                      />
                    </div>
                    <div>
                      <label>SMTP Password</label>
                      <input
                        type="password"
                        .value=${this.cdSmtpPass}
                        @input=${(e: InputEvent) => (this.cdSmtpPass = (e.target as HTMLInputElement).value)}
                      />
                    </div>
                  `
                : null}
          </div>

          <div class="actions">
            <button type="button" class="btn" ?disabled=${this.testing} @click=${this.testCustomDomain}>
              Test Outbound
            </button>
            <button type="submit" class="btn primary" ?disabled=${this.saving}>
              Add Custom Domain Account
            </button>
          </div>
        </form>

        ${this.activeWebhookInfo
          ? html`
              <section class="card">
                <h2>Inbound Webhook Setup — ${this.activeWebhookInfo.emailAddress}</h2>
                <p class="sub">
                  Endpoint: <code>${window.location.origin}${this.activeWebhookInfo.webhookPath}</code><br />
                  Header <code>X-Signet-Webhook-Secret</code>: <code>${this.activeWebhookInfo.webhookSecret}</code>
                </p>
                <div class="sub" style="margin-bottom:4px">Cloudflare Email Routing Worker snippet:</div>
                <pre class="code-box">${this.buildCloudflareWorkerSnippet(this.activeWebhookInfo)}</pre>
              </section>
            `
          : null}
      </div>
    `;
  }
}
