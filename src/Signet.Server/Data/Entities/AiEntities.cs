namespace Signet.Server.Data.Entities;

public sealed class AiProviderProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    /// <summary>ollama | openai | gemini | anthropic | openai_compatible</summary>
    public required string ProviderType { get; set; }
    /// <summary>chat | embedding</summary>
    public string Purpose { get; set; } = "chat";
    public required string BaseUrl { get; set; }
    public required string ModelId { get; set; }
    public string? EncryptedApiKey { get; set; }
    public bool IsLocal { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AiSettings
{
    public int Id { get; set; } = 1;
    public bool AutoTriageEnabled { get; set; } = true;
    public bool AutoEmbedEnabled { get; set; } = true;
    public Guid? DefaultTriageProfileId { get; set; }
    public Guid? SensitiveProfileId { get; set; }
    public Guid? EmbeddingProfileId { get; set; }
    /// <summary>route_sensitive_local | skip_sensitive_if_no_local | allow_cloud</summary>
    public string PrivacyMode { get; set; } = "skip_sensitive_if_no_local";
    public string SensitiveDomainsJson { get; set; } = "[]";
    public string SensitiveKeywordsJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
