using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Npgsql;
using NpgsqlTypes;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.AI;

public sealed record SearchHit(
    Guid ThreadId,
    Guid MessageId,
    Guid? AttachmentId,
    string? AttachmentName,
    string Subject,
    string From,
    DateTimeOffset SentAt,
    string Snippet,
    string MatchedIn,
    double HybridScore,
    double? VectorScore,
    double? FtsScore);

public sealed record HybridSearchResponse(
    string Query,
    string ModeUsed,
    string? EmbeddingModel,
    List<SearchHit> Hits);

public sealed record ChatHistoryTurn(string Role, string Content);

public sealed record AskEmailRequest(
    string Question,
    List<ChatHistoryTurn>? History = null,
    Guid? AccountId = null,
    int TopK = 8);

public sealed record ChatCitation(
    int Index,
    Guid ThreadId,
    Guid MessageId,
    string Subject,
    string From,
    DateTimeOffset SentAt,
    string Snippet,
    string? AttachmentName);

public sealed record AskEmailResponse(
    string Answer,
    List<ChatCitation> Citations,
    string ModelUsed,
    string SearchMode,
    int ExcludedSensitiveCount);

public sealed class EmailSearchAndChatService(
    SignetDbContext db,
    AiModelRouter router,
    EmbeddingService embeddingService,
    ILogger<EmailSearchAndChatService> logger)
{
    private const double RrfK = 60.0;

    public async Task<HybridSearchResponse> HybridSearchAsync(
        string query,
        string mode = "hybrid",
        Guid? accountId = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        var q = (query ?? "").Trim();
        limit = Math.Clamp(limit, 1, 50);
        if (string.IsNullOrWhiteSpace(q))
        {
            return new HybridSearchResponse(q, "fts", null, []);
        }

        mode = (mode ?? "hybrid").Trim().ToLowerInvariant();
        var useFts = mode != "semantic";
        var useSemantic = mode != "fts";

        var ftsHits = useFts ? await RunFtsSearchAsync(q, accountId, limit * 2, ct) : [];

        List<RawCandidate> vecHits = [];
        string? embeddingModelLabel = null;

        if (useSemantic)
        {
            var (embProfile, apiKey, _) = await router.ResolveEmbeddingProfileAsync(message: null, ct);
            if (embProfile is not null)
            {
                try
                {
                    var vecs = await embeddingService.GenerateEmbeddingsAsync(
                        embProfile.ProviderType,
                        embProfile.BaseUrl,
                        embProfile.ModelId,
                        apiKey,
                        [q],
                        ct);

                    if (vecs.Count > 0 && vecs[0].Length > 0)
                    {
                        embeddingModelLabel = $"{embProfile.ProviderType}:{embProfile.ModelId}";
                        vecHits = await RunVectorSearchAsync(vecs[0], embeddingModelLabel, accountId, limit * 2, ct);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Semantic vector search failed; falling back to FTS.");
                }
            }
        }

        var modeUsed = (ftsHits.Count > 0 || useFts) && vecHits.Count > 0
            ? "hybrid"
            : vecHits.Count > 0
                ? "semantic"
                : "fts";

        var merged = MergeWithRrf(ftsHits, vecHits, limit);
        return new HybridSearchResponse(q, modeUsed, embeddingModelLabel, merged);
    }

    public async Task<AskEmailResponse> AskEmailAsync(AskEmailRequest req, CancellationToken ct = default)
    {
        var question = (req.Question ?? "").Trim();
        if (string.IsNullOrWhiteSpace(question))
        {
            throw new ArgumentException("Question cannot be empty.");
        }

        var search = await HybridSearchAsync(question, mode: "hybrid", req.AccountId, Math.Clamp(req.TopK, 3, 15), ct);
        var settings = await router.GetSettingsAsync(ct);

        // Inspect sensitivity of retrieved messages
        var msgIds = search.Hits.Select(h => h.MessageId).Distinct().ToList();
        var msgsById = await db.Messages
            .AsNoTracking()
            .Where(m => msgIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, ct);

        var sensitiveIds = new HashSet<Guid>();
        foreach (var (id, msg) in msgsById)
        {
            if (AiModelRouter.EvaluateSensitivity(msg, settings).Tier == "sensitive")
            {
                sensitiveIds.Add(id);
            }
        }

        var (resolved, allowSensitive, error) = await router.ResolveChatForRagAsync(sensitiveIds.Count > 0, ct);
        if (resolved is null)
        {
            throw new InvalidOperationException(error ?? "No AI chat model configured.");
        }

        var excludedSensitive = 0;
        var filteredHits = new List<SearchHit>();
        foreach (var hit in search.Hits)
        {
            if (!allowSensitive && sensitiveIds.Contains(hit.MessageId))
            {
                excludedSensitive++;
                continue;
            }
            filteredHits.Add(hit);
        }

        var citations = new List<ChatCitation>();
        var contextBuilder = new StringBuilder();

        for (var i = 0; i < filteredHits.Count; i++)
        {
            var h = filteredHits[i];
            var idx = i + 1;
            citations.Add(new ChatCitation(
                idx,
                h.ThreadId,
                h.MessageId,
                h.Subject,
                h.From,
                h.SentAt,
                TrimSnippet(h.Snippet, 280),
                h.AttachmentName));

            contextBuilder.AppendLine($"[{idx}] Date: {h.SentAt:yyyy-MM-dd HH:mm} UTC | From: {h.From} | Subject: {h.Subject}");
            if (!string.IsNullOrWhiteSpace(h.AttachmentName))
            {
                contextBuilder.AppendLine($"Attachment: {h.AttachmentName}");
            }
            contextBuilder.AppendLine(TrimSnippet(h.Snippet, 1400));
            contextBuilder.AppendLine("---");
        }

        var systemPrompt = """
            You are Signet, a private personal email assistant answering questions strictly from the user's retrieved email archive and attachments.
            Rules:
            - Cite supporting emails inline using square brackets like [1] or [2].
            - Be concise, accurate, and directly answer the user's question (include dates, amounts, names, tracking numbers when present).
            - If the retrieved emails do not contain enough information to answer, clearly say so instead of guessing.
            """;

        var chatMessages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt)
        };

        if (req.History is { Count: > 0 })
        {
            foreach (var turn in req.History.TakeLast(6))
            {
                var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : ChatRole.User;
                chatMessages.Add(new ChatMessage(role, turn.Content));
            }
        }

        var userPrompt = filteredHits.Count == 0
            ? $"User question: {question}\n\nNo matching emails or attachments were found in the archive for this query."
            : $"Retrieved email excerpts:\n\n{contextBuilder}\n\nUser question: {question}";

        chatMessages.Add(new ChatMessage(ChatRole.User, userPrompt));

        var response = await resolved.Client.GetResponseAsync(
            chatMessages,
            new ChatOptions { Temperature = 0.2f, MaxOutputTokens = 900 },
            ct);

        return new AskEmailResponse(
            Answer: response.Text.Trim(),
            Citations: citations,
            ModelUsed: $"{resolved.Profile.Name} ({resolved.Profile.ModelId})",
            SearchMode: search.ModeUsed,
            ExcludedSensitiveCount: excludedSensitive);
    }

    public sealed record RawCandidate(
        Guid ThreadId,
        Guid MessageId,
        Guid? AttachmentId,
        string? AttachmentName,
        string Subject,
        string From,
        DateTimeOffset SentAt,
        string Snippet,
        string Source,
        double Score);

    private async Task<List<RawCandidate>> RunFtsSearchAsync(
        string query,
        Guid? accountId,
        int limit,
        CancellationToken ct)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        var shouldClose = conn.State != System.Data.ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);

        try
        {
            const string sql = """
                WITH msg_hits AS (
                    SELECT
                        m."ThreadId" AS thread_id,
                        m."Id" AS message_id,
                        NULL::uuid AS attachment_id,
                        NULL::text AS attachment_name,
                        m."Subject" AS subject,
                        CASE WHEN m."FromName" <> '' THEN m."FromName" ELSE m."FromAddress" END AS sender,
                        m."SentAt" AS sent_at,
                        COALESCE(NULLIF(m."BodyText", ''), m."Snippet") AS snippet,
                        'body'::text AS source,
                        GREATEST(
                            ts_rank_cd(
                                to_tsvector('english', coalesce(m."Subject", '') || ' ' || coalesce(m."FromName", '') || ' ' || coalesce(m."FromAddress", '') || ' ' || coalesce(m."BodyText", '')),
                                plainto_tsquery('english', @q)
                            ),
                            CASE WHEN m."Subject" ILIKE @like OR m."FromAddress" ILIKE @like OR m."FromName" ILIKE @like THEN 0.15 ELSE 0.0 END
                        )::double precision AS score
                    FROM messages m
                    WHERE NOT m."IsTrashed"
                      AND (@acc IS NULL OR m."AccountId" = @acc)
                      AND (
                          to_tsvector('english', coalesce(m."Subject", '') || ' ' || coalesce(m."FromName", '') || ' ' || coalesce(m."FromAddress", '') || ' ' || coalesce(m."BodyText", ''))
                              @@ plainto_tsquery('english', @q)
                          OR m."Subject" ILIKE @like
                          OR m."FromAddress" ILIKE @like
                          OR m."FromName" ILIKE @like
                      )
                ),
                att_hits AS (
                    SELECT
                        m."ThreadId" AS thread_id,
                        m."Id" AS message_id,
                        a."Id" AS attachment_id,
                        a."FileName" AS attachment_name,
                        m."Subject" AS subject,
                        CASE WHEN m."FromName" <> '' THEN m."FromName" ELSE m."FromAddress" END AS sender,
                        m."SentAt" AS sent_at,
                        a."ExtractedText" AS snippet,
                        'attachment'::text AS source,
                        GREATEST(
                            ts_rank_cd(to_tsvector('english', coalesce(a."ExtractedText", '')), plainto_tsquery('english', @q)),
                            CASE WHEN a."FileName" ILIKE @like THEN 0.2 ELSE 0.0 END
                        )::double precision AS score
                    FROM attachments a
                    JOIN messages m ON m."Id" = a."MessageId"
                    WHERE NOT m."IsTrashed"
                      AND (@acc IS NULL OR m."AccountId" = @acc)
                      AND (
                          (a."ExtractedText" IS NOT NULL AND to_tsvector('english', a."ExtractedText") @@ plainto_tsquery('english', @q))
                          OR a."FileName" ILIKE @like
                      )
                )
                SELECT * FROM (
                    SELECT * FROM msg_hits
                    UNION ALL
                    SELECT * FROM att_hits
                ) combined
                ORDER BY score DESC, sent_at DESC
                LIMIT @lim
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("q", query);
            cmd.Parameters.AddWithValue("like", $"%{query}%");
            cmd.Parameters.Add(new NpgsqlParameter("acc", NpgsqlDbType.Uuid) { Value = (object?)accountId ?? DBNull.Value });
            cmd.Parameters.AddWithValue("lim", limit);

            var list = new List<RawCandidate>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new RawCandidate(
                    ThreadId: reader.GetGuid(0),
                    MessageId: reader.GetGuid(1),
                    AttachmentId: reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    AttachmentName: reader.IsDBNull(3) ? null : reader.GetString(3),
                    Subject: reader.GetString(4),
                    From: reader.GetString(5),
                    SentAt: reader.GetFieldValue<DateTimeOffset>(6),
                    Snippet: reader.IsDBNull(7) ? "" : reader.GetString(7),
                    Source: reader.GetString(8),
                    Score: reader.GetDouble(9)));
            }
            return list;
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    private async Task<List<RawCandidate>> RunVectorSearchAsync(
        float[] queryVector,
        string embeddingModel,
        Guid? accountId,
        int limit,
        CancellationToken ct)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        var shouldClose = conn.State != System.Data.ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);

        try
        {
            var vecLiteral = EmbeddingService.FormatVectorLiteral(queryVector);
            const string sql = """
                SELECT
                    m."ThreadId" AS thread_id,
                    m."Id" AS message_id,
                    c.attachment_id,
                    a."FileName" AS attachment_name,
                    m."Subject" AS subject,
                    CASE WHEN m."FromName" <> '' THEN m."FromName" ELSE m."FromAddress" END AS sender,
                    m."SentAt" AS sent_at,
                    c.content AS snippet,
                    CASE WHEN c.attachment_id IS NOT NULL THEN 'attachment' ELSE 'body' END AS source,
                    (1.0 - (c.embedding <=> CAST(@vec AS vector)))::double precision AS score
                FROM message_chunks c
                JOIN messages m ON m."Id" = c.message_id
                LEFT JOIN attachments a ON a."Id" = c.attachment_id
                WHERE NOT m."IsTrashed"
                  AND c.embedding IS NOT NULL
                  AND c.embedding_model = @model
                  AND c.embedding_dim = @dim
                  AND (@acc IS NULL OR m."AccountId" = @acc)
                ORDER BY c.embedding <=> CAST(@vec AS vector) ASC
                LIMIT @lim
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("vec", vecLiteral);
            cmd.Parameters.AddWithValue("model", embeddingModel);
            cmd.Parameters.AddWithValue("dim", queryVector.Length);
            cmd.Parameters.Add(new NpgsqlParameter("acc", NpgsqlDbType.Uuid) { Value = (object?)accountId ?? DBNull.Value });
            cmd.Parameters.AddWithValue("lim", limit);

            var list = new List<RawCandidate>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new RawCandidate(
                    ThreadId: reader.GetGuid(0),
                    MessageId: reader.GetGuid(1),
                    AttachmentId: reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    AttachmentName: reader.IsDBNull(3) ? null : reader.GetString(3),
                    Subject: reader.GetString(4),
                    From: reader.GetString(5),
                    SentAt: reader.GetFieldValue<DateTimeOffset>(6),
                    Snippet: reader.IsDBNull(7) ? "" : reader.GetString(7),
                    Source: reader.GetString(8),
                    Score: reader.GetDouble(9)));
            }
            return list;
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    public static List<SearchHit> MergeWithRrf(
        List<RawCandidate> fts,
        List<RawCandidate> vec,
        int limit)
    {
        var byKey = new Dictionary<(Guid MessageId, Guid? AttachmentId), (RawCandidate Base, double Rrf, double? Vec, double? Fts, HashSet<string> Sources)>();

        for (var i = 0; i < fts.Count; i++)
        {
            var c = fts[i];
            var key = (c.MessageId, c.AttachmentId);
            var contrib = 1.0 / (RrfK + i + 1);
            if (!byKey.TryGetValue(key, out var entry))
            {
                byKey[key] = (c, contrib, null, c.Score, [c.Source]);
            }
            else
            {
                entry.Sources.Add(c.Source);
                byKey[key] = (entry.Base, entry.Rrf + contrib, entry.Vec, Math.Max(entry.Fts ?? 0, c.Score), entry.Sources);
            }
        }

        for (var i = 0; i < vec.Count; i++)
        {
            var c = vec[i];
            var key = (c.MessageId, c.AttachmentId);
            var contrib = 1.0 / (RrfK + i + 1);
            if (!byKey.TryGetValue(key, out var entry))
            {
                byKey[key] = (c, contrib, c.Score, null, [c.Source]);
            }
            else
            {
                entry.Sources.Add(c.Source);
                // Prefer chunk snippet from vector match since it's localized around the semantic hit
                byKey[key] = (c, entry.Rrf + contrib, Math.Max(entry.Vec ?? 0, c.Score), entry.Fts, entry.Sources);
            }
        }

        return byKey.Values
            .OrderByDescending(x => x.Rrf)
            .ThenByDescending(x => x.Base.SentAt)
            .Take(limit)
            .Select(x => new SearchHit(
                ThreadId: x.Base.ThreadId,
                MessageId: x.Base.MessageId,
                AttachmentId: x.Base.AttachmentId,
                AttachmentName: x.Base.AttachmentName,
                Subject: x.Base.Subject,
                From: x.Base.From,
                SentAt: x.Base.SentAt,
                Snippet: TrimSnippet(x.Base.Snippet, 600),
                MatchedIn: x.Sources.Count > 1 ? "both" : x.Sources.First(),
                HybridScore: Math.Round(x.Rrf, 5),
                VectorScore: x.Vec is double vs ? Math.Round(vs, 4) : null,
                FtsScore: x.Fts is double fs ? Math.Round(fs, 4) : null))
            .ToList();
    }

    private static string TrimSnippet(string text, int max)
    {
        var clean = (text ?? "").Trim();
        return clean.Length <= max ? clean : clean[..max] + "…";
    }
}
