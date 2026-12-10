import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'inbox',
  title: 'Smart Inbox, Shortcuts & Privacy',
  category: 'Core',
  summary: 'How Signet owns your local email state, blocks tracking pixels, and accelerates triage with keyboard shortcuts.',
  sections: [
    {
      heading: 'Signet is the Source of Truth',
      body: 'Signet syncs from Gmail read-only (BODY.PEEK). Archiving, starring, tagging, reading, or trashing in Signet never modifies Gmail—and every message is preserved verbatim as a raw .eml file on disk.',
    },
    {
      heading: 'Tracking Pixel & HTML Sandboxing',
      body: 'HTML emails render inside a sandboxed iframe with scripts stripped and remote images blocked by default so senders cannot track when you open a message. Click "Load remote images" on any email when you want to view pictures.',
    },
    {
      heading: 'Keyboard Shortcuts',
      body: 'Single-key shortcuts work whenever you are not typing inside an input or using Ctrl/Cmd/Alt browser shortcuts:',
      bullets: [
        'j / k — Move to next / previous conversation',
        'e — Archive or move back to Inbox',
        's — Toggle Star',
        'r — Reply to the latest message',
        'c — Compose a new email',
        '/ — Focus inbox search',
        'a — Toggle the Ask My Email / Hybrid Search drawer',
        '? — Open this Help Drawer',
        'Esc — Close open drawers or modals',
      ],
    },
  ],
  related: ['ask-email', 'rules-studio', 'accounts-gmail'],
};
