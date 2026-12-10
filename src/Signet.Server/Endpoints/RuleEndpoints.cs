using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.Endpoints;

public static class RuleEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public sealed record UpsertRuleRequest(
        string Name,
        string? Description,
        bool IsEnabled,
        int PriorityOrder,
        bool StopOnMatch,
        RuleConditions Conditions,
        string? LlmPrompt,
        string? ModelProfile,
        List<RuleAction> Actions);

    public sealed record DryRunRuleRequest(
        string? Name,
        RuleConditions Conditions,
        string? LlmPrompt,
        string? ModelProfile,
        List<RuleAction> Actions,
        int Limit = 20);

    public sealed record ReplaySavedRuleRequest(int Limit = 20, bool DryRun = true);
    public sealed record ToggleRuleRequest(bool IsEnabled);

    public static void MapRuleEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/rules");

        group.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var rules = await db.Rules
                .AsNoTracking()
                .OrderBy(r => r.PriorityOrder)
                .ThenBy(r => r.CreatedAt)
                .ToListAsync(ct);

            var matchCounts = await db.RuleRuns
                .AsNoTracking()
                .Where(rr => !rr.IsDryRun && rr.Matched)
                .GroupBy(rr => rr.RuleId)
                .Select(g => new { RuleId = g.Key, Count = g.Count(), LastRunAt = g.Max(x => x.ExecutedAt) })
                .ToDictionaryAsync(x => x.RuleId, ct);

            return Results.Ok(rules.Select(r =>
            {
                matchCounts.TryGetValue(r.Id, out var stat);
                return new
                {
                    r.Id,
                    r.Name,
                    r.Description,
                    r.IsEnabled,
                    r.PriorityOrder,
                    r.StopOnMatch,
                    Conditions = RuleEngineService.ParseConditions(r.ConditionsJson),
                    r.LlmPrompt,
                    r.ModelProfile,
                    Actions = RuleEngineService.ParseActions(r.ActionsJson),
                    MatchCount = stat?.Count ?? 0,
                    LastMatchedAt = stat?.LastRunAt,
                    r.CreatedAt,
                    r.UpdatedAt
                };
            }));
        });

        group.MapPost("/", async (UpsertRuleRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
            {
                return Results.BadRequest(new { error = "Rule name is required." });
            }

            var rule = new Rule
            {
                Name = req.Name.Trim(),
                Description = req.Description?.Trim() ?? "",
                IsEnabled = req.IsEnabled,
                PriorityOrder = req.PriorityOrder,
                StopOnMatch = req.StopOnMatch,
                ConditionsJson = JsonSerializer.Serialize(req.Conditions ?? new RuleConditions(), JsonOpts),
                LlmPrompt = string.IsNullOrWhiteSpace(req.LlmPrompt) ? null : req.LlmPrompt.Trim(),
                ModelProfile = string.IsNullOrWhiteSpace(req.ModelProfile) ? null : req.ModelProfile.Trim(),
                ActionsJson = JsonSerializer.Serialize(req.Actions ?? [], JsonOpts)
            };

            db.Rules.Add(rule);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/rules/{rule.Id}", new { rule.Id, rule.Name });
        });

        group.MapPut("/{id:guid}", async (Guid id, UpsertRuleRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var rule = await db.Rules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null) return Results.NotFound();

            rule.Name = req.Name.Trim();
            rule.Description = req.Description?.Trim() ?? "";
            rule.IsEnabled = req.IsEnabled;
            rule.PriorityOrder = req.PriorityOrder;
            rule.StopOnMatch = req.StopOnMatch;
            rule.ConditionsJson = JsonSerializer.Serialize(req.Conditions ?? new RuleConditions(), JsonOpts);
            rule.LlmPrompt = string.IsNullOrWhiteSpace(req.LlmPrompt) ? null : req.LlmPrompt.Trim();
            rule.ModelProfile = string.IsNullOrWhiteSpace(req.ModelProfile) ? null : req.ModelProfile.Trim();
            rule.ActionsJson = JsonSerializer.Serialize(req.Actions ?? [], JsonOpts);
            rule.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { rule.Id, updated = true });
        });

        group.MapPatch("/{id:guid}/toggle", async (Guid id, ToggleRuleRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var rule = await db.Rules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null) return Results.NotFound();

            rule.IsEnabled = req.IsEnabled;
            rule.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { rule.Id, rule.IsEnabled });
        });

        group.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var rule = await db.Rules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null) return Results.NotFound();

            db.Rules.Remove(rule);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapPost("/dry-run", async (DryRunRuleRequest req, RuleEngineService engine, CancellationToken ct) =>
        {
            var tempRule = new Rule
            {
                Id = Guid.Empty,
                Name = string.IsNullOrWhiteSpace(req.Name) ? "Draft Rule" : req.Name.Trim(),
                ConditionsJson = JsonSerializer.Serialize(req.Conditions ?? new RuleConditions(), JsonOpts),
                LlmPrompt = string.IsNullOrWhiteSpace(req.LlmPrompt) ? null : req.LlmPrompt.Trim(),
                ModelProfile = string.IsNullOrWhiteSpace(req.ModelProfile) ? null : req.ModelProfile.Trim(),
                ActionsJson = JsonSerializer.Serialize(req.Actions ?? [], JsonOpts)
            };

            var results = await engine.ReplayRuleAsync(tempRule, req.Limit, dryRun: true, ct);
            return Results.Ok(new
            {
                dryRun = true,
                scanned = results.Count,
                matched = results.Count(r => r.Matched),
                results
            });
        });

        group.MapPost("/{id:guid}/replay", async (
            Guid id,
            ReplaySavedRuleRequest req,
            SignetDbContext db,
            RuleEngineService engine,
            CancellationToken ct) =>
        {
            var rule = await db.Rules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null) return Results.NotFound();

            var results = await engine.ReplayRuleAsync(rule, req.Limit, req.DryRun, ct);
            return Results.Ok(new
            {
                ruleId = rule.Id,
                dryRun = req.DryRun,
                scanned = results.Count,
                matched = results.Count(r => r.Matched),
                results
            });
        });

        group.MapGet("/runs", async (SignetDbContext db, Guid? ruleId, int limit = 50, CancellationToken ct = default) =>
        {
            limit = Math.Clamp(limit, 1, 200);
            IQueryable<RuleRun> q = db.RuleRuns.AsNoTracking();
            if (ruleId is Guid rid) q = q.Where(x => x.RuleId == rid);

            var runs = await q
                .OrderByDescending(x => x.ExecutedAt)
                .Take(limit)
                .Join(db.Rules.AsNoTracking(), rr => rr.RuleId, r => r.Id, (rr, r) => new { rr, RuleName = r.Name })
                .Join(db.Messages.AsNoTracking(), x => x.rr.MessageId, m => m.Id, (x, m) => new
                {
                    x.rr.Id,
                    x.rr.RuleId,
                    x.RuleName,
                    x.rr.MessageId,
                    m.ThreadId,
                    m.Subject,
                    From = m.FromName != "" ? m.FromName : m.FromAddress,
                    x.rr.Matched,
                    x.rr.Reasoning,
                    x.rr.ActionsResultJson,
                    x.rr.ExecutedAt
                })
                .ToListAsync(ct);

            return Results.Ok(runs.Select(x => new
            {
                x.Id,
                x.RuleId,
                x.RuleName,
                x.MessageId,
                x.ThreadId,
                x.Subject,
                x.From,
                x.Matched,
                x.Reasoning,
                Actions = JsonSerializer.Deserialize<List<string>>(x.ActionsResultJson) ?? [],
                x.ExecutedAt
            }));
        });
    }
}
