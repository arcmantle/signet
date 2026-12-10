import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import { api } from '../api/client';
import { shadowReset } from '../styles/shared';
import type {
  AiProviderProfile,
  RuleAction,
  RuleConditions,
  RuleItem,
  RuleReplayResponse,
  RuleRunLog,
} from '../api/types';

@customElement('signet-rules-studio')
export class SignetRulesStudio extends LitElement {
  @state() private rules: RuleItem[] = [];
  @state() private providers: AiProviderProfile[] = [];
  @state() private recentRuns: RuleRunLog[] = [];

  // Editor state
  @state() private editingId: string | null = null;
  @state() private name = '';
  @state() private description = '';
  @state() private isEnabled = true;
  @state() private priorityOrder = 100;
  @state() private stopOnMatch = false;
  @state() private conditions: RuleConditions = {};
  @state() private llmPrompt = '';
  @state() private modelProfile = '';
  @state() private actions: RuleAction[] = [{ type: 'add_tag', value: 'important' }];

  // Replay / dry-run state
  @state() private replayLimit = 20;
  @state() private replayResult: RuleReplayResponse | null = null;
  @state() private busy = false;
  @state() private feedback = '';
  @state() private isError = false;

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
      max-width: 1040px;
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
      flex-wrap: wrap;
    }
    h1 {
      margin: 0;
      font-size: 20px;
      letter-spacing: -0.02em;
    }
    .layout {
      display: grid;
      grid-template-columns: 320px 1fr;
      gap: 18px;
      align-items: start;
    }
    @media (max-width: 960px) {
      .layout {
        grid-template-columns: 1fr;
      }
    }
    .card {
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: 18px;
    }
    .card h2 {
      margin: 0 0 6px;
      font-size: 15px;
    }
    .sub {
      margin: 0 0 12px;
      font-size: 12px;
      color: var(--text-secondary);
    }
    .rule-item {
      padding: 10px 12px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: var(--bg-canvas);
      margin-bottom: 8px;
      cursor: pointer;
    }
    .rule-item.selected {
      border-color: var(--accent);
      background: var(--bg-active);
    }
    .rule-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
    }
    .rule-meta {
      font-size: 11px;
      color: var(--text-muted);
      margin-top: 4px;
    }
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
      gap: 12px;
    }
    .grid > * {
      min-width: 0;
    }
    label {
      display: block;
      font-size: 11px;
      color: var(--text-secondary);
      margin-bottom: 4px;
    }
    input,
    select,
    textarea {
      width: 100%;
      padding: 8px 10px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 13px;
      font-family: inherit;
    }
    textarea {
      min-height: 76px;
      resize: vertical;
    }
    .section-sep {
      margin: 16px 0 10px;
      padding-top: 12px;
      border-top: 1px solid var(--border-subtle);
      font-size: 12px;
      font-weight: 700;
      color: var(--text-secondary);
      text-transform: uppercase;
      letter-spacing: 0.05em;
    }
    .action-row {
      display: grid;
      grid-template-columns: 180px 1fr auto;
      gap: 8px;
      margin-bottom: 8px;
      align-items: center;
    }
    .btn {
      padding: 7px 12px;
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
    .btn-row {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
      align-items: center;
      margin-top: 14px;
    }
    .check-row {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      font-size: 12px;
      color: var(--text-secondary);
      margin-right: 14px;
    }
    .check-row input {
      width: auto;
    }
    .feedback {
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
    .match-list {
      display: flex;
      flex-direction: column;
      gap: 8px;
      margin-top: 10px;
      max-height: 360px;
      overflow-y: auto;
    }
    .match-card {
      padding: 10px 12px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: var(--bg-canvas);
      font-size: 12px;
    }
    .match-card.matched {
      border-color: rgba(16, 185, 129, 0.45);
    }
    .pill {
      display: inline-block;
      padding: 1px 7px;
      border-radius: 999px;
      font-size: 10px;
      font-weight: 600;
      background: var(--bg-elevated);
      color: var(--text-secondary);
    }
    .pill.ok {
      background: rgba(16, 185, 129, 0.18);
      color: #6ee7b7;
    }
  `];

  connectedCallback() {
    super.connectedCallback();
    void this.load();
  }

  private async load() {
    const [rules, providers, runs] = await Promise.all([
      api.getRules(),
      api.getAiProviders(),
      api.getRuleRuns(undefined, 25),
    ]);
    this.rules = rules;
    this.providers = providers;
    this.recentRuns = runs;
  }

  private startNewRule() {
    this.editingId = null;
    this.name = '';
    this.description = '';
    this.isEnabled = true;
    this.priorityOrder = (this.rules.length + 1) * 10;
    this.stopOnMatch = false;
    this.conditions = {};
    this.llmPrompt = '';
    this.modelProfile = '';
    this.actions = [{ type: 'add_tag', value: 'important' }];
    this.replayResult = null;
    this.feedback = '';
  }

  private selectRule(r: RuleItem) {
    this.editingId = r.id;
    this.name = r.name;
    this.description = r.description;
    this.isEnabled = r.isEnabled;
    this.priorityOrder = r.priorityOrder;
    this.stopOnMatch = r.stopOnMatch;
    this.conditions = { ...r.conditions };
    this.llmPrompt = r.llmPrompt ?? '';
    this.modelProfile = r.modelProfile ?? '';
    this.actions = r.actions.length > 0 ? r.actions.map((a) => ({ ...a })) : [{ type: 'add_tag', value: '' }];
    this.replayResult = null;
    this.feedback = '';
  }

  private updateCond<K extends keyof RuleConditions>(key: K, val: RuleConditions[K]) {
    this.conditions = { ...this.conditions, [key]: val };
  }

  private updateAction(idx: number, patch: Partial<RuleAction>) {
    this.actions = this.actions.map((a, i) => (i === idx ? { ...a, ...patch } : a));
  }

  private addAction() {
    this.actions = [...this.actions, { type: 'archive', value: '' }];
  }

  private removeAction(idx: number) {
    this.actions = this.actions.filter((_, i) => i !== idx);
  }

  private actionNeedsValue(type: string): string | null {
    switch (type) {
      case 'add_tag':
      case 'remove_tag':
        return 'Tag name (e.g. receipts, vip)';
      case 'set_priority':
        return '0 - 100 (e.g. 90)';
      case 'set_category':
        return 'human, newsletter, receipt, notification…';
      case 'webhook':
        return 'https://ntfy.sh/my-topic or webhook URL';
      default:
        return null;
    }
  }

  private async saveRule(e: Event) {
    e.preventDefault();
    if (!this.name.trim()) {
      this.feedback = 'Give your rule a name first.';
      this.isError = true;
      return;
    }

    this.busy = true;
    this.feedback = '';
    this.isError = false;
    try {
      const payload = {
        name: this.name.trim(),
        description: this.description.trim(),
        isEnabled: this.isEnabled,
        priorityOrder: this.priorityOrder,
        stopOnMatch: this.stopOnMatch,
        conditions: this.conditions,
        llmPrompt: this.llmPrompt.trim() || null,
        modelProfile: this.modelProfile || null,
        actions: this.actions,
      };

      if (this.editingId) {
        await api.updateRule(this.editingId, payload);
        this.feedback = `Saved changes to "${payload.name}".`;
      } else {
        const created = await api.createRule(payload);
        this.editingId = created.id;
        this.feedback = `Created rule "${payload.name}".`;
      }
      await this.load();
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.busy = false;
    }
  }

  private async runDryRun() {
    this.busy = true;
    this.feedback = '';
    this.isError = false;
    try {
      this.replayResult = await api.dryRunRule({
        name: this.name || 'Draft Rule',
        conditions: this.conditions,
        llmPrompt: this.llmPrompt.trim() || null,
        modelProfile: this.modelProfile || null,
        actions: this.actions,
        limit: this.replayLimit,
      });
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.busy = false;
    }
  }

  private async applyToExisting() {
    if (!this.editingId) {
      this.feedback = 'Save the rule before applying it live to existing messages.';
      this.isError = true;
      return;
    }
    if (!confirm(`Apply "${this.name}" live to the last ${this.replayLimit} emails (including any webhooks)?`)) {
      return;
    }
    this.busy = true;
    try {
      this.replayResult = await api.replayRule(this.editingId, this.replayLimit, false);
      this.feedback = `Applied rule live: matched ${this.replayResult.matched} of ${this.replayResult.scanned} messages.`;
      this.isError = false;
      await this.load();
      this.dispatchEvent(new CustomEvent('data-changed', { bubbles: true, composed: true }));
    } catch (err) {
      this.feedback = (err as Error).message;
      this.isError = true;
    } finally {
      this.busy = false;
    }
  }

  private async toggleEnabled(r: RuleItem, e: Event) {
    e.stopPropagation();
    await api.toggleRule(r.id, !r.isEnabled);
    await this.load();
  }

  private async deleteSelected() {
    if (!this.editingId) return;
    if (!confirm(`Delete rule "${this.name}"?`)) return;
    await api.deleteRule(this.editingId);
    this.startNewRule();
    await this.load();
  }

  render() {
    return html`
      <div class="container">
        <div class="top-bar">
          <h1 style="display:flex;align-items:center;gap:10px">
            <span>⚡ Rules Studio &amp; Dry-Run Replay</span>
            <signet-help-trigger topic="rules-studio"></signet-help-trigger>
          </h1>
          <div style="display:flex;gap:8px">
            <button class="btn primary" @click=${this.startNewRule}>+ New Rule</button>
            <button
              class="btn"
              @click=${() => this.dispatchEvent(new CustomEvent('back-to-mail', { bubbles: true, composed: true }))}
            >
              ← Back to Inbox
            </button>
          </div>
        </div>

        ${this.feedback
          ? html`<div class="feedback ${this.isError ? 'error' : ''}">${this.feedback}</div>`
          : null}

        <div class="layout">
          <aside class="card">
            <h2>Pipeline Rules (${this.rules.length})</h2>
            <p class="sub">Rules execute in priority order after triage. Sending mail is always human-only.</p>

            ${this.rules.length === 0
              ? html`<div class="sub">No rules yet. Build your first rule on the right and dry-run it against your inbox!</div>`
              : this.rules.map(
                  (r) => html`
                    <div
                      class="rule-item ${this.editingId === r.id ? 'selected' : ''}"
                      @click=${() => this.selectRule(r)}
                    >
                      <div class="rule-head">
                        <strong style="font-size:13px">${r.name}</strong>
                        <button class="btn" style="padding:3px 8px" @click=${(e: Event) => this.toggleEnabled(r, e)}>
                          ${r.isEnabled ? 'On' : 'Off'}
                        </button>
                      </div>
                      <div class="rule-meta">
                        Order #${r.priorityOrder}
                        ${r.llmPrompt ? ' · ✨ AI prompt' : ' · Fast filter'}
                        · ${r.matchCount} matches
                      </div>
                    </div>
                  `
                )}
          </aside>

          <form class="card" @submit=${this.saveRule}>
            <h2>${this.editingId ? `Edit Rule: ${this.name}` : 'Create New Rule'}</h2>

            <div class="grid">
              <div>
                <label>Rule Name</label>
                <input
                  type="text"
                  required
                  placeholder="e.g. Auto-archive newsletters"
                  .value=${this.name}
                  @input=${(e: InputEvent) => (this.name = (e.target as HTMLInputElement).value)}
                />
              </div>
              <div>
                <label>Priority Order (lower runs first)</label>
                <input
                  type="number"
                  .value=${String(this.priorityOrder)}
                  @input=${(e: InputEvent) =>
                    (this.priorityOrder = Number((e.target as HTMLInputElement).value) || 100)}
                />
              </div>
            </div>

            <div style="margin-top:8px">
              <label class="check-row">
                <input
                  type="checkbox"
                  .checked=${this.isEnabled}
                  @change=${(e: Event) => (this.isEnabled = (e.target as HTMLInputElement).checked)}
                />
                <span>Enabled for incoming mail</span>
              </label>
              <label class="check-row">
                <input
                  type="checkbox"
                  .checked=${this.stopOnMatch}
                  @change=${(e: Event) => (this.stopOnMatch = (e.target as HTMLInputElement).checked)}
                />
                <span>Stop running later rules if matched</span>
              </label>
            </div>

            <div class="section-sep">1. Fast Deterministic Filters (Free, Instant)</div>
            <div class="grid">
              <div>
                <label>From contains</label>
                <input
                  type="text"
                  placeholder="e.g. github.com or @stripe.com"
                  .value=${this.conditions.fromContains ?? ''}
                  @input=${(e: InputEvent) =>
                    this.updateCond('fromContains', (e.target as HTMLInputElement).value || null)}
                />
              </div>
              <div>
                <label>Subject contains</label>
                <input
                  type="text"
                  placeholder="e.g. Invoice or Digest"
                  .value=${this.conditions.subjectContains ?? ''}
                  @input=${(e: InputEvent) =>
                    this.updateCond('subjectContains', (e.target as HTMLInputElement).value || null)}
                />
              </div>
              <div>
                <label>Subject regex</label>
                <input
                  type="text"
                  placeholder="e.g. (invoice|receipt)\\s+#\\d+"
                  .value=${this.conditions.subjectRegex ?? ''}
                  @input=${(e: InputEvent) =>
                    this.updateCond('subjectRegex', (e.target as HTMLInputElement).value || null)}
                />
              </div>
              <div>
                <label>Body contains</label>
                <input
                  type="text"
                  placeholder="Optional text match"
                  .value=${this.conditions.bodyContains ?? ''}
                  @input=${(e: InputEvent) =>
                    this.updateCond('bodyContains', (e.target as HTMLInputElement).value || null)}
                />
              </div>
              <div>
                <label>AI Category</label>
                <signet-select
                  .value=${this.conditions.aiCategory ?? ''}
                  .options=${[
                    { value: '', label: 'Any category' },
                    { value: 'human', label: 'human' },
                    { value: 'newsletter', label: 'newsletter' },
                    { value: 'notification', label: 'notification' },
                    { value: 'receipt', label: 'receipt' },
                    { value: 'security', label: 'security' },
                    { value: 'promotional', label: 'promotional' },
                    { value: 'automated', label: 'automated' },
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) =>
                    this.updateCond('aiCategory', e.detail.value || null)}
                ></signet-select>
              </div>
              <div>
                <label>Min Priority (0-100)</label>
                <input
                  type="number"
                  min="0"
                  max="100"
                  placeholder="Any"
                  .value=${this.conditions.minPriority != null ? String(this.conditions.minPriority) : ''}
                  @input=${(e: InputEvent) => {
                    const v = (e.target as HTMLInputElement).value;
                    this.updateCond('minPriority', v === '' ? null : Number(v));
                  }}
                />
              </div>
              <div>
                <label>Mailing List Header</label>
                <signet-select
                  .value=${this.conditions.hasListUnsubscribe == null ? '' : String(this.conditions.hasListUnsubscribe)}
                  .options=${[
                    { value: '', label: 'Any' },
                    { value: 'true', label: 'Has List-Unsubscribe' },
                    { value: 'false', label: 'No List-Unsubscribe' },
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) => {
                    const v = e.detail.value;
                    this.updateCond('hasListUnsubscribe', v === '' ? null : v === 'true');
                  }}
                ></signet-select>
              </div>
              <div>
                <label>Attachments</label>
                <signet-select
                  .value=${this.conditions.hasAttachments == null ? '' : String(this.conditions.hasAttachments)}
                  .options=${[
                    { value: '', label: 'Any' },
                    { value: 'true', label: 'Has attachments' },
                    { value: 'false', label: 'No attachments' },
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) => {
                    const v = e.detail.value;
                    this.updateCond('hasAttachments', v === '' ? null : v === 'true');
                  }}
                ></signet-select>
              </div>
            </div>

            <div class="section-sep">2. Optional AI Condition (Plain English)</div>
            <div class="grid" style="grid-template-columns: 1fr 220px">
              <div>
                <label>Natural-language condition (only runs if fast filters above pass)</label>
                <textarea
                  placeholder="e.g. True if a real person is asking me to reply, schedule a meeting, or pay a bill."
                  .value=${this.llmPrompt}
                  @input=${(e: InputEvent) => (this.llmPrompt = (e.target as HTMLTextAreaElement).value)}
                ></textarea>
              </div>
              <div>
                <label>Model Profile Override</label>
                <signet-select
                  .value=${this.modelProfile}
                  .options=${[
                    { value: '', label: 'Use Default / Privacy Router' },
                    ...this.providers.map((p) => ({ value: p.id, label: `${p.name} (${p.modelId})` })),
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) => (this.modelProfile = e.detail.value)}
                ></signet-select>
              </div>
            </div>

            <div class="section-sep">3. Actions (Autonomous Local Organization &amp; Webhooks)</div>
            ${this.actions.map((act, idx) => {
              const placeholder = this.actionNeedsValue(act.type);
              return html`
                <div class="action-row">
                  <signet-select
                    .value=${act.type}
                    .options=${[
                      { value: 'add_tag', label: 'Add Tag' },
                      { value: 'remove_tag', label: 'Remove Tag' },
                      { value: 'archive', label: 'Archive' },
                      { value: 'unarchive', label: 'Move to Inbox' },
                      { value: 'mark_read', label: 'Mark as Read' },
                      { value: 'mark_unread', label: 'Mark as Unread' },
                      { value: 'star', label: 'Star' },
                      { value: 'set_priority', label: 'Set Priority' },
                      { value: 'set_category', label: 'Set Category' },
                      { value: 'extract_structured', label: 'Extract Structured Records' },
                      { value: 'webhook', label: 'POST Webhook (ntfy/script)' },
                      { value: 'trash', label: 'Move to Trash (soft-delete)' },
                    ]}
                    @change=${(e: CustomEvent<{ value: string }>) =>
                      this.updateAction(idx, { type: e.detail.value })}
                  ></signet-select>
                  ${placeholder
                    ? html`
                        <input
                          type="text"
                          placeholder=${placeholder}
                          .value=${act.value ?? ''}
                          @input=${(e: InputEvent) =>
                            this.updateAction(idx, { value: (e.target as HTMLInputElement).value })}
                        />
                      `
                    : html`<span class="sub" style="margin:0">No extra parameter needed</span>`}
                  <button type="button" class="btn danger" @click=${() => this.removeAction(idx)}>×</button>
                </div>
              `;
            })}
            <button type="button" class="btn" @click=${this.addAction}>+ Add Action</button>

            <div class="btn-row">
              <button type="submit" class="btn primary" ?disabled=${this.busy}>
                ${this.editingId ? 'Save Rule' : 'Create Rule'}
              </button>
              <signet-select
                compact
                style="width:136px"
                .value=${String(this.replayLimit)}
                .options=${[
                  { value: '10', label: 'Last 10 msgs' },
                  { value: '20', label: 'Last 20 msgs' },
                  { value: '50', label: 'Last 50 msgs' },
                  { value: '100', label: 'Last 100 msgs' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) => (this.replayLimit = Number(e.detail.value))}
              ></signet-select>
              <button type="button" class="btn" ?disabled=${this.busy} @click=${this.runDryRun}>
                🧪 Dry-Run Test
              </button>
              ${this.editingId
                ? html`
                    <button type="button" class="btn" ?disabled=${this.busy} @click=${this.applyToExisting}>
                      ▶ Apply Live
                    </button>
                    <button type="button" class="btn danger" @click=${this.deleteSelected}>Delete</button>
                  `
                : null}
            </div>

            ${this.replayResult
              ? html`
                  <div class="section-sep">
                    ${this.replayResult.dryRun ? 'Dry-Run Preview' : 'Live Replay Result'} —
                    Matched ${this.replayResult.matched} of ${this.replayResult.scanned} messages
                  </div>
                  <div class="match-list">
                    ${this.replayResult.results
                      .filter((x) => x.matched)
                      .map(
                        (r) => html`
                          <div class="match-card matched">
                            <div style="display:flex;justify-content:space-between;gap:8px">
                              <strong>${r.subject}</strong>
                              <span class="pill ok">MATCH</span>
                            </div>
                            <div style="color:var(--text-secondary);margin-top:2px">From: ${r.from}</div>
                            <div style="color:var(--text-muted);margin-top:3px">${r.reasoning}</div>
                            <div style="color:#93c5fd;margin-top:4px">${r.actionsExecuted.join(' · ')}</div>
                          </div>
                        `
                      )}
                    ${this.replayResult.matched === 0
                      ? html`<div class="sub">No messages matched in the last ${this.replayResult.scanned} emails.</div>`
                      : null}
                  </div>
                `
              : null}
          </form>
        </div>

        ${this.recentRuns.length > 0
          ? html`
              <section class="card">
                <h2>Recent Rule Execution Log</h2>
                <div class="match-list">
                  ${this.recentRuns.map(
                    (run) => html`
                      <div class="match-card ${run.matched ? 'matched' : ''}">
                        <div style="display:flex;justify-content:space-between;gap:8px">
                          <span><strong>${run.ruleName}</strong> → ${run.subject}</span>
                          <span class="pill ${run.matched ? 'ok' : ''}">${run.matched ? 'MATCHED' : 'NO MATCH'}</span>
                        </div>
                        <div style="color:var(--text-muted);margin-top:2px">
                          ${run.from} · ${new Date(run.executedAt).toLocaleString()} · ${run.reasoning}
                        </div>
                        ${run.actions.length > 0
                          ? html`<div style="color:#93c5fd;margin-top:3px">${run.actions.join(' · ')}</div>`
                          : null}
                      </div>
                    `
                  )}
                </div>
              </section>
            `
          : null}
      </div>
    `;
  }
}
