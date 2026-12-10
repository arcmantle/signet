import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { api, formatRelativeDate } from '../api/client';
import type { ChatCitation, HybridSearchResponse } from '../api/types';
import { shadowReset } from '../styles/shared';

interface ChatMessageTurn {
  role: 'user' | 'assistant';
  content: string;
  citations?: ChatCitation[];
  meta?: string;
}

@customElement('signet-chat-drawer')
export class SignetChatDrawer extends LitElement {
  @property({ type: String }) accountId = '';

  @state() private tab: 'chat' | 'search' = 'chat';
  @state() private question = '';
  @state() private chatTurns: ChatMessageTurn[] = [];
  @state() private asking = false;
  @state() private chatError = '';

  @state() private searchQuery = '';
  @state() private searchMode: 'hybrid' | 'fts' | 'semantic' = 'hybrid';
  @state() private searchResponse: HybridSearchResponse | null = null;
  @state() private searching = false;

  static styles = [shadowReset, css`
    :host {
      position: fixed;
      inset: 0;
      z-index: 45;
      display: flex;
      justify-content: flex-end;
      background: rgba(0, 0, 0, 0.5);
    }
    .panel {
      width: min(520px, 100vw);
      height: 100dvh;
      background: var(--bg-surface);
      border-left: 1px solid var(--border-strong);
      display: flex;
      flex-direction: column;
      box-shadow: -20px 0 60px rgba(0, 0, 0, 0.55);
      min-height: 0;
    }
    .header {
      padding: 14px 16px;
      border-bottom: 1px solid var(--border-subtle);
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
    }
    .tabs {
      display: flex;
      gap: 6px;
    }
    .tab-btn {
      padding: 6px 12px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: transparent;
      color: var(--text-secondary);
      font-size: 12px;
      font-weight: 600;
      cursor: pointer;
    }
    .tab-btn.active {
      background: var(--bg-active);
      color: var(--text-primary);
      border-color: var(--accent);
    }
    .close-btn {
      background: transparent;
      border: 1px solid var(--border-subtle);
      color: var(--text-secondary);
      border-radius: var(--radius-sm);
      padding: 4px 10px;
      cursor: pointer;
      font-size: 14px;
    }
    .body {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      padding: 16px;
      display: flex;
      flex-direction: column;
      gap: 12px;
    }
    .empty-state {
      color: var(--text-secondary);
      font-size: 13px;
      display: flex;
      flex-direction: column;
      gap: 10px;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
    }
    .chip {
      padding: 6px 10px;
      border-radius: 999px;
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text-primary);
      font-size: 12px;
      cursor: pointer;
      text-align: left;
    }
    .chip:hover {
      border-color: var(--accent);
    }
    .bubble {
      padding: 12px 14px;
      border-radius: var(--radius-md);
      font-size: 13px;
      line-height: 1.55;
      white-space: pre-wrap;
      word-break: break-word;
    }
    .bubble.user {
      align-self: flex-end;
      max-width: 88%;
      background: var(--accent-soft);
      border: 1px solid color-mix(in srgb, var(--accent) 42%, transparent);
      color: var(--text-primary);
    }
    .bubble.assistant {
      align-self: stretch;
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      color: var(--text-primary);
    }
    .meta-note {
      margin-top: 8px;
      font-size: 11px;
      color: var(--text-muted);
    }
    .citations {
      margin-top: 10px;
      padding-top: 8px;
      border-top: 1px solid var(--border-subtle);
      display: flex;
      flex-direction: column;
      gap: 6px;
    }
    .citation-card {
      padding: 8px 10px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      cursor: pointer;
      text-align: left;
      color: var(--text-primary);
    }
    .citation-card:hover {
      border-color: var(--accent);
      background: var(--bg-hover);
    }
    .cit-title {
      font-size: 12px;
      font-weight: 600;
      display: flex;
      justify-content: space-between;
      gap: 8px;
    }
    .cit-sub {
      font-size: 11px;
      color: var(--text-muted);
      margin-top: 2px;
    }
    .cit-snip {
      font-size: 11px;
      color: var(--text-secondary);
      margin-top: 4px;
      display: -webkit-box;
      -webkit-line-clamp: 2;
      -webkit-box-orient: vertical;
      overflow: hidden;
    }
    .footer {
      padding: 12px 16px;
      border-top: 1px solid var(--border-subtle);
      display: flex;
      gap: 8px;
    }
    input {
      padding: 9px 11px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 13px;
      outline: none;
      flex: 1;
    }
    input:focus {
      border-color: var(--accent);
    }
    .btn {
      padding: 9px 14px;
      border-radius: var(--radius-md);
      border: none;
      background: var(--accent);
      color: #fff;
      font-size: 13px;
      font-weight: 600;
      cursor: pointer;
    }
    .btn:disabled {
      opacity: 0.6;
      cursor: wait;
    }
    .search-bar {
      display: flex;
      gap: 8px;
      padding: 12px 16px;
      border-bottom: 1px solid var(--border-subtle);
    }
    .pill {
      display: inline-block;
      padding: 1px 6px;
      border-radius: 999px;
      font-size: 10px;
      background: var(--bg-elevated);
      color: var(--text-secondary);
      margin-left: 4px;
    }
    .pill.att {
      background: rgba(16, 185, 129, 0.16);
      color: #6ee7b7;
    }
    .error {
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      background: rgba(239, 68, 68, 0.14);
      border: 1px solid rgba(239, 68, 68, 0.35);
      color: #fca5a5;
      font-size: 12px;
    }
  `];

