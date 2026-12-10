using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Signet.Server.Data;
using Signet.Server.Services;

namespace Signet.Server.Endpoints;

public static partial class SenderEndpoints
{
    public sealed record UnsubscribeInfo(
        bool HasUnsubscribe,
        string? HttpUrl,
        string? Mailto,
        bool SupportsOneClickPost);

    public sealed record SenderUnsubscribeRequest(string FromAddress);
    public sealed record SenderBulkActionRequest(string FromAddress, string Action); // archive_all | mark_read_all | trash_all

    public static void MapSenderEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/senders");

        group.MapGet("/", async (
            SignetDbContext db,
            string? q,
            string? sort,
            bool onlyNewsletters = false,
            int limit = 60,
            int offset = 0,
            CancellationToken ct = default) =>
        {
            limit = Math.Clamp(limit, 1, 200);
            offset = Math.Max(0, offset);
            var search = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";

            var orderClause = (sort ?? "count").Trim().ToLowerInvariant() switch
            {
                "size" => "total_size_bytes DESC, message_count DESC",
                "recent" => "last_sent_at DESC, message_count DESC",
                "unread" => "unread_count DESC, message_count DESC",
                _ => "message_count DESC, total_size_bytes DESC"
            };

            var userSettings = await SettingsEndpoints.GetOrCreateAsync(db, ct);
            var trustedDomains = new HashSet<string>(
                SettingsEndpoints.ParseDomains(userSettings.TrustedImageDomainsJson),
                StringComparer.OrdinalIgnoreCase);

            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
            {
                await conn.OpenAsync(ct);
            }

            var sql = $"""
                WITH grouped AS (
                    SELECT
                        lower(trim("FromAddress")) AS from_address,
                        coalesce((array_agg("FromName" ORDER BY "SentAt" DESC) FILTER (WHERE "FromName" IS NOT NULL AND trim("FromName") <> ''))[1], '') AS from_name,
                        count(*)::int AS message_count,
                        count(*) FILTER (WHERE NOT "IsRead" AND NOT "IsTrashed")::int AS unread_count,
                        coalesce(sum("EmlSizeBytes"), 0)::bigint AS total_size_bytes,
                        max("SentAt") AS last_sent_at,
                        (array_agg("HeadersJson"->>'List-Unsubscribe' ORDER BY "SentAt" DESC) FILTER (WHERE "HeadersJson" ? 'List-Unsubscribe'))[1] AS list_unsub,
                        (array_agg("HeadersJson"->>'List-Unsubscribe-Post' ORDER BY "SentAt" DESC) FILTER (WHERE "HeadersJson" ? 'List-Unsubscribe-Post'))[1] AS list_unsub_post
                    FROM messages
                    WHERE NOT "IsTrashed"
                      AND "Direction" = 'inbound'
                      AND "FromAddress" IS NOT NULL
                      AND trim("FromAddress") <> ''
                    GROUP BY lower(trim("FromAddress"))
                ),
                filtered AS (
                    SELECT *
                    FROM grouped
                    WHERE (@onlyNews = false OR list_unsub IS NOT NULL)
                      AND (@search IS NULL OR from_address ILIKE @search OR from_name ILIKE @search)
                )
                SELECT
                    from_address,
                    from_name,
                    message_count,
                    unread_count,
                    total_size_bytes,
                    last_sent_at,
                    list_unsub,
                    list_unsub_post,
                    count(*) OVER()::int AS total_senders
                FROM filtered
                ORDER BY {orderClause}
                LIMIT @lim OFFSET @off;
                """;

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.Add(new NpgsqlParameter("@onlyNews", NpgsqlDbType.Boolean) { Value = onlyNewsletters });
            cmd.Parameters.Add(new NpgsqlParameter("@search", NpgsqlDbType.Text) { Value = (object?)search ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("@lim", NpgsqlDbType.Integer) { Value = limit });
            cmd.Parameters.Add(new NpgsqlParameter("@off", NpgsqlDbType.Integer) { Value = offset });

            var items = new List<object>();
            var totalSenders = 0;

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var fromAddress = reader.GetString(0);
                var fromName = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var msgCount = reader.GetInt32(2);
                var unreadCount = reader.GetInt32(3);
                var totalSize = reader.GetInt64(4);
                var lastSentAt = reader.GetFieldValue<DateTimeOffset>(5);
                var listUnsub = reader.IsDBNull(6) ? null : reader.GetString(6);
                var listUnsubPost = reader.IsDBNull(7) ? null : reader.GetString(7);
                totalSenders = reader.GetInt32(8);

                var unsub = ParseListUnsubscribe(listUnsub, listUnsubPost);
                var domain = SettingsEndpoints.NormalizeDomain(fromAddress);

                items.Add(new
                {
                    fromAddress,
                    fromName = string.IsNullOrWhiteSpace(fromName) ? fromAddress : fromName,
                    domain,
                    messageCount = msgCount,
                    unreadCount,
                    totalSizeBytes = totalSize,
                    lastSentAt,
                    hasUnsubscribe = unsub.HasUnsubscribe,
                    unsubscribeUrl = unsub.HttpUrl,
                    unsubscribeMailto = unsub.Mailto,
                    supportsOneClickPost = unsub.SupportsOneClickPost,
                    isImageTrusted = !string.IsNullOrWhiteSpace(domain) && trustedDomains.Contains(domain)
                });
            }

            return Results.Ok(new { total = totalSenders, limit, offset, hasMore = offset + items.Count < totalSenders, items });
        });

