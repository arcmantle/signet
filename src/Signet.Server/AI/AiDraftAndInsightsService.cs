using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.AI;

public sealed record AiDraftReplyResult(
    Guid DraftId,
    Guid AccountId,
    Guid ReplyToMessageId,
    List<string> To,
    string Subject,
    string BodyText,
    string ModelUsed);

public sealed record ParsedExtractedItem(
    string RecordType,
    string Title,
    string VendorOrParty,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? DueOrEventDate,
    string DataJson);

public sealed partial class AiDraftAndInsightsService(
    SignetDbContext db,
    AiModelRouter router,
    ILogger<AiDraftAndInsightsService> logger)
{
    private static readonly HashSet<string> ValidRecordTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "receipt", "task", "event", "tracking", "subscription"
    };

    public async Task<AiDraftReplyResult> DraftReplyAsync(
        Guid messageId,
        string? guidance,
        CancellationToken ct = default)
    {
        var target = await db.Messages
            .AsNoTracking()
            .Include(m => m.Account)
            .Include(m => m.Thread)
                .ThenInclude(t => t.Messages.OrderBy(x => x.SentAt))
            .FirstOrDefaultAsync(m => m.Id == messageId, ct)
            ?? throw new InvalidOperationException("Message not found.");

        var (resolved, skippedReason) = await router.ResolveForMessageAsync(target, preferredProfileId: null, ct);
        if (resolved is null)
        {
            throw new InvalidOperationException(skippedReason ?? "No AI chat model configured for drafting replies.");
        }

        var threadContext = new StringBuilder();
        foreach (var m in target.Thread.Messages.OrderBy(x => x.SentAt).TakeLast(5))
        {
            var body = m.BodyText.Length <= 2000 ? m.BodyText : m.BodyText[..2000] + "…";
            threadContext.AppendLine($"From: {m.FromName} <{m.FromAddress}> | Date: {m.SentAt:yyyy-MM-dd HH:mm}");
            threadContext.AppendLine($"Subject: {m.Subject}");
            threadContext.AppendLine(body);
            threadContext.AppendLine("---");
        }

        var systemPrompt = $"""
            You are drafting an email reply on behalf of {target.Account.DisplayName} <{target.Account.EmailAddress}>.
            Write a clear, natural, concise plain-text reply body (no subject line, no markdown code fences).
            Match the language and tone of the conversation unless the user's instructions specify otherwise.
            """;

        var userPrompt = $"""
            Conversation thread:
            {threadContext}

            User guidance for the reply:
            {(string.IsNullOrWhiteSpace(guidance) ? "Draft a helpful, polite, concise reply addressing the main point of the latest message." : guidance.Trim())}
            """;

        var response = await resolved.Client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, systemPrompt),
                new ChatMessage(ChatRole.User, userPrompt)
            ],
            new ChatOptions { Temperature = 0.4f, MaxOutputTokens = 700 },
            ct);

        var replyBody = response.Text.Trim();
        var subject = target.Subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase)
            ? target.Subject
            : $"Re: {target.Subject}";

        var toAddr = target.FromAddress;
        var toList = string.IsNullOrWhiteSpace(toAddr) ? new List<string>() : new List<string> { toAddr };

        // Safety guardrail: strictly save as local Draft — AI never auto-sends!
        var draft = new Draft
        {
            AccountId = target.AccountId,
            ReplyToMessageId = target.Id,
            ToJson = JsonSerializer.Serialize(toList),
            Subject = subject,
            BodyText = replyBody,
            Source = "ai_draft"
        };
        db.Drafts.Add(draft);
        await db.SaveChangesAsync(ct);

        return new AiDraftReplyResult(
            draft.Id,
            target.AccountId,
            target.Id,
            toList,
            subject,
            replyBody,
            $"{resolved.Profile.Name} ({resolved.Profile.ModelId})");
    }

    public async Task<List<ExtractedRecord>> ExtractStructuredForMessageAsync(Guid messageId, CancellationToken ct = default)
    {
        var message = await db.Messages
            .AsNoTracking()
            .Include(m => m.Attachments)
            .Include(m => m.AiMetadata)
            .FirstOrDefaultAsync(m => m.Id == messageId, ct);

        if (message is null) return [];

        var (resolved, _) = await router.ResolveForMessageAsync(message, preferredProfileId: null, ct);

        List<ParsedExtractedItem> parsedItems;
        string modelUsed;

        if (resolved is not null)
        {
            try
            {
                parsedItems = await RunLlmExtractionAsync(resolved.Client, message, ct);
                modelUsed = $"{resolved.Profile.ProviderType}:{resolved.Profile.ModelId}";
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "LLM structured extraction failed for message {MessageId}; falling back to heuristics.", messageId);
                parsedItems = RunHeuristicExtraction(message);
                modelUsed = "heuristic:fallback";
            }
        }
        else
        {
            parsedItems = RunHeuristicExtraction(message);
            modelUsed = "heuristic:local";
        }

        // Replace previous extracted records for this message cleanly
        var existing = await db.ExtractedRecords.Where(r => r.MessageId == messageId).ToListAsync(ct);
        db.ExtractedRecords.RemoveRange(existing);

        var created = new List<ExtractedRecord>();
        foreach (var item in parsedItems)
        {
            var rec = new ExtractedRecord
            {
                MessageId = message.Id,
                ThreadId = message.ThreadId,
                RecordType = item.RecordType,
                Title = item.Title,
                VendorOrParty = item.VendorOrParty,
                Amount = item.Amount,
                Currency = item.Currency,
                DueOrEventDate = item.DueOrEventDate,
                Status = "open",
                DataJson = item.DataJson,
                ModelUsed = modelUsed
            };
            db.ExtractedRecords.Add(rec);
            created.Add(rec);
        }

        await db.SaveChangesAsync(ct);
        return created;
    }

    private static async Task<List<ParsedExtractedItem>> RunLlmExtractionAsync(
        IChatClient client,
        EmailMessage message,
        CancellationToken ct)
    {
        var attText = string.Join("\n\n", message.Attachments
            .Where(a => !string.IsNullOrWhiteSpace(a.ExtractedText))
            .Select(a => $"[Attachment: {a.FileName}]\n{Truncate(a.ExtractedText!, 2000)}"));

        var body = Truncate(message.BodyText, 4500);

        var systemPrompt = """
            Extract structured personal records from the email (receipts/invoices, action items/tasks, calendar events/travel, shipment tracking, or subscriptions).
            Respond ONLY with valid JSON (no markdown fences):
            {
              "items": [
                {
                  "recordType": "receipt" | "task" | "event" | "tracking" | "subscription",
                  "title": "Short descriptive title",
                  "vendorOrParty": "Company or person name",
                  "amount": number or null,
                  "currency": "USD" | "NOK" | "EUR" | "GBP" | null,
                  "dueOrEventDate": "YYYY-MM-DD" or null,
                  "details": { "trackingNumber": "...", "orderId": "...", "notes": "..." }
                }
              ]
            }
            If the email is just a generic newsletter/marketing promo with no concrete receipt, task, event, tracking, or subscription, return {"items": []}.
            """;

        var userPrompt = $"""
            From: {message.FromName} <{message.FromAddress}>
            Date: {message.SentAt:yyyy-MM-dd}
            Subject: {message.Subject}
            Body:
            {body}
            {(attText.Length > 0 ? "\nAttachments:\n" + attText : "")}
            """;

        var response = await client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, systemPrompt),
                new ChatMessage(ChatRole.User, userPrompt)
            ],
            new ChatOptions
            {
                Temperature = 0.1f,
                MaxOutputTokens = 500,
                ResponseFormat = ChatResponseFormat.Json
            },
            ct);

        return ParseExtractedItemsJson(response.Text);
    }

    public static List<ParsedExtractedItem> ParseExtractedItemsJson(string rawResponse)
    {
        var json = EmailTriageService.ExtractJsonObject(rawResponse);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var results = new List<ParsedExtractedItem>();
        foreach (var el in itemsProp.EnumerateArray())
        {
            var rawType = el.TryGetProperty("recordType", out var rt) ? rt.GetString() ?? "" : "";
            if (!ValidRecordTypes.Contains(rawType)) continue;

            var title = el.TryGetProperty("title", out var t) ? t.GetString()?.Trim() ?? "" : "";
            if (string.IsNullOrWhiteSpace(title)) continue;

            var vendor = el.TryGetProperty("vendorOrParty", out var v) ? v.GetString()?.Trim() ?? "" : "";
            decimal? amount = null;
            if (el.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetDecimal(out var dec))
            {
                amount = dec;
            }
            var currency = el.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()?.Trim().ToUpperInvariant()
                : null;

            DateTimeOffset? date = null;
            if (el.TryGetProperty("dueOrEventDate", out var d) && d.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(d.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                date = parsedDate.ToUniversalTime();
            }

            var detailsJson = el.TryGetProperty("details", out var det) && det.ValueKind == JsonValueKind.Object
                ? det.GetRawText()
                : "{}";

            results.Add(new ParsedExtractedItem(rawType.ToLowerInvariant(), title, vendor, amount, currency, date, detailsJson));
        }

        return results;
    }

    public static List<ParsedExtractedItem> RunHeuristicExtraction(EmailMessage message)
    {
        var items = new List<ParsedExtractedItem>();
        var text = $"{message.Subject}\n{message.BodyText}";
        var lower = text.ToLowerInvariant();
        var vendor = !string.IsNullOrWhiteSpace(message.FromName) ? message.FromName : message.FromAddress;

        // Detect receipt / invoice with amount
        if (lower.Contains("receipt") || lower.Contains("invoice") || lower.Contains("kvittering") ||
            lower.Contains("faktura") || lower.Contains("payment") || lower.Contains("order #"))
        {
            var (amount, currency) = TryExtractMoney(text);
            items.Add(new ParsedExtractedItem(
                "receipt",
                Truncate(message.Subject, 120),
                vendor,
                amount,
                currency,
                message.SentAt,
                "{}"));
        }

        // Detect shipment tracking
        if (lower.Contains("tracking") || lower.Contains("shipped") || lower.Contains("delivery") || lower.Contains("pakke") || lower.Contains("posten") || lower.Contains("postnord"))
        {
            items.Add(new ParsedExtractedItem(
                "tracking",
                Truncate(message.Subject, 120),
                vendor,
                null,
                null,
                message.SentAt,
                "{}"));
        }

        return items;
    }

    public async Task<EmailDigest> GenerateDigestAsync(
        string digestType = "daily_briefing",
        int windowHours = 24,
        CancellationToken ct = default)
    {
        digestType = (digestType ?? "daily_briefing").Trim().ToLowerInvariant();
        windowHours = Math.Clamp(windowHours, 1, 720);
        var cutoff = DateTimeOffset.UtcNow.AddHours(-windowHours);

        IQueryable<EmailThread> query = db.Threads
            .AsNoTracking()
            .Where(t => !t.IsTrashed);

        query = digestType switch
        {
            "newsletters" => query.Where(t =>
                t.LastMessageAt >= cutoff &&
                (t.AiCategory == "newsletter" || t.Messages.Any(m => m.HeadersJson.Contains("List-Unsubscribe")))),
            "unread_rollup" => query.Where(t => t.UnreadCount > 0 && !t.IsArchived),
            _ => query.Where(t => t.LastMessageAt >= cutoff)
        };

        var threads = await query
            .OrderByDescending(t => t.AiPriority ?? 50)
            .ThenByDescending(t => t.LastMessageAt)
            .Take(35)
            .Include(t => t.Messages.OrderByDescending(m => m.SentAt).Take(1))
            .ToListAsync(ct);

        var title = digestType switch
        {
            "newsletters" => $"Newsletter Digest (Last {windowHours}h) — {DateTimeOffset.UtcNow:MMM dd}",
            "unread_rollup" => $"Unread Inbox Rollup — {DateTimeOffset.UtcNow:MMM dd, HH:mm}",
            _ => $"Daily Briefing (Last {windowHours}h) — {DateTimeOffset.UtcNow:MMM dd}"
        };

        var threadIds = threads.Select(t => t.Id).ToList();
        if (threads.Count == 0)
        {
            var emptyDigest = new EmailDigest
            {
                Title = title,
                DigestType = digestType,
                WindowHours = windowHours,
                MessageCount = 0,
                MarkdownContent = $"No matching threads found for `{digestType}` in the last {windowHours} hours.",
                IncludedThreadIdsJson = "[]",
                ModelUsed = "none"
            };
            db.Digests.Add(emptyDigest);
            await db.SaveChangesAsync(ct);
            return emptyDigest;
        }

        // Respect Privacy Gate when building digest context
        var settings = await router.GetSettingsAsync(ct);
        var hasSensitive = threads.Any(t => t.Messages.Any(m => AiModelRouter.EvaluateSensitivity(m, settings).Tier == "sensitive"));
        var (resolved, allowSensitive, _) = await router.ResolveChatForRagAsync(hasSensitive, ct);

        var safeThreads = allowSensitive
            ? threads
            : threads.Where(t => !t.Messages.Any(m => AiModelRouter.EvaluateSensitivity(m, settings).Tier == "sensitive")).ToList();

        string markdown;
        string modelUsed;

        if (resolved is not null && safeThreads.Count > 0)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < safeThreads.Count; i++)
            {
                var t = safeThreads[i];
                var latest = t.Messages.FirstOrDefault();
                var sender = latest is null ? "Unknown" : (string.IsNullOrWhiteSpace(latest.FromName) ? latest.FromAddress : latest.FromName);
                var summary = !string.IsNullOrWhiteSpace(t.AiSummary) ? t.AiSummary : t.Snippet;
                sb.AppendLine($"[{i + 1}] {t.Subject} | From: {sender} | Category: {t.AiCategory ?? "uncategorized"} | Priority: P{t.AiPriority ?? 50} | Unread: {t.UnreadCount > 0}");
                sb.AppendLine($"    Summary: {Truncate(summary, 320)}");
            }

            var prompt = digestType == "newsletters"
                ? "Produce a crisp, scannable markdown Newsletter Digest grouping the key themes, stories, and takeaways with inline [number] references."
                : "Produce a crisp, scannable executive Daily Email Briefing in markdown with sections: 'Needs Attention / Replies', 'Key Updates & Receipts', and 'Low-Priority / FYI', using inline [number] references.";

            var response = await resolved.Client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, prompt),
                    new ChatMessage(ChatRole.User, sb.ToString())
                ],
                new ChatOptions { Temperature = 0.2f, MaxOutputTokens = 1100 },
                ct);

            markdown = response.Text.Trim();
            if (!allowSensitive && safeThreads.Count < threads.Count)
            {
                markdown += $"\n\n*Note: {threads.Count - safeThreads.Count} sensitive thread(s) were withheld from cloud summarization by your Privacy Gate.*";
            }
            modelUsed = $"{resolved.Profile.Name} ({resolved.Profile.ModelId})";
            threadIds = safeThreads.Select(t => t.Id).ToList();
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine($"### {title} ({threads.Count} threads)");
            sb.AppendLine();
            for (var i = 0; i < threads.Count; i++)
            {
                var t = threads[i];
                var latest = t.Messages.FirstOrDefault();
                var sender = latest is null ? "Unknown" : (string.IsNullOrWhiteSpace(latest.FromName) ? latest.FromAddress : latest.FromName);
                sb.AppendLine($"- **[{i + 1}] {t.Subject}** — *{sender}* (`{t.AiCategory ?? "mail"}`, P{t.AiPriority ?? 50})");
                if (!string.IsNullOrWhiteSpace(t.AiSummary ?? t.Snippet))
                {
                    sb.AppendLine($"  {Truncate(t.AiSummary ?? t.Snippet, 220)}");
                }
            }
            markdown = sb.ToString();
            modelUsed = "heuristic:local";
        }

        var digest = new EmailDigest
        {
            Title = title,
            DigestType = digestType,
            WindowHours = windowHours,
            MessageCount = threadIds.Count,
            MarkdownContent = markdown,
            IncludedThreadIdsJson = JsonSerializer.Serialize(threadIds),
            ModelUsed = modelUsed
        };

        db.Digests.Add(digest);
        await db.SaveChangesAsync(ct);
        return digest;
    }

    public static (decimal? Amount, string? Currency) TryExtractMoney(string text)
    {
        var m = MoneyRegex().Match(text ?? "");
        if (!m.Success) return (null, null);

        var sym = m.Groups["sym"].Value.ToUpperInvariant();
        var numStr = m.Groups["num"].Value.Replace(" ", "").Replace(",", ".");
        if (!decimal.TryParse(numStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
            return (null, null);

        var cur = sym switch
        {
            "$" or "USD" => "USD",
            "€" or "EUR" => "EUR",
            "£" or "GBP" => "GBP",
            "KR" or "NOK" => "NOK",
            "SEK" => "SEK",
            "DKK" => "DKK",
            _ => sym
        };

        return (val, cur);
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s ?? "" : s[..max] + "…";

    [GeneratedRegex(@"(?:(?<sym>\$|€|£|USD|EUR|GBP|NOK|SEK|DKK|kr)\s*(?<num>\d{1,6}(?:[.,]\d{2})?)|(?<num>\d{1,6}(?:[.,]\d{2})?)\s*(?<sym>NOK|USD|EUR|GBP|SEK|DKK|kr))\b", RegexOptions.IgnoreCase)]
    private static partial Regex MoneyRegex();
}
