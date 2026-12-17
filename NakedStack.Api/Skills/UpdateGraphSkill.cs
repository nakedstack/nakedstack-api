using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.Skills;

/// <summary>Skill per aggiungere concetti o relazioni a una mappa concettuale esistente.</summary>
public sealed class UpdateGraphSkill : ILibrarySkill
{
    private readonly LlmClient _client;

    public UpdateGraphSkill(LlmClient client) => _client = client;

    public SkillInfo Info => new()
    {
        Id = "update_graph",
        Name = "Aggiorna grafico",
        Description = "aggiunge concetti o relazioni a una mappa concettuale esistente",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var map = context.ConceptMapId is > 0
            ? await ConceptMapsRepository.GetByIdAsync(context.ConceptMapId.Value, ct)
            : await ConceptMapsRepository.GetLatestAsync(context.GraphTopicId ?? string.Empty, context.Language, ct);
        if (map is null)
            return new SkillResult { Success = false, Message = "Mappa concettuale non trovata." };

        var request = string.IsNullOrWhiteSpace(context.Content) ? context.Query : context.Content!;
        var prompt = BuildPrompt(map.Payload, request, context.Language);
        var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 2048, JsonObject = true }, ct);

        ConceptMapPayload patch;
        try
        {
            patch = JsonSerializer.Deserialize<ConceptMapPayload>(raw, NakedStackJson.Options) ?? new ConceptMapPayload();
        }
        catch (JsonException)
        {
            return new SkillResult { Success = false, Message = "Non sono riuscito a interpretare i nuovi concetti." };
        }

        var merged = Merge(map.Payload, patch);
        var saved = await ConceptMapsRepository.SaveAsync(map.TopicId, context.Language, merged, map.ParentPageId, ct);
        return new SkillResult
        {
            Message = $"Ho aggiornato la mappa concettuale \"{merged.Topic}\".",
            GraphTopicId = map.TopicId,
            GraphTitle = merged.Topic,
            ConceptMapId = saved.Id,
        };
    }

    private static string BuildPrompt(ConceptMapPayload existing, string request, string language)
    {
        var existingJson = JsonSerializer.Serialize(existing, NakedStackJson.Options);
        return $$"""
            Sei un cartografo che aggiorna una mappa concettuale esistente.
            Lingua: {{Prompts.LanguageName(language)}}.

            MAPPA ESISTENTE (JSON):
            {{existingJson}}

            RICHIESTA DELL'UTENTE:
            {{request}}

            Genera SOLO i nuovi nodi e archi da aggiungere, in JSON con questa struttura:
            {
              "nodes": [ { "id": "identificatore-unico", "label": "Nome concetto", "group": "categoria" } ],
              "edges": [ { "source": "id-nodo-partenza", "target": "id-nodo-arrivo", "relation": "tipo di relazione" } ]
            }

            Regole:
            - Non duplicare nodi o archi gia presenti.
            - Per collegarti a un nodo esistente usa il suo id.
            - Usa id semplici, in lowercase, senza spazi (usa trattini).
            - NON includere spiegazioni, solo JSON puro.
            """;
    }

    private static ConceptMapPayload Merge(ConceptMapPayload existing, ConceptMapPayload patch)
    {
        var nodes = existing.Nodes.ToList();
        foreach (var node in patch.Nodes ?? new List<RawGraphNode>())
        {
            if (string.IsNullOrWhiteSpace(node.Id)) continue;
            var index = nodes.FindIndex(n => string.Equals(n.Id, node.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) nodes[index] = node;
            else nodes.Add(node);
        }

        var edges = existing.Edges.ToList();
        foreach (var edge in patch.Edges ?? new List<RawGraphEdge>())
        {
            if (string.IsNullOrWhiteSpace(edge.Source) || string.IsNullOrWhiteSpace(edge.Target)) continue;
            var exists = edges.Any(e => e.Source == edge.Source && e.Target == edge.Target && e.Relation == edge.Relation);
            if (!exists) edges.Add(edge);
        }

        return new ConceptMapPayload
        {
            Topic = existing.Topic,
            Nodes = nodes,
            Edges = edges,
            Positions = existing.Positions,
        };
    }
}
