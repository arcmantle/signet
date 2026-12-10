import { LitElement, css, html } from 'lit';
import { customElement, property, state } from 'lit/decorators.js';
import { shadowReset } from '../styles/shared';

export interface SelectOption {
  value: string;
  label: string;
  disabled?: boolean;
}

@customElement('signet-select')
export class SignetSelect extends LitElement {
  @property({ type: Array }) options: SelectOption[] = [];
  @property({ type: String }) value = '';
  @property({ type: String }) placeholder = 'Select…';
  @property({ type: Boolean }) disabled = false;
  @property({ type: Boolean, reflect: true }) compact = false;

  @state() private open = false;
  @state() private highlightedIndex = -1;

  private typeaheadBuffer = '';
  private typeaheadTimer: number | null = null;

  static styles = [shadowReset, css`
    :host {
      display: block;
      width: 100%;
      position: relative;
    }

    .trigger {
      width: 100%;
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      padding: 8px 10px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
      color: var(--text-primary);
      font-family: var(--font-sans);
      font-size: 13px;
      line-height: 1.35;
      text-align: left;
      cursor: pointer;
      transition: border-color 0.12s ease, box-shadow 0.12s ease, background 0.12s ease;
    }

    :host([compact]) .trigger {
      padding: 6px 9px;
      font-size: 12px;
      border-radius: var(--radius-sm);
    }

    .trigger:hover:not(:disabled) {
      border-color: rgba(255, 255, 255, 0.28);
      background: var(--bg-elevated);
    }

    .trigger:focus-visible,
    .trigger[aria-expanded='true'] {
      outline: none;
      border-color: var(--accent);
      box-shadow: 0 0 0 2px var(--accent-soft);
    }

    .trigger:disabled {
      opacity: 0.5;
      cursor: not-allowed;
    }

    .label {
      flex: 1;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .label.placeholder {
      color: var(--text-muted);
    }

    .chevron {
      width: 14px;
      height: 14px;
      flex-shrink: 0;
      color: var(--text-muted);
      transition: transform 0.14s ease;
    }

    .trigger[aria-expanded='true'] .chevron {
      transform: rotate(180deg);
      color: var(--text-primary);
    }

    /* Native Top-Layer Popover Menu */
    .menu {
      margin: 0;
      padding: 4px;
      position: fixed;
      inset: auto;
      background: var(--bg-elevated);
      border: 1px solid var(--border-strong);
      border-radius: var(--radius-md);
      box-shadow: 0 16px 40px rgba(0, 0, 0, 0.55);
      color: var(--text-primary);
      max-height: 280px;
      overflow-y: auto;
      overscroll-behavior: contain;
    }

    .menu:popover-open {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .option {
      width: 100%;
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
      padding: 7px 10px;
      border: none;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--text-primary);
      font-family: var(--font-sans);
      font-size: 13px;
      line-height: 1.35;
      text-align: left;
      cursor: pointer;
    }

    :host([compact]) .option {
      padding: 6px 8px;
      font-size: 12px;
    }

    .option:hover:not(:disabled),
    .option.highlighted:not(:disabled) {
      background: var(--bg-hover);
    }

    .option.selected {
      background: var(--accent-soft);
      color: #fff;
      font-weight: 600;
    }

    .option.selected.highlighted {
      background: color-mix(in srgb, var(--accent) 30%, transparent);
    }

    .option:disabled {
      opacity: 0.4;
      cursor: not-allowed;
    }

    .check {
      color: var(--accent-hover);
      font-size: 12px;
      flex-shrink: 0;
    }
  `];

  private get menuEl(): HTMLElement | null {
    return this.renderRoot.querySelector<HTMLElement>('.menu');
  }

