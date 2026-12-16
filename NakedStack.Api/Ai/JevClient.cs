using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NakedStack.Api.Ai;

/// <summary>
/// Client per l'endpoint /decisions di OpenRouter (modello JEV, es. typesafe/jev-1.16).
/// JEV non genera testo: risponde a domande strutturate (predicate, choice, score, noul, box)
/// su uno stato testuale. Usato per le decisioni: pertinenza dei passaggi RAG, azione AI da eseguire.
/// </summary>
public sealed class JevClient
{
    private const string DefaultBaseUrl = "https://openrouter.ai/api/v1";
    private const string DefaultDecisionModel = "typesafe/jev-1.16";

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;

    public JevClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    public string Model => _configuration["LLM_MODEL_DECISION"]
        ?? Environment.GetEnvironmentVariable("LLM_MODEL_DECISION")
        ?? DefaultDecisionModel;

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

    /// <summary>Risposta a una domanda predicate: probabilita (0..1) che il predicato sia vero.</summary>
    public async Task<double> PredicateAsync(string state, string predicate, string trueCriteria, string falseCriteria, CancellationToken ct = default)
    {
        var questions = new Dictionary<string, object>
        {
            ["q"] = new Dictionary<string, object>
            {
                ["type"] = "predicate",
                ["predicate"] = predicate,
                ["criteria"] = new Dictionary<string, string> { ["true"] = trueCriteria, ["false"] = falseCriteria },
            },
        };
        var answers = await AskAsync(state, questions, ct);
        if (answers.TryGetValue("q", out var answer) && answer.ValueKind == JsonValueKind.Object)
        {
            if (answer.TryGetProperty("noul", out var noul) && noul.ValueKind == JsonValueKind.Number)
            {
                return noul.GetDouble();
            }
            if (answer.TryGetProperty("predicate", out var pred) && pred.ValueKind == JsonValueKind.Number)
            {
                return pred.GetDouble();
            }
        }
        return 0;
    }

    /// <summary>Risposta a piu domande predicate in un'unica chiamata: mappa chiave -> probabilita (0..1).</summary>
    public async Task<Dictionary<string, double>> PredicatesAsync(string state, Dictionary<string, (string Predicate, string TrueCriteria, string FalseCriteria)> predicates, CancellationToken ct = default)
    {
        var questions = predicates.ToDictionary(
            kv => kv.Key,
            kv => (object)new Dictionary<string, object>
            {
                ["type"] = "predicate",
                ["predicate"] = kv.Value.Predicate,
                ["criteria"] = new Dictionary<string, string> { ["true"] = kv.Value.TrueCriteria, ["false"] = kv.Value.FalseCriteria },
            });

        var answers = await AskAsync(state, questions, ct);
        var result = new Dictionary<string, double>();
        foreach (var (key, answer) in answers)
        {
            if (answer.ValueKind != JsonValueKind.Object) continue;
            if (answer.TryGetProperty("noul", out var noul) && noul.ValueKind == JsonValueKind.Number)
            {
                result[key] = noul.GetDouble();
            }
            else if (answer.TryGetProperty("predicate", out var pred) && pred.ValueKind == JsonValueKind.Number)
            {
                result[key] = pred.GetDouble();
            }
        }
        return result;
    }

    /// <summary>Risposta a una domanda choice: restituisce la chiave scelta e la confidenza.</summary>
    public async Task<(string Choice, double Confidence)> ChoiceAsync(string state, string question, Dictionary<string, string> criteria, CancellationToken ct = default)
    {
        var questions = new Dictionary<string, object>
        {
            ["q"] = new Dictionary<string, object>
            {
                ["type"] = "choice",
                ["question"] = question,
                ["criteria"] = criteria,
            },
        };
        var answers = await AskAsync(state, questions, ct);
        if (answers.TryGetValue("q", out var answer) && answer.ValueKind == JsonValueKind.Object)
        {
            var choice = answer.TryGetProperty("choice", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : string.Empty;
            var confidence = answer.TryGetProperty("confidence", out var conf) && conf.ValueKind == JsonValueKind.Number ? conf.GetDouble() : 0;
            return (choice, confidence);
        }
        return (string.Empty, 0);
    }

    private async Task<Dictionary<string, JsonElement>> AskAsync(string state, Dictionary<string, object> questions, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["state"] = state,
            ["questions"] = questions,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveBaseUrl()}/decisions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ResolveApiKey());
        request.Headers.TryAddWithoutValidation("HTTP-Referer", "http://localhost:3000");
        request.Headers.TryAddWithoutValidation("X-Title", "nakedstack");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"JEV decisions API error {(int)response.StatusCode}: {body}");
        }

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Object)
        {
            return new Dictionary<string, JsonElement>();
        }

        var result = new Dictionary<string, JsonElement>();
        foreach (var property in answers.EnumerateObject())
        {
            result[property.Name] = property.Value.Clone();
        }
        return result;
    }
}
