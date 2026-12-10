using System.Text.Json;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace Signet.Server.Providers;

public sealed record FetchedImapMessage(
    uint Uid,
    string? GmailThreadId,
    string? GmailMessageId,
    List<string> GmailLabels,
    bool WasSeenOnServer,
    bool WasFlaggedOnServer,
    DateTimeOffset InternalDate,
    byte[] RawEmlBytes);

public sealed class GmailImapSmtpProvider(ILogger<GmailImapSmtpProvider> logger) : IEmailAccountProvider
{
    public string ProviderType => "gmail_imap_smtp";

    public static GmailProviderConfig ParseConfig(string json) =>
        JsonSerializer.Deserialize<GmailProviderConfig>(json)
        ?? throw new InvalidOperationException("Invalid Gmail provider configuration.");

    public async Task<ConnectionTestResult> TestConnectionAsync(string decryptedConfigJson, CancellationToken ct = default)
    {
        var cfg = ParseConfig(decryptedConfigJson);

        try
        {
            using var imap = new ImapClient();
            await imap.ConnectAsync(cfg.ImapHost, cfg.ImapPort, SecureSocketOptions.SslOnConnect, ct);
            await imap.AuthenticateAsync(cfg.Username, cfg.AppPassword, ct);

            var folder = await OpenArchiveFolderReadOnlyAsync(imap, ct);
            long count = folder.Count;
            await imap.DisconnectAsync(true, ct);

            using var smtp = new SmtpClient();
            await smtp.ConnectAsync(cfg.SmtpHost, cfg.SmtpPort, SecureSocketOptions.StartTls, ct);
            await smtp.AuthenticateAsync(cfg.Username, cfg.AppPassword, ct);
            await smtp.DisconnectAsync(true, ct);

            return new ConnectionTestResult(true, $"Connected to IMAP ({folder.FullName}: {count:N0} messages) & SMTP successfully.", count);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Connection test failed for {Username}", cfg.Username);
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

        var mime = new MimeMessage();
        mime.MessageId = MimeUtils.GenerateMessageId();
        mime.Date = DateTimeOffset.UtcNow;
        mime.From.Add(new MailboxAddress(fromDisplayName, fromAddress));

        foreach (var to in command.To.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            mime.To.Add(MailboxAddress.Parse(to.Trim()));
        }
        foreach (var cc in command.Cc.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            mime.Cc.Add(MailboxAddress.Parse(cc.Trim()));
        }
        foreach (var bcc in command.Bcc.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            mime.Bcc.Add(MailboxAddress.Parse(bcc.Trim()));
        }

        mime.Subject = command.Subject;

        // Proper RFC 5322 reply threading headers so recipient clients group replies cleanly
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
                    {
                        mime.References.Add(cleaned);
                    }
                }
            }

