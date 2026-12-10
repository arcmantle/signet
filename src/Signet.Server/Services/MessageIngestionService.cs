using System.Collections.Concurrent;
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
    public sealed record BatchIngestResult(int IngestedCount, int SkippedCount, int FailedCount);

    private sealed record PreparedImapMessage(
        FetchedImapMessage Fetched,
        ParsedMimeMessage Parsed);

    /// <summary>
    /// High-throughput batched IMAP ingestion:
    /// 1) Single-query UID deduplication
    /// 2) Parallel CPU MIME parsing + HTML sanitization across cores
    /// 3) Single-query sent-echo deduplication
    /// 4) Parallel immutable .eml disk archival
    /// 5) Single batched Postgres commit + batched thread rollup refresh
    /// Falls back cleanly to per-message ingestion if any malformed row fails the batch commit.
    /// </summary>
    public async Task<BatchIngestResult> IngestImapBatchAsync(
        Account account,
        IReadOnlyList<FetchedImapMessage> rawBatch,
        bool isHistoricalBackfill,
        CancellationToken ct = default)
    {
        if (rawBatch.Count == 0)
        {
            return new BatchIngestResult(0, 0, 0);
        }

        // 1. Deduplicate within the incoming batch and against already-archived UIDs in ONE query
        var dedupedBatch = rawBatch.DistinctBy(m => m.Uid).ToList();
        var candidateUids = dedupedBatch.Select(m => m.Uid).ToList();
        var existingUids = (await db.Messages
            .AsNoTracking()
            .Where(m => m.AccountId == account.Id && m.ImapUid != null && candidateUids.Contains(m.ImapUid.Value))
            .Select(m => m.ImapUid!.Value)
            .ToListAsync(ct))
            .ToHashSet();

        var freshMessages = dedupedBatch.Where(m => !existingUids.Contains(m.Uid)).ToList();
        var skipped = dedupedBatch.Count - freshMessages.Count;
        if (freshMessages.Count == 0)
        {
            return new BatchIngestResult(0, skipped, 0);
        }

        // 2. Parallel CPU MIME parsing + HTML sanitization
        var preparedBag = new ConcurrentBag<PreparedImapMessage>();
        var parseFailures = 0;
        var maxParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8);

        await Parallel.ForEachAsync(
            freshMessages,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = ct },
            async (fetched, token) =>
            {
                try
                {
                    using var ms = new MemoryStream(fetched.RawEmlBytes, writable: false);
                    var mime = await MimeMessage.LoadAsync(ms, token);
                    var parsed = MimeMessageParser.Parse(mime);
                    preparedBag.Add(new PreparedImapMessage(fetched, parsed));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref parseFailures);
                    logger.LogWarning(ex, "Skipping malformed MIME for UID {Uid} ({Email}).", fetched.Uid, account.EmailAddress);
                }
            });

        // Keep chronological order so first message in a newly created thread becomes the thread's initial subject
        var prepared = preparedBag.OrderBy(p => p.Parsed.SentAt).ThenBy(p => p.Fetched.Uid).ToList();
        if (prepared.Count == 0)
        {
            return new BatchIngestResult(0, skipped, parseFailures);
        }

        // 3. Sent-echo deduplication in ONE query
        var candidateMsgIds = prepared
            .Select(p => p.Parsed.MessageIdHeader)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList();

        var existingByMsgId = candidateMsgIds.Count > 0
            ? (await db.Messages
                .Where(m => m.AccountId == account.Id && m.MessageIdHeader != null && candidateMsgIds.Contains(m.MessageIdHeader))
                .ToListAsync(ct))
                .GroupBy(m => m.MessageIdHeader!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
            : new Dictionary<string, EmailMessage>(StringComparer.Ordinal);

        var toInsert = new List<PreparedImapMessage>(prepared.Count);
        var updatedEchoes = false;

        foreach (var item in prepared)
        {
            var msgIdHeader = item.Parsed.MessageIdHeader;
            if (!string.IsNullOrWhiteSpace(msgIdHeader) && existingByMsgId.TryGetValue(msgIdHeader, out var existingSent))
            {
                existingSent.ImapUid ??= item.Fetched.Uid;
                existingSent.ProviderMessageId ??= item.Fetched.GmailMessageId;
                existingSent.ProviderLabelsJson = JsonSerializer.Serialize(item.Fetched.GmailLabels);
                updatedEchoes = true;
                skipped++;
                continue;
            }

            toInsert.Add(item);
        }

        if (updatedEchoes && toInsert.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            return new BatchIngestResult(0, skipped, parseFailures);
        }

        if (toInsert.Count == 0)
        {
            return new BatchIngestResult(0, skipped, parseFailures);
        }

        // 4. Parallel immutable .eml disk archival + SHA-256 hashing
        var storedByUid = new ConcurrentDictionary<uint, (Guid MessageId, StoredEmlInfo Stored)>();
        await Parallel.ForEachAsync(
            toInsert,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = ct },
            async (item, token) =>
            {
                var messageId = Guid.NewGuid();
                var stored = await emlStore.SaveAsync(account.Id, messageId, item.Parsed.SentAt, item.Fetched.RawEmlBytes, token);
                storedByUid[item.Fetched.Uid] = (messageId, stored);
            });

        // 5. Resolve thread keys in batch (0 DB queries when Gmail X-GM-THRID is present!)
        var rfcRefIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in toInsert)
        {
            if (!string.IsNullOrWhiteSpace(item.Fetched.GmailThreadId))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.Parsed.InReplyToHeader))
            {
                rfcRefIds.Add(item.Parsed.InReplyToHeader);
            }
            if (!string.IsNullOrWhiteSpace(item.Parsed.ReferencesHeader))
            {
                foreach (var token in item.Parsed.ReferencesHeader.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var cleaned = token.Trim('<', '>');
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        rfcRefIds.Add(cleaned);
                    }
                }
            }
        }

        var rfcThreadKeyMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rfcRefIds.Count > 0)
        {
            var refList = rfcRefIds.ToList();
            var matched = await db.Messages
                .AsNoTracking()
                .Where(m => m.AccountId == account.Id && m.MessageIdHeader != null && refList.Contains(m.MessageIdHeader))
                .Select(m => new { m.MessageIdHeader, m.Thread.ExternalThreadKey })
                .ToListAsync(ct);
            foreach (var m in matched)
            {
                if (!string.IsNullOrWhiteSpace(m.MessageIdHeader) && !string.IsNullOrWhiteSpace(m.ExternalThreadKey))
                {
                    rfcThreadKeyMap.TryAdd(m.MessageIdHeader, m.ExternalThreadKey);
                }
            }
        }

        var resolvedKeys = new Dictionary<uint, string>(toInsert.Count);
        foreach (var item in toInsert)
        {
            string key;
            if (!string.IsNullOrWhiteSpace(item.Fetched.GmailThreadId))
            {
                key = $"gm:{item.Fetched.GmailThreadId}";
            }
            else
            {
                key = ResolveRfcThreadKeyInMemory(item.Parsed, rfcThreadKeyMap);
                if (!string.IsNullOrWhiteSpace(item.Parsed.MessageIdHeader))
                {
                    rfcThreadKeyMap.TryAdd(item.Parsed.MessageIdHeader, key);
                }
            }
            resolvedKeys[item.Fetched.Uid] = key;
        }

        // 6. Load all existing threads for this batch in ONE query, create any missing threads in memory
        var distinctThreadKeys = resolvedKeys.Values.Distinct(StringComparer.Ordinal).ToList();
        var threadMap = (await db.Threads
            .Where(t => t.AccountId == account.Id && distinctThreadKeys.Contains(t.ExternalThreadKey))
            .ToListAsync(ct))
            .ToDictionary(t => t.ExternalThreadKey, StringComparer.Ordinal);

        var insertedEntities = new List<EmailMessage>(toInsert.Count);
        var affectedThreadIds = new HashSet<Guid>();

        foreach (var item in toInsert)
        {
            var fetched = item.Fetched;
            var parsed = item.Parsed;
            var threadKey = resolvedKeys[fetched.Uid];

            if (!threadMap.TryGetValue(threadKey, out var thread))
            {
                thread = new EmailThread
                {
                    Id = Guid.NewGuid(),
                    AccountId = account.Id,
                    ExternalThreadKey = threadKey,
                    Subject = parsed.Subject,
                    NormalizedSubject = parsed.NormalizedSubject,
                    Snippet = parsed.Snippet,
                    LastMessageAt = parsed.SentAt
                };
                db.Threads.Add(thread);
                threadMap[threadKey] = thread;
            }

            affectedThreadIds.Add(thread.Id);

            var isSent = fetched.GmailLabels.Any(l => l.Equals("\\Sent", StringComparison.OrdinalIgnoreCase))
                || parsed.FromAddress.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase);
            var isInbox = fetched.GmailLabels.Any(l => l.Equals("\\Inbox", StringComparison.OrdinalIgnoreCase));
            var isTrash = fetched.GmailLabels.Any(l =>
                l.Equals("\\Trash", StringComparison.OrdinalIgnoreCase) ||
                l.Equals("\\Junk", StringComparison.OrdinalIgnoreCase));

            var (messageId, stored) = storedByUid[fetched.Uid];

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
            insertedEntities.Add(entity);

            if (!isHistoricalBackfill && !isTrash)
            {
                db.BackgroundJobs.Add(new BackgroundJob
                {
                    JobType = "triage_message",
                    PayloadJson = JsonSerializer.Serialize(new { messageId = entity.Id, accountId = account.Id })
                });
            }
        }

        try
        {
            // ONE batched commit for all threads, messages, attachments, and triage jobs
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // ONE batched rollup refresh for all affected threads
            await RefreshThreadRollupsBatchAsync(affectedThreadIds, ct);
            db.ChangeTracker.Clear();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Batched ingest commit failed for {Count} messages ({Email}); falling back to per-message ingestion.", toInsert.Count, account.EmailAddress);
            db.ChangeTracker.Clear();

            var fallbackIngested = 0;
            var fallbackFailed = parseFailures;
            foreach (var item in toInsert)
            {
                try
                {
                    var single = await IngestImapMessageAsync(account, item.Fetched, isHistoricalBackfill, ct);
                    if (single is not null) fallbackIngested++;
                    else skipped++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception singleEx)
                {
                    fallbackFailed++;
                    logger.LogWarning(singleEx, "Skipping malformed UID {Uid} for {Email}.", item.Fetched.Uid, account.EmailAddress);
                    db.ChangeTracker.Clear();
                }
            }
            return new BatchIngestResult(fallbackIngested, skipped, fallbackFailed);
        }

        // 7. Real-time SSE notifications for live incoming mail (historical backfill emits throttled progress from AccountSyncWorker)
        if (!isHistoricalBackfill && insertedEntities.Count > 0)
        {
            if (insertedEntities.Count <= 10)
            {
                foreach (var entity in insertedEntities)
                {
                    events.Publish("message.ingested", new
                    {
                        accountId = account.Id,
                        threadId = entity.ThreadId,
                        messageId = entity.Id,
                        subject = entity.Subject,
                        from = string.IsNullOrWhiteSpace(entity.FromName) ? entity.FromAddress : entity.FromName
                    });
                }
            }
            else
            {
                var newest = insertedEntities[^1];
                events.Publish("message.ingested", new
                {
                    accountId = account.Id,
                    threadId = newest.ThreadId,
                    messageId = newest.Id,
                    subject = newest.Subject,
                    count = insertedEntities.Count,
                    from = string.IsNullOrWhiteSpace(newest.FromName) ? newest.FromAddress : newest.FromName
                });
            }
        }

        return new BatchIngestResult(insertedEntities.Count, skipped, parseFailures);
    }

    private static string ResolveRfcThreadKeyInMemory(
        ParsedMimeMessage parsed,
        Dictionary<string, string> knownThreadKeys)
    {
        if (!string.IsNullOrWhiteSpace(parsed.InReplyToHeader) &&
            knownThreadKeys.TryGetValue(parsed.InReplyToHeader, out var parentKey))
        {
            return parentKey;
        }

        if (!string.IsNullOrWhiteSpace(parsed.ReferencesHeader))
        {
            foreach (var token in parsed.ReferencesHeader.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var cleaned = token.Trim('<', '>');
                if (!string.IsNullOrWhiteSpace(cleaned) && knownThreadKeys.TryGetValue(cleaned, out var refKey))
                {
                    return refKey;
                }
            }
        }

        return !string.IsNullOrWhiteSpace(parsed.MessageIdHeader)
            ? $"rfc:{parsed.MessageIdHeader}"
            : $"subj:{parsed.NormalizedSubject}:{parsed.SentAt:yyyyMMdd}";
    }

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

        ApplyThreadRollup(thread);
        await db.SaveChangesAsync(ct);
    }

    public async Task RefreshThreadRollupsBatchAsync(IReadOnlyCollection<Guid> threadIds, CancellationToken ct = default)
    {
        if (threadIds.Count == 0)
        {
            return;
        }

        var idList = threadIds.Distinct().ToList();
        var threads = await db.Threads
            .Include(t => t.Messages)
            .ThenInclude(m => m.Attachments)
            .Where(t => idList.Contains(t.Id))
            .ToListAsync(ct);

        foreach (var thread in threads)
        {
            if (thread.Messages.Count > 0)
            {
                ApplyThreadRollup(thread);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static void ApplyThreadRollup(EmailThread thread)
    {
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
