namespace Signet.Server.Data.Entities;

public sealed class ThemeDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Slug { get; set; }
    /// <summary>dark | light</summary>
    public string BaseMode { get; set; } = "dark";
    public bool IsSystem { get; set; }
    public bool IsActive { get; set; }

    /// <summary>JSON dictionary of CSS custom property design tokens (--bg-canvas, --accent, etc.)</summary>
    public string TokensJson { get; set; } = "{}";

    /// <summary>none | image | canvas</summary>
    public string BackgroundMode { get; set; } = "none";
    public Guid? BackgroundImageId { get; set; }
    public Guid? CanvasScriptId { get; set; }

    /// <summary>0.0 - 1.0 background layer opacity</summary>
    public double BackgroundOpacity { get; set; } = 0.85;
    /// <summary>px blur applied to background image</summary>
    public int BackgroundBlurPx { get; set; } = 0;
    /// <summary>0.4 - 1.0 UI surface translucency when a background is active</summary>
    public double SurfaceOpacity { get; set; } = 0.88;
    /// <summary>px backdrop-filter blur on UI surfaces when a background is active</summary>
    public int SurfaceBlurPx { get; set; } = 14;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BackgroundAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string FileName { get; set; }
    public required string StoredFileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CanvasScript
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string Description { get; set; } = "";
    public required string SourceTs { get; set; }
    public bool IsSystem { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
