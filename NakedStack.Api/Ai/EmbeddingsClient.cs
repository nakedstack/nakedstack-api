using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NakedStack.Api.Configuration;

namespace NakedStack.Api.Ai;

/// <summary>
/// Client per l'API embeddings compatibile OpenAI (OpenRouter di default).
/// Configurazione da appsettings, launchSettings o variabili d'ambiente:
///   LLM_BASE_URL (default https://openrouter.ai/api/v1)
///   LLM_API_KEY (fallback OPENROUTER_API_KEY, DEEPSEEK_API_KEY)
///   LLM_MODEL_EMBEDDING (obbligatorio: modello di embedding, es. cohere/embed-multilingual-v3.0)
/// </summary>
public sealed class EmbeddingsClient
{
    private const string DefaultBaseUrl = "https://openrouter.ai/api/v1";

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public EmbeddingsClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    /// <summary>Modello di embedding dichiarato tramite LLM_MODEL_EMBEDDING (nessun default implicito).</summary>
    public string Model => ConfigValue.FirstNonEmpty(_configuration, "LLM_MODEL_EMBEDDING")
        ?? throw new InvalidOperationException("LLM_MODEL_EMBEDDING non configurato");

    private string ResolveApiKey()
        => ConfigValue.FirstNonEmpty(_configuration, "LLM_API_KEY", "OPENROUTER_API_KEY", "DEEPSEEK_API_KEY")
            ?? throw new InvalidOperationException("Nessuna chiave API configurata (LLM_API_KEY, OPENROUTER_API_KEY o DEEPSEEK_API_KEY)");

    private string ResolveBaseUrl()
        => (ConfigValue.FirstNonEmpty(_configuration, "LLM_BASE_URL") ?? DefaultBaseUrl).TrimEnd('/');

    /// <summary>Calcola l'embedding di un singolo testo.</summary>
    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["input"] = text,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveBaseUrl()}/embeddings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveApiKey());
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "http://localhost:3000");
        request.Headers.TryAddWithoutValidation("X-Title", "nakedstack");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Embeddings API error {(int)response.StatusCode}: {body}");
        }

        var parsed = JsonSerializer.Deserialize<EmbeddingsResponse>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        var embedding = parsed?.Data?.FirstOrDefault()?.Embedding;
        if (embedding is null || embedding.Length == 0)
        {
            throw new InvalidOperationException("Risposta embeddings vuota");
        }
        return embedding;
    }

    private sealed class EmbeddingsResponse
    {
        [JsonPropertyName("data")]
        public List<EmbeddingItem>? Data { get; set; }
    }

    private sealed class EmbeddingItem
    {
        [JsonPropertyName("embedding")]
        public float[]? Embedding { get; set; }
    }
}
