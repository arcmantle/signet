import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'rules-studio',
  title: 'Rules Studio & Dry-Run Replay',
  category: 'Automation',
  summary: 'Combine instant deterministic filters with plain-English AI conditions, preview matches safely, and automate organization.',
  sections: [
    {
      heading: 'Two-Stage Evaluation',
      body: 'Fast filters (sender, subject, regex, mailing list header, attachments, AI category, priority) run first for free. If you add an optional Plain-English AI Condition, the LLM only runs on emails that pass the fast filters.',
    },
    {
      heading: 'Dry-Run Replay Before Enabling',
      body: 'Click "Dry-Run Test" to simulate any draft or saved rule against your last 10–100 emails with zero side effects—no tags changed, no emails archived, and no webhooks fired. Inspect the exact match reasoning before enabling or clicking "Apply Live".',
    },
    {
      heading: 'Safety Boundaries & Webhooks',
      body: 'Rules can tag, archive, mark read, star, override priority/category, extract structured records, soft-delete to Trash, or POST JSON to external webhooks (like ntfy, Pushover, Discord, or n8n). Rules can never auto-send emails or hard-delete .eml files.',
    },
  ],
  related: ['insights-digests', 'privacy-gate'],
};
