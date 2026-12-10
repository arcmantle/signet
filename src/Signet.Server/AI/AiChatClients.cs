using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Signet.Server.AI;

/// <summary>
/// Microsoft.Extensions.AI IChatClient for OpenAI, Ollama (/v1), Gemini OpenAI-compat, and custom OpenAI-compatible endpoints.
/// </summary>
public sealed class OpenAiCompatibleChatClient(
    HttpClient httpClient,
    string baseUrl,
    string modelId,
    string? apiKey) : IChatClient
{
    private readonly string _endpoint = BuildEndpoint(baseUrl);

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var payload = new JsonObject
        {
            ["model"] = options?.ModelId ?? modelId,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject
            {
                ["role"] = MapRole(m.Role),
                ["content"] = m.Text ?? ""
            }).ToArray())
        };

        if (options?.Temperature is float temp)
        {
            payload["temperature"] = temp;
        }
        if (options?.MaxOutputTokens is int maxTok)
        {
            payload["max_tokens"] = maxTok;
        }
        if (options?.ResponseFormat is ChatResponseFormatJson)
        {
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var res = await httpClient.SendAsync(req, cancellationToken);
        var body = await res.Content.ReadAsStringAsync(cancellationToken);

        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"AI provider error ({(int)res.StatusCode}): {Truncate(body, 400)}");
        }

        using var doc = JsonDocument.Parse(body);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "";

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, content))
        {
            ModelId = options?.ModelId ?? modelId
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(IChatClient) ? this : null;

    public void Dispose()
    {
        // HttpClient lifecycle is managed by IHttpClientFactory
    }

    private static string BuildEndpoint(string rawBase)
    {
        var trimmed = rawBase.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
        {
            return $"{trimmed}/chat/completions";
        }
        return $"{trimmed}/v1/chat/completions";
    }

    private static string MapRole(ChatRole role)
    {
        if (role == ChatRole.System) return "system";
        if (role == ChatRole.Assistant) return "assistant";
        return "user";
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";
}

/// <summary>
/// Microsoft.Extensions.AI IChatClient for Anthropic Claude Messages API.
/// </summary>
public sealed class AnthropicChatClient(
    HttpClient httpClient,
    string baseUrl,
    string modelId,
    string apiKey) : IChatClient
{
    private readonly string _endpoint = baseUrl.Trim().TrimEnd('/') + "/v1/messages";

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var systemText = string.Join("\n\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        var convMessages = list.Where(m => m.Role != ChatRole.System).ToList();

        var payload = new JsonObject
        {
            ["model"] = options?.ModelId ?? modelId,
            ["max_tokens"] = options?.MaxOutputTokens ?? 1024,
            ["messages"] = new JsonArray(convMessages.Select(m => (JsonNode)new JsonObject
            {
                ["role"] = m.Role == ChatRole.Assistant ? "assistant" : "user",
                ["content"] = m.Text ?? ""
            }).ToArray())
        };

        if (!string.IsNullOrWhiteSpace(systemText))
        {
            payload["system"] = systemText;
        }
        if (options?.Temperature is float temp)
        {
            payload["temperature"] = temp;
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        using var res = await httpClient.SendAsync(req, cancellationToken);
        var body = await res.Content.ReadAsStringAsync(cancellationToken);

        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Anthropic error ({(int)res.StatusCode}): {body[..Math.Min(body.Length, 400)]}");
        }

        using var doc = JsonDocument.Parse(body);
        var textParts = doc.RootElement
            .GetProperty("content")
            .EnumerateArray()
            .Where(c => c.TryGetProperty("type", out var t) && t.GetString() == "text")
            .Select(c => c.GetProperty("text").GetString() ?? "");

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Join("", textParts)))
        {
            ModelId = options?.ModelId ?? modelId
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(IChatClient) ? this : null;

    public void Dispose() { }
}
