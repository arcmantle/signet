using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Realtime;
using Signet.Server.Services;

namespace Signet.Server.AI;

public sealed record TriageOutcome(
    Guid MessageId,
    string Category,
    int PriorityScore,
    string Summary,
    string SensitivityTier,
    string ModelUsed,
    List<string> AppliedTags,
    string? Note = null);

public sealed partial class EmailTriageService(
    SignetDbContext db,
    AiModelRouter router,
    MessageIngestionService ingestion,
    EventStreamHub events,
    ILogger<EmailTriageService> logger)
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "human", "newsletter", "notification", "receipt", "automated", "security", "promotional"
    };

    public async Task<TriageOutcome?> TriageMessageAsync(Guid messageId, bool force = false, CancellationToken ct = default)
    {
        var message = await db.Messages
            .Include(m => m.Thread)
            .Include(m => m.AiMetadata)
            .Include(m => m.MessageTags)
            .ThenInclude(mt => mt.Tag)
            .FirstOrDefaultAsync(m => m.Id == messageId, ct);

        if (message is null) return null;

        var settings = await router.GetSettingsAsync(ct);
        if (!force && !settings.AutoTriageEnabled)
        {
            return null;
        }

        var existingTags = await db.Tags.AsNoTracking().ToListAsync(ct);
        var (tier, _) = AiModelRouter.EvaluateSensitivity(message, settings);
        var (resolved, skippedReason) = await router.ResolveForMessageAsync(message, preferredProfileId: null, ct);

        string category;
        int priority;
        string summary;
        string modelUsed;
        List<string> suggestedTagSlugs;
        string? note = skippedReason;

        if (resolved is not null)
        {
            try
            {
                var parsed = await RunLlmTriageAsync(resolved.Client, message, existingTags, ct);
                category = parsed.Category;
                priority = parsed.PriorityScore;
                summary = parsed.Summary;
                suggestedTagSlugs = parsed.SuggestedTags;
                modelUsed = $"{resolved.Profile.ProviderType}:{resolved.Profile.ModelId}";
                note = resolved.RoutingReason;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "LLM triage failed for message {MessageId}; falling back to heuristic triage.", messageId);
                var fallback = RunHeuristicTriage(message);
                category = fallback.Category;
                priority = fallback.PriorityScore;
                summary = fallback.Summary;
                suggestedTagSlugs = fallback.SuggestedTags;
                modelUsed = "heuristic:fallback";
                note = $"LLM error: {ex.Message}";
            }
        }
        else
        {
            var fallback = RunHeuristicTriage(message);
            category = fallback.Category;
            priority = fallback.PriorityScore;
            summary = fallback.Summary;
            suggestedTagSlugs = fallback.SuggestedTags;
            modelUsed = "heuristic:local";
        }

        var meta = message.AiMetadata;
        if (meta is null)
        {
            meta = new MessageAiMetadata { MessageId = message.Id };
            db.MessageAiMetadata.Add(meta);
        }

        meta.Category = category;
        meta.PriorityScore = Math.Clamp(priority, 0, 100);
        meta.Summary = summary;
        meta.SensitivityTier = tier;
        meta.ModelUsed = modelUsed;
        meta.PipelineVersion = 1;
        meta.ProcessedAt = DateTimeOffset.UtcNow;

        // Update thread rollup
        message.Thread.AiCategory = category;
        message.Thread.AiPriority = meta.PriorityScore;
        message.Thread.AiSummary = summary;
        message.Thread.UpdatedAt = DateTimeOffset.UtcNow;

        // Apply matching tags (never duplicate existing links)
        var appliedTagNames = new List<string>();
        var existingTagIds = message.MessageTags.Select(mt => mt.TagId).ToHashSet();

        foreach (var rawSlug in suggestedTagSlugs.Distinct(StringComparer.OrdinalIgnoreCase).Take(4))
        {
            var cleanSlug = rawSlug.Trim().ToLowerInvariant();
            var matchedTag = existingTags.FirstOrDefault(t =>
                t.Slug.Equals(cleanSlug, StringComparison.OrdinalIgnoreCase) ||
                t.Name.Equals(cleanSlug, StringComparison.OrdinalIgnoreCase));

            if (matchedTag is not null && !existingTagIds.Contains(matchedTag.Id))
            {
                db.MessageTags.Add(new MessageTag
                {
                    MessageId = message.Id,
                    TagId = matchedTag.Id,
                    Source = "triage"
                });
                existingTagIds.Add(matchedTag.Id);
                appliedTagNames.Add(matchedTag.Name);
            }
        }

        await db.SaveChangesAsync(ct);
        await ingestion.RefreshThreadRollupAsync(message.ThreadId, ct);

        events.Publish("message.triaged", new
        {
            messageId = message.Id,
            threadId = message.ThreadId,
            category,
            priority = meta.PriorityScore,
            summary,
            modelUsed
        });

        return new TriageOutcome(message.Id, category, meta.PriorityScore, summary, tier, modelUsed, appliedTagNames, note);
    }

    public sealed record TriageParsed(string Category, int PriorityScore, string Summary, List<string> SuggestedTags);

    private static async Task<TriageParsed> RunLlmTriageAsync(
        IChatClient client,
        EmailMessage message,
        List<Tag> availableTags,
        CancellationToken ct)
    {
        var tagList = string.Join(", ", availableTags.Select(t => t.Slug));
        var bodySample = Truncate(message.BodyText, 5000);

        var systemPrompt = $$"""
            You are an expert personal email triage engine.
            Analyze the email and respond ONLY with a valid JSON object (no markdown fences, no commentary) matching this exact schema:
            {
              "category": "human" | "newsletter" | "notification" | "receipt" | "automated" | "security" | "promotional",
              "priorityScore": integer 0 to 100 (90-100 urgent personal/action required, 65-89 real human conversation, 40-64 useful notification/receipt, 10-39 newsletter/automated, 0-9 marketing/promo),
              "summary": "Concise 1-2 sentence plain-English summary of what this email says or asks for.",
              "suggestedTags": [subset of available tags that clearly apply: {{tagList}}]
            }
            """;

        var userPrompt = $"""
            Direction: {message.Direction}
            From: {message.FromName} <{message.FromAddress}>
            Subject: {message.Subject}
            Headers: {message.HeadersJson}
            Body:
            {bodySample}
            """;

        var response = await client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, systemPrompt),
                new ChatMessage(ChatRole.User, userPrompt)
            ],
            new ChatOptions
            {
                Temperature = 0.1f,
                MaxOutputTokens = 320,
                ResponseFormat = ChatResponseFormat.Json
            },
            ct);

        return ParseTriageJson(response.Text, message.Snippet);
    }

    public static TriageParsed ParseTriageJson(string rawResponse, string fallbackSummary)
    {
        var json = ExtractJsonObject(rawResponse);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var rawCat = root.TryGetProperty("category", out var c) ? c.GetString() ?? "automated" : "automated";
        var category = ValidCategories.Contains(rawCat) ? rawCat.ToLowerInvariant() : "automated";

        var priority = 50;
        if (root.TryGetProperty("priorityScore", out var p))
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pi)) priority = pi;
        }

        var summary = root.TryGetProperty("summary", out var s) && !string.IsNullOrWhiteSpace(s.GetString())
            ? s.GetString()!.Trim()
            : fallbackSummary;

        var tags = new List<string>();
        if (root.TryGetProperty("suggestedTags", out var t) && t.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in t.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    tags.Add(item.GetString()!.Trim().ToLowerInvariant());
                }
            }
        }

        return new TriageParsed(category, Math.Clamp(priority, 0, 100), summary, tags);
    }

    public static TriageParsed RunHeuristicTriage(EmailMessage message)
    {
        var headers = message.HeadersJson ?? "";
        var from = (message.FromAddress ?? "").ToLowerInvariant();
        var text = $"{message.Subject} {message.Snippet}".ToLowerInvariant();

        if (text.Contains("verification code") || text.Contains("one-time") || text.Contains("2fa") || text.Contains("security alert") || text.Contains("password reset"))
        {
            return new TriageParsed("security", 75, message.Snippet, ["important"]);
        }
        if (text.Contains("receipt") || text.Contains("invoice") || text.Contains("order #") || text.Contains("payment received") || text.Contains("kvittering") || text.Contains("faktura"))
        {
            return new TriageParsed("receipt", 55, message.Snippet, ["receipts"]);
        }
        if (headers.Contains("List-Unsubscribe", StringComparison.OrdinalIgnoreCase) || text.Contains("unsubscribe"))
        {
            return new TriageParsed("newsletter", 25, message.Snippet, ["newsletters"]);
        }
        if (from.Contains("noreply") || from.Contains("no-reply") || from.Contains("notifications@") || from.Contains("alerts@"))
        {
            return new TriageParsed("notification", 40, message.Snippet, ["notifications"]);
        }

        return new TriageParsed("human", 70, message.Snippet, ["personal"]);
    }

    public static string ExtractJsonObject(string raw)
    {
        var trimmed = (raw ?? "").Trim();
        var fenceMatch = JsonFenceRegex().Match(trimmed);
        if (fenceMatch.Success)
        {
            trimmed = fenceMatch.Groups[1].Value.Trim();
        }
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }
        return trimmed;
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s ?? "" : s[..max];

    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase)]
    private static partial Regex JsonFenceRegex();
}
