namespace Signet.Server.Data.Entities;

public sealed class Tag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string Color { get; set; } = "#6366f1";
    public bool IsSystem { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<MessageTag> MessageTags { get; set; } = [];
}

public sealed class MessageTag
{
    public Guid MessageId { get; set; }
    public EmailMessage Message { get; set; } = null!;
    public Guid TagId { get; set; }
    public Tag Tag { get; set; } = null!;

    public string Source { get; set; } = "manual"; // manual, triage, rule:{id}
    public DateTimeOffset AppliedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SavedView
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string Icon { get; set; } = "inbox";
    public string FilterJson { get; set; } = "{}";
    public int SortOrder { get; set; }
    public bool IsSystem { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Draft
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public Guid? ReplyToMessageId { get; set; }

    public string ToJson { get; set; } = "[]";
    public string CcJson { get; set; } = "[]";
    public string BccJson { get; set; } = "[]";
    public string Subject { get; set; } = "";
    public string BodyText { get; set; } = "";
    public string BodyHtml { get; set; } = "";
    public string Source { get; set; } = "manual"; // manual | ai_draft

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
