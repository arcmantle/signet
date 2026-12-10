import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { api } from '../api/client';
import type { EmailDigestItem, ExtractedRecordItem } from '../api/types';
import { shadowReset } from '../styles/shared';

@customElement('signet-insights')
export class SignetInsights extends LitElement {
  @property({ type: String }) tab: 'records' | 'digests' = 'records';
  @state() private records: ExtractedRecordItem[] = [];
  @state() private digests: EmailDigestItem[] = [];
  @state() private typeFilter = 'all';
  @state() private statusFilter = 'open';
  @state() private busy = false;
  @state() private feedback = '';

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
      max-width: 1020px;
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
    }
    .tabs {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
    }
    .btn {
      padding: 7px 13px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: var(--bg-elevated);
      color: var(--text-primary);
      font-size: 12px;
      cursor: pointer;
    }
    .btn:hover:not(:disabled) {
      background: var(--bg-hover);
    }
    .btn.active,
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
    .card {
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: 18px;
    }
    .toolbar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
      flex-wrap: wrap;
      margin-bottom: 14px;
    }
    select {
      padding: 7px 10px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 12px;
    }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 13px;
    }
    th {
      text-align: left;
      font-size: 11px;
      text-transform: uppercase;
      letter-spacing: 0.05em;
      color: var(--text-muted);
      padding: 8px 10px;
      border-bottom: 1px solid var(--border-subtle);
    }
    td {
      padding: 10px;
      border-bottom: 1px solid var(--border-subtle);
      vertical-align: top;
    }
    tr.done td {
      opacity: 0.55;
      text-decoration: line-through;
    }
    .pill {
      display: inline-block;
      padding: 2px 8px;
      border-radius: 999px;
      font-size: 11px;
      font-weight: 600;
      background: var(--bg-elevated);
      color: var(--text-secondary);
      text-transform: capitalize;
    }
    .pill.receipt { background: rgba(16, 185, 129, 0.16); color: #6ee7b7; }
    .pill.task { background: rgba(245, 158, 11, 0.16); color: #fcd34d; }
    .pill.event { background: rgba(59, 130, 246, 0.16); color: #93c5fd; }
    .pill.tracking { background: rgba(139, 92, 246, 0.16); color: #c4b5fd; }
    .link-btn {
      background: transparent;
      border: none;
      color: #93c5fd;
      cursor: pointer;
      padding: 0;
      font-size: 12px;
      text-align: left;
    }
    .link-btn:hover {
      text-decoration: underline;
    }
    .feedback {
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      background: rgba(16, 185, 129, 0.12);
      border: 1px solid rgba(16, 185, 129, 0.35);
      color: #6ee7b7;
      font-size: 13px;
    }
    .digest-card {
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-md);
      padding: 16px;
      margin-bottom: 14px;
    }
    .digest-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
      margin-bottom: 10px;
    }
    .digest-body {
      white-space: pre-wrap;
      font-family: var(--font-sans);
      font-size: 13px;
      line-height: 1.65;
      color: var(--text-primary);
      margin: 0;
    }
    .sub {
      color: var(--text-muted);
      font-size: 12px;
    }
  `];

  connectedCallback() {
    super.connectedCallback();
    void this.load();
  }

  private async load() {
    const [records, digests] = await Promise.all([
      api.getExtractedRecords(this.typeFilter, this.statusFilter),
      api.getDigests(),
    ]);
    this.records = records;
    this.digests = digests;
  }

  private async queueBatchExtract() {
    this.busy = true;
    this.feedback = '';
    try {
      const res = await api.extractBatch(30);
      this.feedback = `Queued ${res.queued} recent messages for structured extraction (receipts, tasks, events, tracking). Refresh in a few seconds!`;
      window.setTimeout(() => void this.load(), 4000);
    } finally {
      this.busy = false;
    }
  }

  private async toggleDone(rec: ExtractedRecordItem) {
    const next = rec.status === 'done' ? 'open' : 'done';
    await api.updateRecordStatus(rec.id, next);
    await this.load();
  }

  private async deleteRec(id: string) {
    await api.deleteExtractedRecord(id);
    await this.load();
  }

  private async generateDigest(type: 'daily_briefing' | 'newsletters' | 'unread_rollup', hours: number) {
    this.busy = true;
    this.feedback = '';
    try {
      const created = await api.generateDigest(type, hours);
      this.digests = [created, ...this.digests];
      this.feedback = `Generated "${created.title}" (${created.messageCount} threads).`;
    } finally {
      this.busy = false;
    }
  }

  private async deleteDigest(id: string) {
    await api.deleteDigest(id);
    this.digests = this.digests.filter((d) => d.id !== id);
  }

  private openThread(threadId: string) {
    this.dispatchEvent(new CustomEvent('open-thread', { detail: { threadId }, bubbles: true, composed: true }));
  }

  render() {
    return html`
      <div class="container">
        <div class="top-bar">
          <h1 style="display:flex;align-items:center;gap:10px">
            <span>📊 Insights, Tables &amp; Digests</span>
            <signet-help-trigger topic="insights-digests"></signet-help-trigger>
          </h1>
          <div class="tabs">
            <button
              class="btn ${this.tab === 'records' ? 'active' : ''}"
              @click=${() => {
                this.tab = 'records';
                this.dispatchEvent(new CustomEvent('tab-change', { detail: { tab: 'records' }, bubbles: true, composed: true }));
              }}
            >
              Structured Tables (${this.records.length})
            </button>
            <button
              class="btn ${this.tab === 'digests' ? 'active' : ''}"
              @click=${() => {
                this.tab = 'digests';
                this.dispatchEvent(new CustomEvent('tab-change', { detail: { tab: 'digests' }, bubbles: true, composed: true }));
              }}
            >
              Automated Digests (${this.digests.length})
            </button>
            <button
              class="btn"
              @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
            >
              ← Back to Inbox
            </button>
          </div>
        </div>

        ${this.feedback ? html`<div class="feedback">${this.feedback}</div>` : null}

        ${this.tab === 'records'
          ? html`
              <section class="card">
                <div class="toolbar">
                  <div style="display:flex;gap:8px;flex-wrap:wrap;align-items:center">
                    <signet-select
                      compact
                      style="width:190px"
                      .value=${this.typeFilter}
                      .options=${[
                        { value: 'all', label: 'All Types' },
                        { value: 'receipt', label: 'Receipts & Invoices' },
                        { value: 'task', label: 'Action Items & Tasks' },
                        { value: 'event', label: 'Events & Travel' },
                        { value: 'tracking', label: 'Shipment Tracking' },
                        { value: 'subscription', label: 'Subscriptions' },
                      ]}
                      @change=${(e: CustomEvent<{ value: string }>) => {
                        this.typeFilter = e.detail.value;
                        void this.load();
                      }}
                    ></signet-select>
                    <signet-select
                      compact
                      style="width:140px"
                      .value=${this.statusFilter}
                      .options=${[
                        { value: 'open', label: 'Open' },
                        { value: 'done', label: 'Done' },
                        { value: 'all', label: 'All Statuses' },
                      ]}
                      @change=${(e: CustomEvent<{ value: string }>) => {
                        this.statusFilter = e.detail.value;
                        void this.load();
                      }}
                    ></signet-select>
                    <button class="btn" @click=${() => void this.load()}>↻ Refresh</button>
                  </div>

                  <button class="btn primary" ?disabled=${this.busy} @click=${this.queueBatchExtract}>
                    ✨ Extract from Recent Mail
                  </button>
                </div>

                ${this.records.length === 0
                  ? html`<div class="sub">No structured records yet. Click <strong>Extract from Recent Mail</strong> above or add an <code>Extract Structured Records</code> action to any rule!</div>`
                  : html`
                      <div style="overflow-x:auto">
                        <table>
                          <thead>
                            <tr>
                              <th></th>
                              <th>Type</th>
                              <th>Title &amp; Source Email</th>
                              <th>Vendor / Party</th>
                              <th>Amount</th>
                              <th>Date</th>
                              <th></th>
                            </tr>
                          </thead>
                          <tbody>
                            ${this.records.map(
                              (r) => html`
                                <tr class=${r.status === 'done' ? 'done' : ''}>
                                  <td>
                                    <input
                                      type="checkbox"
                                      .checked=${r.status === 'done'}
                                      @change=${() => this.toggleDone(r)}
                                    />
                                  </td>
                                  <td><span class="pill ${r.recordType}">${r.recordType}</span></td>
                                  <td>
                                    <div style="font-weight:600">${r.title}</div>
                                    <button class="link-btn" @click=${() => this.openThread(r.threadId)}>
                                      Open email: ${r.emailSubject}
                                    </button>
                                  </td>
                                  <td>${r.vendorOrParty || '—'}</td>
                                  <td>
                                    ${r.amount != null
                                      ? html`<strong>${r.amount.toLocaleString()} ${r.currency ?? ''}</strong>`
                                      : '—'}
                                  </td>
                                  <td class="sub">
                                    ${r.dueOrEventDate
                                      ? new Date(r.dueOrEventDate).toLocaleDateString()
                                      : new Date(r.emailSentAt).toLocaleDateString()}
                                  </td>
                                  <td>
                                    <button class="btn danger" style="padding:3px 7px" @click=${() => this.deleteRec(r.id)}>
                                      ×
                                    </button>
                                  </td>
                                </tr>
                              `
                            )}
                          </tbody>
                        </table>
                      </div>
                    `}
              </section>
            `
          : html`
              <section class="card">
                <div class="toolbar">
                  <div class="sub">Collapse noisy newsletters or unread mail into one readable briefing.</div>
                  <div style="display:flex;gap:8px;flex-wrap:wrap">
                    <button
                      class="btn primary"
                      ?disabled=${this.busy}
                      @click=${() => this.generateDigest('daily_briefing', 24)}
                    >
                      ☀ Daily Briefing (24h)
                    </button>
                    <button
                      class="btn"
                      ?disabled=${this.busy}
                      @click=${() => this.generateDigest('newsletters', 72)}
                    >
                      📰 Newsletter Digest (72h)
                    </button>
                    <button
                      class="btn"
                      ?disabled=${this.busy}
                      @click=${() => this.generateDigest('unread_rollup', 168)}
                    >
                      ● Unread Rollup
                    </button>
                  </div>
                </div>

                ${this.digests.length === 0
                  ? html`<div class="sub">No digests generated yet. Click one of the buttons above to synthesize your first briefing!</div>`
                  : this.digests.map(
                      (d) => html`
                        <article class="digest-card">
                          <div class="digest-head">
                            <div>
                              <strong>${d.title}</strong>
                              <div class="sub">
                                ${d.messageCount} threads · ${new Date(d.createdAt).toLocaleString()} · Model: ${d.modelUsed}
                              </div>
                            </div>
                            <button class="btn danger" @click=${() => this.deleteDigest(d.id)}>Delete</button>
                          </div>
                          <pre class="digest-body">${d.markdownContent}</pre>
                        </article>
                      `
                    )}
              </section>
            `}
      </div>
    `;
  }
}
