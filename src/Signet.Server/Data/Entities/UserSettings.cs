namespace Signet.Server.Data.Entities;

public sealed class UserSettings
{
    public int Id { get; set; } = 1;

    /// <summary>block | always | trusted_only</summary>
    public string RemoteImagePolicy { get; set; } = "block";
    public string TrustedImageDomainsJson { get; set; } = "[]";

    /// <summary>html | plain</summary>
    public string DefaultBodyFormat { get; set; } = "html";
    public bool MarkReadOnOpen { get; set; } = true;
    public bool KeyboardShortcutsEnabled { get; set; } = true;
    public bool ShowAiSummariesInList { get; set; } = true;
    public bool CompactListDensity { get; set; } = false;

    /// <summary>split-right | split-bottom | list-only | drawer</summary>
    public string InboxLayout { get; set; } = "split-right";

    /// <summary>Optional PBKDF2-SHA256 passphrase override set in-app; overrides Signet__Passphrase env var when present.</summary>
    public string? PassphraseHash { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
