using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Security;

namespace Signet.Server.Endpoints;

public static class AiEndpoints
{
    public sealed record CreateProviderRequest(
        string Name,
        string ProviderType,
        string? Purpose,
        string? BaseUrl,
        string ModelId,
        string? ApiKey,
        bool? IsLocal);

    public sealed record TestProviderRequest(
        Guid? ProfileId,
        string? ProviderType,
        string? Purpose,
        string? BaseUrl,
        string? ModelId,
        string? ApiKey);

    public sealed record UpdateAiSettingsRequest(
        bool AutoTriageEnabled,
        bool AutoEmbedEnabled,
        Guid? DefaultTriageProfileId,
        Guid? SensitiveProfileId,
        Guid? EmbeddingProfileId,
        string PrivacyMode,
        List<string> SensitiveDomains,
        List<string> SensitiveKeywords);

    public sealed record BatchTriageRequest(int Limit = 25, bool IncludeAlreadyTriaged = false);

    public static void MapAiEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/ai");

        group.MapGet("/providers", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.AiProviderProfiles
                .AsNoTracking()
                .OrderBy(p => p.CreatedAt)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.ProviderType,
                    p.Purpose,
                    p.BaseUrl,
                    p.ModelId,
                    HasApiKey = p.EncryptedApiKey != null && p.EncryptedApiKey != "",
                    p.IsLocal,
                    p.IsEnabled,
                    p.CreatedAt
                })
                .ToListAsync(ct);

            return Results.Ok(list);
        });

        group.MapPost("/providers/test", async (
            TestProviderRequest req,
            SignetDbContext db,
            ISecretProtector protector,
            AiModelRouter router,
            EmbeddingService embedder,
            CancellationToken ct) =>
        {
            if (req.ProfileId is Guid pid)
            {
                var saved = await db.AiProviderProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid, ct);
                if (saved is null) return Results.NotFound(new { error = "Provider profile not found." });

                var key = string.IsNullOrWhiteSpace(saved.EncryptedApiKey) ? null : protector.Unprotect(saved.EncryptedApiKey);
                if (saved.Purpose == "embedding")
                {
                    var embRes = await embedder.TestEmbeddingProfileAsync(saved.ProviderType, saved.BaseUrl, saved.ModelId, key, ct);
                    return Results.Ok(embRes);
                }
                var res = await router.TestProfileAsync(saved.ProviderType, saved.BaseUrl, saved.ModelId, key, ct);
                return Results.Ok(res);
            }

            if (string.IsNullOrWhiteSpace(req.ProviderType) || string.IsNullOrWhiteSpace(req.ModelId))
            {
                return Results.BadRequest(new { error = "ProviderType and ModelId are required." });
            }

            if (string.Equals(req.Purpose, "embedding", StringComparison.OrdinalIgnoreCase))
            {
                var embAdhoc = await embedder.TestEmbeddingProfileAsync(
                    req.ProviderType,
                    req.BaseUrl ?? "",
                    req.ModelId,
                    req.ApiKey,
                    ct);
                return Results.Ok(embAdhoc);
            }

            var adhoc = await router.TestProfileAsync(
                req.ProviderType,
                req.BaseUrl ?? "",
                req.ModelId,
                req.ApiKey,
                ct);
            return Results.Ok(adhoc);
        });

        group.MapPost("/providers", async (
            CreateProviderRequest req,
            SignetDbContext db,
            ISecretProtector protector,
            AiModelRouter router,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.ProviderType) || string.IsNullOrWhiteSpace(req.ModelId))
            {
                return Results.BadRequest(new { error = "Name, ProviderType, and ModelId are required." });
            }

            var type = req.ProviderType.Trim().ToLowerInvariant();
            var purpose = string.Equals(req.Purpose, "embedding", StringComparison.OrdinalIgnoreCase) ? "embedding" : "chat";
            var isLocal = req.IsLocal ?? (type == "ollama");

            var profile = new AiProviderProfile
            {
                Name = req.Name.Trim(),
                ProviderType = type,
                Purpose = purpose,
                BaseUrl = AiModelRouter.ResolveDefaultBaseUrl(type, req.BaseUrl),
                ModelId = req.ModelId.Trim(),
                EncryptedApiKey = string.IsNullOrWhiteSpace(req.ApiKey) ? null : protector.Protect(req.ApiKey.Trim()),
                IsLocal = isLocal,
                IsEnabled = true
            };

            db.AiProviderProfiles.Add(profile);

            // Wire sensible defaults if none are assigned yet
            var settings = await router.GetSettingsAsync(ct);
            if (purpose == "embedding")
            {
                settings.EmbeddingProfileId ??= profile.Id;
            }
            else
            {
                if (settings.DefaultTriageProfileId is null)
                {
                    settings.DefaultTriageProfileId = profile.Id;
                }
                if (isLocal && settings.SensitiveProfileId is null)
                {
                    settings.SensitiveProfileId = profile.Id;
                }
            }
            settings.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/ai/providers/{profile.Id}", new
            {
                profile.Id,
                profile.Name,
                profile.ProviderType,
                profile.Purpose,
                profile.BaseUrl,
                profile.ModelId,
                HasApiKey = profile.EncryptedApiKey is not null,
                profile.IsLocal,
                profile.IsEnabled
            });
        });

        group.MapDelete("/providers/{id:guid}", async (Guid id, SignetDbContext db, AiModelRouter router, CancellationToken ct) =>
        {
            var profile = await db.AiProviderProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (profile is null) return Results.NotFound();

            var settings = await router.GetSettingsAsync(ct);
            if (settings.DefaultTriageProfileId == id) settings.DefaultTriageProfileId = null;
            if (settings.SensitiveProfileId == id) settings.SensitiveProfileId = null;
            if (settings.EmbeddingProfileId == id) settings.EmbeddingProfileId = null;

            db.AiProviderProfiles.Remove(profile);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapGet("/settings", async (AiModelRouter router, CancellationToken ct) =>
        {
            var s = await router.GetSettingsAsync(ct);
            return Results.Ok(new
            {
                s.AutoTriageEnabled,
                s.AutoEmbedEnabled,
                s.DefaultTriageProfileId,
                s.SensitiveProfileId,
                s.EmbeddingProfileId,
                s.PrivacyMode,
                SensitiveDomains = AiModelRouter.DeserializeStringList(s.SensitiveDomainsJson),
                SensitiveKeywords = AiModelRouter.DeserializeStringList(s.SensitiveKeywordsJson),
                s.UpdatedAt
            });
        });

        group.MapPut("/settings", async (UpdateAiSettingsRequest req, SignetDbContext db, AiModelRouter router, CancellationToken ct) =>
        {
            var s = await router.GetSettingsAsync(ct);
            s.AutoTriageEnabled = req.AutoTriageEnabled;
            s.AutoEmbedEnabled = req.AutoEmbedEnabled;
            s.DefaultTriageProfileId = req.DefaultTriageProfileId;
            s.SensitiveProfileId = req.SensitiveProfileId;
            s.EmbeddingProfileId = req.EmbeddingProfileId;
            s.PrivacyMode = req.PrivacyMode is "route_sensitive_local" or "skip_sensitive_if_no_local" or "allow_cloud"
                ? req.PrivacyMode
                : "skip_sensitive_if_no_local";
            s.SensitiveDomainsJson = JsonSerializer.Serialize(req.SensitiveDomains?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList() ?? []);
            s.SensitiveKeywordsJson = JsonSerializer.Serialize(req.SensitiveKeywords?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList() ?? []);
            s.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true });
        });

        group.MapPost("/triage/thread/{threadId:guid}", async (
            Guid threadId,
            SignetDbContext db,
            EmailTriageService triage,
            RuleEngineService ruleEngine,
            CancellationToken ct) =>
        {
            var messageIds = await db.Messages
                .AsNoTracking()
                .Where(m => m.ThreadId == threadId)
                .OrderBy(m => m.SentAt)
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (messageIds.Count == 0) return Results.NotFound();

            var outcomes = new List<TriageOutcome>();
            var ruleResults = new List<RuleEvaluationResult>();

            foreach (var id in messageIds)
            {
                var outcome = await triage.TriageMessageAsync(id, force: true, ct);
                if (outcome is not null) outcomes.Add(outcome);
                var rr = await ruleEngine.RunAllRulesForMessageAsync(id, ct);
                ruleResults.AddRange(rr.Where(r => r.Matched));
            }

            return Results.Ok(new
            {
                threadId,
                triagedCount = outcomes.Count,
                outcomes,
                matchedRules = ruleResults
            });
        });

        group.MapPost("/triage/batch", async (BatchTriageRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var limit = Math.Clamp(req.Limit, 1, 200);
            IQueryable<EmailMessage> query = db.Messages.AsNoTracking().Where(m => !m.IsTrashed);

            if (!req.IncludeAlreadyTriaged)
            {
                query = query.Where(m => m.AiMetadata == null);
            }

            var messageIds = await query
                .OrderByDescending(m => m.SentAt)
                .Take(limit)
                .Select(m => m.Id)
                .ToListAsync(ct);

            foreach (var id in messageIds)
            {
                db.BackgroundJobs.Add(new BackgroundJob
                {
                    JobType = "triage_message",
                    PayloadJson = JsonSerializer.Serialize(new { messageId = id, force = true })
                });
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { queued = messageIds.Count });
        });
    }
}