  private close() {
    this.dispatchEvent(new CustomEvent('close', { bubbles: true, composed: true }));
  }

  private openThread(threadId: string) {
    this.dispatchEvent(new CustomEvent('open-thread', { detail: { threadId }, bubbles: true, composed: true }));
  }

  private async sendQuestion(text?: string) {
    const q = (text ?? this.question).trim();
    if (!q || this.asking) return;

    const history = this.chatTurns.map((t) => ({ role: t.role, content: t.content }));
    this.chatTurns = [...this.chatTurns, { role: 'user', content: q }];
    this.question = '';
    this.chatError = '';
    this.asking = true;

    try {
      const res = await api.askEmail({
        question: q,
        history,
        accountId: this.accountId || undefined,
      });

      const metaParts = [`Model: ${res.modelUsed}`, `Retrieval: ${res.searchMode.toUpperCase()}`];
      if (res.excludedSensitiveCount > 0) {
        metaParts.push(`${res.excludedSensitiveCount} sensitive msg(s) withheld by Privacy Gate`);
      }

      this.chatTurns = [
        ...this.chatTurns,
        {
          role: 'assistant',
          content: res.answer,
          citations: res.citations,
          meta: metaParts.join(' · '),
        },
      ];
    } catch (err) {
      this.chatError = (err as Error).message;
    } finally {
      this.asking = false;
    }
  }

  private async runSearch(e?: Event) {
    e?.preventDefault();
    if (!this.searchQuery.trim() || this.searching) return;
    this.searching = true;
    this.chatError = '';
    try {
      this.searchResponse = await api.hybridSearch(
        this.searchQuery.trim(),
        this.searchMode,
        this.accountId || undefined,
        25
      );
    } catch (err) {
      this.chatError = (err as Error).message;
    } finally {
      this.searching = false;
    }
  }

