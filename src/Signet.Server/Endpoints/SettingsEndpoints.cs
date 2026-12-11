using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Signet.Server.Data;
using Signet.Server.Data.Entities;

namespace Signet.Server.Endpoints;

public static class SettingsEndpoints
{
    public sealed record UpdateUserSettingsRequest(
        string RemoteImagePolicy,
        List<string> TrustedImageDomains,
        string DefaultBodyFormat,
        bool MarkReadOnOpen,
        bool KeyboardShortcutsEnabled,
        bool ShowAiSummariesInList,
        bool CompactListDensity,
        string? InboxLayout = null);

    public sealed record TrustDomainRequest(string Domain);

    public static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/settings");

        group.MapGet("/", async (SignetDbContext db, CancellationToken ct) =>
        {
            var s = await GetOrCreateAsync(db, ct);
            return Results.Ok(ToDto(s));
        });

        group.MapPut("/", async (UpdateUserSettingsRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var s = await GetOrCreateAsync(db, ct);
            s.RemoteImagePolicy = req.RemoteImagePolicy is "always" or "trusted_only" or "block"
                ? req.RemoteImagePolicy
                : "block";

            var cleanDomains = (req.TrustedImageDomains ?? [])
                .Select(NormalizeDomain)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();
            s.TrustedImageDomainsJson = JsonSerializer.Serialize(cleanDomains);

            s.DefaultBodyFormat = req.DefaultBodyFormat == "plain" ? "plain" : "html";
            s.MarkReadOnOpen = req.MarkReadOnOpen;
            s.KeyboardShortcutsEnabled = req.KeyboardShortcutsEnabled;
            s.ShowAiSummariesInList = req.ShowAiSummariesInList;
            s.CompactListDensity = req.CompactListDensity;
            if (!string.IsNullOrWhiteSpace(req.InboxLayout))
            {
                s.InboxLayout = req.InboxLayout is "split-right" or "split-bottom" or "list-only" or "drawer"
                    ? req.InboxLayout
                    : "split-right";
            }
            s.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(s));
        });

        group.MapPost("/trust-domain", async (TrustDomainRequest req, SignetDbContext db, CancellationToken ct) =>
        {
            var domain = NormalizeDomain(req.Domain);
            if (string.IsNullOrWhiteSpace(domain))
            {
                return Results.BadRequest(new { error = "A valid domain or email address is required." });
            }

            var s = await GetOrCreateAsync(db, ct);
            var list = ParseDomains(s.TrustedImageDomainsJson);
            if (!list.Contains(domain, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(domain);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                s.TrustedImageDomainsJson = JsonSerializer.Serialize(list);
                s.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(ToDto(s));
        });
    }

    public static async Task<UserSettings> GetOrCreateAsync(SignetDbContext db, CancellationToken ct)
    {
        var existing = await db.UserSettings.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (existing is not null) return existing;

        existing = new UserSettings { Id = 1 };
        db.UserSettings.Add(existing);
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public static List<string> ParseDomains(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static string NormalizeDomain(string? raw)
    {
        var v = (raw ?? "").Trim().ToLowerInvariant();
        if (v.Contains('@'))
        {
            v = v.Split('@')[^1];
        }
        return v.TrimStart('.').Trim();
    }

    public static bool EvaluateSenderTrust(
        EmailMessage msg,
        HashSet<string> trustedDomains,
        HashSet<string> repliedAddresses)
    {
        if (msg.Direction == "outbound") return true;

        var fromAddr = (msg.FromAddress ?? "").Trim().ToLowerInvariant();
        var fromDomain = NormalizeDomain(fromAddr);

        if (!string.IsNullOrWhiteSpace(fromDomain) && trustedDomains.Contains(fromDomain))
            return true;

        if (!string.IsNullOrWhiteSpace(fromAddr) && repliedAddresses.Contains(fromAddr))
            return true;

        // AI-assisted trust signal: human or receipt/security mail with solid priority & no marketing/promo flag
        if (msg.AiMetadata is { } ai)
        {
            if (ai.Category is "human" or "receipt" or "security" && ai.PriorityScore >= 55)
                return true;
        }

        return false;
    }

    private static object ToDto(UserSettings s) =>
        new
        {
            s.RemoteImagePolicy,
            TrustedImageDomains = ParseDomains(s.TrustedImageDomainsJson),
            s.DefaultBodyFormat,
            s.MarkReadOnOpen,
            s.KeyboardShortcutsEnabled,
            s.ShowAiSummariesInList,
            s.CompactListDensity,
            s.InboxLayout,
            HasCustomPassphrase = !string.IsNullOrWhiteSpace(s.PassphraseHash),
            s.UpdatedAt
        };
}
