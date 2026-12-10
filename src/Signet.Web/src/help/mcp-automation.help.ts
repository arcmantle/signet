import type { HelpTopic } from './types';

export const mcpAutomationHelp: HelpTopic = {
  id: 'mcp-automation',
  title: 'MCP Server, API Tokens & Scheduled Digests',
  category: 'Automation',
  summary: 'Connect external AI agents via Model Context Protocol (MCP) and push automated daily/weekly email digests to Discord, ntfy, or webhooks.',
  sections: [
    {
      heading: 'Built-in MCP Server (/mcp)',
      body: 'Signet exposes a JSON-RPC 2.0 Streamable HTTP MCP server at /mcp authenticated with personal Bearer tokens (sig_...). External AI agents can call search_emails, list_threads, get_thread, ask_emails, list_extracted_records, and create_draft.',
    },
    {
      heading: 'Human-Only Safety Guardrail',
      body: 'API tokens and MCP tools are strictly read/search/draft-only. They can never send emails, modify accounts, or manage tokens—drafts created via MCP appear in your Drafts view for your explicit human review.',
    },
    {
      heading: 'Scheduled Digests & Webhook Push',
      body: 'In Insights & Digests, create recurring Daily or Weekly schedules that automatically synthesize briefings and push them to Discord webhooks, ntfy topics, or any custom JSON webhook.',
      bullets: [
        'Revoke any personal token instantly from Settings → API Tokens & MCP Server.',
        'Use ntfy.sh or a self-hosted ntfy topic to get clean morning email briefings right on your phone.',
      ],
    },
  ],
  related: ['insights-digests', 'settings', 'ask-email'],
};
