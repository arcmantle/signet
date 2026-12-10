import { LitElement, css, html } from 'lit';
import { customElement, property } from 'lit/decorators.js';
import { getHelpTopic, openHelpTopic } from '../help/registry';

@customElement('signet-help-trigger')
export class SignetHelpTrigger extends LitElement {
  @property({ type: String }) topic = '';
  @property({ type: String }) label = '';

  static styles = css`
    :host {
      display: inline-flex;
      align-items: center;
      vertical-align: middle;
    }
    button {
      width: 20px;
      height: 20px;
      padding: 0;
      border-radius: 999px;
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text-secondary);
      font-family: var(--font-sans);
      font-size: 11px;
      font-weight: 700;
      line-height: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      transition: background 0.12s ease, color 0.12s ease, border-color 0.12s ease;
    }
    button:hover {
      background: var(--accent-soft);
      border-color: var(--accent);
      color: var(--accent-gold, #d4af5a);
    }
    button:focus-visible {
      outline: 2px solid var(--accent);
      outline-offset: 2px;
    }
  `;

  private handleClick(e: Event) {
    e.preventDefault();
    e.stopPropagation();
    openHelpTopic(this.topic || undefined);
  }

  render() {
    const resolvedTitle = this.label || getHelpTopic(this.topic)?.title || 'Help';
    return html`
      <button
        type="button"
        title="Help: ${resolvedTitle}"
        aria-label="Help: ${resolvedTitle}"
        @click=${this.handleClick}
      >
        ?
      </button>
    `;
  }
}
