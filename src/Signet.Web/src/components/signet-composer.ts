import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import type {
  AccountItem,
  AiDraftReplyResult,
  DraftItem,
  MessageDetail,
  OutboundAttachmentPayload,
} from '../api/types';
import { api, formatBytes } from '../api/client';
import { shadowReset } from '../styles/shared';

interface StagedAttachment extends OutboundAttachmentPayload {
  sizeBytes: number;
}

@customElement('signet-composer')
export class SignetComposer extends LitElement {
  @property({ type: Array }) accounts: AccountItem[] = [];
  @property({ type: Object }) replyTo: MessageDetail | null = null;
  @property({ type: String }) composeMode: 'new' | 'reply' | 'reply-all' | 'forward' = 'new';
  @property({ type: Object }) aiDraft: AiDraftReplyResult | null = null;
  @property({ type: Object }) initialDraft: DraftItem | null = null;
  @property({ type: String }) initialTo = '';

  @state() private accountId = '';
  @state() private to = '';
  @state() private cc = '';
  @state() private bcc = '';
  @state() private showBcc = false;
  @state() private subject = '';
  @state() private bodyText = '';
  @state() private attachments: StagedAttachment[] = [];
  @state() private sending = false;
  @state() private savingDraft = false;
  @state() private statusMsg = '';
  @state() private error = '';
  @state() private draftId?: string;
  @state() private dragActive = false;

  private autoSaveTimer: number | null = null;

  static styles = [
    shadowReset,
    css`
      :host {
        position: fixed;
        inset: 0;
        z-index: 50;
        background: rgba(0, 0, 0, 0.65);
        display: grid;
        place-items: center;
        padding: 16px;
      }
      .modal {
        width: 100%;
        max-width: 720px;
        max-height: 92dvh;
        display: flex;
        flex-direction: column;
        background: var(--bg-surface);
        border: 1px solid var(--border-strong);
        border-radius: var(--radius-lg);
        box-shadow: 0 24px 64px rgba(0, 0, 0, 0.55);
        overflow: hidden;
      }
      .modal.drag-over {
        border-color: var(--accent);
        box-shadow: 0 0 0 2px var(--accent-soft), 0 24px 64px rgba(0, 0, 0, 0.55);
      }
      .header {
        padding: 14px 18px;
        border-bottom: 1px solid var(--border-subtle);
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 12px;
      }
      .header-left {
        display: flex;
        align-items: center;
        gap: 10px;
      }
      h3 {
        margin: 0;
        font-size: 15px;
      }
      .autosave-pill {
        font-size: 11px;
        color: var(--text-muted);
      }
      .close-btn {
        background: transparent;
        border: none;
        color: var(--text-secondary);
        font-size: 18px;
        cursor: pointer;
      }
      .form {
        padding: 16px 18px;
        display: flex;
        flex-direction: column;
        gap: 10px;
        overflow-y: auto;
      }
      .field {
        display: flex;
        align-items: center;
        gap: 10px;
        border-bottom: 1px solid var(--border-subtle);
        padding-bottom: 6px;
      }
      .field label {
        width: 62px;
        font-size: 12px;
        color: var(--text-muted);
        flex-shrink: 0;
      }
      .field input {
        flex: 1;
        border: none;
        background: transparent;
        color: var(--text-primary);
        font-size: 13px;
        outline: none;
      }
      .field signet-select {
        flex: 1;
      }
      .mini-link {
        border: 1px solid var(--border-subtle);
        background: transparent;
        color: var(--text-secondary);
        border-radius: var(--radius-sm);
        padding: 2px 7px;
        font-size: 11px;
        cursor: pointer;
      }
      .mini-link:hover {
        color: var(--text-primary);
        border-color: var(--border-strong);
      }
      textarea {
        width: 100%;
        min-height: 240px;
        resize: vertical;
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-md);
        background: var(--bg-canvas);
        color: var(--text-primary);
        padding: 12px;
        font-family: var(--font-sans);
        font-size: 14px;
        line-height: 1.6;
        outline: none;
      }
      textarea:focus {
        border-color: var(--accent);
      }
      .attachments-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        align-items: center;
      }
      .att-pill {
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
      .att-pill button {
        border: none;
        background: transparent;
        color: var(--text-muted);
        cursor: pointer;
        padding: 0;
        font-size: 13px;
      }
      .att-pill button:hover {
        color: var(--danger);
      }
      .footer {
        padding: 12px 18px;
        border-top: 1px solid var(--border-subtle);
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 10px;
        flex-wrap: wrap;
      }
      .footer-left,
      .footer-right {
        display: flex;
        align-items: center;
        gap: 8px;
      }
      .btn {
        padding: 8px 13px;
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
      .btn.primary:hover:not(:disabled) {
        background: var(--accent-hover);
      }
      .btn:disabled {
        opacity: 0.6;
      }
      .error {
        color: #fca5a5;
        font-size: 12px;
      }
      .status {
        color: var(--success);
        font-size: 12px;
      }
    `,
  ];

