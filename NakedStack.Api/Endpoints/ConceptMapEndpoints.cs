using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Api.ConceptMap;
using NakedStack.Api.Data;
using NakedStack.Contracts;
using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint REST per le mappe concettuali versionate. Restituiscono sempre viste pronte al rendering.</summary>
public static class ConceptMapEndpoints
{
    public static void MapConceptMapEndpoints(this WebApplication app)
    {
        var maps = app.MapGroup("/api/concept-map");

        maps.MapGet("/", async (string? topicId, string? language, string? conceptMapId, string? layout, CancellationToken ct) =>
        {
            var lang = string.IsNullOrWhiteSpace(language) ? "it" : language;
            var layoutId = string.IsNullOrWhiteSpace(layout) ? "radial" : layout;

            if (!string.IsNullOrWhiteSpace(conceptMapId))
            {
                if (!long.TryParse(conceptMapId, out var id)) return ApiResults.BadRequest("conceptMapId must be numeric");
                var cm = await ConceptMapsRepository.GetByIdAsync(id, ct);
                if (cm is null) return ApiResults.NotFound("Concept map not found");
                var versions = !string.IsNullOrWhiteSpace(topicId)
                    ? await ConceptMapsRepository.GetVersionsAsync(topicId, lang, ct)
                    : new List<ConceptMapVersion>();
                return Results.Ok(ConceptMapViewBuilder.Build(cm.Payload, cm.Id, cm.Version, versions, cached: false, layoutId));
            }

            if (string.IsNullOrWhiteSpace(topicId)) return ApiResults.BadRequest("topicId is required");
            return Results.Ok(new ConceptMapVersionsResponse
            {
                Versions = await ConceptMapsRepository.GetVersionsAsync(topicId, lang, ct),
            });
        });

        maps.MapPost("/", async (GenerateConceptMapRequest body, LlmClient client, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Topic)) return ApiResults.BadRequest("Topic is required");
            var lang = string.IsNullOrWhiteSpace(body.Language) ? "it" : body.Language;
            var layoutId = string.IsNullOrWhiteSpace(body.Layout) ? "radial" : body.Layout;

            if (!string.IsNullOrWhiteSpace(body.TopicId) && !body.Regenerate)
            {
                var cached = await ConceptMapsRepository.GetLatestAsync(body.TopicId, lang, ct);
                if (cached is not null)
                {
                    var versions = await ConceptMapsRepository.GetVersionsAsync(body.TopicId, lang, ct);
                    return Results.Ok(ConceptMapViewBuilder.Build(cached.Payload, cached.Id, versions.FirstOrDefault()?.Version ?? cached.Version, versions, cached: true, layoutId));
                }
            }

            var prompt = Prompts.BuildConceptMapPrompt(body.Topic, lang);
            // Decisione: il modello sceglie nodi e relazioni della mappa (JEV).
            var raw = await client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
                new LlmClient.CompletionOptions { Temperature = 0.6, MaxTokens = 2048, JsonObject = true, Role = LlmRoles.Decision }, ct);

            ConceptMapPayload payload;
            try
            {
                var generated = JsonSerializer.Deserialize<ConceptMapPayload>(raw, NakedStackJson.Options) ?? new ConceptMapPayload();
                payload = new ConceptMapPayload
                {
                    Topic = body.Topic,
                    Nodes = generated.Nodes ?? new List<RawGraphNode>(),
                    Edges = generated.Edges ?? new List<RawGraphEdge>(),
                };
            }
            catch (JsonException)
            {
                return ApiResults.Error("Failed to parse concept map data");
            }

            long? conceptMapId = null;
            var version = 1;
            if (!string.IsNullOrWhiteSpace(body.TopicId))
            {
                var saved = await ConceptMapsRepository.SaveAsync(body.TopicId, lang, payload, ct);
                conceptMapId = saved.Id;
                version = saved.Version;
            }

            var allVersions = !string.IsNullOrWhiteSpace(body.TopicId)
                ? await ConceptMapsRepository.GetVersionsAsync(body.TopicId, lang, ct)
                : new List<ConceptMapVersion>();

            return Results.Ok(ConceptMapViewBuilder.Build(payload, conceptMapId, version, allVersions, cached: false, layoutId));
        });

        // Salva le posizioni finali dopo il drag e restituisce la vista aggiornata.
        maps.MapPut("/positions", async (SavePositionsRequest body, CancellationToken ct) =>
        {
            if (body.ConceptMapId <= 0) return ApiResults.BadRequest("conceptMapId is required");
            if (body.Nodes is null) return ApiResults.BadRequest("nodes are required");

            var existing = await ConceptMapsRepository.GetByIdAsync(body.ConceptMapId, ct);
            if (existing is null) return ApiResults.NotFound("Concept map not found");

            existing.Payload.Positions = body.Nodes.ToDictionary(n => n.Id, n => new NodePosition { X = n.X, Y = n.Y });
            await ConceptMapsRepository.UpdatePayloadAsync(body.ConceptMapId, existing.Payload, ct);
            return Results.Ok(ConceptMapViewBuilder.Build(existing.Payload, existing.Id, existing.Version, new List<ConceptMapVersion>(), cached: false));
        });
    }
}
