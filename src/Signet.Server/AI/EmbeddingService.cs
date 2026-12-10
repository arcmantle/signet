using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Services;

namespace Signet.Server.AI;

public sealed record IndexMessageResult(
    Guid MessageId,
    int AttachmentsExtracted,
    int ChunksStored,
    int VectorsStored,
    string? EmbeddingModel,
    string? Note = null);

public sealed record EmbeddingTestResult(bool Success, string Message, long LatencyMs, int? Dimensions = null);

public sealed class EmbeddingService(
    SignetDbContext db,
    AiModelRouter router,
    AttachmentExtractorService attachmentExtractor,
    IHttpClientFactory httpClientFactory,
    ILogger<EmbeddingService> logger)
{
    public async Task<IndexMessageResult?> IndexMessageAsync(Guid messageId, bool force = false, CancellationToken ct = default)
    {
        var extractedCount = await attachmentExtractor.ExtractForMessageAsync(messageId, force, ct);

        var message = await db.Messages
            .AsNoTracking()
            .Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId, ct);

        if (message is null) return null;

        var fromLabel = string.IsNullOrWhiteSpace(message.FromName)
            ? message.FromAddress
            : $"{message.FromName} <{message.FromAddress}>";

        var extractedAttachments = message.Attachments
            .Where(a => !string.IsNullOrWhiteSpace(a.ExtractedText))
            .Select(a => (a.Id, a.FileName, a.ExtractedText!))
            .ToList();

        var chunks = TextChunker.BuildMessageChunks(
            fromLabel,
            message.Subject,
            message.SentAt,
            message.BodyText,
            extractedAttachments);

        var (profile, apiKey, skippedReason) = await router.ResolveEmbeddingProfileAsync(message, ct);

        List<float[]>? vectors = null;
        string modelLabel = "fts-only";
        int? dim = null;
        string? note = skippedReason;

        if (profile is not null && chunks.Count > 0)
        {
            try
            {
                vectors = await GenerateEmbeddingsAsync(
                    profile.ProviderType,
                    profile.BaseUrl,
                    profile.ModelId,
                    apiKey,
                    chunks.Select(c => c.Content).ToList(),
                    ct);
                modelLabel = $"{profile.ProviderType}:{profile.ModelId}";
                dim = vectors.FirstOrDefault()?.Length;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Embedding generation failed for message {MessageId}; storing FTS chunks without vectors.", messageId);
                note = $"Embedding error: {ex.Message}";
                vectors = null;
            }
        }

        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        var shouldClose = conn.State != System.Data.ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);

        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct);

            await using (var del = new NpgsqlCommand("DELETE FROM message_chunks WHERE message_id = @mid", conn, tx))
            {
                del.Parameters.AddWithValue("mid", messageId);
                await del.ExecuteNonQueryAsync(ct);
            }

            var storedVectors = 0;
            for (var i = 0; i < chunks.Count; i++)
            {
                var chunk = chunks[i];
                var vec = (vectors is not null && i < vectors.Count && vectors[i].Length > 0) ? vectors[i] : null;
                var vecLiteral = vec is not null ? FormatVectorLiteral(vec) : null;
                if (vec is not null) storedVectors++;

                const string insertSql = """
                    INSERT INTO message_chunks (id, message_id, attachment_id, chunk_index, content, embedding_model, embedding_dim, embedding, created_at)
                    VALUES (@id, @mid, @aid, @idx, @content, @model, @dim, CAST(@vec AS vector), now())
                    """;

                await using var ins = new NpgsqlCommand(insertSql, conn, tx);
                ins.Parameters.AddWithValue("id", Guid.NewGuid());
                ins.Parameters.AddWithValue("mid", messageId);
                ins.Parameters.Add(new NpgsqlParameter("aid", NpgsqlDbType.Uuid) { Value = (object?)chunk.AttachmentId ?? DBNull.Value });
                ins.Parameters.AddWithValue("idx", chunk.Index);
                ins.Parameters.AddWithValue("content", chunk.Content);
                ins.Parameters.AddWithValue("model", modelLabel);
                ins.Parameters.Add(new NpgsqlParameter("dim", NpgsqlDbType.Integer) { Value = (object?)(vec?.Length ?? dim) ?? DBNull.Value });
                ins.Parameters.Add(new NpgsqlParameter("vec", NpgsqlDbType.Text) { Value = (object?)vecLiteral ?? DBNull.Value });
                await ins.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);

            return new IndexMessageResult(
                messageId,
                extractedCount,
                chunks.Count,
                storedVectors,
                vectors is not null ? modelLabel : null,
                note);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    public async Task<EmbeddingTestResult> TestEmbeddingProfileAsync(
        string providerType,
        string baseUrl,
        string modelId,
        string? plaintextApiKey,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var resolvedUrl = AiModelRouter.ResolveDefaultBaseUrl(providerType, baseUrl);
            var vecs = await GenerateEmbeddingsAsync(providerType, resolvedUrl, modelId, plaintextApiKey, ["Signet email search test"], ct);
            sw.Stop();
            var dims = vecs.FirstOrDefault()?.Length ?? 0;
            return new EmbeddingTestResult(true, $"Connected to {modelId} ({dims} dimensions) in {sw.ElapsedMilliseconds}ms.", sw.ElapsedMilliseconds, dims);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new EmbeddingTestResult(false, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<List<float[]>> GenerateEmbeddingsAsync(
        string providerType,
        string baseUrl,
        string modelId,
        string? apiKey,
        List<string> inputs,
        CancellationToken ct = default)
    {
        if (inputs.Count == 0) return [];

        var endpoint = BuildEmbeddingsEndpoint(baseUrl);
        var http = httpClientFactory.CreateClient("SignetAi");

        var payload = new JsonObject
        {
            ["model"] = modelId,
            ["input"] = new JsonArray(inputs.Select(s => JsonValue.Create(s)).ToArray())
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);

        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Embedding provider ({providerType}) error {(int)res.StatusCode}: {body[..Math.Min(body.Length, 400)]}");
        }

        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        var indexed = new List<(int Index, float[] Vector)>();
        var fallbackIdx = 0;
        foreach (var item in data.EnumerateArray())
        {
            var idx = item.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : fallbackIdx;
            fallbackIdx++;
            var emb = item.GetProperty("embedding");
            var arr = new float[emb.GetArrayLength()];
            var j = 0;
            foreach (var v in emb.EnumerateArray())
            {
                arr[j++] = v.GetSingle();
            }
            indexed.Add((idx, arr));
        }

        return indexed.OrderBy(x => x.Index).Select(x => x.Vector).ToList();
    }

    public static string FormatVectorLiteral(float[] vector)
    {
        var sb = new StringBuilder(vector.Length * 10 + 2);
        sb.Append('[');
        for (var i = 0; i < vector.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(vector[i].ToString("G7", CultureInfo.InvariantCulture));
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static string BuildEmbeddingsEndpoint(string rawBase)
    {
        var trimmed = rawBase.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
        {
            return $"{trimmed}/embeddings";
        }
        return $"{trimmed}/v1/embeddings";
    }
}