  render() {
    return html`
      <div class="panel" @click=${(e: Event) => e.stopPropagation()}>
        <div class="header">
          <div class="tabs">
            <button class="tab-btn ${this.tab === 'chat' ? 'active' : ''}" @click=${() => (this.tab = 'chat')}>
              💬 Ask My Email
            </button>
            <button class="tab-btn ${this.tab === 'search' ? 'active' : ''}" @click=${() => (this.tab = 'search')}>
              🔎 Hybrid Search
            </button>
          </div>
          <div style="display:flex;align-items:center;gap:8px">
            <signet-help-trigger topic="ask-email"></signet-help-trigger>
            <button class="close-btn" @click=${this.close}>×</button>
          </div>
        </div>

        ${this.tab === 'chat'
          ? html`
              <div class="body">
                ${this.chatTurns.length === 0
                  ? html`
                      <div class="empty-state">
                        <div>
                          Ask anything across your archived emails and extracted PDF/DOCX/CSV attachments.
                          Answers include clickable citations straight to the original thread.
                        </div>
                        <div class="chips">
                          <button class="chip" @click=${() => this.sendQuestion('What invoices or receipts did I receive recently?')}>
                            Recent invoices &amp; receipts
                          </button>
                          <button class="chip" @click=${() => this.sendQuestion('Which emails look like they need a reply or action from me?')}>
                            Action items &amp; replies needed
                          </button>
                          <button class="chip" @click=${() => this.sendQuestion('Summarize the most important emails from the past week.')}>
                            Weekly highlights
                          </button>
                        </div>
                      </div>
                    `
                  : this.chatTurns.map(
                      (turn) => html`
                        <div class="bubble ${turn.role}">
                          <div>${turn.content}</div>
                          ${turn.meta ? html`<div class="meta-note">${turn.meta}</div>` : null}
                          ${turn.citations && turn.citations.length > 0
                            ? html`
                                <div class="citations">
                                  ${turn.citations.map(
                                    (c) => html`
                                      <button class="citation-card" @click=${() => this.openThread(c.threadId)}>
                                        <div class="cit-title">
                                          <span>[${c.index}] ${c.subject}</span>
                                          <span style="color:var(--text-muted);font-weight:400">${formatRelativeDate(c.sentAt)}</span>
                                        </div>
                                        <div class="cit-sub">
                                          ${c.from}
                                          ${c.attachmentName ? html`<span class="pill att">📎 ${c.attachmentName}</span>` : null}
                                        </div>
                                      </button>
                                    `
                                  )}
                                </div>
                              `
                            : null}
                        </div>
                      `
                    )}
                ${this.asking ? html`<div class="meta-note">Searching archive &amp; synthesizing answer…</div>` : null}
                ${this.chatError ? html`<div class="error">${this.chatError}</div>` : null}
              </div>

              <form
                class="footer"
                @submit=${(e: Event) => {
                  e.preventDefault();
                  void this.sendQuestion();
                }}
              >
                <input
                  type="text"
                  placeholder="Ask your email archive…"
                  .value=${this.question}
                  @input=${(e: InputEvent) => (this.question = (e.target as HTMLInputElement).value)}
                />
                <button class="btn" type="submit" ?disabled=${this.asking}>Ask</button>
              </form>
            `
          : html`
              <form class="search-bar" @submit=${this.runSearch}>
                <input
                  type="search"
                  placeholder="Search bodies & PDF/DOCX attachments…"
                  .value=${this.searchQuery}
                  @input=${(e: InputEvent) => (this.searchQuery = (e.target as HTMLInputElement).value)}
                />
                <signet-select
                  style="width:124px;flex-shrink:0"
                  .value=${this.searchMode}
                  .options=${[
                    { value: 'hybrid', label: 'Hybrid' },
                    { value: 'fts', label: 'Keyword' },
                    { value: 'semantic', label: 'Semantic' },
                  ]}
                  @change=${(e: CustomEvent<{ value: string }>) =>
                    (this.searchMode = e.detail.value as 'hybrid' | 'fts' | 'semantic')}
                ></signet-select>
                <button class="btn" type="submit" ?disabled=${this.searching}>Go</button>
              </form>

              <div class="body">
                ${this.chatError ? html`<div class="error">${this.chatError}</div>` : null}
                ${this.searchResponse
                  ? html`
                      <div class="meta-note" style="margin:0">
                        ${this.searchResponse.hits.length} results · Mode:
                        <strong>${this.searchResponse.modeUsed.toUpperCase()}</strong>
                        ${this.searchResponse.embeddingModel ? ` (${this.searchResponse.embeddingModel})` : ''}
                      </div>
                      ${this.searchResponse.hits.length === 0
                        ? html`<div class="empty-state">No matches found. Tip: run attachment &amp; vector indexing under AI &amp; Models.</div>`
                        : this.searchResponse.hits.map(
                            (hit) => html`
                              <button class="citation-card" @click=${() => this.openThread(hit.threadId)}>
                                <div class="cit-title">
                                  <span>${hit.subject}</span>
                                  <span style="color:var(--text-muted);font-weight:400">${formatRelativeDate(hit.sentAt)}</span>
                                </div>
                                <div class="cit-sub">
                                  ${hit.from}
                                  ${hit.attachmentName ? html`<span class="pill att">📎 ${hit.attachmentName}</span>` : null}
                                  ${hit.vectorScore != null ? html`<span class="pill">sim ${(hit.vectorScore * 100).toFixed(0)}%</span>` : null}
                                  <span class="pill">${hit.matchedIn}</span>
                                </div>
                                <div class="cit-snip">${hit.snippet}</div>
                              </button>
                            `
                          )}
                    `
                  : html`
                      <div class="empty-state">
                        Hybrid Search fuses PostgreSQL full-text search (across emails and extracted PDF/DOCX/CSV attachments) with <code>pgvector</code> semantic embeddings using Reciprocal Rank Fusion.
                      </div>
                    `}
              </div>
            `}
      </div>
    `;
  }
}
