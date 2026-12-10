using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Realtime;
using Signet.Server.Storage;

namespace Signet.Server.Services;

public sealed class MessageIngestionService(
    SignetDbContext db,
    IEmlArchiveStore emlStore,
    EventStreamHub events,
    ILogger<MessageIngestionService> logger)
{
    public async Task<EmailMessage?> IngestImapMessageAsync(
        Account account,
        FetchedImapMessage fetched,
        bool isHistoricalBackfill,
        CancellationToken ct = default)
    {
        // Deduplicate by (AccountId, ImapUid)
        if (await db.Messages.AnyAsync(m => m.AccountId == account.Id && m.ImapUid == fetched.Uid, ct))
        {
            return null;
        }

        using var ms = new MemoryStream(fetched.RawEmlBytes, writable: false);
        var mime = await MimeMessage.LoadAsync(ms, ct);
        var parsed = MimeMessageParser.Parse(mime);

        // Deduplicate messages we sent from Signet that later echo back via Gmail [Gmail]/All Mail
        if (!string.IsNullOrWhiteSpace(parsed.MessageIdHeader))
        {
            var existingSent = await db.Messages
                .FirstOrDefaultAsync(m => m.AccountId == account.Id && m.MessageIdHeader == parsed.MessageIdHeader, ct);
            if (existingSent is not null)
            {
                existingSent.ImapUid ??= fetched.Uid;
                existingSent.ProviderMessageId ??= fetched.GmailMessageId;
                existingSent.ProviderLabelsJson = JsonSerializer.Serialize(fetched.GmailLabels);
                await db.SaveChangesAsync(ct);
                return null;
            }
        }

        var isSent = fetched.GmailLabels.Any(l => l.Equals("\\Sent", StringComparison.OrdinalIgnoreCase))
            || parsed.FromAddress.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase);

        var isInbox = fetched.GmailLabels.Any(l => l.Equals("\\Inbox", StringComparison.OrdinalIgnoreCase));
        var isTrash = fetched.GmailLabels.Any(l =>
            l.Equals("\\Trash", StringComparison.OrdinalIgnoreCase) ||
            l.Equals("\\Junk", StringComparison.OrdinalIgnoreCase));

        var threadKey = await ResolveThreadKeyAsync(account.Id, fetched.GmailThreadId, parsed, ct);
        var thread = await GetOrCreateThreadAsync(account.Id, threadKey, parsed, ct);

        var messageId = Guid.NewGuid();
        var stored = await emlStore.SaveAsync(account.Id, messageId, parsed.SentAt, fetched.RawEmlBytes, ct);

        var entity = new EmailMessage
        {
            Id = messageId,
            AccountId = account.Id,
            ThreadId = thread.Id,
            ImapUid = fetched.Uid,
            ProviderMessageId = fetched.GmailMessageId,
            MessageIdHeader = parsed.MessageIdHeader,
            InReplyToHeader = parsed.InReplyToHeader,
            ReferencesHeader = parsed.ReferencesHeader,
            Direction = isSent ? "outbound" : "inbound",
            EmlPath = stored.RelativePath,
            EmlSizeBytes = stored.SizeBytes,
            ContentHash = stored.Sha256Hex,
            FromName = parsed.FromName,
            FromAddress = parsed.FromAddress,
            ToJson = MimeMessageParser.SerializeJson(parsed.To),
            CcJson = MimeMessageParser.SerializeJson(parsed.Cc),
            BccJson = MimeMessageParser.SerializeJson(parsed.Bcc),
            ReplyToJson = MimeMessageParser.SerializeJson(parsed.ReplyTo),
            Subject = parsed.Subject,
            Snippet = parsed.Snippet,
            BodyText = parsed.BodyText,
            BodyHtmlSanitized = parsed.BodyHtmlSanitized,
            HasRemoteImages = parsed.HasRemoteImages,
            HeadersJson = MimeMessageParser.SerializeJson(parsed.InterestingHeaders),
            ProviderLabelsJson = MimeMessageParser.SerializeJson(fetched.GmailLabels),
            IsRead = isSent || fetched.WasSeenOnServer,
            IsStarred = fetched.WasFlaggedOnServer,
            IsArchived = !isInbox && !isSent && !isTrash && fetched.GmailLabels.Count > 0,
            IsTrashed = isTrash,
            SentAt = parsed.SentAt,
            ReceivedAt = fetched.InternalDate
        };

        foreach (var att in parsed.Attachments)
        {
            entity.Attachments.Add(new EmailAttachment
            {
                MessageId = messageId,
                PartIndex = att.PartIndex,
                FileName = att.FileName,
                ContentType = att.ContentType,
                ContentId = att.ContentId,
                IsInline = att.IsInline,
                SizeBytes = att.SizeBytes,
                ExtractionStatus = "pending"
            });
        }

        db.Messages.Add(entity);
        await db.SaveChangesAsync(ct);

        await RefreshThreadRollupAsync(thread.Id, ct);

        // Enqueue durable pipeline jobs for new (non-backfill) messages; ready for Phase 2/3 workers
        if (!isHistoricalBackfill && !isTrash)
        {
            db.BackgroundJobs.Add(new BackgroundJob
            {
                JobType = "triage_message",
                PayloadJson = JsonSerializer.Serialize(new { messageId = entity.Id, accountId = account.Id })
            });
            await db.SaveChangesAsync(ct);
        }

        events.Publish("message.ingested", new
        {
            accountId = account.Id,
            threadId = thread.Id,
            messageId = entity.Id,
            subject = entity.Subject,
            from = string.IsNullOrWhiteSpace(entity.FromName) ? entity.FromAddress : entity.FromName
        });

        logger.LogDebug("Ingested UID {Uid} ({Subject}) into thread {ThreadId}", fetched.Uid, entity.Subject, thread.Id);
        return entity;
    }

    public async Task<EmailMessage?> IngestWebhookEmlAsync(
        Account account,
        byte[] rawEmlBytes,
        CancellationToken ct = default)
    {
        using var ms = new MemoryStream(rawEmlBytes, writable: false);
        var mime = await MimeMessage.LoadAsync(ms, ct);
        var parsed = MimeMessageParser.Parse(mime);

        if (!string.IsNullOrWhiteSpace(parsed.MessageIdHeader))
        {
            if (await db.Messages.AnyAsync(m => m.AccountId == account.Id && m.MessageIdHeader == parsed.MessageIdHeader, ct))
            {
                return null;
            }
        }

        var isSent = parsed.FromAddress.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase);
        var threadKey = await ResolveThreadKeyAsync(account.Id, gmailThreadId: null, parsed, ct);
        var thread = await GetOrCreateThreadAsync(account.Id, threadKey, parsed, ct);

        var messageId = Guid.NewGuid();
        var stored = await emlStore.SaveAsync(account.Id, messageId, parsed.SentAt, rawEmlBytes, ct);

        var entity = new EmailMessage
        {
            Id = messageId,
            AccountId = account.Id,
            ThreadId = thread.Id,
            MessageIdHeader = parsed.MessageIdHeader,
            InReplyToHeader = parsed.InReplyToHeader,
            ReferencesHeader = parsed.ReferencesHeader,
            Direction = isSent ? "outbound" : "inbound",
            EmlPath = stored.RelativePath,
            EmlSizeBytes = stored.SizeBytes,
            ContentHash = stored.Sha256Hex,
            FromName = parsed.FromName,
            FromAddress = parsed.FromAddress,
            ToJson = MimeMessageParser.SerializeJson(parsed.To),
            CcJson = MimeMessageParser.SerializeJson(parsed.Cc),
            BccJson = MimeMessageParser.SerializeJson(parsed.Bcc),
            ReplyToJson = MimeMessageParser.SerializeJson(parsed.ReplyTo),
            Subject = parsed.Subject,
            Snippet = parsed.Snippet,
            BodyText = parsed.BodyText,
            BodyHtmlSanitized = parsed.BodyHtmlSanitized,
            HasRemoteImages = parsed.HasRemoteImages,
            HeadersJson = MimeMessageParser.SerializeJson(parsed.InterestingHeaders),
            ProviderLabelsJson = """["webhook"]""",
            IsRead = isSent,
            SentAt = parsed.SentAt,
            ReceivedAt = DateTimeOffset.UtcNow
        };

        foreach (var att in parsed.Attachments)
        {
            entity.Attachments.Add(new EmailAttachment
            {
                MessageId = messageId,
                PartIndex = att.PartIndex,
                FileName = att.FileName,
                ContentType = att.ContentType,
                ContentId = att.ContentId,
                IsInline = att.IsInline,
                SizeBytes = att.SizeBytes,
                ExtractionStatus = "pending"
            });
        }

        db.Messages.Add(entity);
        account.LastSyncedAt = DateTimeOffset.UtcNow;
        account.SyncStatus = "listening";
        await db.SaveChangesAsync(ct);

        await RefreshThreadRollupAsync(thread.Id, ct);

        db.BackgroundJobs.Add(new BackgroundJob
        {
            JobType = "triage_message",
            PayloadJson = JsonSerializer.Serialize(new { messageId = entity.Id, accountId = account.Id })
        });
        await db.SaveChangesAsync(ct);

        events.Publish("message.ingested", new
        {
            accountId = account.Id,
            threadId = thread.Id,
            messageId = entity.Id,
            subject = entity.Subject,
            from = string.IsNullOrWhiteSpace(entity.FromName) ? entity.FromAddress : entity.FromName
        });

        return entity;
    }

    public async Task<EmailMessage> RecordOutboundSentMessageAsync(
        Account account,
        SentEmailResult sent,
        Guid? replyToMessageId,
        CancellationToken ct = default)
    {
        using var ms = new MemoryStream(sent.RawEmlBytes, writable: false);
        var mime = await MimeMessage.LoadAsync(ms, ct);
        var parsed = MimeMessageParser.Parse(mime);

        EmailThread thread;
        if (replyToMessageId is Guid replyId)
        {
            var replyTarget = await db.Messages.Include(m => m.Thread)
                .FirstOrDefaultAsync(m => m.Id == replyId && m.AccountId == account.Id, ct);
            thread = replyTarget?.Thread ?? await GetOrCreateThreadAsync(
                account.Id,
                await ResolveThreadKeyAsync(account.Id, null, parsed, ct),
                parsed,
                ct);
        }
        else
        {
            var threadKey = await ResolveThreadKeyAsync(account.Id, null, parsed, ct);
            thread = await GetOrCreateThreadAsync(account.Id, threadKey, parsed, ct);
        }

        var messageId = Guid.NewGuid();
        var stored = await emlStore.SaveAsync(account.Id, messageId, sent.SentAt, sent.RawEmlBytes, ct);

        var entity = new EmailMessage
        {
            Id = messageId,
            AccountId = account.Id,
            ThreadId = thread.Id,
            MessageIdHeader = parsed.MessageIdHeader ?? sent.MessageIdHeader,
            InReplyToHeader = parsed.InReplyToHeader,
            ReferencesHeader = parsed.ReferencesHeader,
            Direction = "outbound",
            EmlPath = stored.RelativePath,
            EmlSizeBytes = stored.SizeBytes,
            ContentHash = stored.Sha256Hex,
            FromName = parsed.FromName,
            FromAddress = parsed.FromAddress,
            ToJson = MimeMessageParser.SerializeJson(parsed.To),
            CcJson = MimeMessageParser.SerializeJson(parsed.Cc),
            BccJson = MimeMessageParser.SerializeJson(parsed.Bcc),
            ReplyToJson = MimeMessageParser.SerializeJson(parsed.ReplyTo),
            Subject = parsed.Subject,
            Snippet = parsed.Snippet,
            BodyText = parsed.BodyText,
            BodyHtmlSanitized = parsed.BodyHtmlSanitized,
            HasRemoteImages = parsed.HasRemoteImages,
            HeadersJson = MimeMessageParser.SerializeJson(parsed.InterestingHeaders),
            ProviderLabelsJson = """["\\Sent"]""",
            IsRead = true,
            IsStarred = false,
            IsArchived = false,
            IsTrashed = false,
            SentAt = sent.SentAt,
            ReceivedAt = sent.SentAt
        };

        db.Messages.Add(entity);
        await db.SaveChangesAsync(ct);

        await RefreshThreadRollupAsync(thread.Id, ct);

        events.Publish("message.sent", new
        {
            accountId = account.Id,
            threadId = thread.Id,
            messageId = entity.Id,
            subject = entity.Subject
        });

        return entity;
    }

    public async Task RefreshThreadRollupAsync(Guid threadId, CancellationToken ct = default)
    {
        var thread = await db.Threads
            .Include(t => t.Messages)
            .ThenInclude(m => m.Attachments)
            .FirstOrDefaultAsync(t => t.Id == threadId, ct);

        if (thread is null || thread.Messages.Count == 0)
        {
            return;
        }

        var ordered = thread.Messages.OrderBy(m => m.SentAt).ToList();
        var latest = ordered[^1];

        var participants = ordered
            .Select(m => new EmailAddressDto(
                string.IsNullOrWhiteSpace(m.FromName) ? m.FromAddress : m.FromName,
                m.FromAddress))
            .Where(p => !string.IsNullOrWhiteSpace(p.Address))
            .DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();

        thread.Subject = ordered[0].Subject;
        thread.NormalizedSubject = MimeMessageParser.NormalizeSubject(thread.Subject);
        thread.Snippet = latest.Snippet;
        thread.ParticipantsJson = JsonSerializer.Serialize(participants);
        thread.MessageCount = ordered.Count;
        thread.UnreadCount = ordered.Count(m => !m.IsRead && !m.IsTrashed);
        thread.HasAttachments = ordered.Any(m => m.Attachments.Any(a => !a.IsInline));
        thread.IsStarred = ordered.Any(m => m.IsStarred);
        thread.IsTrashed = ordered.All(m => m.IsTrashed);
        thread.IsArchived = !thread.IsTrashed && ordered.All(m => m.IsArchived);
        thread.LastMessageAt = latest.SentAt;
        thread.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(ct);
    }

    private async Task<string> ResolveThreadKeyAsync(
        Guid accountId,
        string? gmailThreadId,
        ParsedMimeMessage parsed,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(gmailThreadId))
        {
            return $"gm:{gmailThreadId}";
        }

        // RFC fallback: link to existing thread via In-Reply-To or References
        var candidateIds = new List<string>();
        if (!string.IsNullOrWhiteSpace(parsed.InReplyToHeader))
        {
            candidateIds.Add(parsed.InReplyToHeader);
        }
        if (!string.IsNullOrWhiteSpace(parsed.ReferencesHeader))
        {
            candidateIds.AddRange(parsed.ReferencesHeader
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Trim('<', '>')));
        }

        if (candidateIds.Count > 0)
        {
            var matchedThreadKey = await db.Messages
                .Where(m => m.AccountId == accountId && m.MessageIdHeader != null && candidateIds.Contains(m.MessageIdHeader))
                .Select(m => m.Thread.ExternalThreadKey)
                .FirstOrDefaultAsync(ct);

            if (!string.IsNullOrWhiteSpace(matchedThreadKey))
            {
                return matchedThreadKey;
            }
        }

        return !string.IsNullOrWhiteSpace(parsed.MessageIdHeader)
            ? $"rfc:{parsed.MessageIdHeader}"
            : $"subj:{parsed.NormalizedSubject}:{parsed.SentAt:yyyyMMdd}";
    }

    private async Task<EmailThread> GetOrCreateThreadAsync(
        Guid accountId,
        string externalThreadKey,
        ParsedMimeMessage parsed,
        CancellationToken ct)
    {
        var existing = await db.Threads
            .FirstOrDefaultAsync(t => t.AccountId == accountId && t.ExternalThreadKey == externalThreadKey, ct);
        if (existing is not null)
        {
            return existing;
        }

        var thread = new EmailThread
        {
            AccountId = accountId,
            ExternalThreadKey = externalThreadKey,
            Subject = parsed.Subject,
            NormalizedSubject = parsed.NormalizedSubject,
            Snippet = parsed.Snippet,
            LastMessageAt = parsed.SentAt
        };
        db.Threads.Add(thread);
        await db.SaveChangesAsync(ct);
        return thread;
    }
}
