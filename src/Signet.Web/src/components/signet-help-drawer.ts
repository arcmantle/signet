import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { getAllHelpTopics, getHelpTopic } from '../help/registry';
import type { HelpTopic } from '../help/types';
import { shadowReset } from '../styles/shared';

@customElement('signet-help-drawer')
export class SignetHelpDrawer extends LitElement {
  @property({ type: String }) topicId = '';

  @state() private showingIndex = false;
  @state() private filterQuery = '';

  static styles = [shadowReset, css`
    :host {
      position: fixed;
      inset: 0;
      z-index: 60;
      display: flex;
      justify-content: flex-end;
      background: rgba(0, 0, 0, 0.55);
    }
    .panel {
      width: min(480px, 100vw);
      height: 100dvh;
      background: var(--bg-surface);
      border-left: 1px solid var(--border-strong);
      display: flex;
      flex-direction: column;
      box-shadow: -20px 0 60px rgba(0, 0, 0, 0.6);
      min-height: 0;
    }
    .header {
      padding: 14px 18px;
      border-bottom: 1px solid var(--border-subtle);
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
    }
    .header-left {
      display: flex;
      align-items: center;
      gap: 8px;
    }
    .header-title {
      font-size: 14px;
      font-weight: 700;
      letter-spacing: -0.01em;
    }
    .btn {
      padding: 5px 10px;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: var(--bg-elevated);
      color: var(--text-secondary);
      font-size: 12px;
      cursor: pointer;
    }
    .btn:hover {
      background: var(--bg-hover);
      color: var(--text-primary);
      border-color: var(--border-strong);
    }
    .body {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      padding: 20px 18px 36px;
      display: flex;
      flex-direction: column;
      gap: 18px;
    }
    .category-pill {
      display: inline-block;
      align-self: flex-start;
      padding: 2px 9px;
      border-radius: 999px;
      font-size: 11px;
      font-weight: 600;
      background: var(--accent-soft);
      color: var(--accent-gold, #d4af5a);
      margin-bottom: 6px;
    }
    h2 {
      margin: 0 0 6px;
      font-size: 19px;
      letter-spacing: -0.02em;
    }
    .summary {
      margin: 0;
      color: var(--text-secondary);
      font-size: 13px;
      line-height: 1.55;
    }
    .section {
      padding-top: 14px;
      border-top: 1px solid var(--border-subtle);
    }
    .section h3 {
      margin: 0 0 6px;
      font-size: 14px;
      color: var(--text-primary);
    }
    .section p {
      margin: 0;
      font-size: 13px;
      line-height: 1.6;
      color: var(--text-secondary);
    }
    .section ul {
      margin: 8px 0 0;
      padding-left: 18px;
      display: flex;
      flex-direction: column;
      gap: 6px;
      font-size: 13px;
      color: var(--text-secondary);
      line-height: 1.5;
    }
    .section pre {
      margin: 10px 0 0;
      padding: 10px 12px;
      border-radius: var(--radius-md);
      background: var(--bg-canvas);
      border: 1px solid var(--border-subtle);
      font-family: var(--font-mono);
      font-size: 12px;
      overflow-x: auto;
      color: #cbd5e1;
    }
    .related {
      padding-top: 14px;
      border-top: 1px solid var(--border-subtle);
    }
    .related-label {
      font-size: 11px;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--text-muted);
      margin-bottom: 8px;
      font-weight: 600;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
    }
    .chip {
      padding: 5px 10px;
      border-radius: 999px;
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text-primary);
      font-size: 12px;
      cursor: pointer;
    }
    .chip:hover {
      border-color: var(--accent);
      background: var(--bg-hover);
    }
    .search-input {
      width: 100%;
      padding: 9px 11px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 13px;
      outline: none;
    }
    .search-input:focus {
      border-color: var(--accent);
    }
    .group-title {
      font-size: 11px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--text-muted);
      margin: 8px 0 6px;
    }
    .topic-card {
      width: 100%;
      padding: 11px 12px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-subtle);
      background: var(--bg-canvas);
      color: var(--text-primary);
      text-align: left;
      cursor: pointer;
      margin-bottom: 8px;
      display: block;
    }
    .topic-card:hover {
      border-color: var(--accent);
      background: var(--bg-hover);
    }
    .topic-card-title {
      font-size: 13px;
      font-weight: 600;
      margin-bottom: 3px;
    }
    .topic-card-sum {
      font-size: 12px;
      color: var(--text-secondary);
      line-height: 1.45;
    }
  `];

