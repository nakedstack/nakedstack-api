using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NakedStack.Api.Ai;

/// <summary>Client minimale per l'API chat completions di DeepSeek (compatibile OpenAI).</summary>
public sealed class DeepSeekClient
{
    private const string BaseUrl = "https://api.deepseek.com/v1";
    private const string Model = "deepseek-chat";

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public DeepSeekClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    private string ResolveApiKey()
        => _configuration["DEEPSEEK_API_KEY"]
            ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")
            ?? throw new InvalidOperationException("DEEPSEEK_API_KEY environment variable is not set");

    public sealed record Message(string Role, string Content);

    public sealed class CompletionOptions
    {
        public double Temperature { get; init; } = 0.7;
        public int MaxTokens { get; init; } = 2048;
        public bool JsonObject { get; init; }
    }

    public async Task<string> CompleteAsync(IEnumerable<Message> messages, CompletionOptions? options = null, CancellationToken ct = default)
    {
        options ??= new CompletionOptions();

        var payload = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["messages"] = messages.Select(m => new Dictionary<string, string> { ["role"] = m.Role, ["content"] = m.Content }).ToArray(),
            ["temperature"] = options.Temperature,
            ["max_tokens"] = options.MaxTokens,
        };
        if (options.JsonObject)
        {
            payload["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveApiKey());
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"DeepSeek API error {(int)response.StatusCode}: {body}");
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
