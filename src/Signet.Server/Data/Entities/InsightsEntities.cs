namespace Signet.Server.Data.Entities;

public sealed class ExtractedRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public EmailMessage Message { get; set; } = null!;
    public Guid ThreadId { get; set; }

    /// <summary>receipt | task | event | tracking | subscription</summary>
    public required string RecordType { get; set; }
    public required string Title { get; set; }
    public string VendorOrParty { get; set; } = "";
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public DateTimeOffset? DueOrEventDate { get; set; }
    /// <summary>open | done | archived</summary>
    public string Status { get; set; } = "open";
    public string DataJson { get; set; } = "{}";
    public string ModelUsed { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class EmailDigest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Title { get; set; }
    /// <summary>daily_briefing | newsletters | unread_rollup</summary>
    public required string DigestType { get; set; }
    public int WindowHours { get; set; } = 24;
    public int MessageCount { get; set; }
    public required string MarkdownContent { get; set; }
    public string IncludedThreadIdsJson { get; set; } = "[]";
    public string ModelUsed { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
