using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Signet.Server.Data;
using Signet.Server.Data.Entities;
using Signet.Server.Security;

namespace Signet.Server.AI;

public sealed record ResolvedAiClient(
    IChatClient Client,
    AiProviderProfile Profile,
    string SensitivityTier,
    string RoutingReason);

public sealed record AiTestResult(bool Success, string Message, long LatencyMs, string? SampleReply = null);

public sealed class AiModelRouter(
    SignetDbContext db,
    ISecretProtector protector,
    IHttpClientFactory httpClientFactory)
{
    public async Task<AiSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        var settings = await db.AiSettings.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is not null) return settings;

        settings = new AiSettings { Id = 1 };
        db.AiSettings.Add(settings);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    public static (string Tier, string Reason) EvaluateSensitivity(EmailMessage message, AiSettings settings)
    {
        var domains = DeserializeStringList(settings.SensitiveDomainsJson);
        var keywords = DeserializeStringList(settings.SensitiveKeywordsJson);

        var fromAddr = (message.FromAddress ?? "").ToLowerInvariant();
        foreach (var domain in domains)
        {
            if (!string.IsNullOrWhiteSpace(domain) && fromAddr.Contains(domain.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                return ("sensitive", $"Matched sensitive domain pattern '{domain}'");
            }
        }

        var haystack = $"{message.Subject}\n{message.Snippet}".ToLowerInvariant();
        foreach (var kw in keywords)
        {
            if (!string.IsNullOrWhiteSpace(kw) && haystack.Contains(kw.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                return ("sensitive", $"Matched sensitive keyword '{kw}'");
            }
        }

        return ("standard", "Standard sensitivity");
    }

    public async Task<(ResolvedAiClient? Client, string? SkippedReason)> ResolveForMessageAsync(
        EmailMessage message,
        Guid? preferredProfileId,
        CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var (tier, sensitivityReason) = EvaluateSensitivity(message, settings);

        var profiles = await db.AiProviderProfiles
            .AsNoTracking()
            .Where(p => p.IsEnabled && p.Purpose == "chat")
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        if (profiles.Count == 0)
        {
            return (null, "No AI provider profiles configured.");
        }

        AiProviderProfile? chosen = null;
        string routingReason = sensitivityReason;

        if (tier == "sensitive" && settings.PrivacyMode != "allow_cloud")
        {
            // Prefer explicitly configured sensitive profile, else any local profile
            if (settings.SensitiveProfileId is Guid sensId)
            {
                chosen = profiles.FirstOrDefault(p => p.Id == sensId);
            }
            chosen ??= profiles.FirstOrDefault(p => p.IsLocal);

            if (chosen is null)
            {
                if (settings.PrivacyMode == "skip_sensitive_if_no_local")
                {
                    return (null, $"Skipped cloud AI ({sensitivityReason}; no local/sensitive model configured).");
                }
            }
            else
            {
                routingReason = $"Privacy routed to local/sensitive model '{chosen.Name}' ({sensitivityReason})";
            }
        }

        if (chosen is null && preferredProfileId is Guid prefId)
        {
            chosen = profiles.FirstOrDefault(p => p.Id == prefId);
            if (chosen is not null)
            {
                routingReason = $"Rule/explicit model '{chosen.Name}'";
            }
        }

        if (chosen is null && settings.DefaultTriageProfileId is Guid defId)
        {
            chosen = profiles.FirstOrDefault(p => p.Id == defId);
        }

        chosen ??= profiles[0];

        var client = CreateClient(chosen, DecryptKey(chosen.EncryptedApiKey));
        return (new ResolvedAiClient(client, chosen, tier, routingReason), null);
    }

    public async Task<AiTestResult> TestProfileAsync(
        string providerType,
        string baseUrl,
        string modelId,
        string? plaintextApiKey,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var temp = new AiProviderProfile
            {
                Name = "Test",
                ProviderType = providerType,
                BaseUrl = ResolveDefaultBaseUrl(providerType, baseUrl),
                ModelId = modelId
            };
            var client = CreateClient(temp, plaintextApiKey);
            var response = await client.GetResponseAsync(
                [new ChatMessage(ChatRole.User, "Reply with exactly: OK")],
                new ChatOptions { Temperature = 0f, MaxOutputTokens = 32 },
                ct);
            sw.Stop();

            return new AiTestResult(true, $"Connected to {modelId} in {sw.ElapsedMilliseconds}ms.", sw.ElapsedMilliseconds, response.Text.Trim());
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiTestResult(false, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<(AiProviderProfile? Profile, string? ApiKey, string? SkippedReason)> ResolveEmbeddingProfileAsync(
        EmailMessage? message,
        CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var profiles = await db.AiProviderProfiles
            .AsNoTracking()
            .Where(p => p.IsEnabled && p.Purpose == "embedding")
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        if (profiles.Count == 0)
        {
            return (null, null, "No embedding model profile configured.");
        }

        AiProviderProfile? chosen = null;
        if (settings.EmbeddingProfileId is Guid embId)
        {
            chosen = profiles.FirstOrDefault(p => p.Id == embId);
        }
        chosen ??= profiles[0];

        if (message is not null && settings.PrivacyMode != "allow_cloud")
        {
            var (tier, reason) = EvaluateSensitivity(message, settings);
            if (tier == "sensitive" && !chosen.IsLocal)
            {
                var localEmb = profiles.FirstOrDefault(p => p.IsLocal);
                if (localEmb is not null)
                {
                    chosen = localEmb;
                }
                else if (settings.PrivacyMode == "skip_sensitive_if_no_local")
                {
                    return (null, null, $"Skipped cloud embedding ({reason}; no local embedding model configured).");
                }
            }
        }

        return (chosen, DecryptKey(chosen.EncryptedApiKey), null);
    }

    public async Task<(ResolvedAiClient? Client, bool AllowSensitiveContext, string? Error)> ResolveChatForRagAsync(
        bool hasSensitiveContext,
        CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var profiles = await db.AiProviderProfiles
            .AsNoTracking()
            .Where(p => p.IsEnabled && p.Purpose == "chat")
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        if (profiles.Count == 0)
        {
            return (null, false, "No chat AI model configured. Add a model under AI & Models first.");
        }

        if (hasSensitiveContext && settings.PrivacyMode != "allow_cloud")
        {
            var local = (settings.SensitiveProfileId is Guid sid ? profiles.FirstOrDefault(p => p.Id == sid) : null)
                ?? profiles.FirstOrDefault(p => p.IsLocal);

            if (local is not null)
            {
                var c = CreateClient(local, DecryptKey(local.EncryptedApiKey));
                return (new ResolvedAiClient(c, local, "sensitive", $"Using local model '{local.Name}'"), true, null);
            }

            if (settings.PrivacyMode == "skip_sensitive_if_no_local")
            {
                var standard = (settings.DefaultTriageProfileId is Guid did ? profiles.FirstOrDefault(p => p.Id == did) : null)
                    ?? profiles[0];
                var c = CreateClient(standard, DecryptKey(standard.EncryptedApiKey));
                return (new ResolvedAiClient(c, standard, "standard", "Sensitive mail excluded from cloud context"), false, null);
            }
        }

        var chosen = (settings.DefaultTriageProfileId is Guid defId ? profiles.FirstOrDefault(p => p.Id == defId) : null)
            ?? profiles[0];
        var client = CreateClient(chosen, DecryptKey(chosen.EncryptedApiKey));
        return (new ResolvedAiClient(client, chosen, "standard", $"Using model '{chosen.Name}'"), true, null);
    }

    public IChatClient CreateClient(AiProviderProfile profile, string? plaintextApiKey)
    {
        var http = httpClientFactory.CreateClient("SignetAi");
        var baseUrl = ResolveDefaultBaseUrl(profile.ProviderType, profile.BaseUrl);

        return profile.ProviderType.ToLowerInvariant() switch
        {
            "anthropic" => new AnthropicChatClient(http, baseUrl, profile.ModelId, plaintextApiKey ?? ""),
            _ => new OpenAiCompatibleChatClient(http, baseUrl, profile.ModelId, plaintextApiKey)
        };
    }

    public static string ResolveDefaultBaseUrl(string providerType, string? baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl)) return baseUrl.Trim();
        return providerType.ToLowerInvariant() switch
        {
            "ollama" => "http://host.docker.internal:11434/v1",
            "openai" => "https://api.openai.com/v1",
            "gemini" => "https://generativelanguage.googleapis.com/v1beta/openai",
            "anthropic" => "https://api.anthropic.com",
            _ => "http://host.docker.internal:11434/v1"
        };
    }

    private string? DecryptKey(string? encrypted) =>
        string.IsNullOrWhiteSpace(encrypted) ? null : protector.Unprotect(encrypted);

    public static List<string> DeserializeStringList(string json)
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
}
