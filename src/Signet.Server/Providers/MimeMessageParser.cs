using System.Text.Json;
using System.Text.RegularExpressions;
using Ganss.Xss;
using HtmlAgilityPack;
using MimeKit;
using Signet.Server.Storage;

namespace Signet.Server.Providers;

public sealed record EmailAddressDto(string Name, string Address);

public sealed record ParsedAttachmentInfo(
    int PartIndex,
    string FileName,
    string ContentType,
    string? ContentId,
    bool IsInline,
    long SizeBytes);

public sealed record ParsedMimeMessage(
    string? MessageIdHeader,
    string? InReplyToHeader,
    string? ReferencesHeader,
    string FromName,
    string FromAddress,
    List<EmailAddressDto> To,
    List<EmailAddressDto> Cc,
    List<EmailAddressDto> Bcc,
    List<EmailAddressDto> ReplyTo,
    string Subject,
    string NormalizedSubject,
    string Snippet,
    string BodyText,
    string BodyHtmlSanitized,
    bool HasRemoteImages,
    DateTimeOffset SentAt,
    Dictionary<string, string> InterestingHeaders,
    List<ParsedAttachmentInfo> Attachments);

public static partial class MimeMessageParser
{
    private static readonly string[] TrackedHeaders =
    [
        "List-Unsubscribe",
        "List-Unsubscribe-Post",
        "List-Id",
        "Auto-Submitted",
        "Precedence",
        "Return-Path",
        "X-Mailer",
        "Authentication-Results"
    ];

    public static ParsedMimeMessage Parse(MimeMessage mime)
    {
        var from = mime.From.Mailboxes.FirstOrDefault();
        var fromName = SanitizeForPostgres(from?.Name?.Trim() ?? "");
        var fromAddr = SanitizeForPostgres(from?.Address?.Trim() ?? "");

        var to = ToList(mime.To);
        var cc = ToList(mime.Cc);
        var bcc = ToList(mime.Bcc);
        var replyTo = ToList(mime.ReplyTo);

        var subject = SanitizeForPostgres(string.IsNullOrWhiteSpace(mime.Subject) ? "(no subject)" : mime.Subject.Trim());
        var normalizedSubject = NormalizeSubject(subject);

        var rawHtml = SanitizeForPostgres(mime.HtmlBody ?? "");
        var (sanitizedHtml, hasRemoteImages) = SanitizeHtmlAndBlockRemoteImages(rawHtml);

        var bodyText = SanitizeForPostgres(!string.IsNullOrWhiteSpace(mime.TextBody)
            ? mime.TextBody.Trim()
            : ExtractPlainTextFromHtml(rawHtml));

        var snippet = BuildSnippet(bodyText);

        var sentAt = mime.Date != DateTimeOffset.MinValue
            ? mime.Date.ToUniversalTime()
            : DateTimeOffset.UtcNow;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var headerName in TrackedHeaders)
        {
            var val = mime.Headers[headerName];
            if (!string.IsNullOrWhiteSpace(val))
            {
                headers[headerName] = SanitizeForPostgres(val.Trim());
            }
        }

        var references = mime.References.Count > 0
            ? string.Join(" ", mime.References.Select(r => $"<{r.Trim('<', '>')}>"))
            : null;

        var attachmentParts = EmlArchiveStore.CollectAttachmentParts(mime);
        var attachments = new List<ParsedAttachmentInfo>(attachmentParts.Count);
        for (var i = 0; i < attachmentParts.Count; i++)
        {
            var part = attachmentParts[i];
            long sizeBytes = 0;
            string fileName = $"attachment-{i + 1}";
            bool isInline = part.ContentDisposition?.Disposition?.Equals(ContentDisposition.Inline, StringComparison.OrdinalIgnoreCase) == true;

            if (part is MimePart mp)
            {
                fileName = !string.IsNullOrWhiteSpace(mp.FileName) ? mp.FileName : fileName;
                if (mp.Content?.Stream is { CanSeek: true } s)
                {
                    sizeBytes = s.Length;
                }
                else if (mp.ContentDisposition?.Size is long dispSize)
                {
                    sizeBytes = dispSize;
                }
            }
            else if (part is MessagePart msgPart)
            {
                fileName = msgPart.ContentDisposition?.FileName ?? $"message-{i + 1}.eml";
            }

            attachments.Add(new ParsedAttachmentInfo(
                PartIndex: i,
                FileName: SanitizeForPostgres(fileName),
                ContentType: SanitizeForPostgres(part.ContentType.MimeType),
                ContentId: part.ContentId is null ? null : SanitizeForPostgres(part.ContentId.Trim('<', '>')),
                IsInline: isInline,
                SizeBytes: sizeBytes));
        }

