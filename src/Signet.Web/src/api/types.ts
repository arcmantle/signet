export interface AuthStatus {
  authenticated: boolean;
  trustTailscale: boolean;
  user: string | null;
  hasCustomPassphrase?: boolean;
}

export interface EmailAddress {
  name: string;
  address: string;
}

export interface TagItem {
  id: string;
  name: string;
  slug: string;
  color: string;
  isSystem?: boolean;
  threadCount?: number;
  source?: string;
}

export interface SavedViewItem {
  id: string;
  name: string;
  slug: string;
  icon: string;
  filterJson: string;
  sortOrder: number;
  isSystem: boolean;
  badgeCount: number;
}

export interface AccountItem {
  id: string;
  displayName: string;
  emailAddress: string;
  providerType: string;
  isEnabled: boolean;
  initialSyncDays: number;
  syncStatus: string;
  lastSyncError: string | null;
  lastSyncedAt: string | null;
  backfillRequested: boolean;
  fullBackfillCompleted: boolean;
  messageCount: number;
  threadCount: number;
  createdAt: string;
}

export interface ThreadSummary {
  id: string;
  accountId: string;
  accountEmail: string;
  subject: string;
  snippet: string;
  participants: EmailAddress[];
  messageCount: number;
  unreadCount: number;
  hasAttachments: boolean;
  isStarred: boolean;
  isArchived: boolean;
  isTrashed: boolean;
  snoozedUntil?: string | null;
  aiCategory: string | null;
  aiPriority: number | null;
  aiSummary: string | null;
  lastMessageAt: string;
  tags: TagItem[];
}

export interface ThreadListResponse {
  total: number;
  limit: number;
  offset: number;
  hasMore?: boolean;
  items: ThreadSummary[];
}

export interface AttachmentItem {
  id: string;
  partIndex: number;
  fileName: string;
  contentType: string;
  contentId: string | null;
  isInline: boolean;
  sizeBytes: number;
  extractionStatus: string;
  extractedPreview?: string | null;
}

export interface MessageDetail {
  id: string;
  accountId: string;
  threadId: string;
  direction: 'inbound' | 'outbound';
  messageIdHeader: string | null;
  inReplyToHeader: string | null;
  fromName: string;
  fromAddress: string;
  to: EmailAddress[];
  cc: EmailAddress[];
  replyTo: EmailAddress[];
  subject: string;
  snippet: string;
  bodyText: string;
  bodyHtmlSanitized: string;
  hasRemoteImages: boolean;
  senderIsTrusted?: boolean;
  headers: Record<string, string>;
  providerLabels: string[];
  emlSizeBytes: number;
  isRead: boolean;
  isStarred: boolean;
  isArchived: boolean;
  isTrashed: boolean;
  sentAt: string;
  receivedAt: string;
  attachments: AttachmentItem[];
  tags: TagItem[];
  ai: {
    category: string;
    priorityScore: number;
    summary: string;
    modelUsed: string;
  } | null;
}

export interface ThreadDetail {
  id: string;
  accountId: string;
  accountEmail: string;
  accountDisplayName: string;
  subject: string;
  messageCount: number;
  unreadCount: number;
  isStarred: boolean;
  isArchived: boolean;
  isTrashed: boolean;
  snoozedUntil?: string | null;
  aiCategory: string | null;
  aiPriority: number | null;
  aiSummary: string | null;
  lastMessageAt: string;
  messages: MessageDetail[];
}

export interface ArchiveStats {
  totalMessages: number;
  totalThreads: number;
  totalEmlBytes: number;
  totalAccounts: number;
  pendingJobs: number;
  draftCount?: number;
}

export interface CreateGmailAccountPayload {
  displayName: string;
  emailAddress: string;
  appPassword: string;
  imapHost?: string;
  imapPort?: number;
  smtpHost?: string;
  smtpPort?: number;
  initialSyncDays?: number;
}

export interface OutboundAttachmentPayload {
  fileName: string;
  contentType: string;
  base64Data: string;
}

export interface SendMessagePayload {
  accountId: string;
  to: string[];
  cc?: string[];
  bcc?: string[];
  subject: string;
  bodyText: string;
  bodyHtml?: string;
  replyToMessageId?: string;
  draftId?: string;
  attachments?: OutboundAttachmentPayload[];
}

export interface DraftItem {
  id: string;
  accountId: string;
  accountEmail?: string;
  replyToMessageId: string | null;
  to: string[];
  cc: string[];
  bcc: string[];
  subject: string;
  bodyText: string;
  bodyHtml: string;
  source: string;
  updatedAt: string;
}

