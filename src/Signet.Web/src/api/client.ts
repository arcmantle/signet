import type {
  AccountItem,
  AiDraftReplyResult,
  AiProviderProfile,
  AiSettings,
  ApiTokenItem,
  ArchiveStats,
  AskEmailResponse,
  AuthStatus,
  BackgroundAssetItem,
  BulkThreadActionPayload,
  CanvasScriptItem,
  CreateCustomDomainPayload,
  CreateGmailAccountPayload,
  CustomDomainWebhookInfo,
  DigestScheduleItem,
  DraftItem,
  EmailDigestItem,
  ExtractedRecordItem,
  HybridSearchResponse,
  IndexStats,
  RuleAction,
  RuleConditions,
  RuleItem,
  RuleReplayResponse,
  RuleRunLog,
  SavedViewItem,
  SenderListResponse,
  SendMessagePayload,
  SignetLiveEvent,
  TagItem,
  ThemeItem,
  ThreadDetail,
  ThreadListResponse,
  UnsubscribeResult,
  UpsertThemePayload,
  UserSettings,
} from './types';

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, {
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
      ...(init?.headers ?? {}),
    },
    ...init,
  });

  if (res.status === 204) {
    return undefined as T;
  }

  const text = await res.text();
  const data = text ? JSON.parse(text) : undefined;

  if (!res.ok) {
    const msg = (data && (data.error || data.message)) || `Request failed (${res.status})`;
    throw new Error(msg);
  }

  return data as T;
}

