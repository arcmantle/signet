import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import { api } from '../api/client';
import type { AiProviderProfile, AiSettings, IndexStats } from '../api/types';
import { shadowReset } from '../styles/shared';

@customElement('signet-ai-settings')
export class SignetAiSettings extends LitElement {
  @state() private providers: AiProviderProfile[] = [];
  @state() private settings: AiSettings | null = null;
  @state() private indexStats: IndexStats | null = null;
  @state() private loading = true;

  // Add provider form
  @state() private pName = '';
  @state() private pType: AiProviderProfile['providerType'] = 'ollama';
  @state() private pPurpose: 'chat' | 'embedding' = 'chat';
  @state() private pBaseUrl = 'http://host.docker.internal:11434/v1';
  @state() private pModelId = 'llama3.2';
  @state() private pApiKey = '';
  @state() private pIsLocal = true;

  // Privacy text fields
  @state() private sensitiveDomainsText = '';
  @state() private sensitiveKeywordsText = '';

  @state() private busy = false;
  @state() private feedback = '';
  @state() private isError = false;
  @state() private batchCount = 25;
  @state() private batchRetriage = false;
  @state() private indexBatchCount = 100;
  @state() private indexReindex = false;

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
      max-width: 820px;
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
      margin: 0 0 14px;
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
    select,
    textarea {
      width: 100%;
      padding: 9px 11px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 13px;
      font-family: inherit;
    }
    textarea {
      min-height: 68px;
      resize: vertical;
    }
    .check-row {
      display: flex;
      align-items: center;
      gap: 8px;
      font-size: 13px;
      margin-top: 10px;
    }
    .check-row input {
      width: auto;
    }
    .actions {
      display: flex;
      gap: 8px;
      margin-top: 14px;
      flex-wrap: wrap;
      align-items: center;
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
    .provider-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      padding: 12px 0;
      border-top: 1px solid var(--border-subtle);
      flex-wrap: wrap;
    }
    .provider-row:first-of-type {
      border-top: none;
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
    .pill.local {
      background: rgba(16, 185, 129, 0.16);
      color: #6ee7b7;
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
  `];

  connectedCallback() {
    super.connectedCallback();
    void this.load();
  }

  private async load() {
    this.loading = true;
    try {
      const [providers, settings, indexStats] = await Promise.all([
        api.getAiProviders(),
        api.getAiSettings(),
        api.getIndexStats(),
      ]);
      this.providers = providers;
      this.settings = settings;
      this.indexStats = indexStats;
      this.sensitiveDomainsText = settings.sensitiveDomains.join(', ');
      this.sensitiveKeywordsText = settings.sensitiveKeywords.join(', ');
    } finally {
      this.loading = false;
    }
  }

  private applyProviderDefaults(type: AiProviderProfile['providerType'], purpose: 'chat' | 'embedding') {
    this.pType = type;
    this.pPurpose = purpose;
    switch (type) {
      case 'ollama':
        this.pBaseUrl = 'http://host.docker.internal:11434/v1';
        this.pModelId = purpose === 'embedding' ? 'nomic-embed-text' : 'llama3.2';
        this.pIsLocal = true;
        break;
      case 'openai':
        this.pBaseUrl = 'https://api.openai.com/v1';
        this.pModelId = purpose === 'embedding' ? 'text-embedding-3-small' : 'gpt-4o-mini';
        this.pIsLocal = false;
        break;
      case 'gemini':
        this.pBaseUrl = 'https://generativelanguage.googleapis.com/v1beta/openai';
        this.pModelId = purpose === 'embedding' ? 'gemini-embedding-001' : 'gemini-2.5-flash';
        this.pIsLocal = false;
        break;
      case 'anthropic':
        this.pBaseUrl = 'https://api.anthropic.com';
        this.pModelId = 'claude-3-5-haiku-latest';
        this.pPurpose = 'chat';
        this.pIsLocal = false;
        break;
      default:
        this.pBaseUrl = 'http://host.docker.internal:11434/v1';
        this.pModelId = '';
        this.pIsLocal = true;
        break;
    }
  }

  private showMsg(msg: string, error = false) {
    this.feedback = msg;
    this.isError = error;
  }

  private async testDraftProvider() {
    this.busy = true;
    this.feedback = '';
    try {
      const res = await api.testAiProvider({
        providerType: this.pType,
        purpose: this.pPurpose,
        baseUrl: this.pBaseUrl,
        modelId: this.pModelId,
        apiKey: this.pApiKey || undefined,
      });
      const detail = res.sampleReply ? ` (Reply: "${res.sampleReply}")` : '';
      this.showMsg(res.success ? `${res.message}${detail}` : res.message, !res.success);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async testSavedProvider(id: string) {
    this.busy = true;
    try {
      const res = await api.testAiProvider({ profileId: id });
      const detail = res.sampleReply ? ` (Reply: "${res.sampleReply}")` : '';
      this.showMsg(res.success ? `${res.message}${detail}` : res.message, !res.success);
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async addProvider(e: Event) {
    e.preventDefault();
    this.busy = true;
    try {
      await api.createAiProvider({
        name: this.pName.trim() || `${this.pType} (${this.pModelId})`,
        providerType: this.pType,
        purpose: this.pPurpose,
        baseUrl: this.pBaseUrl,
        modelId: this.pModelId,
        apiKey: this.pApiKey || undefined,
        isLocal: this.pIsLocal,
      });
      this.pName = '';
      this.pApiKey = '';
      this.showMsg('AI model profile saved!');
      await this.load();
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async removeProvider(p: AiProviderProfile) {
    if (!confirm(`Delete model profile "${p.name}"?`)) return;
    await api.deleteAiProvider(p.id);
    await this.load();
  }

  private async saveSettings(e: Event) {
    e.preventDefault();
    if (!this.settings) return;
    this.busy = true;
    try {
      const updated: AiSettings = {
        ...this.settings,
        sensitiveDomains: this.sensitiveDomainsText
          .split(',')
          .map((s) => s.trim())
          .filter(Boolean),
        sensitiveKeywords: this.sensitiveKeywordsText
          .split(',')
          .map((s) => s.trim())
          .filter(Boolean),
      };
      await api.updateAiSettings(updated);
      this.settings = updated;
      this.showMsg('AI routing & privacy settings saved.');
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async queueBatchTriage() {
    this.busy = true;
    try {
      const res = await api.batchTriage(this.batchCount, this.batchRetriage);
      this.showMsg(`Queued ${res.queued} messages for AI triage & rules in the background!`);
      this.dispatchEvent(new CustomEvent('data-changed', { bubbles: true, composed: true }));
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  private async queueBatchIndex() {
    this.busy = true;
    try {
      const res = await api.batchIndex(this.indexBatchCount, this.indexReindex);
      this.showMsg(`Queued ${res.queued} messages for PDF/DOCX attachment extraction & pgvector indexing!`);
      await this.load();
    } catch (err) {
      this.showMsg((err as Error).message, true);
    } finally {
      this.busy = false;
    }
  }

  render() {
    if (this.loading || !this.settings) {
      return html`<div class="container">Loading AI settings…</div>`;
    }

    const s = this.settings;

    return html`
      <div class="container">
        <div class="top-bar">
          <h1>✨ AI Models &amp; Privacy Routing</h1>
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
          <h2 style="display:flex;align-items:center;gap:8px">
            <span>Configured Model Profiles</span>
            <signet-help-trigger topic="ai-models"></signet-help-trigger>
          </h2>
          <p class="sub">
            Mix local models (Ollama/vLLM) with cloud models (OpenAI, Gemini, Anthropic). API keys are encrypted at rest.
          </p>

          ${this.providers.length === 0
            ? html`<div class="sub">No AI providers configured yet. Signet uses fast local heuristic triage until you add a model below.</div>`
            : this.providers.map(
                (p) => html`
                  <div class="provider-row">
                    <div>
                      <strong>${p.name}</strong>
                      <span class="pill">${p.providerType}</span>
                      <span class="pill">${p.purpose}</span>
                      ${p.isLocal ? html`<span class="pill local">Local / Private</span>` : null}
                      <div class="sub" style="margin:3px 0 0">
                        Model: <code>${p.modelId}</code> · ${p.baseUrl}
                      </div>
                    </div>
                    <div class="actions" style="margin:0">
                      <button class="btn" ?disabled=${this.busy} @click=${() => this.testSavedProvider(p.id)}>
                        Test
                      </button>
                      <button class="btn danger" @click=${() => this.removeProvider(p)}>Delete</button>
                    </div>
                  </div>
                `
              )}
        </section>

        <form class="card" @submit=${this.addProvider}>
          <h2>Add AI Model Profile</h2>
          <div class="grid">
            <div>
              <label>Provider</label>
              <signet-select
                .value=${this.pType}
                .options=${[
                  { value: 'ollama', label: 'Ollama (Local)' },
                  { value: 'gemini', label: 'Google Gemini' },
                  { value: 'openai', label: 'OpenAI' },
                  { value: 'anthropic', label: 'Anthropic Claude' },
                  { value: 'openai_compatible', label: 'Custom OpenAI-Compatible' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  this.applyProviderDefaults(
                    e.detail.value as AiProviderProfile['providerType'],
                    this.pPurpose
                  )}
              ></signet-select>
            </div>
            <div>
              <label>Purpose</label>
              <signet-select
                .value=${this.pPurpose}
                .options=${[
                  { value: 'chat', label: 'Chat / Triage / Rules' },
                  { value: 'embedding', label: 'Embeddings (pgvector Search)', disabled: this.pType === 'anthropic' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  this.applyProviderDefaults(this.pType, e.detail.value as 'chat' | 'embedding')}
              ></signet-select>
            </div>
            <div>
              <label>Profile Name</label>
              <input
                type="text"
                placeholder="e.g. Local Llama 3.2 or Gemini Flash"
                .value=${this.pName}
                @input=${(e: InputEvent) => (this.pName = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Model ID</label>
              <input
                type="text"
                required
                placeholder="e.g. llama3.2, gemini-2.5-flash, gpt-4o-mini"
                .value=${this.pModelId}
                @input=${(e: InputEvent) => (this.pModelId = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>Base URL</label>
              <input
                type="url"
                required
                .value=${this.pBaseUrl}
                @input=${(e: InputEvent) => (this.pBaseUrl = (e.target as HTMLInputElement).value)}
              />
            </div>
            <div>
              <label>API Key ${this.pIsLocal ? '(optional for local)' : ''}</label>
              <input
                type="password"
                placeholder=${this.pIsLocal ? 'Leave blank for Ollama' : 'sk-... / AIza...'}
                .value=${this.pApiKey}
                @input=${(e: InputEvent) => (this.pApiKey = (e.target as HTMLInputElement).value)}
              />
            </div>
          </div>

          <label class="check-row">
            <input
              type="checkbox"
              .checked=${this.pIsLocal}
              @change=${(e: Event) => (this.pIsLocal = (e.target as HTMLInputElement).checked)}
            />
            <span>Mark as Local / Private (eligible to process sensitive financial/medical/2FA mail)</span>
          </label>

          <div class="actions">
            <button type="button" class="btn" ?disabled=${this.busy} @click=${this.testDraftProvider}>
              Test Model
            </button>
            <button type="submit" class="btn primary" ?disabled=${this.busy}>Add Model Profile</button>
          </div>
        </form>

        <form class="card" @submit=${this.saveSettings}>
          <h2 style="display:flex;align-items:center;gap:8px">
            <span>Privacy Gate &amp; Routing Policy</span>
            <signet-help-trigger topic="privacy-gate"></signet-help-trigger>
          </h2>
          <p class="sub">
            Sensitive emails (banking, 2FA, medical, tax) are intercepted before any cloud LLM call.
          </p>

          <div class="grid">
            <div>
              <label>Default Triage / Chat Model</label>
              <signet-select
                .value=${s.defaultTriageProfileId ?? ''}
                .options=${[
                  { value: '', label: '(Heuristic / First Enabled Chat)' },
                  ...this.providers
                    .filter((p) => p.purpose === 'chat')
                    .map((p) => ({ value: p.id, label: `${p.name} (${p.modelId})` })),
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  (this.settings = {
                    ...s,
                    defaultTriageProfileId: e.detail.value || null,
                  })}
              ></signet-select>
            </div>

            <div>
              <label>Sensitive / Local Chat Model</label>
              <signet-select
                .value=${s.sensitiveProfileId ?? ''}
                .options=${[
                  { value: '', label: '(Auto-pick any Local Chat profile)' },
                  ...this.providers
                    .filter((p) => p.purpose === 'chat')
                    .map((p) => ({ value: p.id, label: `${p.name}${p.isLocal ? ' [Local]' : ''}` })),
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  (this.settings = {
                    ...s,
                    sensitiveProfileId: e.detail.value || null,
                  })}
              ></signet-select>
            </div>

            <div>
              <label>Embedding Model (pgvector Search)</label>
              <signet-select
                .value=${s.embeddingProfileId ?? ''}
                .options=${[
                  { value: '', label: '(None — FTS Keyword Search only)' },
                  ...this.providers
                    .filter((p) => p.purpose === 'embedding')
                    .map((p) => ({ value: p.id, label: `${p.name} (${p.modelId})` })),
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  (this.settings = {
                    ...s,
                    embeddingProfileId: e.detail.value || null,
                  })}
              ></signet-select>
            </div>

            <div>
              <label>Sensitive Mail Policy</label>
              <signet-select
                .value=${s.privacyMode}
                .options=${[
                  { value: 'skip_sensitive_if_no_local', label: 'Route local; skip cloud if no local model (Strictest)' },
                  { value: 'route_sensitive_local', label: 'Prefer local; fallback to default model' },
                  { value: 'allow_cloud', label: 'Allow cloud models for all mail' },
                ]}
                @change=${(e: CustomEvent<{ value: string }>) =>
                  (this.settings = {
                    ...s,
                    privacyMode: e.detail.value as AiSettings['privacyMode'],
                  })}
              ></signet-select>
            </div>
          </div>

          <label class="check-row">
            <input
              type="checkbox"
              .checked=${s.autoTriageEnabled}
              @change=${(e: Event) =>
                (this.settings = { ...s, autoTriageEnabled: (e.target as HTMLInputElement).checked })}
            />
            <span>Automatically triage and run rules on every newly arriving email</span>
          </label>
          <label class="check-row">
            <input
              type="checkbox"
              .checked=${s.autoEmbedEnabled}
              @change=${(e: Event) =>
                (this.settings = { ...s, autoEmbedEnabled: (e.target as HTMLInputElement).checked })}
            />
            <span>Automatically extract PDF/DOCX/CSV attachments &amp; embed chunks into pgvector</span>
          </label>

          <div class="grid" style="margin-top:12px">
            <div>
              <label>Sensitive Sender Domains / Patterns (comma-separated)</label>
              <textarea
                .value=${this.sensitiveDomainsText}
                @input=${(e: InputEvent) => (this.sensitiveDomainsText = (e.target as HTMLTextAreaElement).value)}
              ></textarea>
            </div>
            <div>
              <label>Sensitive Keywords (comma-separated)</label>
              <textarea
                .value=${this.sensitiveKeywordsText}
                @input=${(e: InputEvent) => (this.sensitiveKeywordsText = (e.target as HTMLTextAreaElement).value)}
              ></textarea>
            </div>
          </div>

          <div class="actions">
            <button type="submit" class="btn primary" ?disabled=${this.busy}>Save Routing Policy</button>
          </div>
        </form>

        <section class="card">
          <h2 style="display:flex;align-items:center;gap:8px">
            <span>Search &amp; Attachment Indexing (pgvector + FTS)</span>
            <signet-help-trigger topic="search-and-indexing"></signet-help-trigger>
          </h2>
          <p class="sub">
            Extract plain text from PDF, DOCX, TXT, and CSV attachments (&le; 10 MB) and index chunks for Hybrid Search &amp; "Ask My Email".
          </p>
          ${this.indexStats
            ? html`
                <div class="sub" style="color:var(--text-primary)">
                  Indexed messages: <strong>${this.indexStats.indexedMessages} / ${this.indexStats.totalMessages}</strong>
                  · Chunks: <strong>${this.indexStats.totalChunks}</strong>
                  (<strong>${this.indexStats.embeddedChunks}</strong> vectors)
                  · Attachments extracted: <strong>${this.indexStats.extractedAttachments}</strong>
                  (${this.indexStats.pendingAttachments} pending)
                  · Queued jobs: <strong>${this.indexStats.pendingJobs}</strong>
                </div>
              `
            : null}
          <div class="actions" style="margin-top:0">
            <signet-select
              compact
              style="width:154px"
              .value=${String(this.indexBatchCount)}
              .options=${[
                { value: '50', label: 'Up to 50 msgs' },
                { value: '100', label: 'Up to 100 msgs' },
                { value: '250', label: 'Up to 250 msgs' },
                { value: '500', label: 'Up to 500 msgs' },
              ]}
              @change=${(e: CustomEvent<{ value: string }>) => (this.indexBatchCount = Number(e.detail.value))}
            ></signet-select>
            <label class="check-row" style="margin:0">
              <input
                type="checkbox"
                .checked=${this.indexReindex}
                @change=${(e: Event) => (this.indexReindex = (e.target as HTMLInputElement).checked)}
              />
              <span>Force re-index existing</span>
            </label>
            <button class="btn primary" ?disabled=${this.busy} @click=${this.queueBatchIndex}>
              🔎 Extract Attachments &amp; Index
            </button>
          </div>
        </section>

        <section class="card">
          <h2>Batch Triage Existing Mail</h2>
          <p class="sub">
            Run AI triage + active rules over your already-synced messages in the background. Live results stream into your inbox automatically.
          </p>
          <div class="actions" style="margin-top:0">
            <signet-select
              compact
              style="width:146px"
              .value=${String(this.batchCount)}
              .options=${[
                { value: '10', label: 'Last 10 msgs' },
                { value: '25', label: 'Last 25 msgs' },
                { value: '50', label: 'Last 50 msgs' },
                { value: '100', label: 'Last 100 msgs' },
              ]}
              @change=${(e: CustomEvent<{ value: string }>) => (this.batchCount = Number(e.detail.value))}
            ></signet-select>
            <label class="check-row" style="margin:0">
              <input
                type="checkbox"
                .checked=${this.batchRetriage}
                @change=${(e: Event) => (this.batchRetriage = (e.target as HTMLInputElement).checked)}
              />
              <span>Re-triage already processed</span>
            </label>
            <button class="btn primary" ?disabled=${this.busy} @click=${this.queueBatchTriage}>
              ✨ Queue Batch Triage
            </button>
          </div>
        </section>
      </div>
    `;
  }
}
