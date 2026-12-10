using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Realtime;

namespace Signet.Server.Endpoints;

public static partial class ViewEndpoints
{
    public sealed record CreateTagRequest(string Name, string? Color);
    public sealed record CreateSavedViewRequest(string Name, string? Icon, string FilterJson);

    public static void MapViewAndTagEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/views", async (SignetDbContext db, CancellationToken ct) =>
        {
            var views = await db.SavedViews
                .AsNoTracking()
                .OrderBy(v => v.SortOrder)
                .ThenBy(v => v.Name)
                .ToListAsync(ct);

            var now = DateTimeOffset.UtcNow;
            var inboxUnread = await db.Threads.CountAsync(t => !t.IsArchived && !t.IsTrashed && (t.SnoozedUntil == null || t.SnoozedUntil <= now) && t.UnreadCount > 0, ct);
            var totalUnread = await db.Threads.CountAsync(t => !t.IsTrashed && t.UnreadCount > 0, ct);
            var snoozedCount = await db.Threads.CountAsync(t => !t.IsTrashed && t.SnoozedUntil != null && t.SnoozedUntil > now, ct);
            var starredCount = await db.Threads.CountAsync(t => t.IsStarred && !t.IsTrashed, ct);

            return Results.Ok(views.Select(v => new
            {
                v.Id,
                v.Name,
                v.Slug,
                v.Icon,
                v.FilterJson,
                v.SortOrder,
                v.IsSystem,
                BadgeCount = v.Slug switch
                {
                    "inbox" => inboxUnread,
                    "unread" => totalUnread,
                    "snoozed" => snoozedCount,
                    "starred" => starredCount,
                    _ => 0
                }
            }));
        });

        api.MapPost("/views", async (CreateSavedViewRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var slug = Slugify(req.Name);
            if (string.IsNullOrWhiteSpace(slug)) return Results.BadRequest(new { error = "Invalid view name." });
            if (await db.SavedViews.AnyAsync(v => v.Slug == slug, ct))
            {
                return Results.Conflict(new { error = "A view with this name already exists." });
            }

            var view = new SavedView
            {
                Name = req.Name.Trim(),
                Slug = slug,
                Icon = string.IsNullOrWhiteSpace(req.Icon) ? "filter" : req.Icon.Trim(),
                FilterJson = string.IsNullOrWhiteSpace(req.FilterJson) ? "{}" : req.FilterJson,
                SortOrder = 100,
                IsSystem = false
            };

            db.SavedViews.Add(view);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/views/{view.Id}", view);
        });

        api.MapDelete("/views/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var view = await db.SavedViews.FirstOrDefaultAsync(v => v.Id == id, ct);
            if (view is null) return Results.NotFound();
            if (view.IsSystem) return Results.BadRequest(new { error = "System views cannot be deleted." });

            db.SavedViews.Remove(view);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/tags", async (SignetDbContext db, CancellationToken ct) =>
        {
            var tags = await db.Tags
                .AsNoTracking()
                .OrderBy(t => t.Name)
                .Select(t => new
                {
                    t.Id,
                    t.Name,
                    t.Slug,
                    t.Color,
                    t.IsSystem,
                    ThreadCount = db.Messages
                        .Where(m => !m.IsTrashed && m.MessageTags.Any(mt => mt.TagId == t.Id))
                        .Select(m => m.ThreadId)
                        .Distinct()
                        .Count()
                })
                .ToListAsync(ct);

            return Results.Ok(tags);
        });

        api.MapPost("/tags", async (CreateTagRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var slug = Slugify(req.Name);
            if (string.IsNullOrWhiteSpace(slug)) return Results.BadRequest(new { error = "Invalid tag name." });
            if (await db.Tags.AnyAsync(t => t.Slug == slug, ct))
            {
                return Results.Conflict(new { error = "A tag with this name already exists." });
            }

            var tag = new Tag
            {
                Name = req.Name.Trim(),
                Slug = slug,
                Color = string.IsNullOrWhiteSpace(req.Color) ? "#6366f1" : req.Color.Trim(),
                IsSystem = false
            };

            db.Tags.Add(tag);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/tags/{tag.Id}", tag);
        });

        api.MapDelete("/tags/{id:guid}", async (Guid id, SignetDbContext db, CancellationToken ct) =>
        {
            var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tag is null) return Results.NotFound();

            db.Tags.Remove(tag);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/stats", async (SignetDbContext db, CancellationToken ct) =>
        {
            var totalMessages = await db.Messages.CountAsync(ct);
            var totalThreads = await db.Threads.CountAsync(ct);
            var totalEmlBytes = await db.Messages.SumAsync(m => (long?)m.EmlSizeBytes, ct) ?? 0L;
            var totalAccounts = await db.Accounts.CountAsync(ct);
            var pendingJobs = await db.BackgroundJobs.CountAsync(j => j.Status == "pending", ct);
            var draftCount = await db.Drafts.CountAsync(ct);

            return Results.Ok(new
            {
                totalMessages,
                totalThreads,
                totalEmlBytes,
                totalAccounts,
                pendingJobs,
                draftCount
            });
        });

        api.MapGet("/events", async (HttpContext ctx, EventStreamHub hub, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";

            var (id, reader) = hub.Subscribe();
            try
            {
                await ctx.Response.WriteAsync("event: connected\ndata: {\"ok\":true}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);

                await foreach (var json in reader.ReadAllAsync(ct))
                {
                    await ctx.Response.WriteAsync($"data: {json}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected
            }
            finally
            {
                hub.Unsubscribe(id);
            }
        });
    }

    private static string Slugify(string input)
    {
        var lower = (input ?? "").Trim().ToLowerInvariant();
        return NonSlugRegex().Replace(lower, "-").Trim('-');
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonSlugRegex();
}