export const api = {
  authStatus: () => request<AuthStatus>('/api/auth/status'),
  login: (passphrase: string) =>
    request<AuthStatus>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ passphrase }),
    }),
  changePassphrase: (currentPassphrase: string, newPassphrase: string) =>
    request<{ changed: boolean; hasCustomPassphrase: boolean }>('/api/auth/passphrase', {
      method: 'POST',
      body: JSON.stringify({ currentPassphrase, newPassphrase }),
    }),
  logout: () => request<AuthStatus>('/api/auth/logout', { method: 'POST' }),

  getAccounts: () => request<AccountItem[]>('/api/accounts'),
  testGmailAccount: (payload: CreateGmailAccountPayload) =>
    request<{ success: boolean; message: string; totalMessages?: number }>('/api/accounts/test', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  createGmailAccount: (payload: CreateGmailAccountPayload) =>
    request<AccountItem>('/api/accounts', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  triggerSync: (accountId: string) =>
    request<{ triggered: boolean }>(`/api/accounts/${accountId}/sync`, { method: 'POST' }),
  setBackfill: (accountId: string, enabled: boolean) =>
    request<{ id: string; backfillRequested: boolean; fullBackfillCompleted: boolean }>(
      `/api/accounts/${accountId}/backfill`,
      { method: 'POST', body: JSON.stringify({ enabled }) }
    ),
  deleteAccount: (accountId: string) =>
    request<void>(`/api/accounts/${accountId}`, { method: 'DELETE' }),

  getViews: () => request<SavedViewItem[]>('/api/views'),
  createView: (name: string, filterJson: string, icon = 'filter') =>
    request<SavedViewItem>('/api/views', {
      method: 'POST',
      body: JSON.stringify({ name, icon, filterJson }),
    }),
  deleteView: (viewId: string) => request<void>(`/api/views/${viewId}`, { method: 'DELETE' }),
  getTags: () => request<TagItem[]>('/api/tags'),
  createTag: (name: string, color: string) =>
    request<TagItem>('/api/tags', { method: 'POST', body: JSON.stringify({ name, color }) }),
  getStats: () => request<ArchiveStats>('/api/stats'),

  // Phase 2: AI Providers, Settings & Triage
  getAiProviders: () => request<AiProviderProfile[]>('/api/ai/providers'),
  testAiProvider: (payload: {
    profileId?: string;
    providerType?: string;
    purpose?: 'chat' | 'embedding';
    baseUrl?: string;
    modelId?: string;
    apiKey?: string;
  }) =>
    request<{ success: boolean; message: string; latencyMs: number; sampleReply?: string; dimensions?: number }>(
      '/api/ai/providers/test',
      { method: 'POST', body: JSON.stringify(payload) }
    ),
  createAiProvider: (payload: {
    name: string;
    providerType: string;
    purpose?: 'chat' | 'embedding';
    baseUrl?: string;
    modelId: string;
    apiKey?: string;
    isLocal?: boolean;
  }) =>
    request<AiProviderProfile>('/api/ai/providers', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  deleteAiProvider: (id: string) => request<void>(`/api/ai/providers/${id}`, { method: 'DELETE' }),
  getAiSettings: () => request<AiSettings>('/api/ai/settings'),
  updateAiSettings: (settings: AiSettings) =>
    request<{ saved: boolean }>('/api/ai/settings', {
      method: 'PUT',
      body: JSON.stringify(settings),
    }),
  triageThread: (threadId: string) =>
    request<{ threadId: string; triagedCount: number }>(`/api/ai/triage/thread/${threadId}`, {
      method: 'POST',
    }),
  batchTriage: (limit = 25, includeAlreadyTriaged = false) =>
    request<{ queued: number }>('/api/ai/triage/batch', {
      method: 'POST',
      body: JSON.stringify({ limit, includeAlreadyTriaged }),
    }),

  // Phase 2: Rules Studio & Dry-Run Replay
  getRules: () => request<RuleItem[]>('/api/rules'),
  createRule: (payload: {
    name: string;
    description: string;
    isEnabled: boolean;
    priorityOrder: number;
    stopOnMatch: boolean;
    conditions: RuleConditions;
    llmPrompt: string | null;
    modelProfile: string | null;
    actions: RuleAction[];
  }) => request<{ id: string; name: string }>('/api/rules', { method: 'POST', body: JSON.stringify(payload) }),
  updateRule: (
    id: string,
    payload: {
      name: string;
      description: string;
      isEnabled: boolean;
      priorityOrder: number;
      stopOnMatch: boolean;
      conditions: RuleConditions;
      llmPrompt: string | null;
      modelProfile: string | null;
      actions: RuleAction[];
    }
  ) => request<{ id: string; updated: boolean }>(`/api/rules/${id}`, { method: 'PUT', body: JSON.stringify(payload) }),
  toggleRule: (id: string, isEnabled: boolean) =>
    request<{ id: string; isEnabled: boolean }>(`/api/rules/${id}/toggle`, {
      method: 'PATCH',
      body: JSON.stringify({ isEnabled }),
    }),
  deleteRule: (id: string) => request<void>(`/api/rules/${id}`, { method: 'DELETE' }),
  dryRunRule: (payload: {
    name?: string;
    conditions: RuleConditions;
    llmPrompt?: string | null;
    modelProfile?: string | null;
    actions: RuleAction[];
    limit?: number;
  }) => request<RuleReplayResponse>('/api/rules/dry-run', { method: 'POST', body: JSON.stringify(payload) }),
  replayRule: (id: string, limit = 20, dryRun = true) =>
    request<RuleReplayResponse>(`/api/rules/${id}/replay`, {
      method: 'POST',
      body: JSON.stringify({ limit, dryRun }),
    }),
  getRuleRuns: (ruleId?: string, limit = 40) => {
    const qs = new URLSearchParams({ limit: String(limit) });
    if (ruleId) qs.set('ruleId', ruleId);
    return request<RuleRunLog[]>(`/api/rules/runs?${qs.toString()}`);
  },

  // Phase 3: Attachment Indexing, Hybrid Search & RAG Email Chat
  hybridSearch: (q: string, mode: 'hybrid' | 'fts' | 'semantic' = 'hybrid', accountId?: string, limit = 20) => {
    const qs = new URLSearchParams({ q, mode, limit: String(limit) });
    if (accountId) qs.set('accountId', accountId);
    return request<HybridSearchResponse>(`/api/search?${qs.toString()}`);
  },
  askEmail: (payload: {
    question: string;
    history?: Array<{ role: string; content: string }>;
    accountId?: string;
    topK?: number;
  }) => request<AskEmailResponse>('/api/chat/ask', { method: 'POST', body: JSON.stringify(payload) }),
  getIndexStats: () => request<IndexStats>('/api/index/stats'),
  batchIndex: (limit = 100, reindexExisting = false) =>
    request<{ queued: number }>('/api/index/batch', {
      method: 'POST',
      body: JSON.stringify({ limit, reindexExisting }),
    }),
  indexThread: (threadId: string) =>
    request<{ extractedAttachments: number; chunksStored: number; vectorsStored: number }>(
      `/api/index/thread/${threadId}`,
      { method: 'POST' }
    ),

  // Phase 4: Custom Domain, AI Draft Replies, Structured Extraction & Digests
  testCustomDomain: (payload: CreateCustomDomainPayload) =>
    request<{ success: boolean; message: string }>('/api/accounts/custom-domain/test', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  createCustomDomain: (payload: CreateCustomDomainPayload) =>
    request<CustomDomainWebhookInfo & { connectionMessage: string }>('/api/accounts/custom-domain', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  getWebhookInfo: (accountId: string) =>
    request<CustomDomainWebhookInfo>(`/api/accounts/${accountId}/webhook-info`),

  draftAiReply: (messageId: string, guidance?: string) =>
    request<AiDraftReplyResult>(`/api/ai/draft-reply/${messageId}`, {
      method: 'POST',
      body: JSON.stringify({ guidance: guidance || null }),
    }),

  getExtractedRecords: (type = 'all', status = 'all') => {
    const qs = new URLSearchParams({ type, status });
    return request<ExtractedRecordItem[]>(`/api/insights/records?${qs.toString()}`);
  },
  updateRecordStatus: (id: string, status: 'open' | 'done' | 'archived') =>
    request<{ id: string; status: string }>(`/api/insights/records/${id}`, {
      method: 'PATCH',
      body: JSON.stringify({ status }),
    }),
  deleteExtractedRecord: (id: string) =>
    request<void>(`/api/insights/records/${id}`, { method: 'DELETE' }),
  extractBatch: (limit = 25) =>
    request<{ queued: number }>('/api/insights/extract/batch', {
      method: 'POST',
      body: JSON.stringify({ limit }),
    }),

  getDigests: () => request<EmailDigestItem[]>('/api/digests'),
  generateDigest: (digestType: 'daily_briefing' | 'newsletters' | 'unread_rollup', windowHours = 24) =>
    request<EmailDigestItem>('/api/digests/generate', {
      method: 'POST',
      body: JSON.stringify({ digestType, windowHours }),
    }),
  deleteDigest: (id: string) => request<void>(`/api/digests/${id}`, { method: 'DELETE' }),

  // Themes, Background Assets & TypeScript Canvas Scripts
  getActiveTheme: () => request<ThemeItem>('/api/themes/active'),
  getThemes: () => request<ThemeItem[]>('/api/themes'),
  createTheme: (payload: UpsertThemePayload) =>
    request<ThemeItem>('/api/themes', { method: 'POST', body: JSON.stringify(payload) }),
  updateTheme: (id: string, payload: UpsertThemePayload) =>
    request<ThemeItem>(`/api/themes/${id}`, { method: 'PUT', body: JSON.stringify(payload) }),
  activateTheme: (id: string) =>
    request<ThemeItem>(`/api/themes/${id}/activate`, { method: 'POST' }),
  deleteTheme: (id: string) => request<void>(`/api/themes/${id}`, { method: 'DELETE' }),

  getBackgrounds: () => request<BackgroundAssetItem[]>('/api/themes/backgrounds'),
  uploadBackground: async (file: File): Promise<BackgroundAssetItem> => {
    const fd = new FormData();
    fd.append('file', file);
    const res = await fetch('/api/themes/backgrounds', {
      method: 'POST',
      credentials: 'include',
      body: fd,
    });
    const text = await res.text();
    const data = text ? JSON.parse(text) : undefined;
    if (!res.ok) {
      throw new Error((data && (data.error || data.message)) || `Upload failed (${res.status})`);
    }
    return data as BackgroundAssetItem;
  },
  deleteBackground: (id: string) => request<void>(`/api/themes/backgrounds/${id}`, { method: 'DELETE' }),

  getCanvasScripts: () => request<CanvasScriptItem[]>('/api/themes/scripts'),
  createCanvasScript: (payload: { name: string; description?: string; sourceTs: string }) =>
    request<CanvasScriptItem>('/api/themes/scripts', { method: 'POST', body: JSON.stringify(payload) }),
  uploadCanvasScriptFile: async (file: File, name?: string): Promise<CanvasScriptItem> => {
    const fd = new FormData();
    fd.append('file', file);
    if (name) fd.append('name', name);
    const res = await fetch('/api/themes/scripts', {
      method: 'POST',
      credentials: 'include',
      body: fd,
    });
    const text = await res.text();
    const data = text ? JSON.parse(text) : undefined;
    if (!res.ok) {
      throw new Error((data && (data.error || data.message)) || `Script upload failed (${res.status})`);
    }
    return data as CanvasScriptItem;
  },
  updateCanvasScript: (id: string, payload: { name: string; description?: string; sourceTs: string }) =>
    request<CanvasScriptItem>(`/api/themes/scripts/${id}`, { method: 'PUT', body: JSON.stringify(payload) }),
  deleteCanvasScript: (id: string) => request<void>(`/api/themes/scripts/${id}`, { method: 'DELETE' }),

  // General User Settings
  getUserSettings: () => request<UserSettings>('/api/settings'),
  updateUserSettings: (settings: UserSettings) =>
    request<UserSettings>('/api/settings', { method: 'PUT', body: JSON.stringify(settings) }),
  trustImageDomain: (domain: string) =>
    request<UserSettings>('/api/settings/trust-domain', { method: 'POST', body: JSON.stringify({ domain }) }),

  getThreads: (params: {
    view?: string;
    tag?: string;
    accountId?: string;
    q?: string;
    sender?: string;
    limit?: number;
    offset?: number;
  }) => {
    const qs = new URLSearchParams();
    if (params.view) qs.set('view', params.view);
    if (params.tag) qs.set('tag', params.tag);
    if (params.accountId) qs.set('accountId', params.accountId);
    if (params.q) qs.set('q', params.q);
    if (params.sender) qs.set('sender', params.sender);
    if (params.limit) qs.set('limit', String(params.limit));
    if (params.offset) qs.set('offset', String(params.offset));
    return request<ThreadListResponse>(`/api/threads?${qs.toString()}`);
  },

  getThread: (threadId: string) => request<ThreadDetail>(`/api/threads/${threadId}`),

  snoozeThread: (threadId: string, until: string | null) =>
    request<{ id: string; snoozedUntil: string | null }>(`/api/threads/${threadId}/snooze`, {
      method: 'POST',
      body: JSON.stringify({ until }),
    }),

  bulkThreadAction: (payload: BulkThreadActionPayload) =>
    request<{ updatedCount: number }>('/api/threads/bulk', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  updateThreadState: (
    threadId: string,
    state: { isRead?: boolean; isArchived?: boolean; isStarred?: boolean; isTrashed?: boolean }
  ) =>
    request<{ updated: boolean }>(`/api/threads/${threadId}/state`, {
      method: 'PATCH',
      body: JSON.stringify(state),
    }),

  addThreadTag: (threadId: string, tagId: string) =>
    request<{ tagged: boolean }>(`/api/threads/${threadId}/tags/${tagId}`, { method: 'POST' }),

  removeThreadTag: (threadId: string, tagId: string) =>
    request<void>(`/api/threads/${threadId}/tags/${tagId}`, { method: 'DELETE' }),

  sendMessage: (payload: SendMessagePayload) =>
    request<{ id: string; threadId: string; sentAt: string }>('/api/messages/send', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  getDrafts: () => request<DraftItem[]>('/api/drafts'),

  saveDraft: (payload: {
    id?: string;
    accountId: string;
    replyToMessageId?: string;
    to: string[];
    cc?: string[];
    bcc?: string[];
    subject: string;
    bodyText: string;
  }) =>
    request<{ id: string; updatedAt: string }>('/api/drafts', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  deleteDraft: (id: string) => request<void>(`/api/drafts/${id}`, { method: 'DELETE' }),

  // Phase 5: Scheduled Digests, API Tokens / MCP & Senders Intelligence
  getDigestSchedules: () => request<DigestScheduleItem[]>('/api/digests/schedules'),
  createDigestSchedule: (payload: {
    name: string;
    digestType: string;
    windowHours: number;
    intervalHours: number;
    webhookUrl: string;
    webhookFormat: string;
    enabled: boolean;
  }) =>
    request<DigestScheduleItem>('/api/digests/schedules', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  updateDigestSchedule: (
    id: string,
    payload: {
      name: string;
      digestType: string;
      windowHours: number;
      intervalHours: number;
      webhookUrl: string;
      webhookFormat: string;
      enabled: boolean;
    }
  ) =>
    request<DigestScheduleItem>(`/api/digests/schedules/${id}`, {
      method: 'PUT',
      body: JSON.stringify(payload),
    }),
  deleteDigestSchedule: (id: string) => request<void>(`/api/digests/schedules/${id}`, { method: 'DELETE' }),
  runDigestSchedule: (id: string) =>
    request<{ id: string; title: string; messageCount: number; pushStatus: string }>(
      `/api/digests/schedules/${id}/run`,
      { method: 'POST' }
    ),

  getApiTokens: () => request<ApiTokenItem[]>('/api/tokens'),
  createApiToken: (name: string) =>
    request<ApiTokenItem & { token: string }>('/api/tokens', {
      method: 'POST',
      body: JSON.stringify({ name }),
    }),
  revokeApiToken: (id: string) => request<void>(`/api/tokens/${id}`, { method: 'DELETE' }),

  getSenders: (params: {
    q?: string;
    sort?: 'count' | 'size' | 'recent' | 'unread';
    onlyNewsletters?: boolean;
    limit?: number;
    offset?: number;
  }) => {
    const qs = new URLSearchParams();
    if (params.q) qs.set('q', params.q);
    if (params.sort) qs.set('sort', params.sort);
    if (params.onlyNewsletters) qs.set('onlyNewsletters', 'true');
    if (params.limit) qs.set('limit', String(params.limit));
    if (params.offset) qs.set('offset', String(params.offset));
    return request<SenderListResponse>(`/api/senders?${qs.toString()}`);
  },
  unsubscribeSender: (fromAddress: string) =>
    request<UnsubscribeResult>('/api/senders/unsubscribe', {
      method: 'POST',
      body: JSON.stringify({ fromAddress }),
    }),
  senderBulkAction: (fromAddress: string, action: 'archive_all' | 'mark_read_all' | 'trash_all') =>
    request<{ updatedMessages: number; updatedThreads: number }>('/api/senders/bulk-action', {
      method: 'POST',
      body: JSON.stringify({ fromAddress, action }),
    }),

  getAttachmentText: (messageId: string, partIndex: number) =>
    request<{ fileName: string; contentType: string; text: string }>(
      `/api/messages/${messageId}/attachments/${partIndex}/text`
    ),

  subscribeEvents: (onEvent: (evt: SignetLiveEvent) => void): (() => void) => {
    const es = new EventSource('/api/events', { withCredentials: true });
    es.onmessage = (e) => {
      try {
        const parsed = JSON.parse(e.data) as SignetLiveEvent;
        onEvent(parsed);
      } catch {
        // ignore keepalive/non-JSON
      }
    };
    return () => es.close();
  },
};

export function formatRelativeDate(iso: string): string {
  const date = new Date(iso);
  const now = new Date();
  const diffMs = now.getTime() - date.getTime();
  const diffMins = Math.floor(diffMs / 60000);
  if (diffMins < 1) return 'now';
  if (diffMins < 60) return `${diffMins}m`;
  const diffHours = Math.floor(diffMins / 60);
  if (diffHours < 24 && date.getDate() === now.getDate()) {
    return date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }
  if (date.getFullYear() === now.getFullYear()) {
    return date.toLocaleDateString([], { month: 'short', day: 'numeric' });
  }
  return date.toLocaleDateString([], { year: 'numeric', month: 'short', day: 'numeric' });
}

export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}
