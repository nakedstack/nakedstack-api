using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NakedStack.Api.Configuration;

namespace NakedStack.Api.Ai;

/// <summary>Ruoli del modello di generazione testo.</summary>
public static class LlmRoles
{
    /// <summary>Generazione di testo: chat, ricerca, espansione, mappe, titoli, descrizioni.</summary>
    public const string Chat = "chat";
}

/// <summary>
/// Client per l'API chat completions compatibile OpenAI (OpenRouter di default).
/// Le decisioni (pertinenza RAG, scelta azione) sono delegate a JevClient (/decisions).
/// Configurazione da appsettings, launchSettings o variabili d'ambiente:
///   LLM_BASE_URL (default https://openrouter.ai/api/v1)
///   LLM_API_KEY (fallback OPENROUTER_API_KEY, DEEPSEEK_API_KEY)
///   LLM_MODEL_CHAT (default deepseek/deepseek-chat)
/// </summary>
public sealed class LlmClient
{
    private const string DefaultBaseUrl = "https://openrouter.ai/api/v1";
    private const string DefaultChatModel = "deepseek/deepseek-chat";

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public LlmClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    private string ResolveApiKey()
        => ConfigValue.FirstNonEmpty(_configuration, "LLM_API_KEY", "OPENROUTER_API_KEY", "DEEPSEEK_API_KEY")
            ?? throw new InvalidOperationException("Nessuna chiave API configurata (LLM_API_KEY, OPENROUTER_API_KEY o DEEPSEEK_API_KEY)");

    private string ResolveBaseUrl()
        => (ConfigValue.FirstNonEmpty(_configuration, "LLM_BASE_URL") ?? DefaultBaseUrl).TrimEnd('/');

    /// <summary>Modello di generazione testo.</summary>
    public string ResolveModel(string role)
    {
        return ConfigValue.FirstNonEmpty(_configuration, "LLM_MODEL_CHAT", "LLM_MODEL") ?? DefaultChatModel;
    }

    public sealed record Message(string Role, string Content);

    public sealed class CompletionOptions
    {
        public double Temperature { get; init; } = 0.7;
        public int MaxTokens { get; init; } = 2048;
        public bool JsonObject { get; init; }

        /// <summary>Ruolo del modello (LlmRoles.Chat o LlmRoles.Decision). Default: chat.</summary>
        public string Role { get; init; } = LlmRoles.Chat;
    }

    public async Task<string> CompleteAsync(IEnumerable<Message> messages, CompletionOptions? options = null, CancellationToken ct = default)
    {
        options ??= new CompletionOptions();

        using var request = BuildRequest(BuildPayload(messages, options, stream: false));
        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"LLM API error {(int)response.StatusCode}: {body}");
        }

        var parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return parsed?.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;
    }

    /// <summary>
    /// Completa la richiesta in streaming, notificando ogni frammento di testo tramite <paramref name="onDelta"/>.
    /// Senza callback usa la chiamata non in streaming.
    /// </summary>
    public async Task<string> CompleteStreamingAsync(
        IEnumerable<Message> messages,
        CompletionOptions? options,
        Action<string>? onDelta,
        CancellationToken ct = default)
    {
        if (onDelta is null) return await CompleteAsync(messages, options, ct);

        var builder = new StringBuilder();
        await foreach (var delta in StreamAsync(messages, options, ct))
        {
            builder.Append(delta);
            onDelta(delta);
        }
        return builder.ToString();
    }

    /// <summary>Streaming dei frammenti di testo dalla chat completions compatibile OpenAI.</summary>
    public async IAsyncEnumerable<string> StreamAsync(
        IEnumerable<Message> messages,
        CompletionOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        options ??= new CompletionOptions();

        using var request = BuildRequest(BuildPayload(messages, options, stream: true));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"LLM API error {(int)response.StatusCode}: {body}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line[5..].Trim();
            if (data.Length == 0) continue;
            if (data == "[DONE]") yield break;

            var delta = ParseDelta(data);
            if (!string.IsNullOrEmpty(delta)) yield return delta;
        }
    }

    private static string? ParseDelta(string data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0 ||
                !choices[0].TryGetProperty("delta", out var delta) ||
                !delta.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            return content.GetString();
        }
        catch (JsonException)
        {
            // Riga non valida o parziale: ignora e continua lo stream.
            return null;
        }
    }

    private Dictionary<string, object?> BuildPayload(IEnumerable<Message> messages, CompletionOptions options, bool stream)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = ResolveModel(options.Role),
            ["messages"] = messages.Select(m => new Dictionary<string, string> { ["role"] = m.Role, ["content"] = m.Content }).ToArray(),
            ["temperature"] = options.Temperature,
            ["max_tokens"] = options.MaxTokens,
        };
        if (options.JsonObject)
        {
            payload["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        }
        if (stream) payload["stream"] = true;
        return payload;
    }

    private HttpRequestMessage BuildRequest(Dictionary<string, object?> payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveBaseUrl()}/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveApiKey());
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "http://localhost:3000");
        request.Headers.TryAddWithoutValidation("X-Title", "nakedstack");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        return request;
    }

    private sealed class ChatCompletionResponse
    {
        [JsonPropertyName("choices")]
        public List<Choice>? Choices { get; set; }
    }

    private sealed class Choice
    {
        [JsonPropertyName("message")]
        public CompletionMessage? Message { get; set; }
    }

    private sealed class CompletionMessage
    {
        [JsonPropertyName("content")]
        public string? Content { get; set; }
    }
}
