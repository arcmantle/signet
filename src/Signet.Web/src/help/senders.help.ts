import type { HelpTopic } from './types';

export const sendersHelp: HelpTopic = {
  id: 'senders',
  title: 'Senders & Newsletters Intelligence',
  category: 'Core',
  summary: 'Audit who sends you the most mail, which senders consume the most archive storage, and unsubscribe in one click.',
  sections: [
    {
      heading: 'Volume & Storage Insights',
      body: 'Signet aggregates all inbound messages in PostgreSQL so you can instantly sort senders by email count, total .eml storage footprint, unread backlog, or recency.',
    },
    {
      heading: 'RFC 8058 One-Click Unsubscribe',
      body: 'Senders advertising both List-Unsubscribe and List-Unsubscribe-Post headers support automatic HTTPS one-click unsubscribe directly from Signet. Senders without RFC 8058 open their unsubscribe link safely in a new tab or prefill an unsubscribe email.',
    },
    {
      heading: 'Bulk Cleanup & Image Trust',
      body: 'Use Archive All or Mark Read to clear noisy senders in one click, or Trust Images to automatically load remote images from domains you recognize.',
      bullets: [
        'Toggle "Newsletters only" to focus exclusively on mailing lists with List-Unsubscribe headers.',
        'Click "View Mail" on any sender to jump straight to a filtered thread list of every email they have ever sent you.',
      ],
    },
  ],
  related: ['settings', 'rules-studio', 'inbox'],
};