export interface BulkThreadActionPayload {
  threadIds: string[];
  isRead?: boolean;
  isArchived?: boolean;
  isStarred?: boolean;
  isTrashed?: boolean;
  snoozedUntil?: string | null;
  clearSnooze?: boolean;
  addTagId?: string | null;
  removeTagId?: string | null;
}

export interface DigestScheduleItem {
  id: string;
  name: string;
  digestType: 'daily_briefing' | 'newsletter_rollup' | 'action_items';
  windowHours: number;
  intervalHours: number;
  webhookUrl: string;
  webhookFormat: 'generic' | 'discord' | 'ntfy';
  enabled: boolean;
  nextRunAt: string;
  lastRunAt: string | null;
  lastStatus: string | null;
  createdAt: string;
}

export interface ApiTokenItem {
  id: string;
  name: string;
  tokenPrefix: string;
  scopes: string;
  createdAt: string;
  lastUsedAt: string | null;
  token?: string;
}

export interface SenderSummary {
  fromAddress: string;
  fromName: string;
  domain: string;
  messageCount: number;
  unreadCount: number;
  totalSizeBytes: number;
  lastSentAt: string;
  hasUnsubscribe: boolean;
  unsubscribeUrl: string | null;
  unsubscribeMailto: string | null;
  supportsOneClickPost: boolean;
  isImageTrusted: boolean;
}

export interface SenderListResponse {
  total: number;
  limit: number;
  offset: number;
  hasMore: boolean;
  items: SenderSummary[];
}

export interface UnsubscribeResult {
  executed: boolean;
  method: 'one_click_post' | 'manual_link' | 'mailto';
  statusCode?: number;
  url?: string | null;
  mailto?: string | null;
  message: string;
}

export interface SignetLiveEvent {
  type: string;
  payload: Record<string, unknown>;
  timestamp: string;
}

export interface AiProviderProfile {
  id: string;
  name: string;
  providerType: 'ollama' | 'openai' | 'gemini' | 'anthropic' | 'openai_compatible';
  purpose: 'chat' | 'embedding';
  baseUrl: string;
  modelId: string;
  hasApiKey: boolean;
  isLocal: boolean;
  isEnabled: boolean;
  createdAt?: string;
}

export interface AiSettings {
  autoTriageEnabled: boolean;
  autoEmbedEnabled: boolean;
  defaultTriageProfileId: string | null;
  sensitiveProfileId: string | null;
  embeddingProfileId: string | null;
  privacyMode: 'skip_sensitive_if_no_local' | 'route_sensitive_local' | 'allow_cloud';
  sensitiveDomains: string[];
  sensitiveKeywords: string[];
  updatedAt?: string;
}

export interface RuleConditions {
  fromContains?: string | null;
  toContains?: string | null;
  subjectContains?: string | null;
  subjectRegex?: string | null;
  bodyContains?: string | null;
  hasAttachments?: boolean | null;
  hasListUnsubscribe?: boolean | null;
  direction?: string | null;
  aiCategory?: string | null;
  minPriority?: number | null;
  maxPriority?: number | null;
  accountId?: string | null;
}

export interface RuleAction {
  type: string;
  value?: string | null;
}

export interface RuleItem {
  id: string;
  name: string;
  description: string;
  isEnabled: boolean;
  priorityOrder: number;
  stopOnMatch: boolean;
  conditions: RuleConditions;
  llmPrompt: string | null;
  modelProfile: string | null;
  actions: RuleAction[];
  matchCount: number;
  lastMatchedAt: string | null;
}

export interface RuleEvalResult {
  ruleId: string;
  ruleName: string;
  messageId: string;
  threadId: string;
  subject: string;
  from: string;
  matched: boolean;
  isDryRun: boolean;
  reasoning: string;
  actionsExecuted: string[];
}

export interface RuleReplayResponse {
  dryRun: boolean;
  scanned: number;
  matched: number;
  results: RuleEvalResult[];
}

export interface RuleRunLog {
  id: string;
  ruleId: string;
  ruleName: string;
  messageId: string;
  threadId: string;
  subject: string;
  from: string;
  matched: boolean;
  reasoning: string;
  actions: string[];
  executedAt: string;
}

export interface SearchHit {
  threadId: string;
  messageId: string;
  attachmentId: string | null;
  attachmentName: string | null;
  subject: string;
  from: string;
  sentAt: string;
  snippet: string;
  matchedIn: 'body' | 'attachment' | 'both';
  hybridScore: number;
  vectorScore: number | null;
  ftsScore: number | null;
}