            if (!mime.References.Contains(cleanReplyId))
            {
                mime.References.Add(cleanReplyId);
            }
        }

        var builder = new BodyBuilder
        {
            TextBody = command.BodyText
        };
        if (!string.IsNullOrWhiteSpace(command.BodyHtml))
        {
            builder.HtmlBody = command.BodyHtml;
        }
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

        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        var rawBytes = ms.ToArray();

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(cfg.SmtpHost, cfg.SmtpPort, SecureSocketOptions.StartTls, ct);
        await smtp.AuthenticateAsync(cfg.Username, cfg.AppPassword, ct);
        await smtp.SendAsync(mime, ct);
        await smtp.DisconnectAsync(true, ct);

        return new SentEmailResult(mime.MessageId, rawBytes, mime.Date.ToUniversalTime());
    }

    public async Task<(ImapClient Client, IMailFolder Folder)> ConnectAndOpenArchiveReadOnlyAsync(
        GmailProviderConfig cfg,
        CancellationToken ct)
    {
        var imap = new ImapClient
        {
            Timeout = 120_000
        };
        try
        {
            await imap.ConnectAsync(cfg.ImapHost, cfg.ImapPort, SecureSocketOptions.SslOnConnect, ct);
            await imap.AuthenticateAsync(cfg.Username, cfg.AppPassword, ct);

            // Enable RFC 4978 COMPRESS=DEFLATE when supported (Gmail supports this; ~65-75% wire reduction on HTML/text mail)
            if (imap.Capabilities.Contains(ImapCapability.Compress))
            {
                try
                {
                    await imap.CompressAsync(ct);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "IMAP COMPRESS=DEFLATE negotiation skipped for {Username}", cfg.Username);
                }
            }

            var folder = await OpenArchiveFolderReadOnlyAsync(imap, ct);
            return (imap, folder);
        }
        catch
        {
            imap.Dispose();
            throw;
        }
    }

    public async Task<IMailFolder> OpenArchiveFolderReadOnlyAsync(ImapClient imap, CancellationToken ct)
    {
        // Prefer Gmail's [Gmail]/All Mail so a single read-only folder captures Inbox, Sent, and Archived mail
        var allMail = imap.GetFolder(SpecialFolder.All);
        if (allMail is not null)
        {
            await allMail.OpenAsync(FolderAccess.ReadOnly, ct);
            return allMail;
        }

        await imap.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        return imap.Inbox;
    }

    public async Task<(List<FetchedImapMessage> Messages, uint UidValidity, bool HasMoreBackfill)> FetchBatchAsync(
        ImapClient imap,
        IMailFolder folder,
        IList<UniqueId> uidsToFetch,
        CancellationToken ct)
    {
        var fetched = new List<FetchedImapMessage>(uidsToFetch.Count);
        if (uidsToFetch.Count == 0)
        {
            return (fetched, folder.UidValidity, false);
        }

        var items = MessageSummaryItems.UniqueId
            | MessageSummaryItems.InternalDate
            | MessageSummaryItems.Flags
            | MessageSummaryItems.Size;

        if (imap.Capabilities.Contains(ImapCapability.GMailExt1))
        {
            items |= MessageSummaryItems.GMailThreadId
                | MessageSummaryItems.GMailMessageId
                | MessageSummaryItems.GMailLabels;
        }

        var summaries = await folder.FetchAsync(uidsToFetch, items, ct);
        var summaryMap = summaries.ToDictionary(s => s.UniqueId);

        // Partition into byte-budgeted sub-batches (~10 MB or 35 messages max) so huge attachments never spike memory
        var subBatches = BuildByteBudgetedSubBatches(uidsToFetch, summaryMap, maxMessagesPerFetch: 35, maxBytesPerFetch: 10 * 1024 * 1024);

        foreach (var subBatch in subBatches)
        {
            ct.ThrowIfCancellationRequested();

            if (folder is ImapFolder imapFolder)
            {
                var rawByUid = new Dictionary<UniqueId, byte[]>(subBatch.Count);

                // Single pipelined UID FETCH (BODY.PEEK[]) for the entire sub-batch — zero per-message RTT & zero MailKit MIME re-serialization
                await imapFolder.GetStreamsAsync(
                    subBatch,
                    async (_, _, uid, stream, token) =>
                    {
                        var estimatedSize = summaryMap.TryGetValue(uid, out var s) && s.Size is long sz && sz > 0 && sz < 64 * 1024 * 1024
                            ? (int)sz
                            : 16 * 1024;
                        using var ms = new MemoryStream(estimatedSize);
                        await stream.CopyToAsync(ms, 81920, token);
                        rawByUid[uid] = ms.ToArray();
                    },
                    ct);

                foreach (var uid in subBatch)
                {
                    if (!rawByUid.TryGetValue(uid, out var rawBytes))
                    {
                        continue;
                    }

                    fetched.Add(BuildFetchedMessage(uid, summaryMap, rawBytes));
                }
            }
            else
            {
                foreach (var uid in subBatch)
                {
                    ct.ThrowIfCancellationRequested();
                    await using var stream = await folder.GetStreamAsync(uid, ct);
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, 81920, ct);
                    fetched.Add(BuildFetchedMessage(uid, summaryMap, ms.ToArray()));
                }
            }
        }

        return (fetched, folder.UidValidity, false);
    }

    private static FetchedImapMessage BuildFetchedMessage(
        UniqueId uid,
        Dictionary<UniqueId, IMessageSummary> summaryMap,
        byte[] rawBytes)
    {
        summaryMap.TryGetValue(uid, out var summary);
        var labels = summary?.GMailLabels?.ToList() ?? [];

        return new FetchedImapMessage(
            Uid: uid.Id,
            GmailThreadId: summary?.GMailThreadId?.ToString(),
            GmailMessageId: summary?.GMailMessageId?.ToString(),
            GmailLabels: labels,
            WasSeenOnServer: summary?.Flags?.HasFlag(MessageFlags.Seen) == true,
            WasFlaggedOnServer: summary?.Flags?.HasFlag(MessageFlags.Flagged) == true,
            InternalDate: summary?.InternalDate?.ToUniversalTime() ?? DateTimeOffset.UtcNow,
            RawEmlBytes: rawBytes);
    }

    public static List<List<UniqueId>> BuildByteBudgetedSubBatches(
        IList<UniqueId> uids,
        IReadOnlyDictionary<UniqueId, IMessageSummary> summaryMap,
        int maxMessagesPerFetch = 35,
        long maxBytesPerFetch = 10 * 1024 * 1024)
    {
        var result = new List<List<UniqueId>>();
        var current = new List<UniqueId>();
        long currentBytes = 0;

        foreach (var uid in uids)
        {
            long msgBytes = summaryMap.TryGetValue(uid, out var summary) && summary.Size is long sz
                ? sz
                : 64 * 1024;

            if (current.Count > 0 && (current.Count >= maxMessagesPerFetch || currentBytes + msgBytes > maxBytesPerFetch))
            {
                result.Add(current);
                current = new List<UniqueId>();
                currentBytes = 0;
            }

            current.Add(uid);
            currentBytes += msgBytes;
        }

        if (current.Count > 0)
        {
            result.Add(current);
        }

        return result;
    }

    public async Task<List<UniqueId>> FindAllBackfillUidsAsync(IMailFolder folder, uint oldestSyncedUid, CancellationToken ct)
    {
        if (oldestSyncedUid <= 1)
        {
            return [];
        }

        var range = new UniqueIdRange(UniqueId.MinValue, new UniqueId(oldestSyncedUid - 1));
        var uids = await folder.SearchAsync(SearchQuery.Uids(range), ct);
        // Order descending so backfill walks smoothly backward through time (newest historical mail first)
        return uids
            .Where(u => u.Id < oldestSyncedUid)
            .OrderByDescending(u => u.Id)
            .ToList();
    }

    public async Task<List<UniqueId>> FindInitialWindowUidsAsync(IMailFolder folder, int lookbackDays, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, lookbackDays));
        var uids = await folder.SearchAsync(SearchQuery.DeliveredAfter(cutoff), ct);
        return uids.OrderBy(u => u.Id).ToList();
    }

    public async Task<List<UniqueId>> FindIncrementalUidsAsync(IMailFolder folder, uint lastSyncedUid, CancellationToken ct)
    {
        if (lastSyncedUid == uint.MaxValue)
        {
            return [];
        }

        var range = new UniqueIdRange(new UniqueId(lastSyncedUid + 1), UniqueId.MaxValue);
        var uids = await folder.SearchAsync(SearchQuery.Uids(range), ct);
        return uids.Where(u => u.Id > lastSyncedUid).OrderBy(u => u.Id).ToList();
    }

    public async Task<List<UniqueId>> FindBackfillBatchUidsAsync(IMailFolder folder, uint oldestSyncedUid, int batchSize, CancellationToken ct)
    {
        if (oldestSyncedUid <= 1)
        {
            return [];
        }

        var range = new UniqueIdRange(UniqueId.MinValue, new UniqueId(oldestSyncedUid - 1));
        var uids = await folder.SearchAsync(SearchQuery.Uids(range), ct);
        // Take the newest of the older messages first (walking cleanly backward through time)
        return uids
            .Where(u => u.Id < oldestSyncedUid)
            .OrderByDescending(u => u.Id)
            .Take(batchSize)
            .OrderBy(u => u.Id)
            .ToList();
    }
}