  protected updated(changed: Map<string, unknown>) {
    if (changed.has('topicId')) {
      this.showingIndex = !this.topicId || !getHelpTopic(this.topicId);
      const body = this.renderRoot.querySelector<HTMLElement>('.body');
      if (body) body.scrollTop = 0;
    }
  }

  private close() {
    this.dispatchEvent(new CustomEvent('close', { bubbles: true, composed: true }));
  }

  private selectTopic(id: string) {
    this.topicId = id;
    this.showingIndex = false;
    this.dispatchEvent(new CustomEvent('select-topic', { detail: { topicId: id }, bubbles: true, composed: true }));
  }

  private renderIndex() {
    const q = this.filterQuery.trim().toLowerCase();
    const all = getAllHelpTopics().filter(
      (t) =>
        !q ||
        t.title.toLowerCase().includes(q) ||
        t.summary.toLowerCase().includes(q) ||
        t.category.toLowerCase().includes(q) ||
        t.sections.some((s) => s.heading.toLowerCase().includes(q) || s.body.toLowerCase().includes(q))
    );

    const groups = new Map<string, HelpTopic[]>();
    for (const t of all) {
      const list = groups.get(t.category) ?? [];
      list.push(t);
      groups.set(t.category, list);
    }

    return html`
      <div>
        <h2>Signet Documentation</h2>
        <p class="summary">Click any <strong>(?)</strong> icon anywhere in Signet for contextual help, or browse topics below.</p>
      </div>

      <input
        class="search-input"
        type="search"
        placeholder="Filter help topics…"
        .value=${this.filterQuery}
        @input=${(e: InputEvent) => (this.filterQuery = (e.target as HTMLInputElement).value)}
      />

      ${Array.from(groups.entries()).map(
        ([category, items]) => html`
          <div>
            <div class="group-title">${category}</div>
            ${items.map(
              (item) => html`
                <button class="topic-card" @click=${() => this.selectTopic(item.id)}>
                  <div class="topic-card-title">${item.title}</div>
                  <div class="topic-card-sum">${item.summary}</div>
                </button>
              `
            )}
          </div>
        `
      )}
    `;
  }

  private renderTopic(topic: HelpTopic) {
    const relatedTopics = (topic.related ?? [])
      .map((id) => getHelpTopic(id))
      .filter((t): t is HelpTopic => Boolean(t));

    return html`
      <div>
        <span class="category-pill">${topic.category}</span>
        <h2>${topic.title}</h2>
        <p class="summary">${topic.summary}</p>
      </div>

      ${topic.sections.map(
        (sec) => html`
          <section class="section">
            <h3>${sec.heading}</h3>
            <p>${sec.body}</p>
            ${sec.bullets && sec.bullets.length > 0
              ? html`
                  <ul>
                    ${sec.bullets.map((b) => html`<li>${b}</li>`)}
                  </ul>
                `
              : null}
            ${sec.code ? html`<pre>${sec.code}</pre>` : null}
          </section>
        `
      )}

      ${relatedTopics.length > 0
        ? html`
            <div class="related">
              <div class="related-label">Related Topics</div>
              <div class="chips">
                ${relatedTopics.map(
                  (rel) => html`
                    <button class="chip" @click=${() => this.selectTopic(rel.id)}>
                      ${rel.title} →
                    </button>
                  `
                )}
              </div>
            </div>
          `
        : null}
    `;
  }

  render() {
    const topic = this.topicId ? getHelpTopic(this.topicId) : undefined;
    const showIndex = this.showingIndex || !topic;

    return html`
      <div class="panel" @click=${(e: Event) => e.stopPropagation()}>
        <div class="header">
          <div class="header-left">
            ${!showIndex
              ? html`<button class="btn" @click=${() => (this.showingIndex = true)}>← All Topics</button>`
              : null}
            <span class="header-title">Help</span>
          </div>
          <button class="btn" @click=${this.close}>×</button>
        </div>

        <div class="body">
          ${showIndex ? this.renderIndex() : this.renderTopic(topic!)}
        </div>
      </div>
    `;
  }
}
