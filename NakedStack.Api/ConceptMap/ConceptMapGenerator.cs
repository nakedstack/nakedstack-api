using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Contracts;
using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.ConceptMap;

/// <summary>Genera il payload di una mappa concettuale a partire da un argomento.</summary>
public sealed class ConceptMapGenerator
{
    private readonly LlmClient _client;

    public ConceptMapGenerator(LlmClient client) => _client = client;

    public async Task<ConceptMapPayload> GenerateAsync(string topic, string language, CancellationToken ct = default)
    {
        var prompt = Prompts.BuildConceptMapPrompt(topic, language);
        var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.6, MaxTokens = 2048, JsonObject = true }, ct);
        var generated = JsonSerializer.Deserialize<ConceptMapPayload>(raw, NakedStackJson.Options) ?? new ConceptMapPayload();
        return new ConceptMapPayload
        {
            Topic = topic,
            Nodes = generated.Nodes ?? new List<RawGraphNode>(),
            Edges = generated.Edges ?? new List<RawGraphEdge>(),
        };
    }
}
