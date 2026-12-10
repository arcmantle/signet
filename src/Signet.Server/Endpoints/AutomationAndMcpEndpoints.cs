using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.Endpoints;

public static class AutomationAndMcpEndpoints
{
    public sealed record UpsertDigestScheduleRequest(
        string Name,
        string DigestType,
        int WindowHours,
        int IntervalHours,
        string? WebhookUrl,
        string? WebhookFormat,
        bool Enabled);

    public sealed record CreateApiTokenRequest(string Name);

    public static void MapPhase5AutomationAndMcpEndpoints(this WebApplication app, RouteGroupBuilder api)
    {
        // --- Scheduled Digests & Webhook Push (Discord / ntfy / Generic) ---
        var schedules = api.MapGroup("/digests/schedules");

        schedules.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.DigestSchedules
                .AsNoTracking()
                .OrderByDescending(s => s.CreatedAt)
                .ToListAsync(ct);
            return Results.Ok(list);
        });

        schedules.MapPost("/", async (UpsertDigestScheduleRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var interval = Math.Clamp(req.IntervalHours, 1, 24 * 30);
            var window = Math.Clamp(req.WindowHours, 1, 24 * 30);
            var schedule = new DigestSchedule
            {
                Name = string.IsNullOrWhiteSpace(req.Name) ? "Scheduled Digest" : req.Name.Trim(),
                DigestType = NormalizeDigestType(req.DigestType),
                WindowHours = window,
                IntervalHours = interval,
                WebhookUrl = (req.WebhookUrl ?? "").Trim(),
                WebhookFormat = NormalizeWebhookFormat(req.WebhookFormat),
                Enabled = req.Enabled,
                NextRunAt = DateTimeOffset.UtcNow.AddHours(interval)
            };

            db.DigestSchedules.Add(schedule);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/digests/schedules/{schedule.Id}", schedule);
        });

        schedules.MapPut("/{id:guid}", async (Guid id, UpsertDigestScheduleRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var schedule = await db.DigestSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (schedule is null) return Results.NotFound();

            var interval = Math.Clamp(req.IntervalHours, 1, 24 * 30);
            schedule.Name = string.IsNullOrWhiteSpace(req.Name) ? schedule.Name : req.Name.Trim();
            schedule.DigestType = NormalizeDigestType(req.DigestType);
            schedule.WindowHours = Math.Clamp(req.WindowHours, 1, 24 * 30);
            schedule.IntervalHours = interval;
            schedule.WebhookUrl = (req.WebhookUrl ?? "").Trim();
            schedule.WebhookFormat = NormalizeWebhookFormat(req.WebhookFormat);
            schedule.Enabled = req.Enabled;
            if (schedule.NextRunAt < DateTimeOffset.UtcNow)
            {
                schedule.NextRunAt = DateTimeOffset.UtcNow.AddHours(interval);
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(schedule);
        });

        schedules.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var schedule = await db.DigestSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (schedule is null) return Results.NotFound();

            db.DigestSchedules.Remove(schedule);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        schedules.MapPost("/{id:guid}/run", async (
            Guid id,
            SignetDbContext db,
            AiDraftAndInsightsService insights,
            IHttpClientFactory httpClientFactory,
            CancellationToken ct) =>
        {
            var schedule = await db.DigestSchedules.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (schedule is null) return Results.NotFound();

            var (digest, pushStatus) = await ExecuteScheduledDigestAsync(schedule, db, insights, httpClientFactory, ct);
            return Results.Ok(new
            {
                digest.Id,
                digest.Title,
                digest.MessageCount,
                pushStatus,
                schedule.LastRunAt,
                schedule.NextRunAt,
                schedule.LastStatus
            });
        });

        // --- Personal API Tokens (Read + Search + Drafts ONLY; human-only send guardrail enforced!) ---
        var tokens = api.MapGroup("/tokens");

        tokens.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.ApiTokens
                .AsNoTracking()
                .Where(t => t.RevokedAt == null)
                .OrderByDescending(t => t.CreatedAt)
                .Select(t => new
                {
                    t.Id,
                    t.Name,
                    t.TokenPrefix,
                    t.Scopes,
                    t.CreatedAt,
                    t.LastUsedAt
                })
                .ToListAsync(ct);

            return Results.Ok(list);
        });

        tokens.MapPost("/", async (CreateApiTokenRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var rawToken = GenerateApiToken();
            var entity = new ApiToken
            {
                Name = string.IsNullOrWhiteSpace(req.Name) ? "MCP Agent Token" : req.Name.Trim(),
                TokenPrefix = rawToken[..Math.Min(12, rawToken.Length)],
                TokenHash = HashToken(rawToken),
                Scopes = "read,search,draft"
            };

            db.ApiTokens.Add(entity);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/tokens/{entity.Id}", new
            {
                entity.Id,
                entity.Name,
                entity.TokenPrefix,
                entity.Scopes,
                entity.CreatedAt,
                Token = rawToken // Shown once!
            });
        });

        tokens.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var entity = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (entity is null) return Results.NotFound();

            entity.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // --- Built-in Model Context Protocol (MCP) Streamable HTTP Server (JSON-RPC 2.0) ---
        app.MapPost("/mcp", async (
            HttpContext httpCtx,
            SignetDbContext db,
            EmailSearchAndChatService searchAndChat,
            CancellationToken ct) =>
        {
            JsonDocument? doc = null;
            try
            {
                doc = await JsonDocument.ParseAsync(httpCtx.Request.Body, cancellationToken: ct);
            }
            catch
            {
                return Results.Json(McpError(null, -32700, "Parse error: invalid JSON."));
            }

            using (doc)
            {
                var root = doc.RootElement;
                JsonNode? idNode = root.TryGetProperty("id", out var idEl) ? JsonNode.Parse(idEl.GetRawText()) : null;
                var method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() ?? "" : "";
                var hasParams = root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object;

                if (method == "notifications/initialized")
                {
                    return Results.StatusCode(StatusCodes.Status202Accepted);
                }

                if (method == "initialize")
                {
                    return Results.Json(McpResult(idNode, new
                    {
                        protocolVersion = "2025-03-26",
                        capabilities = new { tools = new { listChanged = false } },
                        serverInfo = new { name = "signet-mail", version = "1.0.0" },
                        instructions = "Signet personal email archive MCP server. You can search, read, ask questions, inspect extracted records, and create local drafts. Sending emails is strictly human-only."
                    }));
                }

                if (method == "ping")
                {
                    return Results.Json(McpResult(idNode, new { }));
                }

                if (method == "tools/list")
                {
                    return Results.Json(McpResult(idNode, new { tools = GetMcpToolDefinitions() }));
                }

                if (method == "tools/call")
                {
                    if (!hasParams || !paramsEl.TryGetProperty("name", out var nameEl))
                    {
                        return Results.Json(McpError(idNode, -32602, "Missing tool name."));
                    }

                    var toolName = nameEl.GetString() ?? "";
                    var args = paramsEl.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object
                        ? argsEl
                        : default;

                    try
                    {
                        var resultObj = await ExecuteMcpToolAsync(toolName, args, db, searchAndChat, ct);
                        var text = JsonSerializer.Serialize(resultObj, new JsonSerializerOptions
                        {
                            WriteIndented = true,
                            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                        });
                        return Results.Json(McpResult(idNode, new
                        {
                            content = new[] { new { type = "text", text } },
                            isError = false
                        }));
                    }
                    catch (Exception ex)
                    {
                        return Results.Json(McpResult(idNode, new
                        {
                            content = new[] { new { type = "text", text = $"Error: {ex.Message}" } },
                            isError = true
                        }));
                    }
                }

                return Results.Json(McpError(idNode, -32601, $"Method not found: '{method}'"));
            }
        }).RequireAuthorization();
    }

    public static async Task<(EmailDigest Digest, string PushStatus)> ExecuteScheduledDigestAsync(
        DigestSchedule schedule,
        SignetDbContext db,
        AiDraftAndInsightsService insights,
        IHttpClientFactory httpClientFactory,
        CancellationToken ct)
    {
        var digest = await insights.GenerateDigestAsync(schedule.DigestType, schedule.WindowHours, ct);
        var pushStatus = "Digest generated (no webhook configured).";

        if (!string.IsNullOrWhiteSpace(schedule.WebhookUrl))
        {
            try
            {
                await PushDigestWebhookAsync(schedule.WebhookUrl, schedule.WebhookFormat, digest, httpClientFactory, ct);
                pushStatus = $"Pushed to {schedule.WebhookFormat} webhook.";
            }
            catch (Exception ex)
            {
                pushStatus = $"Digest generated, webhook failed: {ex.Message}";
            }
        }

        var now = DateTimeOffset.UtcNow;
        schedule.LastRunAt = now;
        schedule.NextRunAt = now.AddHours(Math.Max(1, schedule.IntervalHours));
        schedule.LastStatus = pushStatus;
        await db.SaveChangesAsync(ct);

        return (digest, pushStatus);
    }

    public static async Task PushDigestWebhookAsync(
        string webhookUrl,
        string format,
        EmailDigest digest,
        IHttpClientFactory httpClientFactory,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(webhookUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Webhook URL must be a valid http(s) URL.");
        }

        var http = httpClientFactory.CreateClient("SignetWebhook");
        using var req = new HttpRequestMessage(HttpMethod.Post, uri);

        switch (NormalizeWebhookFormat(format))
        {
            case "discord":
            {
                var desc = digest.MarkdownContent.Length > 3800
                    ? digest.MarkdownContent[..3800] + "\n…"
                    : digest.MarkdownContent;
                var payload = new
                {
                    content = $"**Signet Digest — {digest.Title}** ({digest.MessageCount} messages)",
                    embeds = new[]
                    {
                        new
                        {
                            title = digest.Title,
                            description = desc,
                            color = 14749261
                        }
                    }
                };
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                break;
            }

            case "ntfy":
            {
                var body = digest.MarkdownContent.Length > 3500
                    ? digest.MarkdownContent[..3500] + "\n…"
                    : digest.MarkdownContent;
                req.Headers.TryAddWithoutValidation("Title", $"Signet: {digest.Title}");
                req.Headers.TryAddWithoutValidation("Tags", "envelope,sparkles");
                req.Headers.TryAddWithoutValidation("Markdown", "yes");
                req.Content = new StringContent(body, Encoding.UTF8, "text/plain");
                break;
            }

            default:
            {
                var payload = new
                {
                    @event = "signet.digest",
                    digest.Id,
                    digest.Title,
                    digest.DigestType,
                    digest.WindowHours,
                    digest.MessageCount,
                    markdown = digest.MarkdownContent,
                    digest.CreatedAt
                };
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                break;
            }
        }

        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"HTTP {(int)res.StatusCode}: {err[..Math.Min(err.Length, 200)]}");
        }
    }

    public static object[] GetMcpToolDefinitions() =>
    [
        new
        {
            name = "search_emails",
            description = "Hybrid full-text + pgvector semantic search across the Signet email and attachment archive.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "Search query or natural language phrase." },
                    limit = new { type = "integer", description = "Max results (1-50, default 15)." }
                },
                required = new[] { "query" }
            }
        },
        new
        {
            name = "list_threads",
            description = "List email threads by view (inbox, unread, snoozed, starred, sent, archive, all), tag, or sender.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    view = new { type = "string", description = "View slug (default: inbox)." },
                    sender = new { type = "string", description = "Optional exact sender email address filter." },
                    tag = new { type = "string", description = "Optional tag slug filter." },
                    limit = new { type = "integer", description = "Max threads (1-50, default 20)." }
                }
            }
        },
        new
        {
            name = "get_thread",
            description = "Read the full messages, metadata, and attachment summaries for a specific thread ID.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    threadId = new { type = "string", description = "Thread UUID." }
                },
                required = new[] { "threadId" }
            }
        },
        new
        {
            name = "ask_emails",
            description = "Ask a natural-language question answered via RAG over the Signet email archive with citations.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    question = new { type = "string", description = "Question to answer from the email archive." }
                },
                required = new[] { "question" }
            }
        },
        new
        {
            name = "list_extracted_records",
            description = "List AI-extracted structured records (receipts, invoices, tasks, events, packages).",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    type = new { type = "string", description = "Optional type filter: receipt, invoice, task, event, package." },
                    status = new { type = "string", description = "Optional status filter: open, done, archived." },
                    limit = new { type = "integer", description = "Max records (1-100, default 25)." }
                }
            }
        },
        new
        {
            name = "create_draft",
            description = "Create a local email draft in Signet for human review. Never sends email directly.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    to = new { type = "array", items = new { type = "string" }, description = "Recipient email addresses." },
                    cc = new { type = "array", items = new { type = "string" }, description = "Optional CC email addresses." },
                    subject = new { type = "string", description = "Email subject." },
                    bodyText = new { type = "string", description = "Plain text body of the draft." },
                    replyToMessageId = new { type = "string", description = "Optional message UUID being replied to." }
                },
                required = new[] { "to", "subject", "bodyText" }
            }
        }
    ];

    private static async Task<object> ExecuteMcpToolAsync(
        string toolName,
        JsonElement args,
        SignetDbContext db,
        EmailSearchAndChatService searchAndChat,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case "search_emails":
            {
                var q = GetStringArg(args, "query");
                if (string.IsNullOrWhiteSpace(q)) throw new ArgumentException("query is required.");
                var limit = Math.Clamp(GetIntArg(args, "limit", 15), 1, 50);
                return await searchAndChat.HybridSearchAsync(q, mode: "hybrid", accountId: null, limit: limit, ct: ct);
            }

            case "list_threads":
            {
                var view = (GetStringArg(args, "view") ?? "inbox").Trim().ToLowerInvariant();
                var sender = GetStringArg(args, "sender");
                var tag = GetStringArg(args, "tag");
                var limit = Math.Clamp(GetIntArg(args, "limit", 20), 1, 50);
                var now = DateTimeOffset.UtcNow;

                IQueryable<EmailThread> q = db.Threads.AsNoTracking();
                if (!string.IsNullOrWhiteSpace(sender))
                {
                    var s = sender.Trim().ToLowerInvariant();
                    q = q.Where(t => t.Messages.Any(m => m.FromAddress.ToLower() == s));
                }
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    var slug = tag.Trim().ToLowerInvariant();
                    q = q.Where(t => t.Messages.Any(m => m.MessageTags.Any(mt => mt.Tag.Slug == slug)));
                }

                q = view switch
                {
                    "inbox" => q.Where(t => !t.IsArchived && !t.IsTrashed && (t.SnoozedUntil == null || t.SnoozedUntil <= now)),
                    "unread" => q.Where(t => t.UnreadCount > 0 && !t.IsTrashed),
                    "snoozed" => q.Where(t => !t.IsTrashed && t.SnoozedUntil != null && t.SnoozedUntil > now),
                    "starred" => q.Where(t => t.IsStarred && !t.IsTrashed),
                    "archive" => q.Where(t => t.IsArchived && !t.IsTrashed),
                    "all" => q.Where(t => !t.IsTrashed),
                    _ => q.Where(t => !t.IsArchived && !t.IsTrashed)
                };

                var items = await q
                    .OrderByDescending(t => t.LastMessageAt)
                    .Take(limit)
                    .Select(t => new
                    {
                        t.Id,
                        t.Subject,
                        t.Snippet,
                        t.AiSummary,
                        t.AiCategory,
                        t.AiPriority,
                        t.MessageCount,
                        t.UnreadCount,
                        t.IsStarred,
                        t.SnoozedUntil,
                        t.LastMessageAt
                    })
                    .ToListAsync(ct);

                return new { view, count = items.Count, threads = items };
            }

            case "get_thread":
            {
                var idStr = GetStringArg(args, "threadId");
                if (!Guid.TryParse(idStr, out var threadId)) throw new ArgumentException("Valid threadId UUID is required.");

                var thread = await db.Threads
                    .AsNoTracking()
                    .Include(t => t.Messages.OrderBy(m => m.SentAt))
                        .ThenInclude(m => m.Attachments)
                    .FirstOrDefaultAsync(t => t.Id == threadId, ct);

                if (thread is null) throw new InvalidOperationException("Thread not found.");

                return new
                {
                    thread.Id,
                    thread.Subject,
                    thread.AiSummary,
                    thread.AiCategory,
                    thread.AiPriority,
                    thread.SnoozedUntil,
                    messages = thread.Messages.OrderBy(m => m.SentAt).Select(m => new
                    {
                        m.Id,
                        m.Direction,
                        m.FromName,
                        m.FromAddress,
                        m.Subject,
                        m.SentAt,
                        bodyText = m.BodyText.Length > 12000 ? m.BodyText[..12000] + "\n… (truncated)" : m.BodyText,
                        attachments = m.Attachments.Select(a => new { a.FileName, a.ContentType, a.SizeBytes })
                    })
                };
            }

            case "ask_emails":
            {
                var question = GetStringArg(args, "question");
                if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("question is required.");
                return await searchAndChat.AskEmailAsync(new AskEmailRequest(question), ct);
            }

            case "list_extracted_records":
            {
                var type = GetStringArg(args, "type");
                var status = GetStringArg(args, "status");
                var limit = Math.Clamp(GetIntArg(args, "limit", 25), 1, 100);

                IQueryable<ExtractedRecord> q = db.ExtractedRecords.AsNoTracking();
                if (!string.IsNullOrWhiteSpace(type) && type != "all") q = q.Where(r => r.RecordType == type.ToLowerInvariant());
                if (!string.IsNullOrWhiteSpace(status) && status != "all") q = q.Where(r => r.Status == status.ToLowerInvariant());

                var records = await q
                    .OrderByDescending(r => r.CreatedAt)
                    .Take(limit)
                    .Select(r => new
                    {
                        r.Id,
                        r.ThreadId,
                        r.RecordType,
                        r.Title,
                        r.VendorOrParty,
                        r.Amount,
                        r.Currency,
                        r.DueOrEventDate,
                        r.Status
                    })
                    .ToListAsync(ct);

                return new { count = records.Count, records };
            }

            case "create_draft":
            {
                var to = GetStringListArg(args, "to");
                var cc = GetStringListArg(args, "cc");
                var subject = GetStringArg(args, "subject") ?? "(no subject)";
                var bodyText = GetStringArg(args, "bodyText") ?? "";
                if (to.Count == 0) throw new ArgumentException("At least one 'to' recipient is required.");

                Guid? replyToId = Guid.TryParse(GetStringArg(args, "replyToMessageId"), out var rId) ? rId : null;
                var account = await db.Accounts.AsNoTracking().OrderBy(a => a.CreatedAt).FirstOrDefaultAsync(ct)
                    ?? throw new InvalidOperationException("No email account configured in Signet.");

                var draft = new Draft
                {
                    AccountId = account.Id,
                    ReplyToMessageId = replyToId,
                    ToJson = JsonSerializer.Serialize(to),
                    CcJson = JsonSerializer.Serialize(cc),
                    BccJson = "[]",
                    Subject = subject,
                    BodyText = bodyText,
                    Source = "mcp_draft"
                };

                db.Drafts.Add(draft);
                await db.SaveChangesAsync(ct);
                return new
                {
                    saved = true,
                    draftId = draft.Id,
                    accountEmail = account.EmailAddress,
                    note = "Draft saved locally in Signet for human review (MCP tools never send email directly)."
                };
            }

            default:
                throw new InvalidOperationException($"Unknown MCP tool '{toolName}'.");
        }
    }

    public static string GenerateApiToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        var encoded = Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return $"sig_{encoded}";
    }

    public static string HashToken(string rawToken) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim())));

    public static string NormalizeDigestType(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "newsletter_rollup" => "newsletter_rollup",
        "action_items" => "action_items",
        _ => "daily_briefing"
    };

    public static string NormalizeWebhookFormat(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "discord" => "discord",
        "ntfy" => "ntfy",
        _ => "generic"
    };

    private static object McpResult(JsonNode? id, object result) => new { jsonrpc = "2.0", id, result };
    private static object McpError(JsonNode? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    private static string? GetStringArg(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static int GetIntArg(JsonElement args, string name, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)
            ? v
            : fallback;

    private static List<string> GetStringListArg(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        return el.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString()))
            .Select(x => x.GetString()!.Trim())
            .ToList();
    }
}
