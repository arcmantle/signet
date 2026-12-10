import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'ask-email',
  title: 'Ask My Email (RAG Chat) & Hybrid Search',
  category: 'AI & Search',
  summary: 'Chat across your entire email archive and PDF/DOCX attachments with clickable source citations.',
  sections: [
    {
      heading: 'Grounded Answers with Citations',
      body: 'Ask natural questions like "What was the invoice total from last month?" or "Which emails need a reply?". Signet retrieves the most relevant email and attachment chunks via Hybrid Search and cites sources inline like [1]. Click any citation card to jump straight to that thread.',
    },
    {
      heading: 'Works With or Without Embeddings',
      body: 'If you have an Embedding model configured under AI & Models, retrieval uses Hybrid RRF (Keyword FTS + pgvector semantics). Even without an embedding model, Signet seamlessly searches email bodies and extracted PDF/DOCX attachments via PostgreSQL full-text search.',
    },
  ],
  related: ['search-and-indexing', 'privacy-gate'],
};
