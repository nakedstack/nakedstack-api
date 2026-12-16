using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NakedStack.Api.Ai;

/// <summary>Ruoli del modello: generazione di contenuto e decisione.</summary>
public static class LlmRoles
{
    /// <summary>Generazione di testo: chat, ricerca, espansione.</summary>
    public const string Chat = "chat";

    /// <summary>Decisioni e output strutturati: azioni AI sulla pagina, mappe concettuali, titoli, suggerimenti, descrizioni nodo.</summary>
    public const string Decision = "decision";
}

/// <summary>
/// Client per l'API chat completions compatibile OpenAI (OpenRouter di default).
/// Configurazione da ambiente/.env:
///   LLM_BASE_URL (default https://openrouter.ai/api/v1)
///   LLM_API_KEY (fallback OPENROUTER_API_KEY, DEEPSEEK_API_KEY)
///   LLM_MODEL_CHAT (default deepseek/deepseek-chat)
///   LLM_MODEL_DECISION (default typesafe/jev-router, il modello che prende le decisioni)
/// </summary>
public sealed class LlmClient
{
    private const string DefaultBaseUrl = "https://openrouter.ai/api/v1";
    private const string DefaultChatModel = "deepseek/deepseek-chat";
    private const string DefaultDecisionModel = "typesafe/jev-router";

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public LlmClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    private string ResolveApiKey()
        => _configuration["LLM_API_KEY"]
            ?? _configuration["OPENROUTER_API_KEY"]
            ?? _configuration["DEEPSEEK_API_KEY"]
            ?? Environment.GetEnvironmentVariable("LLM_API_KEY")
            ?? Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")
            ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")
            ?? throw new InvalidOperationException("Nessuna chiave API configurata (LLM_API_KEY, OPENROUTER_API_KEY o DEEPSEEK_API_KEY)");

    private string ResolveBaseUrl()
        => (_configuration["LLM_BASE_URL"] ?? Environment.GetEnvironmentVariable("LLM_BASE_URL") ?? DefaultBaseUrl).TrimEnd('/');

    /// <summary>Modello per ruolo: chat (generazione) o decision (JEV).</summary>
    public string ResolveModel(string role)
    {
        if (role == LlmRoles.Decision)
        {
            return _configuration["LLM_MODEL_DECISION"]
                ?? Environment.GetEnvironmentVariable("LLM_MODEL_DECISION")
                ?? DefaultDecisionModel;
        }
        return _configuration["LLM_MODEL_CHAT"]
            ?? _configuration["LLM_MODEL"]
            ?? Environment.GetEnvironmentVariable("LLM_MODEL_CHAT")
            ?? Environment.GetEnvironmentVariable("LLM_MODEL")
            ?? DefaultChatModel;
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

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveBaseUrl()}/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveApiKey());
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "http://localhost:3000");
        request.Headers.TryAddWithoutValidation("X-Title", "nakedstack");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"LLM API error {(int)response.StatusCode}: {body}");
        }

        var parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return parsed?.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;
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
