import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'settings',
  title: 'General Settings & Remote Image Policies',
  category: 'Core',
  summary: 'Configure how Signet loads remote images, displays messages, and behaves across all your devices.',
  sections: [
    {
      heading: 'Remote Image Policies',
      body: 'Marketing senders often embed invisible 1×1 tracking pixels to detect when you open an email. Signet gives you three policies:',
      bullets: [
        'Block by default (Safest) — Remote images are replaced until you click "Load remote images" on a message.',
        'Load if sender seems trustworthy — Automatically loads images for your Trusted Domains list, people you have previously emailed, and high-trust AI-triaged mail (human, receipts, security >= P55), while blocking unknown senders and promos.',
        'Always load remote images — Loads all images immediately when opening any email.',
      ],
    },
    {
      heading: 'Synced Across Devices',
      body: 'Settings are persisted in PostgreSQL on your home server, so preferences apply consistently whether you open Signet on your laptop or phone over Tailscale.',
    },
  ],
  related: ['inbox', 'privacy-gate', 'themes'],
};
