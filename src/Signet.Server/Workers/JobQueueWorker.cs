using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;

namespace Signet.Server.Workers;

/// <summary>
/// Durable PostgreSQL job worker (FOR UPDATE SKIP LOCKED).
/// Executes AI triage and custom rule pipelines asynchronously on incoming & batch-queued emails.
/// </summary>
public sealed class JobQueueWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<JobQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Signet JobQueueWorker started (AI triage & rule pipelines active).");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await TryProcessNextJobAsync(stoppingToken);
                if (!processed)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "JobQueueWorker loop error.");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private async Task<bool> TryProcessNextJobAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var job = await db.BackgroundJobs
            .FromSqlRaw("""
                SELECT * FROM jobs
                WHERE "Status" = 'pending' AND "RunAfter" <= now()
                ORDER BY "CreatedAt" ASC
                FOR UPDATE SKIP LOCKED
                LIMIT 1
                """)
            .FirstOrDefaultAsync(ct);

        if (job is null)
        {
            await tx.CommitAsync(ct);
            return false;
        }

        job.Status = "processing";
        job.Attempts++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        try
        {
            await ExecuteJobAsync(scope.ServiceProvider, job.JobType, job.PayloadJson, ct);

            job.Status = "completed";
            job.LastError = null;
            job.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Job {JobType} ({JobId}) failed (attempt {Attempts}).", job.JobType, job.Id, job.Attempts);
            job.LastError = ex.Message;
            job.Status = job.Attempts >= job.MaxAttempts ? "failed" : "pending";
            job.RunAfter = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, job.Attempts) * 10);
            await db.SaveChangesAsync(ct);
            return true;
        }
    }

    private static async Task ExecuteJobAsync(IServiceProvider sp, string jobType, string payloadJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        var root = doc.RootElement;

        switch (jobType)
        {
            case "triage_message":
            {
                if (!root.TryGetProperty("messageId", out var idProp) || !Guid.TryParse(idProp.GetString(), out var messageId))
                    return;

                var force = root.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True;
                var triage = sp.GetRequiredService<EmailTriageService>();
                var rules = sp.GetRequiredService<RuleEngineService>();
                var embedder = sp.GetRequiredService<EmbeddingService>();
                var router = sp.GetRequiredService<AiModelRouter>();

                await triage.TriageMessageAsync(messageId, force, ct);
                await rules.RunAllRulesForMessageAsync(messageId, ct);

                var settings = await router.GetSettingsAsync(ct);
                if (settings.AutoEmbedEnabled)
                {
                    await embedder.IndexMessageAsync(messageId, force, ct);
                }
                break;
            }

            case "index_message":
            {
                if (!root.TryGetProperty("messageId", out var idProp) || !Guid.TryParse(idProp.GetString(), out var messageId))
                    return;

                var force = root.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True;
                var embedder = sp.GetRequiredService<EmbeddingService>();
                await embedder.IndexMessageAsync(messageId, force, ct);
                break;
            }

            case "run_rules":
            {
                if (!root.TryGetProperty("messageId", out var idProp) || !Guid.TryParse(idProp.GetString(), out var messageId))
                    return;

                var rules = sp.GetRequiredService<RuleEngineService>();
                await rules.RunAllRulesForMessageAsync(messageId, ct);
                break;
            }

            case "extract_structured":
            {
                if (!root.TryGetProperty("messageId", out var idProp) || !Guid.TryParse(idProp.GetString(), out var messageId))
                    return;

                var insights = sp.GetRequiredService<AiDraftAndInsightsService>();
                await insights.ExtractStructuredForMessageAsync(messageId, ct);
                break;
            }
        }
    }
}
