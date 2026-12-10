using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Storage;
using UglyToad.PdfPig;

namespace Signet.Server.Services;

public sealed partial class AttachmentExtractorService(
    SignetDbContext db,
    IEmlArchiveStore emlStore,
    ILogger<AttachmentExtractorService> logger)
{
    public const long MaxExtractableBytes = 10 * 1024 * 1024; // 10 MB cap
    public const int MaxExtractedChars = 120_000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".csv", ".md", ".markdown", ".json", ".xml", ".log", ".yaml", ".yml", ".tsv"
    };

    public async Task<int> ExtractForMessageAsync(Guid messageId, bool force = false, CancellationToken ct = default)
    {
        var message = await db.Messages
            .Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId, ct);

        if (message is null || message.Attachments.Count == 0)
        {
            return 0;
        }

        var extractedCount = 0;

        foreach (var att in message.Attachments)
        {
            if (!force && att.ExtractionStatus is "done" or "skipped")
            {
                continue;
            }

            if (att.IsInline || att.SizeBytes > MaxExtractableBytes || !IsSupported(att.FileName, att.ContentType))
            {
                att.ExtractionStatus = "skipped";
                continue;
            }

            try
            {
                var opened = await emlStore.OpenAttachmentAsync(message.EmlPath, att.PartIndex, ct);
                if (opened is null)
                {
                    att.ExtractionStatus = "skipped";
                    continue;
                }

                await using var stream = opened.Value.Content;
                if (stream.Length > MaxExtractableBytes)
                {
                    att.ExtractionStatus = "skipped";
                    continue;
                }

                var rawText = ExtractTextFromStream(stream, att.FileName, att.ContentType);
                var cleaned = NormalizeExtractedText(rawText);

                att.ExtractedText = cleaned.Length > MaxExtractedChars ? cleaned[..MaxExtractedChars] : cleaned;
                att.ExtractionStatus = "done";
                extractedCount++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Attachment extraction failed for {FileName} (Message {MessageId})", att.FileName, messageId);
                att.ExtractionStatus = "failed";
            }
        }

        await db.SaveChangesAsync(ct);
        return extractedCount;
    }

    public static bool IsSupported(string fileName, string contentType)
    {
        var ext = Path.GetExtension(fileName ?? "");
        var ct = (contentType ?? "").ToLowerInvariant();

        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ct == "application/pdf")
            return true;

        if (ext.Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
            ct == "application/vnd.openxmlformats-officedocument.wordprocessingml.document")
            return true;

        if (TextExtensions.Contains(ext))
            return true;

        if (ct is "text/plain" or "text/csv" or "text/markdown" or "application/json" or "application/xml" or "text/xml")
            return true;

        return false;
    }

    public static string ExtractTextFromStream(Stream stream, string fileName, string contentType)
    {
        var ext = Path.GetExtension(fileName ?? "");
        var ct = (contentType ?? "").ToLowerInvariant();

        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ct == "application/pdf")
        {
            return ExtractPdf(stream);
        }

        if (ext.Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
            ct == "application/vnd.openxmlformats-officedocument.wordprocessingml.document")
        {
            return ExtractDocx(stream);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static string ExtractPdf(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;

        using var pdf = PdfDocument.Open(ms);
        var sb = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            var text = page.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                sb.AppendLine(text);
                sb.AppendLine();
            }
            if (sb.Length >= MaxExtractedChars)
            {
                break;
            }
        }
        return sb.ToString();
    }

    private static string ExtractDocx(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;

        using var doc = WordprocessingDocument.Open(ms, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return "";

        var sb = new StringBuilder();
        foreach (var para in body.Descendants<Paragraph>())
        {
            var text = para.InnerText;
            if (!string.IsNullOrWhiteSpace(text))
            {
                sb.AppendLine(text.Trim());
            }
            if (sb.Length >= MaxExtractedChars)
            {
                break;
            }
        }
        return sb.ToString();
    }

    private static string NormalizeExtractedText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var noNulls = raw.Replace("\0", "");
        return MultiBlankRegex().Replace(noNulls, "\n\n").Trim();
    }

    [GeneratedRegex(@"(\r?\n\s*){3,}")]
    private static partial Regex MultiBlankRegex();
}
