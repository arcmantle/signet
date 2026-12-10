using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Realtime;
using Signet.Server.Services;

namespace Signet.Server.AI;

public sealed record RuleConditions(
    string? FromContains = null,
    string? ToContains = null,
    string? SubjectContains = null,
    string? SubjectRegex = null,
    string? BodyContains = null,
    bool? HasAttachments = null,
    bool? HasListUnsubscribe = null,
    string? Direction = null,
    string? AiCategory = null,
    int? MinPriority = null,
    int? MaxPriority = null,
    Guid? AccountId = null);

public sealed record RuleAction(string Type, string? Value = null);

public sealed record RuleEvaluationResult(
    Guid RuleId,
    string RuleName,
    Guid MessageId,
    Guid ThreadId,
    string Subject,
    string From,
    bool Matched,
    bool IsDryRun,
    string Reasoning,
    List<string> ActionsExecuted);

public sealed partial class RuleEngineService(
    SignetDbContext db,
    AiModelRouter router,
    MessageIngestionService ingestion,
    AiDraftAndInsightsService insightsService,
    IHttpClientFactory httpClientFactory,
    EventStreamHub events,
    ILogger<RuleEngineService> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<List<RuleEvaluationResult>> RunAllRulesForMessageAsync(Guid messageId, CancellationToken ct = default)
    {
        var message = await LoadMessageForRulesAsync(messageId, ct);
        if (message is null) return [];

        var rules = await db.Rules
            .AsNoTracking()
            .Where(r => r.IsEnabled)
            .OrderBy(r => r.PriorityOrder)
            .ThenBy(r => r.CreatedAt)
            .ToListAsync(ct);

        var results = new List<RuleEvaluationResult>();
        foreach (var rule in rules)
        {
            var res = await EvaluateRuleAsync(rule, message, dryRun: false, ct);
            results.Add(res);
            if (res.Matched && rule.StopOnMatch)
            {
                break;
            }
        }
        return results;
    }

    public async Task<List<RuleEvaluationResult>> ReplayRuleAsync(
        Rule rule,
        int limit,
        bool dryRun,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 100);

        var messageIds = await db.Messages
            .AsNoTracking()
            .Where(m => !m.IsTrashed)
            .OrderByDescending(m => m.SentAt)
            .Take(limit)
            .Select(m => m.Id)
            .ToListAsync(ct);

        var results = new List<RuleEvaluationResult>(messageIds.Count);
        foreach (var id in messageIds)
        {
            var msg = await LoadMessageForRulesAsync(id, ct);
            if (msg is null) continue;
            var res = await EvaluateRuleAsync(rule, msg, dryRun, ct);
            results.Add(res);
        }

        return results;
    }

    public async Task<RuleEvaluationResult> EvaluateRuleAsync(
        Rule rule,
        EmailMessage message,
        bool dryRun,
        CancellationToken ct = default)
    {
        var conditions = ParseConditions(rule.ConditionsJson);
        var actions = ParseActions(rule.ActionsJson);

        var (detMatched, detReason) = EvaluateDeterministicConditions(conditions, message);
        if (!detMatched)
        {
            return new RuleEvaluationResult(
                rule.Id, rule.Name, message.Id, message.ThreadId, message.Subject,
                string.IsNullOrWhiteSpace(message.FromName) ? message.FromAddress : message.FromName,
                Matched: false, IsDryRun: dryRun, Reasoning: detReason, ActionsExecuted: []);
        }

        var reasoning = detReason;
        var matched = true;

        if (!string.IsNullOrWhiteSpace(rule.LlmPrompt))
        {
            Guid? preferredModelId = Guid.TryParse(rule.ModelProfile, out var parsedGuid) ? parsedGuid : null;
            var (resolved, skippedReason) = await router.ResolveForMessageAsync(message, preferredModelId, ct);

            if (resolved is null)
            {
                matched = false;
                reasoning = $"LLM condition skipped: {skippedReason}";
            }
            else
            {
                var (llmMatched, llmReason) = await EvaluateLlmConditionAsync(resolved.Client, rule.LlmPrompt, message, ct);
                matched = llmMatched;
                reasoning = $"[{resolved.Profile.ModelId}] {llmReason}";
            }
        }

        var executedActions = new List<string>();
        if (matched)
        {
            executedActions = await ExecuteActionsAsync(rule, message, actions, dryRun, ct);
        }

        if (!dryRun && rule.Id != Guid.Empty)
        {
            db.RuleRuns.Add(new RuleRun
            {
                RuleId = rule.Id,
                MessageId = message.Id,
                IsDryRun = false,
                Matched = matched,
                Reasoning = reasoning,
                ActionsResultJson = JsonSerializer.Serialize(executedActions, JsonOpts)
            });
            await db.SaveChangesAsync(ct);

            if (matched)
            {
                events.Publish("rule.applied", new
                {
                    ruleId = rule.Id,
                    ruleName = rule.Name,
                    messageId = message.Id,
                    threadId = message.ThreadId,
                    actions = executedActions
                });
            }
        }

        return new RuleEvaluationResult(
            rule.Id, rule.Name, message.Id, message.ThreadId, message.Subject,
            string.IsNullOrWhiteSpace(message.FromName) ? message.FromAddress : message.FromName,
            Matched: matched, IsDryRun: dryRun, Reasoning: reasoning, ActionsExecuted: executedActions);
    }

    public static (bool Matched, string Reason) EvaluateDeterministicConditions(RuleConditions cond, EmailMessage message)
    {
        var reasons = new List<string>();

        if (cond.AccountId is Guid accId && message.AccountId != accId)
            return (false, "Account mismatch");

        if (!string.IsNullOrWhiteSpace(cond.Direction) &&
            !message.Direction.Equals(cond.Direction.Trim(), StringComparison.OrdinalIgnoreCase))
            return (false, $"Direction is '{message.Direction}' (expected '{cond.Direction}')");

        if (!string.IsNullOrWhiteSpace(cond.FromContains))
        {
            var from = $"{message.FromName} {message.FromAddress}";
            if (!from.Contains(cond.FromContains.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"From does not contain '{cond.FromContains}'");
            reasons.Add($"from~'{cond.FromContains}'");
        }

        if (!string.IsNullOrWhiteSpace(cond.ToContains))
        {
            if (!(message.ToJson ?? "").Contains(cond.ToContains.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"To does not contain '{cond.ToContains}'");
            reasons.Add($"to~'{cond.ToContains}'");
        }

        if (!string.IsNullOrWhiteSpace(cond.SubjectContains))
        {
            if (!(message.Subject ?? "").Contains(cond.SubjectContains.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"Subject does not contain '{cond.SubjectContains}'");
            reasons.Add($"subject~'{cond.SubjectContains}'");
        }

        if (!string.IsNullOrWhiteSpace(cond.SubjectRegex))
        {
            try
            {
                if (!Regex.IsMatch(message.Subject ?? "", cond.SubjectRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250)))
                    return (false, $"Subject did not match regex /{cond.SubjectRegex}/");
                reasons.Add($"subject~/{cond.SubjectRegex}/");
            }
            catch (Exception ex)
            {
                return (false, $"Invalid regex: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(cond.BodyContains))
        {
            if (!(message.BodyText ?? "").Contains(cond.BodyContains.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"Body does not contain '{cond.BodyContains}'");
            reasons.Add($"body~'{cond.BodyContains}'");
        }

        if (cond.HasAttachments is bool reqAtt)
        {
            var hasAtt = message.Attachments.Any(a => !a.IsInline);
            if (hasAtt != reqAtt)
                return (false, reqAtt ? "No attachments" : "Has attachments");
            reasons.Add(reqAtt ? "has attachments" : "no attachments");
        }

        if (cond.HasListUnsubscribe is bool reqUnsub)
        {
            var hasUnsub = (message.HeadersJson ?? "").Contains("List-Unsubscribe", StringComparison.OrdinalIgnoreCase);
            if (hasUnsub != reqUnsub)
                return (false, reqUnsub ? "Missing List-Unsubscribe header" : "Has List-Unsubscribe header");
            reasons.Add(reqUnsub ? "is mailing list" : "not mailing list");
        }

        if (!string.IsNullOrWhiteSpace(cond.AiCategory))
        {
            var actualCat = message.AiMetadata?.Category ?? message.Thread?.AiCategory ?? "";
            if (!actualCat.Equals(cond.AiCategory.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, $"AI category is '{actualCat}' (expected '{cond.AiCategory}')");
            reasons.Add($"category={actualCat}");
        }

        if (cond.MinPriority is int minP)
        {
            var actualP = message.AiMetadata?.PriorityScore ?? message.Thread?.AiPriority ?? 50;
            if (actualP < minP)
                return (false, $"Priority {actualP} < {minP}");
            reasons.Add($"priority>={minP}");
        }

        if (cond.MaxPriority is int maxP)
        {
            var actualP = message.AiMetadata?.PriorityScore ?? message.Thread?.AiPriority ?? 50;
            if (actualP > maxP)
                return (false, $"Priority {actualP} > {maxP}");
            reasons.Add($"priority<={maxP}");
        }

        return (true, reasons.Count == 0 ? "Matched (all emails)" : $"Matched: {string.Join(", ", reasons)}");
    }

    private static async Task<(bool Matched, string Reasoning)> EvaluateLlmConditionAsync(
        IChatClient client,
        string prompt,
        EmailMessage message,
        CancellationToken ct)
    {
        var bodySample = message.BodyText.Length <= 4000 ? message.BodyText : message.BodyText[..4000];

        var systemPrompt = """
            You are evaluating an email automation rule condition.
            Respond ONLY with valid JSON (no markdown fences):
            {"matched": true or false, "reasoning": "Brief 1-sentence explanation"}
            """;

        var userPrompt = $"""
            Rule condition to evaluate:
            {prompt}

            Email:
            From: {message.FromName} <{message.FromAddress}>
            Subject: {message.Subject}
            AI Summary: {message.AiMetadata?.Summary ?? "(none)"}
            AI Category: {message.AiMetadata?.Category ?? "(none)"}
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
                Temperature = 0f,
                MaxOutputTokens = 160,
                ResponseFormat = ChatResponseFormat.Json
            },
            ct);

        var json = EmailTriageService.ExtractJsonObject(response.Text);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var matched = root.TryGetProperty("matched", out var m) && m.ValueKind == JsonValueKind.True;
        var reasoning = root.TryGetProperty("reasoning", out var r) ? r.GetString() ?? "" : "";
        return (matched, reasoning);
    }

    private async Task<List<string>> ExecuteActionsAsync(
        Rule rule,
        EmailMessage message,
        List<RuleAction> actions,
        bool dryRun,
        CancellationToken ct)
    {
        var log = new List<string>();
        bool threadDirty = false;

        foreach (var action in actions)
        {
            var type = (action.Type ?? "").Trim().ToLowerInvariant();
            var value = (action.Value ?? "").Trim();

            switch (type)
            {
                case "add_tag" when !string.IsNullOrWhiteSpace(value):
                    log.Add(dryRun ? $"[dry-run] Add tag '{value}'" : $"Added tag '{value}'");
                    if (!dryRun)
                    {
                        var slug = Slugify(value);
                        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == slug, ct);
                        if (tag is null)
                        {
                            tag = new Tag { Name = value, Slug = slug, Color = "#6366f1", IsSystem = false };
                            db.Tags.Add(tag);
                            await db.SaveChangesAsync(ct);
                        }
                        var already = await db.MessageTags.AnyAsync(mt => mt.MessageId == message.Id && mt.TagId == tag.Id, ct);
                        if (!already)
                        {
                            db.MessageTags.Add(new MessageTag
                            {
                                MessageId = message.Id,
                                TagId = tag.Id,
                                Source = $"rule:{rule.Id:N}"
                            });
                        }
                    }
                    break;

                case "remove_tag" when !string.IsNullOrWhiteSpace(value):
                    log.Add(dryRun ? $"[dry-run] Remove tag '{value}'" : $"Removed tag '{value}'");
                    if (!dryRun)
                    {
                        var slug = Slugify(value);
                        var links = await db.MessageTags
                            .Where(mt => mt.MessageId == message.Id && mt.Tag.Slug == slug)
                            .ToListAsync(ct);
                        db.MessageTags.RemoveRange(links);
                    }
                    break;

                case "archive":
                    log.Add(dryRun ? "[dry-run] Archive message" : "Archived message");
                    if (!dryRun) { message.IsArchived = true; threadDirty = true; }
                    break;

                case "unarchive":
                    log.Add(dryRun ? "[dry-run] Move to Inbox" : "Moved to Inbox");
                    if (!dryRun) { message.IsArchived = false; threadDirty = true; }
                    break;

                case "mark_read":
                    log.Add(dryRun ? "[dry-run] Mark as read" : "Marked as read");
                    if (!dryRun) { message.IsRead = true; threadDirty = true; }
                    break;

                case "mark_unread":
                    log.Add(dryRun ? "[dry-run] Mark as unread" : "Marked as unread");
                    if (!dryRun) { message.IsRead = false; threadDirty = true; }
                    break;

                case "star":
                    log.Add(dryRun ? "[dry-run] Star message" : "Starred message");
                    if (!dryRun) { message.IsStarred = true; threadDirty = true; }
                    break;

                case "trash":
                    // Safety guardrail: strictly soft-delete only (raw .eml is never deleted)
                    log.Add(dryRun ? "[dry-run] Move to Trash (soft-delete)" : "Moved to Trash");
                    if (!dryRun) { message.IsTrashed = true; threadDirty = true; }
                    break;

                case "set_priority" when int.TryParse(value, out var prio):
                    var clamped = Math.Clamp(prio, 0, 100);
                    log.Add(dryRun ? $"[dry-run] Set priority to {clamped}" : $"Set priority to {clamped}");
                    if (!dryRun)
                    {
                        message.Thread.AiPriority = clamped;
                        if (message.AiMetadata is not null) message.AiMetadata.PriorityScore = clamped;
                    }
                    break;

                case "set_category" when !string.IsNullOrWhiteSpace(value):
                    log.Add(dryRun ? $"[dry-run] Set category to '{value}'" : $"Set category to '{value}'");
                    if (!dryRun)
                    {
                        message.Thread.AiCategory = value.ToLowerInvariant();
                        if (message.AiMetadata is not null) message.AiMetadata.Category = value.ToLowerInvariant();
                    }
                    break;

                case "extract_structured":
                    if (dryRun)
                    {
                        log.Add("[dry-run] Extract structured records (receipts/tasks/events/tracking)");
                    }
                    else
                    {
                        var extracted = await insightsService.ExtractStructuredForMessageAsync(message.Id, ct);
                        log.Add($"Extracted {extracted.Count} structured record(s)");
                    }
                    break;

                case "webhook" when !string.IsNullOrWhiteSpace(value):
                    if (dryRun)
                    {
                        log.Add($"[dry-run] Would POST webhook to {value}");
                    }
                    else
                    {
                        var whStatus = await FireWebhookAsync(value, rule, message, ct);
                        log.Add($"Webhook {value}: {whStatus}");
                    }
                    break;
            }
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync(ct);
            if (threadDirty)
            {
                await ingestion.RefreshThreadRollupAsync(message.ThreadId, ct);
            }
        }

        return log;
    }

    private async Task<string> FireWebhookAsync(string url, Rule rule, EmailMessage message, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "Skipped (invalid URL)";
        }

        try
        {
            var http = httpClientFactory.CreateClient("SignetWebhook");
            var payload = new
            {
                source = "signet",
                rule = new { rule.Id, rule.Name },
                message = new
                {
                    message.Id,
                    message.ThreadId,
                    message.FromName,
                    message.FromAddress,
                    message.Subject,
                    message.Snippet,
                    message.SentAt,
                    aiCategory = message.AiMetadata?.Category,
                    aiPriority = message.AiMetadata?.PriorityScore,
                    aiSummary = message.AiMetadata?.Summary
                }
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
            using var res = await http.PostAsync(uri, content, ct);
            return $"HTTP {(int)res.StatusCode}";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Webhook failed for rule {RuleName} -> {Url}", rule.Name, url);
            return $"Failed ({ex.Message})";
        }
    }

    private Task<EmailMessage?> LoadMessageForRulesAsync(Guid messageId, CancellationToken ct) =>
        db.Messages
            .Include(m => m.Thread)
            .Include(m => m.Attachments)
            .Include(m => m.AiMetadata)
            .Include(m => m.MessageTags)
            .ThenInclude(mt => mt.Tag)
            .FirstOrDefaultAsync(m => m.Id == messageId, ct);

    public static RuleConditions ParseConditions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RuleConditions>(json, JsonOpts) ?? new RuleConditions();
        }
        catch
        {
            return new RuleConditions();
        }
    }

    public static List<RuleAction> ParseActions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleAction>>(json, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string Slugify(string input) =>
        NonSlugRegex().Replace(input.Trim().ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonSlugRegex();
}