  private get triggerEl(): HTMLButtonElement | null {
    return this.renderRoot.querySelector<HTMLButtonElement>('.trigger');
  }

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('resize', this.repositionIfOpen);
    window.addEventListener('scroll', this.repositionIfOpen, true);
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener('resize', this.repositionIfOpen);
    window.removeEventListener('scroll', this.repositionIfOpen, true);
  }

  private repositionIfOpen = () => {
    if (this.open) {
      this.positionMenu();
    }
  };

  private positionMenu() {
    const trigger = this.triggerEl;
    const menu = this.menuEl;
    if (!trigger || !menu) return;

    const rect = trigger.getBoundingClientRect();
    const gap = 4;
    const margin = 8;
    const maxMenuHeight = 280;

    const minWidth = Math.max(rect.width, 140);
    menu.style.minWidth = `${minWidth}px`;
    menu.style.maxWidth = `${Math.min(420, window.innerWidth - margin * 2)}px`;

    // Measure menu height after top-layer open
    const menuHeight = Math.min(menu.scrollHeight || 160, maxMenuHeight);
    const spaceBelow = window.innerHeight - rect.bottom - margin;
    const spaceAbove = rect.top - margin;

    let top: number;
    if (spaceBelow >= menuHeight || spaceBelow >= spaceAbove) {
      top = rect.bottom + gap;
      menu.style.maxHeight = `${Math.max(120, Math.min(maxMenuHeight, spaceBelow - gap))}px`;
    } else {
      const avail = Math.max(120, Math.min(maxMenuHeight, spaceAbove - gap));
      menu.style.maxHeight = `${avail}px`;
      top = Math.max(margin, rect.top - gap - Math.min(menuHeight, avail));
    }

    const menuWidth = Math.max(minWidth, menu.offsetWidth || minWidth);
    const left = Math.max(margin, Math.min(rect.left, window.innerWidth - menuWidth - margin));

    menu.style.top = `${top}px`;
    menu.style.left = `${left}px`;
  }

  private handleToggle(e: ToggleEvent) {
    this.open = e.newState === 'open';
    if (this.open) {
      const currentIdx = this.options.findIndex((o) => o.value === this.value && !o.disabled);
      this.highlightedIndex = currentIdx >= 0 ? currentIdx : this.findNextEnabled(-1, 1);
      requestAnimationFrame(() => {
        this.positionMenu();
        this.scrollHighlightedIntoView();
      });
    } else {
      this.highlightedIndex = -1;
    }
  }

  private openMenu() {
    if (this.disabled) return;
    const menu = this.menuEl;
    if (!menu) return;
    if (!this.open) {
      menu.showPopover();
    }
  }

  private closeMenu(restoreFocus = false) {
    const menu = this.menuEl;
    if (menu && this.open) {
      menu.hidePopover();
    }
    if (restoreFocus) {
      this.triggerEl?.focus();
    }
  }

  private toggleMenu() {
    if (this.disabled) return;
    if (this.open) {
      this.closeMenu(true);
    } else {
      this.openMenu();
    }
  }

  private selectOption(opt: SelectOption) {
    if (opt.disabled) return;
    const changed = opt.value !== this.value;
    this.value = opt.value;
    this.closeMenu(true);
    if (changed) {
      this.dispatchEvent(
        new CustomEvent<{ value: string }>('change', {
          detail: { value: opt.value },
          bubbles: true,
          composed: true,
        })
      );
    }
  }

  private findNextEnabled(startIdx: number, delta: 1 | -1): number {
    const len = this.options.length;
    if (len === 0) return -1;
    let idx = startIdx;
    for (let step = 0; step < len; step++) {
      idx = (idx + delta + len) % len;
      if (!this.options[idx].disabled) return idx;
    }
    return -1;
  }

  private scrollHighlightedIntoView() {
    if (this.highlightedIndex < 0) return;
    const optEl = this.renderRoot.querySelector<HTMLElement>(`.option[data-idx="${this.highlightedIndex}"]`);
    optEl?.scrollIntoView({ block: 'nearest' });
  }

  private handleKeyDown(e: KeyboardEvent) {
    if (this.disabled) return;

    if (e.key === 'Escape' && this.open) {
      e.preventDefault();
      e.stopPropagation();
      this.closeMenu(true);
      return;
    }

    if (e.key === 'ArrowDown') {
      e.preventDefault();
      e.stopPropagation();
      if (!this.open) {
        this.openMenu();
      } else {
        this.highlightedIndex = this.findNextEnabled(this.highlightedIndex, 1);
        this.scrollHighlightedIntoView();
      }
      return;
    }

    if (e.key === 'ArrowUp') {
      e.preventDefault();
      e.stopPropagation();
      if (!this.open) {
        this.openMenu();
      } else {
        this.highlightedIndex = this.findNextEnabled(
          this.highlightedIndex < 0 ? 0 : this.highlightedIndex,
          -1
        );
        this.scrollHighlightedIntoView();
      }
      return;
    }

    if (e.key === 'Home' && this.open) {
      e.preventDefault();
      this.highlightedIndex = this.findNextEnabled(-1, 1);
      this.scrollHighlightedIntoView();
      return;
    }

    if (e.key === 'End' && this.open) {
      e.preventDefault();
      this.highlightedIndex = this.findNextEnabled(0, -1);
      this.scrollHighlightedIntoView();
      return;
    }

    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      e.stopPropagation();
      if (!this.open) {
        this.openMenu();
      } else if (this.highlightedIndex >= 0 && this.highlightedIndex < this.options.length) {
        this.selectOption(this.options[this.highlightedIndex]);
      }
      return;
    }

    // Type-ahead search when menu is open or focused
    if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
      e.stopPropagation();
      this.typeaheadBuffer += e.key.toLowerCase();
      if (this.typeaheadTimer) window.clearTimeout(this.typeaheadTimer);
      this.typeaheadTimer = window.setTimeout(() => (this.typeaheadBuffer = ''), 550);

      const matchIdx = this.options.findIndex(
        (o) => !o.disabled && o.label.toLowerCase().startsWith(this.typeaheadBuffer)
      );
      if (matchIdx >= 0) {
        if (this.open) {
          this.highlightedIndex = matchIdx;
          this.scrollHighlightedIntoView();
        } else {
          this.selectOption(this.options[matchIdx]);
        }
      }
    }
  }

  render() {
    const selected = this.options.find((o) => o.value === this.value);

    return html`
      <button
        type="button"
        class="trigger"
        role="combobox"
        aria-haspopup="listbox"
        aria-expanded=${String(this.open)}
        ?disabled=${this.disabled}
        @click=${this.toggleMenu}
        @keydown=${this.handleKeyDown}
      >
        <span class="label ${selected ? '' : 'placeholder'}">
          ${selected ? selected.label : this.placeholder}
        </span>
        <svg class="chevron" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8">
          <path d="M4 6l4 4 4-4" stroke-linecap="round" stroke-linejoin="round" />
        </svg>
      </button>

      <div
        class="menu"
        popover="auto"
        role="listbox"
        @toggle=${this.handleToggle}
        @keydown=${this.handleKeyDown}
      >
        ${this.options.map(
          (opt, idx) => html`
            <button
              type="button"
              class="option ${opt.value === this.value ? 'selected' : ''} ${idx === this.highlightedIndex ? 'highlighted' : ''}"
              role="option"
              aria-selected=${String(opt.value === this.value)}
              data-idx=${idx}
              ?disabled=${Boolean(opt.disabled)}
              @mouseenter=${() => (this.highlightedIndex = idx)}
              @click=${() => this.selectOption(opt)}
            >
              <span>${opt.label}</span>
              ${opt.value === this.value ? html`<span class="check">✓</span>` : null}
            </button>
          `
        )}
      </div>
    `;
  }
}
