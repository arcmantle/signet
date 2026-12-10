import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'accounts-gmail',
  title: 'Gmail Sync & App Passwords',
  category: 'Accounts',
  summary: 'Connect Gmail read-only via IMAP IDLE + SMTP without Google Cloud OAuth token expiry.',
  sections: [
    {
      heading: 'Creating a Google App Password',
      body: 'When 2-Step Verification is enabled on your Google Account, generate a dedicated 16-character App Password so Signet never sees your real Google password:',
      bullets: [
        'Enable 2-Step Verification in your Google Account Security settings.',
        'Open https://myaccount.google.com/apppasswords directly.',
        'Name it "Signet" and click Create.',
        'Copy the 16-character code into Signet (spaces are stripped automatically) and click Test Connection.',
      ],
    },
    {
      heading: 'Initial Sync Window & Full Backfill',
      body: 'On first connect, Signet syncs only the recent lookback window you choose (e.g. 10 or 90 days) so your inbox lights up fast without blowing AI token budgets. Click "Backfill Full History" anytime to politely archive older mail in batches.',
    },
    {
      heading: 'Read-Only Guarantee',
      body: 'Signet opens [Gmail]/All Mail in ReadOnly IMAP mode (capturing Inbox, Sent, and Archived mail plus native Gmail thread IDs) and listens in real time via IMAP IDLE. Your Gmail read/unread state is never altered.',
    },
  ],
  related: ['accounts-custom-domain', 'inbox'],
};
