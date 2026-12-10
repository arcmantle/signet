using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Security;
using Signet.Server.Services;

namespace Signet.Server.Endpoints;

public static class InsightsAndDomainEndpoints
{
    public sealed record CreateCustomDomainRequest(
        string DisplayName,
        string EmailAddress,
        string OutboundMode, // resend | smtp | inbound_only
        string? ResendApiKey = null,
        string? SmtpHost = null,
        int? SmtpPort = null,
        string? SmtpUsername = null,
        string? SmtpPassword = null);

    public sealed record DraftReplyRequest(string? Guidance = null);
    public sealed record UpdateRecordStatusRequest(string Status);
    public sealed record BatchExtractRequest(int Limit = 25);
    public sealed record GenerateDigestRequest(string DigestType = "daily_briefing", int WindowHours = 24);

    public static void MapPhase4Endpoints(this WebApplication app, RouteGroupBuilder api)
    {
        // --- Public (secret-authenticated) Inbound Email Webhook for Custom Domains / Cloudflare Email Workers ---
        app.MapPost("/api/webhooks/inbound/{accountId:guid}", async (
            Guid accountId,
            HttpRequest request,
            SignetDbContext db,
            ISecretProtector protector,
            MessageIngestionService ingestion,
            CancellationToken ct) =>
        {
            var account = await db.Accounts.FirstOrDefaultAsync(
                a => a.Id == accountId && a.ProviderType == "custom_domain" && a.IsEnabled, ct);
            if (account is null)
            {
                return Results.NotFound(new { error = "Custom domain account not found." });
            }

            var cfg = CustomDomainProvider.ParseConfig(protector.Unprotect(account.EncryptedConfig));

            var providedSecret = request.Headers["X-Signet-Webhook-Secret"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(providedSecret))
            {
                var authHeader = request.Headers.Authorization.FirstOrDefault();
                if (authHeader is not null && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    providedSecret = authHeader["Bearer ".Length..].Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(providedSecret) ||
                !ConstantTimeEquals(cfg.WebhookSecret, providedSecret))
            {
                return Results.Unauthorized();
            }

            using var ms = new MemoryStream();
            await request.Body.CopyToAsync(ms, ct);
            var bodyBytes = ms.ToArray();
            if (bodyBytes.Length == 0)
            {
                return Results.BadRequest(new { error = "Empty webhook payload." });
            }

            byte[] rawEml;
            var contentType = (request.ContentType ?? "").ToLowerInvariant();
            if (contentType.Contains("application/json"))
            {
                using var doc = JsonDocument.Parse(bodyBytes);
                var root = doc.RootElement;
                if (root.TryGetProperty("rawEml", out var rawProp) && rawProp.ValueKind == JsonValueKind.String)
                {
                    rawEml = Encoding.UTF8.GetBytes(rawProp.GetString()!);
                }
                else
                {
                    var from = root.TryGetProperty("from", out var f) ? f.GetString() ?? "" : "";
                    var to = root.TryGetProperty("to", out var t) ? t.GetString() ?? account.EmailAddress : account.EmailAddress;
                    var subject = root.TryGetProperty("subject", out var s) ? s.GetString() ?? "(no subject)" : "(no subject)";
                    var text = root.TryGetProperty("text", out var tx) ? tx.GetString() : null;
                    var html = root.TryGetProperty("html", out var h) ? h.GetString() : null;
                    rawEml = CustomDomainProvider.BuildSyntheticEmlFromJson(from, to, subject, text, html);
                }
            }
            else
            {
                rawEml = bodyBytes;
            }

            var ingested = await ingestion.IngestWebhookEmlAsync(account, rawEml, ct);
            return Results.Ok(new
            {
                accepted = true,
                deduplicated = ingested is null,
                messageId = ingested?.Id,
                threadId = ingested?.ThreadId
            });
        }).AllowAnonymous();

        // --- Authenticated Custom Domain Account Setup ---
        var accounts = api.MapGroup("/accounts/custom-domain");

        accounts.MapPost("/test", async (
            CreateCustomDomainRequest req,
            CustomDomainProvider provider,
            CancellationToken ct) =>
        {
            var cfg = BuildCustomConfig(req, "test-secret");
            var res = await provider.TestConnectionAsync(JsonSerializer.Serialize(cfg), ct);
            return Results.Ok(res);
        });

        accounts.MapPost("/", async (
            CreateCustomDomainRequest req,
            SignetDbContext db,
            ISecretProtector protector,
            CustomDomainProvider provider,
            CancellationToken ct) =>
        {
            var email = (req.EmailAddress ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            {
                return Results.BadRequest(new { error = "A valid custom domain email address is required." });
            }
            if (await db.Accounts.AnyAsync(a => a.EmailAddress == email, ct))
            {
                return Results.Conflict(new { error = "An account with this email address already exists." });
            }

            var secret = GenerateWebhookSecret();
            var cfg = BuildCustomConfig(req, secret);
            var cfgJson = JsonSerializer.Serialize(cfg);

            var test = await provider.TestConnectionAsync(cfgJson, ct);
            if (!test.Success)
            {
                return Results.BadRequest(new { error = $"Connection test failed: {test.Message}" });
            }

            var account = new Account
            {
                DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? email : req.DisplayName.Trim(),
                EmailAddress = email,
                ProviderType = provider.ProviderType,
                EncryptedConfig = protector.Protect(cfgJson),
                InitialSyncDays = 0,
                SyncStatus = "listening"
            };

            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/accounts/{account.Id}", new
            {
                account.Id,
                account.DisplayName,
                account.EmailAddress,
                account.ProviderType,
                OutboundMode = cfg.OutboundMode,
                WebhookPath = $"/api/webhooks/inbound/{account.Id}",
                WebhookSecret = secret,
                ConnectionMessage = test.Message
            });
        });

        api.MapGet("/accounts/{id:guid}/webhook-info", async (
            Guid id,
            SignetDbContext db,
            ISecretProtector protector,
            CancellationToken ct) =>
        {
            var acc = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.ProviderType == "custom_domain", ct);
            if (acc is null) return Results.NotFound();

            var cfg = CustomDomainProvider.ParseConfig(protector.Unprotect(acc.EncryptedConfig));
            return Results.Ok(new
            {
                acc.Id,
                acc.EmailAddress,
                cfg.OutboundMode,
                WebhookPath = $"/api/webhooks/inbound/{acc.Id}",
                cfg.WebhookSecret
            });
        });

        // --- AI-Drafted Replies (Human-Only Sending!) ---
        api.MapPost("/ai/draft-reply/{messageId:guid}", async (
            Guid messageId,
            DraftReplyRequest? req,
            AiDraftAndInsightsService svc,
            CancellationToken ct) =>
        {
            try
            {
                var result = await svc.DraftReplyAsync(messageId, req?.Guidance, ct);
                return Results.Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // --- Structured Data Extraction & Custom Tables ---
        var insights = api.MapGroup("/insights");

        insights.MapGet("/records", async (
            SignetDbContext db,
            string? type,
            string? status,
            int limit = 100,
            CancellationToken ct = default) =>
        {
            limit = Math.Clamp(limit, 1, 300);
            IQueryable<ExtractedRecord> q = db.ExtractedRecords.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(type) && !type.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var t = type.Trim().ToLowerInvariant();
                q = q.Where(r => r.RecordType == t);
            }
            if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var s = status.Trim().ToLowerInvariant();
                q = q.Where(r => r.Status == s);
            }

            var items = await q
                .OrderByDescending(r => r.CreatedAt)
                .Take(limit)
                .Select(r => new
                {
                    r.Id,
                    r.MessageId,
                    r.ThreadId,
                    r.RecordType,
                    r.Title,
                    r.VendorOrParty,
                    r.Amount,
                    r.Currency,
                    r.DueOrEventDate,
                    r.Status,
                    r.DataJson,
                    r.ModelUsed,
                    r.CreatedAt,
                    EmailSubject = r.Message.Subject,
                    EmailSentAt = r.Message.SentAt
                })
                .ToListAsync(ct);

            return Results.Ok(items);
        });

        insights.MapPatch("/records/{id:guid}", async (
            Guid id,
            UpdateRecordStatusRequest req,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            var rec = await db.ExtractedRecords.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rec is null) return Results.NotFound();

            var st = (req.Status ?? "open").Trim().ToLowerInvariant();
            if (st is not ("open" or "done" or "archived"))
            {
                return Results.BadRequest(new { error = "Status must be open, done, or archived." });
            }

            rec.Status = st;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { rec.Id, rec.Status });
        });

