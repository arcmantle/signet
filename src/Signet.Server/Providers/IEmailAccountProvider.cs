namespace Signet.Server.Providers;

public sealed record GmailProviderConfig(
    string ImapHost,
    int ImapPort,
    string SmtpHost,
    int SmtpPort,
    string Username,
    string AppPassword);

public sealed record ConnectionTestResult(bool Success, string Message, long? TotalMessages = null);

public sealed record OutboundAttachment(
    string FileName,
    string ContentType,
    byte[] Content);

public sealed record SendEmailCommand(
    List<string> To,
    List<string> Cc,
    List<string> Bcc,
    string Subject,
    string BodyText,
    string? BodyHtml = null,
    string? InReplyToMessageId = null,
    string? ReferencesHeader = null,
    List<OutboundAttachment>? Attachments = null);

public sealed record SentEmailResult(
    string MessageIdHeader,
    byte[] RawEmlBytes,
    DateTimeOffset SentAt);

public sealed record SyncBatchResult(
    int IngestedCount,
    int SkippedCount,
    uint? HighestUid,
    uint? LowestUid,
    uint? UidValidity,
    bool HasMoreBackfill);

public interface IEmailAccountProvider
{
    string ProviderType { get; }

    Task<ConnectionTestResult> TestConnectionAsync(string decryptedConfigJson, CancellationToken ct = default);

    Task<SentEmailResult> SendAsync(
        string fromDisplayName,
        string fromAddress,
        string decryptedConfigJson,
        SendEmailCommand command,
        CancellationToken ct = default);
}
