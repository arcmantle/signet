import { LitElement, css, html } from 'lit';
import { customElement, property } from 'lit/decorators.js';
import type * as MonacoNs from 'monaco-editor';

/**
 * Shadow-DOM Lit wrapper for Monaco Editor (0.58+).
 * Monaco 0.58 natively handles Shadow DOM focus/selection/colors, while Vite injects
 * Monaco's static CSS bundle into document.head — so we mirror Monaco's stylesheet
 * links/styles into this component's Shadow Root before creating the editor instance.
 */
@customElement('signet-monaco-editor')
export class SignetMonacoEditor extends LitElement {
  @property({ type: String }) value = '';
  @property({ type: String }) language = 'typescript';
  @property({ type: String }) themeMode: 'dark' | 'light' = 'dark';
  @property({ type: Boolean }) readOnly = false;

  private monaco: typeof MonacoNs | null = null;
  private editor: MonacoNs.editor.IStandaloneCodeEditor | null = null;
  private resizeObserver: ResizeObserver | null = null;
  private headObserver: MutationObserver | null = null;
  private suppressChange = false;
  private mirroredKeys = new Set<string>();

  static styles = css`
    :host {
      display: block;
      width: 100%;
      height: 100%;
      min-height: 380px;
      min-width: 0;
      position: relative;
    }
    .monaco-host {
      position: relative;
      width: 100%;
      height: 100%;
      min-height: 380px;
      border-radius: var(--radius-md, 10px);
      overflow: hidden;
      border: 1px solid var(--border-strong);
      background: var(--bg-canvas);
    }
  `;

  private async mirrorMonacoStyles(): Promise<void> {
    const root = this.shadowRoot;
    if (!root) return;

    const loadPromises: Promise<void>[] = [];

    const syncNode = (node: Element) => {
      if (node.tagName === 'LINK') {
        const link = node as HTMLLinkElement;
        if (link.rel === 'stylesheet' && link.href && link.href.includes('monaco')) {
          const key = `link:${link.href}`;
          if (this.mirroredKeys.has(key)) return;
          this.mirroredKeys.add(key);

          const clone = document.createElement('link');
          clone.rel = 'stylesheet';
          clone.href = link.href;
          const p = new Promise<void>((resolve) => {
            clone.addEventListener('load', () => resolve(), { once: true });
            clone.addEventListener('error', () => resolve(), { once: true });
            window.setTimeout(resolve, 1500);
          });
          root.prepend(clone);
          loadPromises.push(p);
        }
      } else if (node.tagName === 'STYLE') {
        const style = node as HTMLStyleElement;
        const devId = style.getAttribute('data-vite-dev-id') ?? '';
        const text = style.textContent ?? '';
        if (devId.includes('monaco') || text.includes('.monaco-editor')) {
          const key = `style:${devId || text.slice(0, 80)}`;
          if (this.mirroredKeys.has(key)) return;
          this.mirroredKeys.add(key);

          const clone = document.createElement('style');
          clone.textContent = text;
          root.prepend(clone);
        }
      }
    };

    for (const child of Array.from(document.head.children)) {
      syncNode(child);
    }

    if (!this.headObserver) {
      this.headObserver = new MutationObserver((mutations) => {
        for (const m of mutations) {
          for (const added of Array.from(m.addedNodes)) {
            if (added instanceof Element) syncNode(added);
          }
        }
      });
      this.headObserver.observe(document.head, { childList: true });
    }

    if (loadPromises.length > 0) {
      await Promise.all(loadPromises);
    }
  }

  async firstUpdated() {
    const container = this.renderRoot.querySelector<HTMLElement>('.monaco-host');
    if (!container) return;

    const { loadMonaco } = await import('../theme/monaco-loader');
    const monaco = loadMonaco();
    this.monaco = monaco;

    await this.mirrorMonacoStyles();

    this.editor = monaco.editor.create(container, {
      value: this.value,
      language: this.language,
      theme: this.themeMode === 'light' ? 'vs' : 'vs-dark',
      readOnly: this.readOnly,
      automaticLayout: false,
      minimap: { enabled: false },
      fontSize: 13,
      tabSize: 2,
      scrollBeyondLastLine: false,
      padding: { top: 12, bottom: 12 },
      wordWrap: 'on',
      smoothScrolling: true,
    });

    this.editor.onDidChangeModelContent(() => {
      if (this.suppressChange || !this.editor) return;
      const next = this.editor.getValue();
      this.value = next;
      this.dispatchEvent(
        new CustomEvent<{ value: string }>('value-change', {
          detail: { value: next },
          bubbles: true,
          composed: true,
        })
      );
    });

    this.resizeObserver = new ResizeObserver(() => {
      this.editor?.layout();
    });
    this.resizeObserver.observe(container);
    requestAnimationFrame(() => this.editor?.layout());
  }

  protected updated(changed: Map<string, unknown>) {
    if (this.editor && changed.has('value')) {
      const current = this.editor.getValue();
      if (current !== this.value) {
        this.suppressChange = true;
        this.editor.setValue(this.value ?? '');
        this.suppressChange = false;
      }
    }
    if (this.monaco && changed.has('themeMode')) {
      this.monaco.editor.setTheme(this.themeMode === 'light' ? 'vs' : 'vs-dark');
    }
    if (this.editor && changed.has('readOnly')) {
      this.editor.updateOptions({ readOnly: this.readOnly });
    }
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    this.resizeObserver?.disconnect();
    this.headObserver?.disconnect();
    this.headObserver = null;
    this.editor?.dispose();
    this.editor = null;
  }

  render() {
    return html`<div class="monaco-host"></div>`;
  }
}
