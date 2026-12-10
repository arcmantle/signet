import type { HelpTopic } from './types';

export const help: HelpTopic = {
  id: 'accounts-custom-domain',
  title: 'Custom Domain (Cloudflare & Resend)',
  category: 'Accounts',
  summary: 'Receive mail directly on your own domain via webhook and send using Resend API or custom SMTP.',
  sections: [
    {
      heading: 'How Inbound Delivery Works',
      body: 'Each custom domain account generates a dedicated inbound webhook URL and a 32-byte secret header (X-Signet-Webhook-Secret). Point a Cloudflare Email Routing Worker (or Postmark/Mailgun/custom script) at that URL.',
      bullets: [
        'Supports raw RFC 5322 .eml bodies (Content-Type: message/rfc822) for lossless archival.',
        'Also accepts JSON payloads ({ rawEml } or { from, to, subject, text, html }).',
        'Every incoming message is saved to /data/eml and enters the same AI triage, rules, and indexing pipeline as Gmail.',
      ],
    },
    {
      heading: 'Outbound Sending',
      body: 'Choose Resend API (simplest once SPF/DKIM/DMARC DNS records are verified) or Custom SMTP (AWS SES, Postmark, Fastmail, Migadu). Signet automatically sets In-Reply-To and References headers so replies thread cleanly for recipients.',
    },
  ],
  related: ['accounts-gmail', 'inbox'],
};
