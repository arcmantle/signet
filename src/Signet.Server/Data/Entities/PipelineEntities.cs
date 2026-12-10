namespace Signet.Server.Data.Entities;

public sealed class MessageAiMetadata
{
    public Guid MessageId { get; set; }
    public EmailMessage Message { get; set; } = null!;

    public string Category { get; set; } = "uncategorized";
    public int PriorityScore { get; set; } = 50; // 0-100
    public string Summary { get; set; } = "";
    public string SensitivityTier { get; set; } = "standard"; // standard | sensitive
    public string ExtractedJson { get; set; } = "{}";
    public string ModelUsed { get; set; } = "";
    public int PipelineVersion { get; set; } = 1;
    public DateTimeOffset ProcessedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Rule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public int PriorityOrder { get; set; } = 100;
    public bool StopOnMatch { get; set; }

    public string ConditionsJson { get; set; } = "{}";
    public string? LlmPrompt { get; set; }
    public string? ModelProfile { get; set; }
    public string ActionsJson { get; set; } = "[]";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RuleRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RuleId { get; set; }
    public Guid MessageId { get; set; }
    public bool IsDryRun { get; set; }
    public bool Matched { get; set; }
    public string Reasoning { get; set; } = "";
    public string ActionsResultJson { get; set; } = "[]";
    public DateTimeOffset ExecutedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackgroundJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string JobType { get; set; } // sync_backfill, extract_attachment, triage_message, embed_message, run_rules
    public string PayloadJson { get; set; } = "{}";
    public string Status { get; set; } = "pending"; // pending, processing, completed, failed
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public string? LastError { get; set; }
    public DateTimeOffset RunAfter { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}
