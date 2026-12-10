namespace Signet.Server.Data.Entities;

public sealed class EmailMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public Guid ThreadId { get; set; }
    public EmailThread Thread { get; set; } = null!;

    // Provider & RFC identifiers
    public uint? ImapUid { get; set; }
    public string? ProviderMessageId { get; set; } // e.g. X-GM-MSGID
    public string? MessageIdHeader { get; set; }   // RFC 5322 Message-ID
    public string? InReplyToHeader { get; set; }
    public string? ReferencesHeader { get; set; }
    public string Direction { get; set; } = "inbound"; // inbound | outbound

    // Immutable raw .eml relative path under /data/eml
    public required string EmlPath { get; set; }
    public long EmlSizeBytes { get; set; }
    public string ContentHash { get; set; } = "";

    // Parsed envelope
    public string FromName { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string ToJson { get; set; } = "[]";
    public string CcJson { get; set; } = "[]";
    public string BccJson { get; set; } = "[]";
    public string ReplyToJson { get; set; } = "[]";
    public string Subject { get; set; } = "(no subject)";
    public string Snippet { get; set; } = "";

    // Parsed content
    public string BodyText { get; set; } = "";
    public string BodyHtmlSanitized { get; set; } = "";
    public bool HasRemoteImages { get; set; }
    public string HeadersJson { get; set; } = "{}";
    public string ProviderLabelsJson { get; set; } = "[]"; // Gmail X-GM-LABELS captured read-only

    // Local app state (Signet is source of truth)
    public bool IsRead { get; set; }
    public bool IsStarred { get; set; }
    public bool IsArchived { get; set; }
    public bool IsTrashed { get; set; }

    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<EmailAttachment> Attachments { get; set; } = [];
    public List<MessageTag> MessageTags { get; set; } = [];
    public MessageAiMetadata? AiMetadata { get; set; }
}
