using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Signet.Server.Configuration;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.Endpoints;

public static partial class ThemeEndpoints
{
    public const long MaxImageBytes = 15 * 1024 * 1024; // 15 MB

    private static readonly Dictionary<string, string> AllowedImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
        ["image/avif"] = ".avif"
    };

    public sealed record UpsertThemeRequest(
        string Name,
        string BaseMode,
        Dictionary<string, string> Tokens,
        string BackgroundMode,
        Guid? BackgroundImageId,
        Guid? CanvasScriptId,
        double BackgroundOpacity,
        int BackgroundBlurPx,
        double SurfaceOpacity,
        int SurfaceBlurPx);

    public sealed record UpsertCanvasScriptRequest(
        string Name,
        string? Description,
        string SourceTs);

    public static void MapThemeEndpoints(this WebApplication app, RouteGroupBuilder api)
    {
        // Publicly readable active theme & background asset streaming so even the login screen matches your theme
        app.MapGet("/api/themes/active", async (SignetDbContext db, CancellationToken ct) =>
        {
            var theme = await db.Themes.AsNoTracking().FirstOrDefaultAsync(t => t.IsActive, ct)
                ?? await db.Themes.AsNoTracking().OrderBy(t => t.CreatedAt).FirstOrDefaultAsync(ct);

            if (theme is null) return Results.NotFound();

            string? scriptSource = null;
            string? scriptName = null;
            if (theme.CanvasScriptId is Guid sid)
            {
                var script = await db.CanvasScripts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct);
                scriptSource = script?.SourceTs;
                scriptName = script?.Name;
            }

            return Results.Ok(ToThemeDto(theme, scriptSource, scriptName));
        }).AllowAnonymous();

        app.MapGet("/api/themes/backgrounds/{id:guid}", async (
            Guid id,
            SignetDbContext db,
            IOptions<SignetOptions> opts,
            HttpResponse response,
            CancellationToken ct) =>
        {
            var asset = await db.BackgroundAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();

            var baseDir = Path.GetFullPath(opts.Value.BackgroundsDir);
            var absPath = Path.GetFullPath(Path.Combine(baseDir, asset.StoredFileName));
            if (!absPath.StartsWith(baseDir, StringComparison.Ordinal) || !File.Exists(absPath))
            {
                return Results.NotFound();
            }

            response.Headers.CacheControl = "public, max-age=31536000, immutable";
            var stream = new FileStream(absPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            return Results.File(stream, asset.ContentType);
        }).AllowAnonymous();

        // Authenticated theme, background asset, and TypeScript canvas script CRUD
        var themes = api.MapGroup("/themes");

        themes.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.Themes
                .AsNoTracking()
                .OrderByDescending(t => t.IsSystem)
                .ThenBy(t => t.Name)
                .ToListAsync(ct);

            return Results.Ok(list.Select(t => ToThemeDto(t, null, null)));
        });

        themes.MapPost("/", async (UpsertThemeRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
            {
                return Results.BadRequest(new { error = "Theme name is required." });
            }

            var baseSlug = Slugify(req.Name);
            var slug = baseSlug;
            var suffix = 2;
            while (await db.Themes.AnyAsync(t => t.Slug == slug, ct))
            {
                slug = $"{baseSlug}-{suffix++}";
            }

            var theme = new ThemeDefinition
            {
                Name = req.Name.Trim(),
                Slug = slug,
                BaseMode = req.BaseMode == "light" ? "light" : "dark",
                IsSystem = false,
                IsActive = false,
                TokensJson = JsonSerializer.Serialize(SanitizeTokens(req.Tokens)),
                BackgroundMode = SanitizeBgMode(req.BackgroundMode),
                BackgroundImageId = req.BackgroundImageId,
                CanvasScriptId = req.CanvasScriptId,
                BackgroundOpacity = Math.Clamp(req.BackgroundOpacity, 0.05, 1.0),
                BackgroundBlurPx = Math.Clamp(req.BackgroundBlurPx, 0, 40),
                SurfaceOpacity = Math.Clamp(req.SurfaceOpacity, 0.35, 1.0),
                SurfaceBlurPx = Math.Clamp(req.SurfaceBlurPx, 0, 32)
            };

            db.Themes.Add(theme);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/themes/{theme.Id}", ToThemeDto(theme, null, null));
        });

        themes.MapPut("/{id:guid}", async (Guid id, UpsertThemeRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var theme = await db.Themes.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (theme is null) return Results.NotFound();

            if (!string.IsNullOrWhiteSpace(req.Name)) theme.Name = req.Name.Trim();
            theme.BaseMode = req.BaseMode == "light" ? "light" : "dark";
            theme.TokensJson = JsonSerializer.Serialize(SanitizeTokens(req.Tokens));
            theme.BackgroundMode = SanitizeBgMode(req.BackgroundMode);
            theme.BackgroundImageId = req.BackgroundImageId;
            theme.CanvasScriptId = req.CanvasScriptId;
            theme.BackgroundOpacity = Math.Clamp(req.BackgroundOpacity, 0.05, 1.0);
            theme.BackgroundBlurPx = Math.Clamp(req.BackgroundBlurPx, 0, 40);
            theme.SurfaceOpacity = Math.Clamp(req.SurfaceOpacity, 0.35, 1.0);
            theme.SurfaceBlurPx = Math.Clamp(req.SurfaceBlurPx, 0, 32);
            theme.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);

            string? scriptSource = null;
            string? scriptName = null;
            if (theme.CanvasScriptId is Guid sid)
            {
                var s = await db.CanvasScripts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid, ct);
                scriptSource = s?.SourceTs;
                scriptName = s?.Name;
            }
            return Results.Ok(ToThemeDto(theme, scriptSource, scriptName));
        });

        themes.MapPost("/{id:guid}/activate", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var target = await db.Themes.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (target is null) return Results.NotFound();

            var all = await db.Themes.ToListAsync(ct);
            foreach (var t in all)
            {
                t.IsActive = t.Id == id;
            }
            await db.SaveChangesAsync(ct);

            string? scriptSource = null;
            string? scriptName = null;
            if (target.CanvasScriptId is Guid sid)
            {
                var s = await db.CanvasScripts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid, ct);
                scriptSource = s?.SourceTs;
                scriptName = s?.Name;
            }
            return Results.Ok(ToThemeDto(target, scriptSource, scriptName));
        });

        themes.MapDelete("/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var theme = await db.Themes.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (theme is null) return Results.NotFound();
            if (theme.IsSystem) return Results.BadRequest(new { error = "Built-in Dark and Light themes cannot be deleted." });

            var wasActive = theme.IsActive;
            db.Themes.Remove(theme);
            if (wasActive)
            {
                var fallback = await db.Themes.FirstOrDefaultAsync(t => t.Slug == "dark" && t.Id != id, ct);
                if (fallback is not null) fallback.IsActive = true;
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // --- Background Images ---
        themes.MapGet("/backgrounds", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.BackgroundAssets
                .AsNoTracking()
                .OrderByDescending(a => a.CreatedAt)
                .Select(a => new
                {
                    a.Id,
                    a.FileName,
                    a.ContentType,
                    a.SizeBytes,
                    Url = $"/api/themes/backgrounds/{a.Id}",
                    a.CreatedAt
                })
                .ToListAsync(ct);

            return Results.Ok(list);
        });

        themes.MapPost("/backgrounds", async (
            HttpRequest request,
            SignetDbContext db,
            IOptions<SignetOptions> opts,
            CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart/form-data upload with an image file." });
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "No image file provided." });
            }
            if (file.Length > MaxImageBytes)
            {
                return Results.BadRequest(new { error = "Image exceeds maximum allowed size (15 MB)." });
            }
            if (!AllowedImageTypes.TryGetValue(file.ContentType ?? "", out var ext))
            {
                return Results.BadRequest(new { error = "Unsupported image format. Use PNG, JPEG, WebP, GIF, or AVIF." });
            }

            var id = Guid.NewGuid();
            var storedFileName = $"{id:N}{ext}";
            var baseDir = Path.GetFullPath(opts.Value.BackgroundsDir);
            Directory.CreateDirectory(baseDir);

            var destPath = Path.Combine(baseDir, storedFileName);
            await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await file.CopyToAsync(fs, ct);
            }

            var asset = new BackgroundAsset
            {
                Id = id,
                FileName = Path.GetFileName(file.FileName),
                StoredFileName = storedFileName,
                ContentType = file.ContentType!,
                SizeBytes = file.Length
            };

            db.BackgroundAssets.Add(asset);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/themes/backgrounds/{asset.Id}", new
            {
                asset.Id,
                asset.FileName,
                asset.ContentType,
                asset.SizeBytes,
                Url = $"/api/themes/backgrounds/{asset.Id}",
                asset.CreatedAt
            });
        }).DisableAntiforgery();

        themes.MapDelete("/backgrounds/{id:guid}", async (
            Guid id,
            SignetDbContext db,
            IOptions<SignetOptions> opts,
            CancellationToken ct) =>
        {
            var asset = await db.BackgroundAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();

            var referencing = await db.Themes.Where(t => t.BackgroundImageId == id).ToListAsync(ct);
            foreach (var t in referencing)
            {
                t.BackgroundImageId = null;
                if (t.BackgroundMode == "image") t.BackgroundMode = "none";
            }

            db.BackgroundAssets.Remove(asset);
            await db.SaveChangesAsync(ct);

            var baseDir = Path.GetFullPath(opts.Value.BackgroundsDir);
            var absPath = Path.GetFullPath(Path.Combine(baseDir, asset.StoredFileName));
            if (absPath.StartsWith(baseDir, StringComparison.Ordinal) && File.Exists(absPath))
            {
                File.Delete(absPath);
            }

            return Results.NoContent();
        });

        // --- TypeScript Canvas Animation Scripts (JSON or multipart .ts upload!) ---
        themes.MapGet("/scripts", async (SignetDbContext db, CancellationToken ct) =>
        {
            var list = await db.CanvasScripts
                .AsNoTracking()
                .OrderByDescending(s => s.IsSystem)
                .ThenBy(s => s.Name)
                .ToListAsync(ct);

            return Results.Ok(list);
        });

        themes.MapGet("/scripts/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var script = await db.CanvasScripts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            return script is null ? Results.NotFound() : Results.Ok(script);
        });

        themes.MapPost("/scripts", async (HttpRequest request, SignetDbContext db, CancellationToken ct) =>
        {
            string name;
            string description;
            string sourceTs;

            if (request.HasFormContentType)
            {
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.FirstOrDefault();
                if (file is null || file.Length == 0)
                {
                    return Results.BadRequest(new { error = "Provide a .ts script file." });
                }
                if (file.Length > 512 * 1024)
                {
                    return Results.BadRequest(new { error = "Script exceeds 512 KB limit." });
                }
                using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8);
                sourceTs = await reader.ReadToEndAsync(ct);
                name = form["name"].FirstOrDefault() ?? Path.GetFileNameWithoutExtension(file.FileName);
                description = form["description"].FirstOrDefault() ?? $"Uploaded from {file.FileName}";
            }
            else
            {
                var req = await request.ReadFromJsonAsync<UpsertCanvasScriptRequest>(ct);
                if (req is null || string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.SourceTs))
                {
                    return Results.BadRequest(new { error = "Name and sourceTs are required." });
                }
                name = req.Name.Trim();
                description = req.Description?.Trim() ?? "";
                sourceTs = req.SourceTs;
            }

            var baseSlug = Slugify(name);
            var slug = string.IsNullOrWhiteSpace(baseSlug) ? $"script-{Guid.NewGuid():N}"[..16] : baseSlug;
            var suffix = 2;
            while (await db.CanvasScripts.AnyAsync(s => s.Slug == slug, ct))
            {
                slug = $"{baseSlug}-{suffix++}";
            }

            var script = new CanvasScript
            {
                Name = name,
                Slug = slug,
                Description = description,
                SourceTs = sourceTs,
                IsSystem = false
            };

            db.CanvasScripts.Add(script);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/themes/scripts/{script.Id}", script);
        }).DisableAntiforgery();

        themes.MapPut("/scripts/{id:guid}", async (Guid id, UpsertCanvasScriptRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var script = await db.CanvasScripts.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (script is null) return Results.NotFound();

            if (!string.IsNullOrWhiteSpace(req.Name)) script.Name = req.Name.Trim();
            if (req.Description is not null) script.Description = req.Description.Trim();
            script.SourceTs = req.SourceTs ?? "";
            script.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(script);
        });

        themes.MapDelete("/scripts/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var script = await db.CanvasScripts.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (script is null) return Results.NotFound();
            if (script.IsSystem) return Results.BadRequest(new { error = "Built-in starter scripts cannot be deleted (you can edit or duplicate them)." });

            var referencing = await db.Themes.Where(t => t.CanvasScriptId == id).ToListAsync(ct);
            foreach (var t in referencing)
            {
                t.CanvasScriptId = null;
                if (t.BackgroundMode == "canvas") t.BackgroundMode = "none";
            }

            db.CanvasScripts.Remove(script);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static object ToThemeDto(ThemeDefinition t, string? scriptSource, string? scriptName) =>
        new
        {
            t.Id,
            t.Name,
            t.Slug,
            t.BaseMode,
            t.IsSystem,
            t.IsActive,
            Tokens = ParseTokens(t.TokensJson),
            t.BackgroundMode,
            t.BackgroundImageId,
            BackgroundImageUrl = t.BackgroundImageId is Guid bid ? $"/api/themes/backgrounds/{bid}" : null,
            t.CanvasScriptId,
            CanvasScriptName = scriptName,
            CanvasScriptSource = scriptSource,
            t.BackgroundOpacity,
            t.BackgroundBlurPx,
            t.SurfaceOpacity,
            t.SurfaceBlurPx,
            t.UpdatedAt
        };

    private static Dictionary<string, string> ParseTokens(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private static Dictionary<string, string> SanitizeTokens(Dictionary<string, string>? tokens)
    {
        var clean = new Dictionary<string, string>();
        if (tokens is null) return clean;
        foreach (var (k, v) in tokens)
        {
            if (k.StartsWith("--", StringComparison.Ordinal) && k.Length <= 64 && !string.IsNullOrWhiteSpace(v) && v.Length <= 120)
            {
                clean[k.Trim()] = v.Trim();
            }
        }
        return clean;
    }

    private static string SanitizeBgMode(string? mode) =>
        (mode ?? "none").Trim().ToLowerInvariant() switch
        {
            "image" => "image",
            "canvas" => "canvas",
            _ => "none"
        };

    private static string Slugify(string input) =>
        NonSlugRegex().Replace((input ?? "").Trim().ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonSlugRegex();
}
