using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace Signet.Server.Providers;

public sealed record CustomDomainProviderConfig(
    string WebhookSecret,
    string OutboundMode, // resend | smtp | inbound_only
    string? ResendApiKey = null,
    string? SmtpHost = null,
    int? SmtpPort = null,
    string? SmtpUsername = null,
    string? SmtpPassword = null);

public sealed class CustomDomainProvider(
    IHttpClientFactory httpClientFactory,
    ILogger<CustomDomainProvider> logger) : IEmailAccountProvider
{
    public string ProviderType => "custom_domain";

    public static CustomDomainProviderConfig ParseConfig(string json) =>
        JsonSerializer.Deserialize<CustomDomainProviderConfig>(json)
        ?? throw new InvalidOperationException("Invalid custom domain provider configuration.");

    public async Task<ConnectionTestResult> TestConnectionAsync(string decryptedConfigJson, CancellationToken ct = default)
    {
        var cfg = ParseConfig(decryptedConfigJson);

        try
        {
            switch ((cfg.OutboundMode ?? "inbound_only").ToLowerInvariant())
            {
                case "inbound_only":
                    return new ConnectionTestResult(true, "Inbound webhook ready (send disabled until Resend or SMTP is configured).");

                case "resend":
                {
                    if (string.IsNullOrWhiteSpace(cfg.ResendApiKey))
                    {
                        return new ConnectionTestResult(false, "Resend API key is required.");
                    }
                    var http = httpClientFactory.CreateClient("SignetAi");
                    using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.resend.com/domains");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ResendApiKey.Trim());
                    using var res = await http.SendAsync(req, ct);
                    if (!res.IsSuccessStatusCode)
                    {
                        var body = await res.Content.ReadAsStringAsync(ct);
                        return new ConnectionTestResult(false, $"Resend returned HTTP {(int)res.StatusCode}: {body[..Math.Min(body.Length, 200)]}");
                    }
                    return new ConnectionTestResult(true, "Connected to Resend API & inbound webhook ready.");
                }

                case "smtp":
                {
                    if (string.IsNullOrWhiteSpace(cfg.SmtpHost))
                    {
                        return new ConnectionTestResult(false, "SMTP host is required.");
                    }
                    using var smtp = new SmtpClient();
                    var port = cfg.SmtpPort ?? 587;
                    var sec = port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
                    await smtp.ConnectAsync(cfg.SmtpHost.Trim(), port, sec, ct);
                    if (!string.IsNullOrWhiteSpace(cfg.SmtpUsername))
                    {
                        await smtp.AuthenticateAsync(cfg.SmtpUsername.Trim(), cfg.SmtpPassword ?? "", ct);
                    }
                    await smtp.DisconnectAsync(true, ct);
                    return new ConnectionTestResult(true, $"Connected to SMTP ({cfg.SmtpHost}:{port}) & inbound webhook ready.");
                }

                default:
                    return new ConnectionTestResult(false, $"Unsupported outbound mode '{cfg.OutboundMode}'.");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Custom domain test failed.");
            return new ConnectionTestResult(false, ex.Message);
        }
    }

    public async Task<SentEmailResult> SendAsync(
        string fromDisplayName,
        string fromAddress,
        string decryptedConfigJson,
        SendEmailCommand command,
        CancellationToken ct = default)
    {
        var cfg = ParseConfig(decryptedConfigJson);

        var mime = BuildMimeMessage(fromDisplayName, fromAddress, command);
        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        var rawBytes = ms.ToArray();

        switch ((cfg.OutboundMode ?? "inbound_only").ToLowerInvariant())
        {
            case "resend":
                await SendViaResendAsync(cfg, fromDisplayName, fromAddress, mime, command, ct);
                break;

            case "smtp":
            {
                if (string.IsNullOrWhiteSpace(cfg.SmtpHost))
                    throw new InvalidOperationException("SMTP host is not configured for this account.");

                using var smtp = new SmtpClient();
                var port = cfg.SmtpPort ?? 587;
                var sec = port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
                await smtp.ConnectAsync(cfg.SmtpHost.Trim(), port, sec, ct);
                if (!string.IsNullOrWhiteSpace(cfg.SmtpUsername))
                {
                    await smtp.AuthenticateAsync(cfg.SmtpUsername.Trim(), cfg.SmtpPassword ?? "", ct);
                }
                await smtp.SendAsync(mime, ct);
                await smtp.DisconnectAsync(true, ct);
                break;
            }

            default:
                throw new InvalidOperationException("This custom domain account is configured as inbound-only. Configure Resend or SMTP to send.");
        }

        return new SentEmailResult(mime.MessageId ?? "", rawBytes, mime.Date.ToUniversalTime());
    }

    private async Task SendViaResendAsync(
        CustomDomainProviderConfig cfg,
        string fromDisplayName,
        string fromAddress,
        MimeMessage mime,
        SendEmailCommand command,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.ResendApiKey))
        {
            throw new InvalidOperationException("Resend API key is not configured.");
        }

        var headers = new JsonObject
        {
            ["Message-ID"] = $"<{mime.MessageId}>"
        };
        if (!string.IsNullOrWhiteSpace(mime.InReplyTo))
        {
            headers["In-Reply-To"] = $"<{mime.InReplyTo}>";
        }
        if (mime.References.Count > 0)
        {
            headers["References"] = string.Join(" ", mime.References.Select(r => $"<{r.Trim('<', '>')}>"));
        }

        var payload = new JsonObject
        {
            ["from"] = string.IsNullOrWhiteSpace(fromDisplayName) ? fromAddress : $"{fromDisplayName} <{fromAddress}>",
            ["to"] = new JsonArray(command.To.Select(x => JsonValue.Create(x.Trim())).ToArray()),
            ["subject"] = command.Subject,
            ["text"] = command.BodyText,
            ["headers"] = headers
        };

        if (command.Cc.Count > 0)
            payload["cc"] = new JsonArray(command.Cc.Select(x => JsonValue.Create(x.Trim())).ToArray());
        if (command.Bcc.Count > 0)
            payload["bcc"] = new JsonArray(command.Bcc.Select(x => JsonValue.Create(x.Trim())).ToArray());
        if (!string.IsNullOrWhiteSpace(command.BodyHtml))
            payload["html"] = command.BodyHtml;
        if (command.Attachments is { Count: > 0 })
        {
            var attArr = new JsonArray();
            foreach (var att in command.Attachments)
            {
                attArr.Add(new JsonObject
                {
                    ["filename"] = att.FileName,
                    ["content"] = Convert.ToBase64String(att.Content)
                });
            }
            payload["attachments"] = attArr;
        }

        var http = httpClientFactory.CreateClient("SignetAi");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ResendApiKey.Trim());

        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Resend send failed ({(int)res.StatusCode}): {err[..Math.Min(err.Length, 300)]}");
        }
    }

    public static MimeMessage BuildMimeMessage(string fromDisplayName, string fromAddress, SendEmailCommand command)
    {
        var mime = new MimeMessage();
        mime.MessageId = MimeUtils.GenerateMessageId(fromAddress.Contains('@') ? fromAddress.Split('@')[1] : "signet.local");
        mime.Date = DateTimeOffset.UtcNow;
        mime.From.Add(new MailboxAddress(fromDisplayName, fromAddress));

        foreach (var to in command.To.Where(x => !string.IsNullOrWhiteSpace(x)))
            mime.To.Add(MailboxAddress.Parse(to.Trim()));
        foreach (var cc in command.Cc.Where(x => !string.IsNullOrWhiteSpace(x)))
            mime.Cc.Add(MailboxAddress.Parse(cc.Trim()));
        foreach (var bcc in command.Bcc.Where(x => !string.IsNullOrWhiteSpace(x)))
            mime.Bcc.Add(MailboxAddress.Parse(bcc.Trim()));

        mime.Subject = command.Subject;

        if (!string.IsNullOrWhiteSpace(command.InReplyToMessageId))
        {
            var cleanReplyId = command.InReplyToMessageId.Trim('<', '>');
            mime.InReplyTo = cleanReplyId;
            if (!string.IsNullOrWhiteSpace(command.ReferencesHeader))
            {
                foreach (var token in command.ReferencesHeader.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var cleaned = token.Trim('<', '>');
                    if (!string.IsNullOrWhiteSpace(cleaned) && !mime.References.Contains(cleaned))
                        mime.References.Add(cleaned);
                }
            }
            if (!mime.References.Contains(cleanReplyId))
                mime.References.Add(cleanReplyId);
        }

        var builder = new BodyBuilder { TextBody = command.BodyText };
        if (!string.IsNullOrWhiteSpace(command.BodyHtml)) builder.HtmlBody = command.BodyHtml;
        if (command.Attachments is { Count: > 0 })
        {
            foreach (var att in command.Attachments)
            {
                var ctVal = ContentType.TryParse(att.ContentType, out var parsedCt)
                    ? parsedCt
                    : new ContentType("application", "octet-stream");
                builder.Attachments.Add(att.FileName, att.Content, ctVal);
            }
        }
        mime.Body = builder.ToMessageBody();
        return mime;
    }

    public static byte[] BuildSyntheticEmlFromJson(string from, string to, string subject, string? text, string? html)
    {
        var mime = new MimeMessage();
        mime.MessageId = MimeUtils.GenerateMessageId();
        mime.Date = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(from)) mime.From.Add(MailboxAddress.Parse(from.Trim()));
        if (!string.IsNullOrWhiteSpace(to)) mime.To.Add(MailboxAddress.Parse(to.Trim()));
        mime.Subject = string.IsNullOrWhiteSpace(subject) ? "(no subject)" : subject.Trim();
        var builder = new BodyBuilder { TextBody = text ?? "", HtmlBody = html };
        mime.Body = builder.ToMessageBody();
        using var ms = new MemoryStream();
        mime.WriteTo(ms);
        return ms.ToArray();
    }
}