        return new ParsedMimeMessage(
            MessageIdHeader: string.IsNullOrWhiteSpace(mime.MessageId) ? null : SanitizeForPostgres(mime.MessageId.Trim('<', '>')),
            InReplyToHeader: string.IsNullOrWhiteSpace(mime.InReplyTo) ? null : SanitizeForPostgres(mime.InReplyTo.Trim('<', '>')),
            ReferencesHeader: references is null ? null : SanitizeForPostgres(references),
            FromName: fromName,
            FromAddress: fromAddr,
            To: to,
            Cc: cc,
            Bcc: bcc,
            ReplyTo: replyTo,
            Subject: subject,
            NormalizedSubject: normalizedSubject,
            Snippet: snippet,
            BodyText: bodyText,
            BodyHtmlSanitized: SanitizeForPostgres(sanitizedHtml),
            HasRemoteImages: hasRemoteImages,
            SentAt: sentAt,
            InterestingHeaders: headers,
            Attachments: attachments);
    }

    public static string NormalizeSubject(string subject)
    {
        var current = subject.Trim();
        while (true)
        {
            var next = SubjectPrefixRegex().Replace(current, "").Trim();
            if (next.Length == current.Length)
            {
                break;
            }
            current = next;
        }
        return current.ToLowerInvariant();
    }

    public static (string SanitizedHtml, bool HasRemoteImages) SanitizeHtmlAndBlockRemoteImages(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return ("", false);
        }

        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowedAttributes.Add("style");
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("cid");
        sanitizer.AllowedSchemes.Add("data");

        var clean = sanitizer.Sanitize(html);

        var doc = new HtmlDocument();
        doc.LoadHtml(clean);

        bool hasRemote = false;

        // Block remote images by default to prevent tracking pixels
        var imgNodes = doc.DocumentNode.SelectNodes("//img[@src]");
        if (imgNodes is not null)
        {
            foreach (var img in imgNodes)
            {
                var src = img.GetAttributeValue("src", "").Trim();
                if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    src.StartsWith("//", StringComparison.OrdinalIgnoreCase))
                {
                    hasRemote = true;
                    img.SetAttributeValue("data-signet-src", src);
                    img.Attributes.Remove("src");
                }
            }
        }

        // Open links safely in new tab
        var linkNodes = doc.DocumentNode.SelectNodes("//a[@href]");
        if (linkNodes is not null)
        {
            foreach (var link in linkNodes)
            {
                link.SetAttributeValue("target", "_blank");
                link.SetAttributeValue("rel", "noopener noreferrer");
            }
        }

        return (doc.DocumentNode.OuterHtml, hasRemote);
    }

    public static string ExtractPlainTextFromHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return "";
        }

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var removable = doc.DocumentNode.SelectNodes("//script|//style|//head");
        if (removable is not null)
        {
            foreach (var node in removable)
            {
                node.Remove();
            }
        }

        var text = HtmlEntity.DeEntitize(doc.DocumentNode.InnerText ?? "");
        text = MultiBlankLineRegex().Replace(text, "\n\n").Trim();
        return text;
    }

    public static string BuildSnippet(string bodyText)
    {
        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return "";
        }

        var collapsed = SanitizeForPostgres(WhitespaceRegex().Replace(bodyText, " ").Trim());
        return SafeTruncate(collapsed, 220, "...");
    }

    /// <summary>
    /// Truncates a string to at most maxLength UTF-16 code units without ever slicing a surrogate pair (emoji) in half.
    /// </summary>
    public static string SafeTruncate(string text, int maxLength, string suffix = "")
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text ?? "";
        }

        var end = maxLength;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return text[..end] + suffix;
    }

    /// <summary>
    /// Strips NUL bytes (\0) and replaces any unpaired UTF-16 surrogate code units so PostgreSQL UTF-8 binding never fails.
    /// </summary>
    public static string SanitizeForPostgres(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return "";
        }

        var needsSanitize = false;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\0')
            {
                needsSanitize = true;
                break;
            }
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= input.Length || !char.IsLowSurrogate(input[i + 1]))
                {
                    needsSanitize = true;
                    break;
                }
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                needsSanitize = true;
                break;
            }
        }

        if (!needsSanitize)
        {
            return input;
        }

        var sb = new System.Text.StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\0') continue;

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(input[i + 1]);
                    i++;
                }
                else
                {
                    sb.Append('\uFFFD');
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                sb.Append('\uFFFD');
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    public static string SerializeJson<T>(T value) => JsonSerializer.Serialize(value);

    private static List<EmailAddressDto> ToList(InternetAddressList addresses) =>
        addresses.Mailboxes
            .Select(m => new EmailAddressDto(
                SanitizeForPostgres(m.Name?.Trim() ?? ""),
                SanitizeForPostgres(m.Address?.Trim() ?? "")))
            .Where(m => !string.IsNullOrWhiteSpace(m.Address))
            .ToList();

    [GeneratedRegex(@"^(re|fwd|fw|aw|sv|vs)\s*(\[\d+\])?:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex SubjectPrefixRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(\r?\n\s*){3,}")]
    private static partial Regex MultiBlankLineRegex();
}