export interface HybridSearchResponse {
  query: string;
  modeUsed: 'hybrid' | 'fts' | 'semantic';
  embeddingModel: string | null;
  hits: SearchHit[];
}

export interface ChatCitation {
  index: number;
  threadId: string;
  messageId: string;
  subject: string;
  from: string;
  sentAt: string;
  snippet: string;
  attachmentName: string | null;
}

export interface AskEmailResponse {
  answer: string;
  citations: ChatCitation[];
  modelUsed: string;
  searchMode: string;
  excludedSensitiveCount: number;
}

export interface IndexStats {
  totalMessages: number;
  indexedMessages: number;
  totalChunks: number;
  embeddedChunks: number;
  extractedAttachments: number;
  pendingAttachments: number;
  pendingJobs: number;
}

export interface CreateCustomDomainPayload {
  displayName: string;
  emailAddress: string;
  outboundMode: 'resend' | 'smtp' | 'inbound_only';
  resendApiKey?: string;
  smtpHost?: string;
  smtpPort?: number;
  smtpUsername?: string;
  smtpPassword?: string;
}

export interface CustomDomainWebhookInfo {
  id: string;
  emailAddress: string;
  outboundMode: string;
  webhookPath: string;
  webhookSecret: string;
}

export interface AiDraftReplyResult {
  draftId: string;
  accountId: string;
  replyToMessageId: string;
  to: string[];
  subject: string;
  bodyText: string;
  modelUsed: string;
}

export interface ExtractedRecordItem {
  id: string;
  messageId: string;
  threadId: string;
  recordType: 'receipt' | 'task' | 'event' | 'tracking' | 'subscription';
  title: string;
  vendorOrParty: string;
  amount: number | null;
  currency: string | null;
  dueOrEventDate: string | null;
  status: 'open' | 'done' | 'archived';
  dataJson: string;
  modelUsed: string;
  createdAt: string;
  emailSubject: string;
  emailSentAt: string;
}

export interface EmailDigestItem {
  id: string;
  title: string;
  digestType: string;
  windowHours: number;
  messageCount: number;
  markdownContent: string;
  includedThreadIds: string[];
  modelUsed: string;
  createdAt: string;
}

export interface ThemeItem {
  id: string;
  name: string;
  slug: string;
  baseMode: 'dark' | 'light';
  isSystem: boolean;
  isActive: boolean;
  tokens: Record<string, string>;
  backgroundMode: 'none' | 'image' | 'canvas';
  backgroundImageId: string | null;
  backgroundImageUrl: string | null;
  canvasScriptId: string | null;
  canvasScriptName: string | null;
  canvasScriptSource: string | null;
  backgroundOpacity: number;
  backgroundBlurPx: number;
  surfaceOpacity: number;
  surfaceBlurPx: number;
  updatedAt?: string;
}

export interface UpsertThemePayload {
  name: string;
  baseMode: 'dark' | 'light';
  tokens: Record<string, string>;
  backgroundMode: 'none' | 'image' | 'canvas';
  backgroundImageId: string | null;
  canvasScriptId: string | null;
  backgroundOpacity: number;
  backgroundBlurPx: number;
  surfaceOpacity: number;
  surfaceBlurPx: number;
}

export interface BackgroundAssetItem {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  url: string;
  createdAt: string;
}

export interface CanvasScriptItem {
  id: string;
  name: string;
  slug: string;
  description: string;
  sourceTs: string;
  isSystem: boolean;
  createdAt: string;
  updatedAt: string;
}

export type InboxLayout = 'split-right' | 'split-bottom' | 'list-only' | 'drawer';

export interface UserSettings {
  remoteImagePolicy: 'block' | 'always' | 'trusted_only';
  trustedImageDomains: string[];
  defaultBodyFormat: 'html' | 'plain';
  markReadOnOpen: boolean;
  keyboardShortcutsEnabled: boolean;
  showAiSummariesInList: boolean;
  compactListDensity: boolean;
  inboxLayout?: InboxLayout;
  hasCustomPassphrase?: boolean;
  updatedAt?: string;
}

export const DEFAULT_USER_SETTINGS: UserSettings = {
  remoteImagePolicy: 'block',
  trustedImageDomains: [],
  defaultBodyFormat: 'html',
  markReadOnOpen: true,
  keyboardShortcutsEnabled: true,
  showAiSummariesInList: true,
  compactListDensity: false,
  inboxLayout: 'split-right',
};
