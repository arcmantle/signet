import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'privacy-gate',
  title: 'Privacy Gate & Sensitive Mail Routing',
  category: 'AI & Search',
  summary: 'Prevent banking, 2FA, medical, or tax emails from ever leaving your home server for a cloud LLM.',
  sections: [
    {
      heading: 'Pre-LLM Deterministic Inspection',
      body: 'Before any email is sent to an AI model (for triage, rules, embeddings, chat, or digests), Signet checks the sender domain and subject/snippet against your Sensitive Domains and Sensitive Keywords lists.',
    },
    {
      heading: 'Routing Policies',
      body: 'Choose how strictly Signet enforces privacy for matched emails:',
      bullets: [
        'Route local; skip cloud if no local model (Strictest) — Uses your configured Local/Sensitive model. If none exists, skips cloud APIs entirely and falls back to local heuristics / FTS.',
        'Prefer local; fallback to default — Routes locally when available, otherwise falls back to your default model.',
        'Allow cloud for all mail — Disables local-only restriction.',
      ],
    },
  ],
  related: ['ai-models', 'search-and-indexing'],
};
