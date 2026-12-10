import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'ai-models',
  title: 'AI Model Profiles (Chat & Embeddings)',
  category: 'AI & Search',
  summary: 'Configure local Ollama models alongside cloud APIs (Gemini, OpenAI, Anthropic) for triage, rules, chat, and pgvector search.',
  sections: [
    {
      heading: 'Chat vs. Embedding Profiles',
      body: 'Signet separates model profiles by purpose so you can mix-and-match fast/cheap models with private local models:',
      bullets: [
        'Chat / Triage / Rules — Powers smart triage, plain-English rule conditions, AI-drafted replies, digests, and Ask My Email.',
        'Embeddings (pgvector) — Generates semantic vectors for Hybrid Search (e.g. Ollama nomic-embed-text, Gemini gemini-embedding-001, OpenAI text-embedding-3-small).',
      ],
    },
    {
      heading: 'Connecting Local Ollama from Docker',
      body: 'If Ollama runs on your host machine alongside Docker, use http://host.docker.internal:11434/v1 (or your LAN/Tailscale IP) as the Base URL and leave the API Key blank. Mark the profile as "Local / Private" so the Privacy Gate can route sensitive mail to it.',
    },
  ],
  related: ['privacy-gate', 'search-and-indexing'],
};
