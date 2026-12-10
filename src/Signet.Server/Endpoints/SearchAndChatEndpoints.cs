using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.Endpoints;

public static class SearchAndChatEndpoints
{
    public sealed record BatchIndexRequest(int Limit = 50, bool ReindexExisting = false);

    public static void MapSearchAndChatEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/search", async (
            string? q,
            string? mode,
            Guid? accountId,
            int limit,
            EmailSearchAndChatService svc,
            CancellationToken ct) =>
        {
            var res = await svc.HybridSearchAsync(
                q ?? "",
                mode ?? "hybrid",
                accountId,
                limit <= 0 ? 20 : limit,
                ct);
            return Results.Ok(res);
        });

        api.MapPost("/chat/ask", async (
            AskEmailRequest req,
            EmailSearchAndChatService svc,
            CancellationToken ct) =>
        {
            try
            {
                var res = await svc.AskEmailAsync(req, ct);
                return Results.Ok(res);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        var idx = api.MapGroup("/index");

        idx.MapGet("/stats", async (SignetDbContext db, CancellationToken ct) =>
        {
            var totalMessages = await db.Messages.CountAsync(m => !m.IsTrashed, ct);
            var extractedAttachments = await db.Attachments.CountAsync(a => a.ExtractionStatus == "done", ct);
            var pendingAttachments = await db.Attachments.CountAsync(a => a.ExtractionStatus == "pending" && !a.IsInline, ct);
            var pendingJobs = await db.BackgroundJobs.CountAsync(j => j.Status == "pending" || j.Status == "processing", ct);

            long indexedMessages = 0;
            long totalChunks = 0;
            long embeddedChunks = 0;

            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            var shouldClose = conn.State != System.Data.ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync(ct);

            try
            {
                const string sql = """
                    SELECT
                        COUNT(DISTINCT message_id),
                        COUNT(*),
                        COUNT(*) FILTER (WHERE embedding IS NOT NULL)
                    FROM message_chunks
                    """;
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    indexedMessages = reader.GetInt64(0);
                    totalChunks = reader.GetInt64(1);
                    embeddedChunks = reader.GetInt64(2);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            return Results.Ok(new
            {
                totalMessages,
                indexedMessages,
                totalChunks,
                embeddedChunks,
                extractedAttachments,
                pendingAttachments,
                pendingJobs
            });
        });

        idx.MapPost("/batch", async (BatchIndexRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var limit = Math.Clamp(req.Limit, 1, 500);
            List<Guid> messageIds;

            if (req.ReindexExisting)
            {
                messageIds = await db.Messages
                    .AsNoTracking()
                    .Where(m => !m.IsTrashed)
                    .OrderByDescending(m => m.SentAt)
                    .Take(limit)
                    .Select(m => m.Id)
                    .ToListAsync(ct);
            }
            else
            {
                var conn = (NpgsqlConnection)db.Database.GetDbConnection();
                var shouldClose = conn.State != System.Data.ConnectionState.Open;
                if (shouldClose) await conn.OpenAsync(ct);

                messageIds = [];
                try
                {
                    const string sql = """
                        SELECT m."Id"
                        FROM messages m
                        WHERE NOT m."IsTrashed"
                          AND (
                              NOT EXISTS (SELECT 1 FROM message_chunks c WHERE c.message_id = m."Id")
                              OR EXISTS (SELECT 1 FROM attachments a WHERE a."MessageId" = m."Id" AND a."ExtractionStatus" = 'pending' AND NOT a."IsInline")
                          )
                        ORDER BY m."SentAt" DESC
                        LIMIT @lim
                        """;
                    await using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("lim", limit);
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        messageIds.Add(reader.GetGuid(0));
                    }
                }
                finally
                {
                    if (shouldClose) await conn.CloseAsync();
                }
            }

            foreach (var id in messageIds)
            {
                db.BackgroundJobs.Add(new BackgroundJob
                {
                    JobType = "index_message",
                    PayloadJson = JsonSerializer.Serialize(new { messageId = id, force = req.ReindexExisting })
                });
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { queued = messageIds.Count });
        });

        idx.MapPost("/thread/{threadId:guid}", async (
            Guid threadId,
            SignetDbContext db,
            EmbeddingService embedder,
            CancellationToken ct) =>
        {
            var messageIds = await db.Messages
                .AsNoTracking()
                .Where(m => m.ThreadId == threadId)
                .OrderBy(m => m.SentAt)
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (messageIds.Count == 0) return Results.NotFound();

            var results = new List<IndexMessageResult>();
            foreach (var id in messageIds)
            {
                var r = await embedder.IndexMessageAsync(id, force: true, ct);
                if (r is not null) results.Add(r);
            }

            return Results.Ok(new
            {
                threadId,
                indexedMessages = results.Count,
                extractedAttachments = results.Sum(r => r.AttachmentsExtracted),
                chunksStored = results.Sum(r => r.ChunksStored),
                vectorsStored = results.Sum(r => r.VectorsStored)
            });
        });
    }
}
