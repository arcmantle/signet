using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Services;

namespace Signet.Server.Endpoints;

public static class ThreadEndpoints
{
    public sealed record UpdateThreadStateRequest(
        bool? IsRead = null,
        bool? IsArchived = null,
        bool? IsStarred = null,
        bool? IsTrashed = null);

    public sealed record SnoozeThreadRequest(DateTimeOffset? Until);

    public sealed record BulkThreadActionRequest(
        List<Guid> ThreadIds,
        bool? IsRead = null,
        bool? IsArchived = null,
        bool? IsStarred = null,
        bool? IsTrashed = null,
        DateTimeOffset? SnoozedUntil = null,
        bool ClearSnooze = false,
        Guid? AddTagId = null,
        Guid? RemoveTagId = null);

    public static void MapThreadEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/threads");

        group.MapGet("/", async (
            SignetDbContext db,
            string? view,
            string? tag,
            Guid? accountId,
            string? q,
            string? sender,
            int limit = 50,
            int offset = 0,
            CancellationToken ct = default) =>
        {
            limit = Math.Clamp(limit, 1, 200);
            offset = Math.Max(0, offset);
            var now = DateTimeOffset.UtcNow;

            IQueryable<EmailThread> query = db.Threads.AsNoTracking();

            if (accountId is Guid accId)
            {
                query = query.Where(t => t.AccountId == accId);
            }

            if (!string.IsNullOrWhiteSpace(tag))
            {
                var slug = tag.Trim().ToLowerInvariant();
                query = query.Where(t => t.Messages.Any(m => m.MessageTags.Any(mt => mt.Tag.Slug == slug)));
            }

            if (!string.IsNullOrWhiteSpace(sender))
            {
                var s = sender.Trim().ToLowerInvariant();
                query = query.Where(t => t.Messages.Any(m => m.FromAddress.ToLower() == s));
            }

            var viewSlug = (view ?? "inbox").Trim().ToLowerInvariant();
            query = viewSlug switch
            {
                "inbox" => query.Where(t => !t.IsArchived && !t.IsTrashed && (t.SnoozedUntil == null || t.SnoozedUntil <= now)),
                "unread" => query.Where(t => t.UnreadCount > 0 && !t.IsTrashed),
                "snoozed" => query.Where(t => !t.IsTrashed && t.SnoozedUntil != null && t.SnoozedUntil > now),
                "starred" => query.Where(t => t.IsStarred && !t.IsTrashed),
                "sent" => query.Where(t => !t.IsTrashed && t.Messages.Any(m => m.Direction == "outbound")),
                "archive" => query.Where(t => t.IsArchived && !t.IsTrashed),
                "trash" => query.Where(t => t.IsTrashed),
                "all" => query.Where(t => !t.IsTrashed),
                _ => await ApplyCustomSavedViewAsync(db, query, viewSlug, ct)
            };

            if (!string.IsNullOrWhiteSpace(q))
            {
                var search = q.Trim();
                // Combine PostgreSQL full-text search with substring fallback for partial matches/addresses
                var matchingThreadIds = await db.Messages
                    .FromSql($"""
                        SELECT * FROM messages
                        WHERE to_tsvector('english', coalesce("Subject", '') || ' ' || coalesce("FromName", '') || ' ' || coalesce("FromAddress", '') || ' ' || coalesce("BodyText", ''))
                              @@ plainto_tsquery('english', {search})
                           OR "Subject" ILIKE {'%' + search + '%'}
                           OR "FromAddress" ILIKE {'%' + search + '%'}
                           OR "FromName" ILIKE {'%' + search + '%'}
                        """)
                    .Select(m => m.ThreadId)
                    .Distinct()
                    .ToListAsync(ct);

                query = query.Where(t => matchingThreadIds.Contains(t.Id));
            }

            var total = await query.CountAsync(ct);

            var orderedQuery = viewSlug == "snoozed"
                ? query.OrderBy(t => t.SnoozedUntil)
                : query.OrderByDescending(t => t.LastMessageAt);

            var rawThreads = await orderedQuery
                .Skip(offset)
                .Take(limit)
                .Select(t => new
                {
                    t.Id,
                    t.AccountId,
                    AccountEmail = t.Account.EmailAddress,
                    t.Subject,
                    t.Snippet,
                    t.ParticipantsJson,
                    t.MessageCount,
                    t.UnreadCount,
                    t.HasAttachments,
                    t.IsStarred,
                    t.IsArchived,
                    t.IsTrashed,
                    t.SnoozedUntil,
                    t.AiCategory,
                    t.AiPriority,
                    t.AiSummary,
                    t.LastMessageAt,
                    Tags = t.Messages
                        .SelectMany(m => m.MessageTags)
                        .Select(mt => new { mt.Tag.Id, mt.Tag.Name, mt.Tag.Slug, mt.Tag.Color })
                        .Distinct()
                        .ToList()
                })
                .ToListAsync(ct);

            var items = rawThreads.Select(t => new
            {
                t.Id,
                t.AccountId,
                t.AccountEmail,
                t.Subject,
                t.Snippet,
                Participants = ParseJsonOrEmpty<List<EmailAddressDto>>(t.ParticipantsJson),
                t.MessageCount,
                t.UnreadCount,
                t.HasAttachments,
                t.IsStarred,
                t.IsArchived,
                t.IsTrashed,
                t.SnoozedUntil,
                t.AiCategory,
                t.AiPriority,
                t.AiSummary,
                t.LastMessageAt,
                t.Tags
            }).ToList();

            var hasMore = offset + items.Count < total;
            return Results.Ok(new { total, limit, offset, hasMore, items });
        });

