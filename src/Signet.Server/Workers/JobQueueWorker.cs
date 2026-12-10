using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Endpoints;
using Signet.Server.Realtime;
using Signet.Server.Services;

namespace Signet.Server.Workers;

/// <summary>
/// Durable PostgreSQL job worker (FOR UPDATE SKIP LOCKED).
/// Executes AI triage and custom rule pipelines asynchronously on incoming & batch-queued emails.
/// </summary>
public sealed class JobQueueWorker(
    IServiceScopeFactory scopeFactory,
    EventStreamHub events,
    IHttpClientFactory httpClientFactory,
    ILogger<JobQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Signet JobQueueWorker started (AI triage, rule pipelines, snooze wake-up & digest scheduler active).");

        var lastMaintenanceAt = 0L;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (lastMaintenanceAt == 0 || Stopwatch.GetElapsedTime(lastMaintenanceAt) >= TimeSpan.FromSeconds(30))
                {
                    lastMaintenanceAt = Stopwatch.GetTimestamp();
                    await WakeUpDueSnoozedThreadsAsync(stoppingToken);
                    await RunDueDigestSchedulesAsync(stoppingToken);
                }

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

    private async Task WakeUpDueSnoozedThreadsAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        var ingestion = scope.ServiceProvider.GetRequiredService<MessageIngestionService>();

        var now = DateTimeOffset.UtcNow;
        var dueThreads = await db.Threads
            .Include(t => t.Messages)
            .Where(t => !t.IsTrashed && t.SnoozedUntil != null && t.SnoozedUntil <= now)
            .Take(50)
            .ToListAsync(ct);

        if (dueThreads.Count == 0) return;

        foreach (var thread in dueThreads)
        {
            thread.SnoozedUntil = null;
            thread.IsArchived = false;
            thread.UpdatedAt = now;

            var latest = thread.Messages.OrderByDescending(m => m.SentAt).FirstOrDefault();
            if (latest is not null)
            {
                latest.IsArchived = false;
                latest.IsRead = false;
            }
            foreach (var m in thread.Messages)
            {
                m.IsArchived = false;
            }
        }

        await db.SaveChangesAsync(ct);
        await ingestion.RefreshThreadRollupsBatchAsync(dueThreads.Select(t => t.Id).ToList(), ct);

        foreach (var thread in dueThreads)
        {
            events.Publish("message.ingested", new
            {
                accountId = thread.AccountId,
                threadId = thread.Id,
                subject = thread.Subject,
                unsnoozed = true
            });
        }

        logger.LogInformation("Woke up {Count} snoozed thread(s) back into Inbox.", dueThreads.Count);
    }

    private async Task RunDueDigestSchedulesAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SignetDbContext>();
        var insights = scope.ServiceProvider.GetRequiredService<AiDraftAndInsightsService>();

        var now = DateTimeOffset.UtcNow;
        var dueSchedules = await db.DigestSchedules
            .Where(s => s.Enabled && s.NextRunAt <= now)
            .Take(5)
            .ToListAsync(ct);

        foreach (var schedule in dueSchedules)
        {
            try
            {
                var (digest, status) = await AutomationAndMcpEndpoints.ExecuteScheduledDigestAsync(
                    schedule, db, insights, httpClientFactory, ct);
                logger.LogInformation("Executed scheduled digest '{Name}' ({Title}): {Status}", schedule.Name, digest.Title, status);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Scheduled digest '{Name}' failed.", schedule.Name);
                schedule.LastRunAt = now;
                schedule.NextRunAt = now.AddHours(Math.Max(1, schedule.IntervalHours));
                schedule.LastStatus = $"Error: {ex.Message}";
                await db.SaveChangesAsync(ct);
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