        group.MapPost("/unsubscribe", async (
            SenderUnsubscribeRequest req,
            SignetDbContext db,
            IHttpClientFactory httpClientFactory,
            CancellationToken ct) =>
        {
            var addr = (req.FromAddress ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(addr))
            {
                return Results.BadRequest(new { error = "fromAddress is required." });
            }

            var latestHeaders = await db.Messages
                .AsNoTracking()
                .Where(m => m.FromAddress.ToLower() == addr && m.HeadersJson.Contains("List-Unsubscribe"))
                .OrderByDescending(m => m.SentAt)
                .Select(m => m.HeadersJson)
                .FirstOrDefaultAsync(ct);

            if (string.IsNullOrWhiteSpace(latestHeaders))
            {
                return Results.NotFound(new { error = "No List-Unsubscribe header found for this sender." });
            }

            string? unsubHeader = null;
            string? unsubPostHeader = null;
            using (var doc = System.Text.Json.JsonDocument.Parse(latestHeaders))
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("List-Unsubscribe", StringComparison.OrdinalIgnoreCase))
                        unsubHeader = prop.Value.GetString();
                    else if (prop.Name.Equals("List-Unsubscribe-Post", StringComparison.OrdinalIgnoreCase))
                        unsubPostHeader = prop.Value.GetString();
                }
            }

            var info = ParseListUnsubscribe(unsubHeader, unsubPostHeader);
            if (!info.HasUnsubscribe)
            {
                return Results.BadRequest(new { error = "Could not parse a valid unsubscribe URL or mailto address." });
            }

            // RFC 8058 One-Click Unsubscribe POST (strictly HTTPS + public IP check to prevent SSRF)
            if (info.SupportsOneClickPost && !string.IsNullOrWhiteSpace(info.HttpUrl))
            {
                if (!await IsSafePublicHttpsUrlAsync(info.HttpUrl, ct))
                {
                    return Results.BadRequest(new { error = "Blocked unsafe or non-public unsubscribe URL." });
                }

                try
                {
                    var http = httpClientFactory.CreateClient("SignetWebhook");
                    using var postReq = new HttpRequestMessage(HttpMethod.Post, info.HttpUrl)
                    {
                        Content = new StringContent("List-Unsubscribe=One-Click", Encoding.UTF8, "application/x-www-form-urlencoded")
                    };
                    using var res = await http.SendAsync(postReq, ct);
                    return Results.Ok(new
                    {
                        executed = res.IsSuccessStatusCode,
                        method = "one_click_post",
                        statusCode = (int)res.StatusCode,
                        url = info.HttpUrl,
                        mailto = info.Mailto,
                        message = res.IsSuccessStatusCode
                            ? $"RFC 8058 one-click unsubscribe accepted (HTTP {(int)res.StatusCode})."
                            : $"Server returned HTTP {(int)res.StatusCode}; you can open the unsubscribe link manually."
                    });
                }
                catch (Exception ex)
                {
                    return Results.Ok(new
                    {
                        executed = false,
                        method = "manual_link",
                        url = info.HttpUrl,
                        mailto = info.Mailto,
                        message = $"One-click POST failed ({ex.Message}); open the unsubscribe link manually."
                    });
                }
            }

            return Results.Ok(new
            {
                executed = false,
                method = !string.IsNullOrWhiteSpace(info.HttpUrl) ? "manual_link" : "mailto",
                url = info.HttpUrl,
                mailto = info.Mailto,
                message = !string.IsNullOrWhiteSpace(info.HttpUrl)
                    ? "Sender requires web confirmation — opening unsubscribe link."
                    : $"Sender uses email unsubscribe: {info.Mailto}"
            });
        });

        group.MapPost("/bulk-action", async (
            SenderBulkActionRequest req,
            SignetDbContext db,
            MessageIngestionService ingestion,
            CancellationToken ct) =>
        {
            var addr = (req.FromAddress ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(addr))
            {
                return Results.BadRequest(new { error = "fromAddress is required." });
            }

            var action = (req.Action ?? "").Trim().ToLowerInvariant();
            if (action is not ("archive_all" or "mark_read_all" or "trash_all"))
            {
                return Results.BadRequest(new { error = "Action must be archive_all, mark_read_all, or trash_all." });
            }

            var affectedThreadIds = await db.Messages
                .AsNoTracking()
                .Where(m => !m.IsTrashed && m.FromAddress.ToLower() == addr)
                .Select(m => m.ThreadId)
                .Distinct()
                .ToListAsync(ct);

            if (affectedThreadIds.Count == 0)
            {
                return Results.Ok(new { updatedMessages = 0, updatedThreads = 0 });
            }

            var updated = action switch
            {
                "archive_all" => await db.Messages
                    .Where(m => !m.IsTrashed && m.FromAddress.ToLower() == addr)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsArchived, true).SetProperty(m => m.IsRead, true), ct),
                "mark_read_all" => await db.Messages
                    .Where(m => !m.IsTrashed && m.FromAddress.ToLower() == addr)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsRead, true), ct),
                "trash_all" => await db.Messages
                    .Where(m => !m.IsTrashed && m.FromAddress.ToLower() == addr)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsTrashed, true), ct),
                _ => 0
            };

            // Refresh rollups in chunks of 200 to stay fast and memory-safe even for high-volume senders
            for (var i = 0; i < affectedThreadIds.Count; i += 200)
            {
                var chunk = affectedThreadIds.GetRange(i, Math.Min(200, affectedThreadIds.Count - i));
                await ingestion.RefreshThreadRollupsBatchAsync(chunk, ct);
                db.ChangeTracker.Clear();
            }

            return Results.Ok(new { updatedMessages = updated, updatedThreads = affectedThreadIds.Count });
        });
    }

    public static UnsubscribeInfo ParseListUnsubscribe(string? listUnsubscribe, string? listUnsubscribePost)
    {
        if (string.IsNullOrWhiteSpace(listUnsubscribe))
        {
            return new UnsubscribeInfo(false, null, null, false);
        }

        string? httpUrl = null;
        string? mailto = null;

        var matches = AngleBracketUriRegex().Matches(listUnsubscribe);
        IEnumerable<string> candidates = matches.Count > 0
            ? matches.Select(m => m.Groups[1].Value.Trim())
            : listUnsubscribe.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var raw in candidates)
        {
            if (httpUrl is null && (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                httpUrl = raw;
            }
            else if (mailto is null && raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                mailto = raw;
            }
        }

        var supportsOneClick =
            !string.IsNullOrWhiteSpace(httpUrl) &&
            httpUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(listUnsubscribePost) &&
            listUnsubscribePost.Contains("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase);

        var hasAny = !string.IsNullOrWhiteSpace(httpUrl) || !string.IsNullOrWhiteSpace(mailto);
        return new UnsubscribeInfo(hasAny, httpUrl, mailto, supportsOneClick);
    }

    private static async Task<bool> IsSafePublicHttpsUrlAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;
        if (string.IsNullOrWhiteSpace(uri.Host) || uri.IsLoopback)
            return false;

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct);
            if (addresses.Length == 0) return false;

            foreach (var ip in addresses)
            {
                if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                    return false;

                var bytes = ip.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    // Block RFC1918, 127/8, 169.254/16, 100.64/10 (CGNAT/Tailscale), 0/8
                    if (bytes[0] == 10 ||
                        bytes[0] == 127 ||
                        bytes[0] == 0 ||
                        (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                        (bytes[0] == 192 && bytes[1] == 168) ||
                        (bytes[0] == 169 && bytes[1] == 254) ||
                        (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"<([^>]+)>")]
    private static partial Regex AngleBracketUriRegex();
}
