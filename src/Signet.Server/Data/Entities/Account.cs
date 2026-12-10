namespace Signet.Server.Data.Entities;

public sealed class Account
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string DisplayName { get; set; }
    public required string EmailAddress { get; set; }
    public string ProviderType { get; set; } = "gmail_imap_smtp";

    // Encrypted JSON payload (IMAP/SMTP host, port, username, App Password, etc.)
    public required string EncryptedConfig { get; set; }

    public bool IsEnabled { get; set; } = true;
    public int InitialSyncDays { get; set; } = 90;

    // Sync state & watermarks
    public uint? ImapUidValidity { get; set; }
    public uint? LastSyncedUid { get; set; }
    public uint? OldestSyncedUid { get; set; }
    public bool FullBackfillCompleted { get; set; }
    public bool BackfillRequested { get; set; }
    public string SyncStatus { get; set; } = "idle"; // idle, syncing, listening, error
    public string? LastSyncError { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<EmailThread> Threads { get; set; } = [];
    public List<EmailMessage> Messages { get; set; } = [];
}
