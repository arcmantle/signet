namespace Signet.Server.Data.Entities;

public sealed class DigestSchedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Daily Morning Briefing";
    public string DigestType { get; set; } = "daily_briefing"; // daily_briefing | newsletter_rollup | action_items
    public int WindowHours { get; set; } = 24;
    public int IntervalHours { get; set; } = 24; // 24 = daily, 168 = weekly
    public string WebhookUrl { get; set; } = "";
    public string WebhookFormat { get; set; } = "generic"; // generic | discord | ntfy
    public bool Enabled { get; set; } = true;
    public DateTimeOffset NextRunAt { get; set; } = DateTimeOffset.UtcNow.AddHours(24);
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ApiToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Personal Agent Token";
    public string TokenPrefix { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Scopes { get; set; } = "read,search,draft"; // read-only + local drafts; NEVER send/delete
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
