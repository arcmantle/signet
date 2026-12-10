import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'insights-digests',
  title: 'Structured Tables, Digests & AI Drafts',
  category: 'Automation',
  summary: 'Turn unstructured emails into queryable receipts/tasks tables, daily briefings, and human-reviewed reply drafts.',
  sections: [
    {
      heading: 'Structured Data Tables',
      body: 'Extract receipts/invoices (vendor, amount, currency), action items/tasks, events, shipment tracking, and subscriptions into PostgreSQL. Trigger extraction in batch from Insights, or add "Extract Structured Records" as an automatic action inside any Rule.',
    },
    {
      heading: 'Automated Digests',
      body: 'Synthesize a Daily Briefing (24h), Newsletter Digest (72h), or Unread Rollup in one click. Digests honor your Privacy Gate and remain saved in Postgres so you can read past summaries anytime.',
    },
    {
      heading: 'Human-Only AI Draft Replies',
      body: 'Click "AI Draft" on any conversation to generate a context-aware reply (with optional guidance). Signet always saves the result as a local Draft and opens it in the Composer—nothing is ever sent without your click.',
    },
  ],
  related: ['rules-studio', 'ask-email'],
};
