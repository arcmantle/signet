import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'search-and-indexing',
  title: 'Attachment Extraction & pgvector Indexing',
  category: 'AI & Search',
  summary: 'Extract plain text from PDF, DOCX, TXT, and CSV attachments and index chunks for Hybrid Search.',
  sections: [
    {
      heading: 'Supported Attachment Formats',
      body: 'Signet reads attachments straight out of your immutable .eml archive (up to 10 MB per file) without duplicating binaries on disk:',
      bullets: [
        'PDF documents (via PdfPig)',
        'Word documents (.docx via OpenXML)',
        'Plain text, CSV, Markdown, JSON, XML, YAML, and logs',
      ],
    },
    {
      heading: 'How Hybrid RRF Search Works',
      body: 'Every email body and extracted attachment is split into overlapping contextual chunks and indexed in PostgreSQL. When you search, Signet fuses PostgreSQL full-text search with pgvector cosine similarity using Reciprocal Rank Fusion (RRF). Switching embedding models later is safe because vectors are tracked per (model, dimension).',
    },
  ],
  related: ['ask-email', 'ai-models'],
};
