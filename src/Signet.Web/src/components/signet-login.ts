import { LitElement, css, html } from 'lit';
import { customElement, state } from 'lit/decorators.js';
import { api } from '../api/client';
import { shadowReset } from '../styles/shared';

@customElement('signet-login')
export class SignetLogin extends LitElement {
  @state() private passphrase = '';
  @state() private loading = false;
  @state() private error = '';

  static styles = [shadowReset, css`
    :host {
      display: grid;
      place-items: center;
      min-height: 100dvh;
      padding: 24px;
      background:
        radial-gradient(circle at 30% 10%, rgba(155, 28, 46, 0.24), transparent 52%),
        radial-gradient(circle at 75% 15%, rgba(212, 175, 90, 0.12), transparent 48%),
        var(--bg-canvas);
    }
    .card {
      width: 100%;
      max-width: 380px;
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-lg);
      padding: 32px 28px;
      box-shadow: 0 24px 64px rgba(0, 0, 0, 0.45);
    }
    .brand {
      display: flex;
      align-items: center;
      gap: 12px;
      margin-bottom: 8px;
    }
    .brand img {
      width: 44px;
      height: 44px;
      border-radius: 10px;
    }
    h1 {
      margin: 0;
      font-size: 22px;
      letter-spacing: -0.02em;
    }
    p {
      margin: 0 0 24px;
      color: var(--text-secondary);
      font-size: 13px;
    }
    label {
      display: block;
      font-size: 12px;
      font-weight: 600;
      color: var(--text-secondary);
      margin-bottom: 6px;
    }
    input {
      width: 100%;
      padding: 11px 12px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-size: 14px;
      outline: none;
    }
    input:focus {
      border-color: var(--accent);
      box-shadow: 0 0 0 3px var(--accent-soft);
    }
    button {
      margin-top: 16px;
      width: 100%;
      padding: 11px 16px;
      border: none;
      border-radius: var(--radius-md);
      background: var(--accent);
      color: white;
      font-size: 14px;
      font-weight: 600;
      cursor: pointer;
    }
    button:hover:not(:disabled) {
      background: var(--accent-hover);
    }
    button:disabled {
      opacity: 0.6;
      cursor: wait;
    }
    .error {
      margin-top: 12px;
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      background: rgba(239, 68, 68, 0.14);
      border: 1px solid rgba(239, 68, 68, 0.35);
      color: #fca5a5;
      font-size: 13px;
    }
  `];

  private async handleSubmit(e: Event) {
    e.preventDefault();
    if (!this.passphrase.trim() || this.loading) return;
    this.loading = true;
    this.error = '';
    try {
      await api.login(this.passphrase);
      this.dispatchEvent(new CustomEvent('authenticated', { bubbles: true, composed: true }));
    } catch {
      this.error = 'Invalid passphrase. Check SIGNET_PASSPHRASE in your container environment.';
    } finally {
      this.loading = false;
    }
  }

  render() {
    return html`
      <form class="card" @submit=${this.handleSubmit}>
        <div class="brand">
          <img src="/icon.svg?v=2" alt="Signet" />
          <h1>Signet</h1>
        </div>
        <p>Your sovereign email archive &amp; AI mailroom.</p>

        <label for="passphrase">Passphrase</label>
        <input
          id="passphrase"
          type="password"
          autocomplete="current-password"
          placeholder="Enter your Signet passphrase"
          .value=${this.passphrase}
          @input=${(e: InputEvent) => (this.passphrase = (e.target as HTMLInputElement).value)}
          autofocus
        />

        ${this.error ? html`<div class="error">${this.error}</div>` : null}

        <button type="submit" ?disabled=${this.loading}>
          ${this.loading ? 'Unlocking…' : 'Unlock Signet'}
        </button>
      </form>
    `;
  }
}