  connectedCallback() {
    super.connectedCallback();

    if (this.initialDraft) {
      this.draftId = this.initialDraft.id;
      this.accountId = this.initialDraft.accountId || this.accounts[0]?.id || '';
      this.to = (this.initialDraft.to ?? []).join(', ');
      this.cc = (this.initialDraft.cc ?? []).join(', ');
      this.bcc = (this.initialDraft.bcc ?? []).join(', ');
      this.showBcc = Boolean(this.bcc);
      this.subject = this.initialDraft.subject || '';
      this.bodyText = this.initialDraft.bodyText || '';
      this.statusMsg =
        this.initialDraft.source === 'mcp_draft'
          ? 'Loaded draft created via MCP agent — review before sending.'
          : 'Loaded saved draft.';
    } else if (this.aiDraft) {
      this.accountId = this.aiDraft.accountId;
      this.to = this.aiDraft.to.join(', ');
      this.subject = this.aiDraft.subject;
      this.bodyText = this.aiDraft.bodyText;
      this.draftId = this.aiDraft.draftId;
      this.statusMsg = `AI draft generated by ${this.aiDraft.modelUsed} — review before sending.`;
    } else if (this.replyTo) {
      this.accountId = this.replyTo.accountId;
      const ownAccount = this.accounts.find((a) => a.id === this.replyTo?.accountId);
      const ownEmail = (ownAccount?.emailAddress || '').toLowerCase();

      if (this.composeMode === 'forward') {
        this.to = '';
        this.cc = '';
        this.subject = this.replyTo.subject.toLowerCase().startsWith('fwd:')
          ? this.replyTo.subject
          : `Fwd: ${this.replyTo.subject}`;
        const toSummary = this.replyTo.to.map((r) => (r.name ? `${r.name} <${r.address}>` : r.address)).join(', ');
        this.bodyText =
          `\n\n---------- Forwarded message ---------\n` +
          `From: ${this.replyTo.fromName ? `${this.replyTo.fromName} <${this.replyTo.fromAddress}>` : this.replyTo.fromAddress}\n` +
          `Date: ${new Date(this.replyTo.sentAt).toLocaleString()}\n` +
          `Subject: ${this.replyTo.subject}\n` +
          `To: ${toSummary}\n\n` +
          `${this.replyTo.bodyText || ''}`;
      } else {
        const replyTarget = this.replyTo.replyTo[0]?.address || this.replyTo.fromAddress;
        this.to = replyTarget;
        this.subject = this.replyTo.subject.toLowerCase().startsWith('re:')
          ? this.replyTo.subject
          : `Re: ${this.replyTo.subject}`;

        if (this.composeMode === 'reply-all') {
          const seen = new Set<string>([ownEmail, replyTarget.toLowerCase()].filter(Boolean));
          const ccCandidates: string[] = [];
          for (const rec of [...this.replyTo.to, ...this.replyTo.cc]) {
            const addr = (rec.address || '').trim();
            if (addr && !seen.has(addr.toLowerCase())) {
              seen.add(addr.toLowerCase());
              ccCandidates.push(addr);
            }
          }
          this.cc = ccCandidates.join(', ');
        }

        const quoted = (this.replyTo.bodyText || '')
          .split('\n')
          .slice(0, 30)
          .map((line) => `> ${line}`)
          .join('\n');
        this.bodyText = `\n\nOn ${new Date(this.replyTo.sentAt).toLocaleString()}, ${this.replyTo.fromName || this.replyTo.fromAddress} wrote:\n${quoted}`;
      }
    } else {
      if (this.accounts.length > 0) {
        this.accountId = this.accounts[0].id;
      }
      if (this.initialTo) {
        this.to = this.initialTo;
      }
    }
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    if (this.autoSaveTimer) {
      window.clearTimeout(this.autoSaveTimer);
      this.autoSaveTimer = null;
    }
  }