        group.MapGet("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var thread = await db.Threads
                .AsNoTracking()
                .Include(t => t.Account)
                .Include(t => t.Messages.OrderBy(m => m.SentAt))
                    .ThenInclude(m => m.Attachments.OrderBy(a => a.PartIndex))
                .Include(t => t.Messages)
                    .ThenInclude(m => m.MessageTags)
                        .ThenInclude(mt => mt.Tag)
                .Include(t => t.Messages)
                    .ThenInclude(m => m.AiMetadata)
                .FirstOrDefaultAsync(t => t.Id == id, ct);

            if (thread is null) return Results.NotFound();

            var userSettings = await SettingsEndpoints.GetOrCreateAsync(db, ct);
            var trustedDomains = new HashSet<string>(
                SettingsEndpoints.ParseDomains(userSettings.TrustedImageDomainsJson),
                StringComparer.OrdinalIgnoreCase);

            var senderAddresses = thread.Messages
                .Select(m => (m.FromAddress ?? "").Trim().ToLowerInvariant())
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct()
                .ToList();

            var repliedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (senderAddresses.Count > 0)
            {
                var outboundTos = await db.Messages
                    .AsNoTracking()
                    .Where(m => m.AccountId == thread.AccountId && m.Direction == "outbound")
                    .OrderByDescending(m => m.SentAt)
                    .Take(400)
                    .Select(m => m.ToJson)
                    .ToListAsync(ct);

                foreach (var addr in senderAddresses)
                {
                    if (outboundTos.Any(to => to.Contains(addr, StringComparison.OrdinalIgnoreCase)))
                    {
                        repliedAddresses.Add(addr);
                    }
                }
            }

            return Results.Ok(new
            {
                thread.Id,
                thread.AccountId,
                AccountEmail = thread.Account.EmailAddress,
                AccountDisplayName = thread.Account.DisplayName,
                thread.Subject,
                thread.MessageCount,
                thread.UnreadCount,
                thread.IsStarred,
                thread.IsArchived,
                thread.IsTrashed,
                thread.SnoozedUntil,
                thread.AiCategory,
                thread.AiPriority,
                thread.AiSummary,
                thread.LastMessageAt,
                Messages = thread.Messages.OrderBy(m => m.SentAt).Select(m => new
                {
                    m.Id,
                    m.AccountId,
                    m.ThreadId,
                    m.Direction,
                    m.MessageIdHeader,
                    m.InReplyToHeader,
                    m.FromName,
                    m.FromAddress,
                    To = ParseJsonOrEmpty<List<EmailAddressDto>>(m.ToJson),
                    Cc = ParseJsonOrEmpty<List<EmailAddressDto>>(m.CcJson),
                    ReplyTo = ParseJsonOrEmpty<List<EmailAddressDto>>(m.ReplyToJson),
                    m.Subject,
                    m.Snippet,
                    m.BodyText,
                    m.BodyHtmlSanitized,
                    m.HasRemoteImages,
                    SenderIsTrusted = SettingsEndpoints.EvaluateSenderTrust(m, trustedDomains, repliedAddresses),
                    Headers = ParseJsonOrEmpty<Dictionary<string, string>>(m.HeadersJson),
                    ProviderLabels = ParseJsonOrEmpty<List<string>>(m.ProviderLabelsJson),
                    m.EmlSizeBytes,
                    m.IsRead,
                    m.IsStarred,
                    m.IsArchived,
                    m.IsTrashed,
                    m.SentAt,
                    m.ReceivedAt,
                    Attachments = m.Attachments.Select(a => new
                    {
                        a.Id,
                        a.PartIndex,
                        a.FileName,
                        a.ContentType,
                        a.ContentId,
                        a.IsInline,
                        a.SizeBytes,
                        a.ExtractionStatus,
                        ExtractedPreview = a.ExtractedText == null
                            ? null
                            : (a.ExtractedText.Length <= 1500 ? a.ExtractedText : a.ExtractedText.Substring(0, 1500) + "…")
                    }),
                    Tags = m.MessageTags.Select(mt => new
                    {
                        mt.Tag.Id,
                        mt.Tag.Name,
                        mt.Tag.Slug,
                        mt.Tag.Color,
                        mt.Source
                    }),
                    Ai = m.AiMetadata is null ? null : new
                    {
                        m.AiMetadata.Category,
                        m.AiMetadata.PriorityScore,
                        m.AiMetadata.Summary,
                        m.AiMetadata.ModelUsed
                    }
                })
            });
        });

        group.MapPatch("/{id:guid}/state", async (
            Guid id,
            UpdateThreadStateRequest req,
            SignetDbContext db,
            MessageIngestionService ingestion,
            CancellationToken ct) =>
        {
            var messages = await db.Messages.Where(m => m.ThreadId == id).ToListAsync(ct);
            if (messages.Count == 0) return Results.NotFound();

            foreach (var msg in messages)
            {
                if (req.IsRead.HasValue) msg.IsRead = req.IsRead.Value;
                if (req.IsArchived.HasValue) msg.IsArchived = req.IsArchived.Value;
                if (req.IsStarred.HasValue) msg.IsStarred = req.IsStarred.Value;
                if (req.IsTrashed.HasValue) msg.IsTrashed = req.IsTrashed.Value;
            }

            await db.SaveChangesAsync(ct);
            await ingestion.RefreshThreadRollupAsync(id, ct);

            return Results.Ok(new { updated = true });
        });

        group.MapPost("/{id:guid}/tags/{tagId:guid}", async (
            Guid id,
            Guid tagId,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            var tagExists = await db.Tags.AnyAsync(t => t.Id == tagId, ct);
            if (!tagExists) return Results.NotFound();

            var messageIds = await db.Messages
                .Where(m => m.ThreadId == id)
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (messageIds.Count == 0) return Results.NotFound();

            var existing = await db.MessageTags
                .Where(mt => mt.TagId == tagId && messageIds.Contains(mt.MessageId))
                .Select(mt => mt.MessageId)
                .ToHashSetAsync(ct);

            foreach (var msgId in messageIds.Where(m => !existing.Contains(m)))
            {
                db.MessageTags.Add(new MessageTag
                {
                    MessageId = msgId,
                    TagId = tagId,
                    Source = "manual"
                });
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { tagged = true });
        });

        group.MapDelete("/{id:guid}/tags/{tagId:guid}", async (
            Guid id,
            Guid tagId,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            var links = await db.MessageTags
                .Where(mt => mt.TagId == tagId && mt.Message.ThreadId == id)
                .ToListAsync(ct);

            db.MessageTags.RemoveRange(links);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapPost("/{id:guid}/snooze", async (
            Guid id,
            SnoozeThreadRequest req,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            var thread = await db.Threads.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (thread is null) return Results.NotFound();

            thread.SnoozedUntil = req.Until?.ToUniversalTime();
            thread.UpdatedAt = DateTimeOffset.UtcNow;
            if (req.Until is null)
            {
                // Unsnooze brings thread back into active Inbox
                thread.IsArchived = false;
                var msgs = await db.Messages.Where(m => m.ThreadId == id).ToListAsync(ct);
                foreach (var m in msgs) m.IsArchived = false;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { thread.Id, thread.SnoozedUntil });
        });

        group.MapPost("/bulk", async (
            BulkThreadActionRequest req,
            SignetDbContext db,
            MessageIngestionService ingestion,
            CancellationToken ct) =>
        {
            var ids = (req.ThreadIds ?? []).Distinct().Take(500).ToList();
            if (ids.Count == 0)
            {
                return Results.BadRequest(new { error = "At least one threadId is required." });
            }

            var hasMsgMutation = req.IsRead.HasValue || req.IsArchived.HasValue || req.IsStarred.HasValue || req.IsTrashed.HasValue;
            if (hasMsgMutation)
            {
                var messages = await db.Messages.Where(m => ids.Contains(m.ThreadId)).ToListAsync(ct);
                foreach (var msg in messages)
                {
                    if (req.IsRead.HasValue) msg.IsRead = req.IsRead.Value;
                    if (req.IsArchived.HasValue) msg.IsArchived = req.IsArchived.Value;
                    if (req.IsStarred.HasValue) msg.IsStarred = req.IsStarred.Value;
                    if (req.IsTrashed.HasValue) msg.IsTrashed = req.IsTrashed.Value;
                }
                await db.SaveChangesAsync(ct);
                await ingestion.RefreshThreadRollupsBatchAsync(ids, ct);
            }

            if (req.SnoozedUntil.HasValue || req.ClearSnooze)
            {
                var threads = await db.Threads.Where(t => ids.Contains(t.Id)).ToListAsync(ct);
                var now = DateTimeOffset.UtcNow;
                foreach (var t in threads)
                {
                    t.SnoozedUntil = req.ClearSnooze ? null : req.SnoozedUntil?.ToUniversalTime();
                    if (req.ClearSnooze) t.IsArchived = false;
                    t.UpdatedAt = now;
                }
                await db.SaveChangesAsync(ct);
            }

            if (req.AddTagId is Guid addTagId && await db.Tags.AnyAsync(t => t.Id == addTagId, ct))
            {
                var messageIds = await db.Messages
                    .AsNoTracking()
                    .Where(m => ids.Contains(m.ThreadId))
                    .Select(m => m.Id)
                    .ToListAsync(ct);

                var existing = await db.MessageTags
                    .AsNoTracking()
                    .Where(mt => mt.TagId == addTagId && messageIds.Contains(mt.MessageId))
                    .Select(mt => mt.MessageId)
                    .ToHashSetAsync(ct);

                foreach (var mid in messageIds.Where(m => !existing.Contains(m)))
                {
                    db.MessageTags.Add(new MessageTag { MessageId = mid, TagId = addTagId, Source = "manual" });
                }
                await db.SaveChangesAsync(ct);
            }

            if (req.RemoveTagId is Guid removeTagId)
            {
                var links = await db.MessageTags
                    .Where(mt => mt.TagId == removeTagId && ids.Contains(mt.Message.ThreadId))
                    .ToListAsync(ct);
                db.MessageTags.RemoveRange(links);
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new { updatedCount = ids.Count });
        });
    }

    private static async Task<IQueryable<EmailThread>> ApplyCustomSavedViewAsync(
        SignetDbContext db,
        IQueryable<EmailThread> query,
        string viewSlug,
        CancellationToken ct)
    {
        var saved = await db.SavedViews.AsNoTracking().FirstOrDefaultAsync(v => v.Slug == viewSlug, ct);
        if (saved is null)
        {
            return query.Where(t => !t.IsArchived && !t.IsTrashed);
        }

        using var doc = JsonDocument.Parse(saved.FilterJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("trashed", out var trashed) && trashed.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var val = trashed.GetBoolean();
            query = query.Where(t => t.IsTrashed == val);
        }
        else
        {
            query = query.Where(t => !t.IsTrashed);
        }

        if (root.TryGetProperty("archived", out var archived) && archived.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var val = archived.GetBoolean();
            query = query.Where(t => t.IsArchived == val);
        }

        if (root.TryGetProperty("unreadOnly", out var unread) && unread.ValueKind == JsonValueKind.True)
        {
            query = query.Where(t => t.UnreadCount > 0);
        }

        if (root.TryGetProperty("starredOnly", out var starred) && starred.ValueKind == JsonValueKind.True)
        {
            query = query.Where(t => t.IsStarred);
        }

        if (root.TryGetProperty("tag", out var tagProp) && tagProp.GetString() is { Length: > 0 } tagSlug)
        {
            query = query.Where(t => t.Messages.Any(m => m.MessageTags.Any(mt => mt.Tag.Slug == tagSlug)));
        }

        if (root.TryGetProperty("category", out var catProp) && catProp.GetString() is { Length: > 0 } cat)
        {
            query = query.Where(t => t.AiCategory == cat);
        }

        if (root.TryGetProperty("minPriority", out var minP) && minP.ValueKind == JsonValueKind.Number && minP.TryGetInt32(out var minVal))
        {
            query = query.Where(t => t.AiPriority != null && t.AiPriority >= minVal);
        }

        if (root.TryGetProperty("maxPriority", out var maxP) && maxP.ValueKind == JsonValueKind.Number && maxP.TryGetInt32(out var maxVal))
        {
            query = query.Where(t => t.AiPriority != null && t.AiPriority <= maxVal);
        }

        return query;
    }

    private static T ParseJsonOrEmpty<T>(string json) where T : new()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json) ?? new T();
        }
        catch
        {
            return new T();
        }
    }
}
