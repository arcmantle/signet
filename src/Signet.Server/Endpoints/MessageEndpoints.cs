using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Providers;
using Signet.Server.Security;
using Signet.Server.Services;
using Signet.Server.Storage;

namespace Signet.Server.Endpoints;

public static class MessageEndpoints
{
    public sealed record OutboundAttachmentDto(
        string FileName,
        string ContentType,
        string Base64Data);

    public sealed record SendMessageRequest(
        Guid AccountId,
        List<string> To,
        List<string>? Cc,
        List<string>? Bcc,
        string Subject,
        string BodyText,
        string? BodyHtml = null,
        Guid? ReplyToMessageId = null,
        Guid? DraftId = null,
        List<OutboundAttachmentDto>? Attachments = null);

    public sealed record SaveDraftRequest(
        Guid? Id,
        Guid AccountId,
        Guid? ReplyToMessageId,
        List<string> To,
        List<string>? Cc,
        List<string>? Bcc,
        string Subject,
        string BodyText,
        string? BodyHtml = null);

    public static void MapMessageEndpoints(this RouteGroupBuilder api)
    {
        var messages = api.MapGroup("/messages");

        messages.MapPost("/send", async (
            SendMessageRequest req,
            SignetDbContext db,
            ISecretProtector protector,
            IEnumerable<IEmailAccountProvider> providers,
            MessageIngestionService ingestion,
            CancellationToken ct) =>
        {
            var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == req.AccountId, ct);
            if (account is null)
            {
                return Results.NotFound(new { error = "Account not found." });
            }

            var provider = providers.FirstOrDefault(p => p.ProviderType == account.ProviderType);
            if (provider is null)
            {
                return Results.BadRequest(new { error = $"No outbound provider registered for '{account.ProviderType}'." });
            }

            if (req.To is null || req.To.Count == 0 || req.To.All(string.IsNullOrWhiteSpace))
            {
                return Results.BadRequest(new { error = "At least one recipient is required." });
            }

            string? inReplyTo = null;
            string? references = null;

            if (req.ReplyToMessageId is Guid replyId)
            {
                var target = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == replyId, ct);
                if (target is not null)
                {
                    inReplyTo = target.MessageIdHeader;
                    references = target.ReferencesHeader;
                }
            }

            var decodedAttachments = new List<OutboundAttachment>();
            if (req.Attachments is { Count: > 0 })
            {
                long totalBytes = 0;
                foreach (var a in req.Attachments)
                {
                    if (string.IsNullOrWhiteSpace(a.Base64Data)) continue;
                    byte[] bytes;
                    try
                    {
                        bytes = Convert.FromBase64String(a.Base64Data);
                    }
                    catch (FormatException)
                    {
                        return Results.BadRequest(new { error = $"Invalid base64 attachment payload for '{a.FileName}'." });
                    }

                    totalBytes += bytes.LongLength;
                    if (bytes.LongLength > 15 * 1024 * 1024 || totalBytes > 22 * 1024 * 1024)
                    {
                        return Results.BadRequest(new { error = "Attachments exceed the 15 MB per-file / 22 MB total limit." });
                    }

                    var safeName = Path.GetFileName(string.IsNullOrWhiteSpace(a.FileName) ? "attachment.bin" : a.FileName.Trim());
                    decodedAttachments.Add(new OutboundAttachment(
                        safeName,
                        ResolveEffectiveContentType(a.ContentType, safeName),
                        bytes));
                }
            }

            var decryptedConfig = protector.Unprotect(account.EncryptedConfig);
            var cmd = new SendEmailCommand(
                To: req.To,
                Cc: req.Cc ?? [],
                Bcc: req.Bcc ?? [],
                Subject: string.IsNullOrWhiteSpace(req.Subject) ? "(no subject)" : req.Subject.Trim(),
                BodyText: req.BodyText ?? "",
                BodyHtml: req.BodyHtml,
                InReplyToMessageId: inReplyTo,
                ReferencesHeader: references,
                Attachments: decodedAttachments.Count > 0 ? decodedAttachments : null);

            var sent = await provider.SendAsync(account.DisplayName, account.EmailAddress, decryptedConfig, cmd, ct);
            var stored = await ingestion.RecordOutboundSentMessageAsync(account, sent, req.ReplyToMessageId, ct);

            if (req.DraftId is Guid draftId)
            {
                var draft = await db.Drafts.FirstOrDefaultAsync(d => d.Id == draftId, ct);
                if (draft is not null)
                {
                    db.Drafts.Remove(draft);
                    await db.SaveChangesAsync(ct);
                }
            }

            return Results.Ok(new
            {
                stored.Id,
                stored.ThreadId,
                stored.MessageIdHeader,
                stored.SentAt
            });
        });

        messages.MapGet("/{id:guid}/raw", async (
            Guid id,
            SignetDbContext db,
            IEmlArchiveStore emlStore,
            CancellationToken ct) =>
        {
            var msg = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
            if (msg is null) return Results.NotFound();

            var stream = await emlStore.OpenReadAsync(msg.EmlPath, ct);
            return Results.File(stream, "message/rfc822", $"signet-{msg.Id:N}.eml");
        });

        messages.MapGet("/{id:guid}/attachments/{partIndex:int}", async (
            Guid id,
            int partIndex,
            bool? inline,
            HttpResponse response,
            SignetDbContext db,
            IEmlArchiveStore emlStore,
            CancellationToken ct) =>
        {
            var msg = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
            if (msg is null) return Results.NotFound();

            var att = await emlStore.OpenAttachmentAsync(msg.EmlPath, partIndex, ct);
            if (att is null) return Results.NotFound();

            var (stream, rawContentType, fileName) = att.Value;
            var contentType = ResolveEffectiveContentType(rawContentType, fileName);

            response.Headers["X-Content-Type-Options"] = "nosniff";
            if (inline == true)
            {
                var safeName = (fileName ?? "attachment").Replace("\"", "").Replace("\r", "").Replace("\n", "");
                response.Headers.ContentDisposition = $"inline; filename=\"{safeName}\"";
                return Results.File(stream, contentType);
            }

            return Results.File(stream, contentType, fileName);
        });

        messages.MapGet("/{id:guid}/attachments/{partIndex:int}/text", async (
            Guid id,
            int partIndex,
            SignetDbContext db,
            IEmlArchiveStore emlStore,
            CancellationToken ct) =>
        {
            var msg = await db.Messages
                .AsNoTracking()
                .Include(m => m.Attachments)
                .FirstOrDefaultAsync(m => m.Id == id, ct);
            if (msg is null) return Results.NotFound();

            var meta = msg.Attachments.FirstOrDefault(a => a.PartIndex == partIndex);
            if (meta is not null && !string.IsNullOrWhiteSpace(meta.ExtractedText))
            {
                return Results.Ok(new
                {
                    fileName = meta.FileName,
                    contentType = ResolveEffectiveContentType(meta.ContentType, meta.FileName),
                    text = meta.ExtractedText
                });
            }

            var att = await emlStore.OpenAttachmentAsync(msg.EmlPath, partIndex, ct);
            if (att is null) return Results.NotFound();

            var (stream, rawContentType, fileName) = att.Value;
            await using (stream)
            {
                var contentType = ResolveEffectiveContentType(rawContentType, fileName);
                if (stream.Length > AttachmentExtractorService.MaxExtractableBytes)
                {
                    return Results.BadRequest(new { error = "Attachment is too large for inline text preview (> 10 MB)." });
                }

                var text = AttachmentExtractorService.ExtractTextFromStream(stream, fileName, contentType);
                if (text.Length > 200_000) text = text[..200_000] + "\n\n… (truncated)";
                return Results.Ok(new { fileName, contentType, text });
            }
        });

        // Drafts endpoints
        var drafts = api.MapGroup("/drafts");

        drafts.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.Drafts
                .AsNoTracking()
                .Include(d => d.Account)
                .OrderByDescending(d => d.UpdatedAt)
                .ToListAsync(ct);

            return Results.Ok(list.Select(d => new
            {
                d.Id,
                d.AccountId,
                AccountEmail = d.Account.EmailAddress,
                d.ReplyToMessageId,
                To = JsonSerializer.Deserialize<List<string>>(d.ToJson) ?? [],
                Cc = JsonSerializer.Deserialize<List<string>>(d.CcJson) ?? [],
                Bcc = JsonSerializer.Deserialize<List<string>>(d.BccJson) ?? [],
                d.Subject,
                d.BodyText,
                d.BodyHtml,
                d.Source,
                d.UpdatedAt
            }));
        });

        drafts.MapPost("/", async (SaveDraftRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            Draft? draft = req.Id is Guid existingId
                ? await db.Drafts.FirstOrDefaultAsync(d => d.Id == existingId, ct)
                : null;

            if (draft is null)
            {
                draft = new Draft { AccountId = req.AccountId };
                db.Drafts.Add(draft);
            }

            draft.ReplyToMessageId = req.ReplyToMessageId;
            draft.ToJson = JsonSerializer.Serialize(req.To ?? []);
            draft.CcJson = JsonSerializer.Serialize(req.Cc ?? []);
            draft.BccJson = JsonSerializer.Serialize(req.Bcc ?? []);
            draft.Subject = req.Subject ?? "";
            draft.BodyText = req.BodyText ?? "";
            draft.BodyHtml = req.BodyHtml ?? "";
            draft.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { draft.Id, draft.UpdatedAt });
        });

        drafts.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var draft = await db.Drafts.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (draft is null) return Results.NotFound();

            db.Drafts.Remove(draft);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    public static string ResolveEffectiveContentType(string? rawContentType, string? fileName)
    {
        var ct = (rawContentType ?? "").Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(ct) &&
            ct != "application/octet-stream" &&
            ct != "binary/octet-stream" &&
            ct != "application/unknown")
        {
            return ct;
        }

        return Path.GetExtension(fileName ?? "").ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".avif" => "image/avif",
            ".svg" => "image/svg+xml",
            ".txt" or ".log" or ".md" or ".markdown" or ".yaml" or ".yml" => "text/plain; charset=utf-8",
            ".csv" => "text/csv; charset=utf-8",
            ".tsv" => "text/tab-separated-values; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".xml" => "application/xml; charset=utf-8",
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            _ => string.IsNullOrWhiteSpace(ct) ? "application/octet-stream" : ct
        };
    }
}
