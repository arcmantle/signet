namespace Signet.Server.Data.Entities;

public sealed class EmailThread
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;

    // Provider-native thread id (e.g. Gmail X-GM-THRID) or RFC fallback key
    public required string ExternalThreadKey { get; set; }
    public string Subject { get; set; } = "(no subject)";
    public string NormalizedSubject { get; set; } = "";
    public string Snippet { get; set; } = "";

    // JSON array of participant names/emails for fast list rendering
    public string ParticipantsJson { get; set; } = "[]";

    public int MessageCount { get; set; }
    public int UnreadCount { get; set; }
    public bool HasAttachments { get; set; }
    public bool IsStarred { get; set; }
    public bool IsArchived { get; set; }
    public bool IsTrashed { get; set; }
    public DateTimeOffset? SnoozedUntil { get; set; }

    // AI rollup fields (populated in Phase 2, nullable in Phase 1)
    public string? AiCategory { get; set; }
    public int? AiPriority { get; set; }
    public string? AiSummary { get; set; }

    public DateTimeOffset LastMessageAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<EmailMessage> Messages { get; set; } = [];
}
