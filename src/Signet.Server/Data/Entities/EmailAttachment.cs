namespace Signet.Server.Data.Entities;

public sealed class EmailAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public EmailMessage Message { get; set; } = null!;

    public int PartIndex { get; set; }
    public required string FileName { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
    public string? ContentId { get; set; }
    public bool IsInline { get; set; }
    public long SizeBytes { get; set; }

    // Populated in Phase 3 for PDF/DOCX/TXT/CSV indexing
    public string? ExtractedText { get; set; }
    public string ExtractionStatus { get; set; } = "pending"; // pending, done, skipped, failed

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