  private parseEmails(raw: string): string[] {
    return raw
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean);
  }

  private scheduleAutoSave() {
    if (!this.accountId) return;
    if (this.autoSaveTimer) window.clearTimeout(this.autoSaveTimer);
    this.autoSaveTimer = window.setTimeout(() => {
      if (this.to.trim() || this.subject.trim() || this.bodyText.trim()) {
        void this.saveDraftInternal(true);
      }
    }, 1500);
  }

  private async saveDraftInternal(isAuto: boolean) {
    if (!this.accountId || this.sending || this.savingDraft) return;
    this.savingDraft = true;
    if (!isAuto) this.error = '';
    try {
      const res = await api.saveDraft({
        id: this.draftId,
        accountId: this.accountId,
        replyToMessageId: this.composeMode === 'forward' ? undefined : this.replyTo?.id ?? this.initialDraft?.replyToMessageId ?? undefined,
        to: this.parseEmails(this.to),
        cc: this.parseEmails(this.cc),
        bcc: this.parseEmails(this.bcc),
        subject: this.subject,
        bodyText: this.bodyText,
      });
      this.draftId = res.id;
      this.statusMsg = `Draft saved ${new Date(res.updatedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`;
      this.dispatchEvent(new CustomEvent('draft-changed', { bubbles: true, composed: true }));
    } catch (err) {
      if (!isAuto) this.error = (err as Error).message;
    } finally {
      this.savingDraft = false;
    }
  }

  private async addFiles(files: FileList | File[]) {
    this.error = '';
    const existingBytes = this.attachments.reduce((acc, a) => acc + a.sizeBytes, 0);
    let runningBytes = existingBytes;
    const next = [...this.attachments];

    for (const file of Array.from(files)) {
      if (file.size > 15 * 1024 * 1024) {
        this.error = `"${file.name}" exceeds the 15 MB per-file attachment limit.`;
        continue;
      }
      if (runningBytes + file.size > 20 * 1024 * 1024) {
        this.error = 'Total attachments cannot exceed 20 MB.';
        break;
      }
      const base64Data = await this.fileToBase64(file);
      next.push({
        fileName: file.name,
        contentType: file.type || 'application/octet-stream',
        base64Data,
        sizeBytes: file.size,
      });
      runningBytes += file.size;
    }

    this.attachments = next;
  }

  private fileToBase64(file: File): Promise<string> {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => {
        const result = String(reader.result || '');
        const comma = result.indexOf(',');
        resolve(comma >= 0 ? result.slice(comma + 1) : result);
      };
      reader.onerror = () => reject(new Error(`Failed to read ${file.name}`));
      reader.readAsDataURL(file);
    });
  }

  private async handleDiscardDraft() {
    if (this.draftId) {
      await api.deleteDraft(this.draftId).catch(() => undefined);
      this.dispatchEvent(new CustomEvent('draft-changed', { bubbles: true, composed: true }));
    }
    this.close();
  }

  private async handleSend(e: Event) {
    e.preventDefault();
    if (this.sending) return;
    if (this.autoSaveTimer) {
      window.clearTimeout(this.autoSaveTimer);
      this.autoSaveTimer = null;
    }

    const toList = this.parseEmails(this.to);
    if (!this.accountId) {
      this.error = 'Connect an email account in Accounts first.';
      return;
    }
    if (toList.length === 0) {
      this.error = 'Please enter at least one recipient.';
      return;
    }

    this.sending = true;
    this.error = '';
    try {
      const sent = await api.sendMessage({
        accountId: this.accountId,
        to: toList,
        cc: this.parseEmails(this.cc),
        bcc: this.parseEmails(this.bcc),
        subject: this.subject,
        bodyText: this.bodyText,
        replyToMessageId: this.composeMode === 'forward' ? undefined : this.replyTo?.id ?? this.initialDraft?.replyToMessageId ?? undefined,
        draftId: this.draftId,
        attachments:
          this.attachments.length > 0
            ? this.attachments.map(({ fileName, contentType, base64Data }) => ({
                fileName,
                contentType,
                base64Data,
              }))
            : undefined,
      });
      this.dispatchEvent(new CustomEvent('sent', { detail: sent, bubbles: true, composed: true }));
    } catch (err) {
      this.error = (err as Error).message;
    } finally {
      this.sending = false;
    }
  }

  private close() {
    this.dispatchEvent(new CustomEvent('close', { bubbles: true, composed: true }));
  }

  private modalTitle(): string {
    if (this.initialDraft) return 'Edit Draft';
    switch (this.composeMode) {
      case 'reply':
        return 'Reply';
      case 'reply-all':
        return 'Reply All';
      case 'forward':
        return 'Forward';
      default:
        return this.replyTo ? 'Reply' : 'New Message';
    }
  }

  render() {
    const totalAttSize = this.attachments.reduce((acc, a) => acc + a.sizeBytes, 0);

    return html`
      <div
        class="modal ${this.dragActive ? 'drag-over' : ''}"
        @click=${(e: Event) => e.stopPropagation()}
        @dragover=${(e: DragEvent) => {
          e.preventDefault();
          this.dragActive = true;
        }}
        @dragleave=${() => (this.dragActive = false)}
        @drop=${(e: DragEvent) => {
          e.preventDefault();
          this.dragActive = false;
          if (e.dataTransfer?.files?.length) {
            void this.addFiles(e.dataTransfer.files);
          }
        }}
      >
        <div class="header">
          <div class="header-left">
            <h3>${this.modalTitle()}</h3>
            <span class="autosave-pill">
              ${this.savingDraft ? 'Saving draft…' : this.statusMsg}
            </span>
          </div>
          <button class="close-btn" @click=${this.close}>×</button>
        </div>

        <form class="form" @submit=${this.handleSend}>
          <div class="field">
            <label>From</label>
            <signet-select
              compact
              .value=${this.accountId}
              .options=${this.accounts.map((a) => ({
                value: a.id,
                label: `${a.displayName} <${a.emailAddress}>`,
              }))}
              @change=${(e: CustomEvent<{ value: string }>) => {
                this.accountId = e.detail.value;
                this.scheduleAutoSave();
              }}
            ></signet-select>
          </div>

          <div class="field">
            <label>To</label>
            <input
              type="text"
              placeholder="alice@example.com, bob@example.com"
              .value=${this.to}
              @input=${(e: InputEvent) => {
                this.to = (e.target as HTMLInputElement).value;
                this.scheduleAutoSave();
              }}
            />
            ${!this.showBcc
              ? html`<button type="button" class="mini-link" @click=${() => (this.showBcc = true)}>+ Bcc</button>`
              : null}
          </div>

          <div class="field">
            <label>Cc</label>
            <input
              type="text"
              placeholder="Optional comma-separated addresses"
              .value=${this.cc}
              @input=${(e: InputEvent) => {
                this.cc = (e.target as HTMLInputElement).value;
                this.scheduleAutoSave();
              }}
            />
          </div>

          ${this.showBcc
            ? html`
                <div class="field">
                  <label>Bcc</label>
                  <input
                    type="text"
                    placeholder="Blind carbon copy"
                    .value=${this.bcc}
                    @input=${(e: InputEvent) => {
                      this.bcc = (e.target as HTMLInputElement).value;
                      this.scheduleAutoSave();
                    }}
                  />
                </div>
              `
            : null}

          <div class="field">
            <label>Subject</label>
            <input
              type="text"
              placeholder="Subject"
              .value=${this.subject}
              @input=${(e: InputEvent) => {
                this.subject = (e.target as HTMLInputElement).value;
                this.scheduleAutoSave();
              }}
            />
          </div>

          <textarea
            placeholder="Write your message… (drag & drop files here to attach)"
            .value=${this.bodyText}
            @input=${(e: InputEvent) => {
              this.bodyText = (e.target as HTMLTextAreaElement).value;
              this.scheduleAutoSave();
            }}
          ></textarea>

          ${this.attachments.length > 0
            ? html`
                <div class="attachments-bar">
                  ${this.attachments.map(
                    (att, idx) => html`
                      <span class="att-pill">
                        <span>📎 ${att.fileName} (${formatBytes(att.sizeBytes)})</span>
                        <button
                          type="button"
                          title="Remove attachment"
                          @click=${() => (this.attachments = this.attachments.filter((_, i) => i !== idx))}
                        >
                          ×
                        </button>
                      </span>
                    `
                  )}
                  <span class="autosave-pill">Total: ${formatBytes(totalAttSize)}</span>
                </div>
              `
            : null}

          ${this.error ? html`<div class="error">${this.error}</div>` : null}

          <div class="footer">
            <div class="footer-left">
              <label class="btn" style="display:inline-flex;align-items:center;gap:6px">
                <span>📎 Attach</span>
                <input
                  type="file"
                  multiple
                  style="display:none"
                  @change=${(e: Event) => {
                    const input = e.target as HTMLInputElement;
                    if (input.files?.length) {
                      void this.addFiles(input.files);
                      input.value = '';
                    }
                  }}
                />
              </label>
              <button type="button" class="btn" @click=${() => void this.saveDraftInternal(false)}>
                Save Draft
              </button>
              ${this.draftId
                ? html`<button type="button" class="btn" @click=${this.handleDiscardDraft}>Discard</button>`
                : null}
            </div>
            <div class="footer-right">
              <button type="button" class="btn" @click=${this.close}>Close</button>
              <button type="submit" class="btn primary" ?disabled=${this.sending}>
                ${this.sending ? 'Sending…' : 'Send Email'}
              </button>
            </div>
          </div>
        </form>
      </div>
    `;
  }
}