        insights.MapDelete("/records/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var rec = await db.ExtractedRecords.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rec is null) return Results.NotFound();

            db.ExtractedRecords.Remove(rec);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        insights.MapPost("/extract/thread/{threadId:guid}", async (
            Guid threadId,
            SignetDbContext db,
            AiDraftAndInsightsService svc,
            CancellationToken ct) =>
        {
            var messageIds = await db.Messages
                .AsNoTracking()
                .Where(m => m.ThreadId == threadId)
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (messageIds.Count == 0) return Results.NotFound();

            var count = 0;
            foreach (var mid in messageIds)
            {
                var recs = await svc.ExtractStructuredForMessageAsync(mid, ct);
                count += recs.Count;
            }
            return Results.Ok(new { threadId, extractedCount = count });
        });

        insights.MapPost("/extract/batch", async (
            BatchExtractRequest req,
            SignetDbContext db,
            CancellationToken ct) =>
        {
            var limit = Math.Clamp(req.Limit, 1, 100);
            var messageIds = await db.Messages
                .AsNoTracking()
                .Where(m => !m.IsTrashed)
                .OrderByDescending(m => m.SentAt)
                .Take(limit)
                .Select(m => m.Id)
                .ToListAsync(ct);

            foreach (var id in messageIds)
            {
                db.BackgroundJobs.Add(new BackgroundJob
                {
                    JobType = "extract_structured",
                    PayloadJson = JsonSerializer.Serialize(new { messageId = id })
                });
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { queued = messageIds.Count });
        });

        // --- Automated Digests & Rollups ---
        var digests = api.MapGroup("/digests");

        digests.MapGet("/", async (SignetDbContext db, int limit = 20, CancellationToken ct = default) =>
        {
            var list = await db.Digests
                .AsNoTracking()
                .OrderByDescending(d => d.CreatedAt)
                .Take(Math.Clamp(limit, 1, 100))
                .ToListAsync(ct);

            return Results.Ok(list.Select(d => new
            {
                d.Id,
                d.Title,
                d.DigestType,
                d.WindowHours,
                d.MessageCount,
                d.MarkdownContent,
                IncludedThreadIds = JsonSerializer.Deserialize<List<Guid>>(d.IncludedThreadIdsJson) ?? [],
                d.ModelUsed,
                d.CreatedAt
            }));
        });

        digests.MapPost("/generate", async (
            GenerateDigestRequest req,
            AiDraftAndInsightsService svc,
            CancellationToken ct) =>
        {
            var digest = await svc.GenerateDigestAsync(req.DigestType, req.WindowHours, ct);
            return Results.Ok(new
            {
                digest.Id,
                digest.Title,
                digest.DigestType,
                digest.WindowHours,
                digest.MessageCount,
                digest.MarkdownContent,
                IncludedThreadIds = JsonSerializer.Deserialize<List<Guid>>(digest.IncludedThreadIdsJson) ?? [],
                digest.ModelUsed,
                digest.CreatedAt
            });
        });

        digests.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var d = await db.Digests.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return Results.NotFound();
            db.Digests.Remove(d);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static CustomDomainProviderConfig BuildCustomConfig(CreateCustomDomainRequest req, string secret) =>
        new(
            WebhookSecret: secret,
            OutboundMode: string.IsNullOrWhiteSpace(req.OutboundMode) ? "inbound_only" : req.OutboundMode.Trim().ToLowerInvariant(),
            ResendApiKey: string.IsNullOrWhiteSpace(req.ResendApiKey) ? null : req.ResendApiKey.Trim(),
            SmtpHost: string.IsNullOrWhiteSpace(req.SmtpHost) ? null : req.SmtpHost.Trim(),
            SmtpPort: req.SmtpPort ?? 587,
            SmtpUsername: string.IsNullOrWhiteSpace(req.SmtpUsername) ? null : req.SmtpUsername.Trim(),
            SmtpPassword: string.IsNullOrWhiteSpace(req.SmtpPassword) ? null : req.SmtpPassword);

    private static string GenerateWebhookSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    private static bool ConstantTimeEquals(string expected, string provided)
    {
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
