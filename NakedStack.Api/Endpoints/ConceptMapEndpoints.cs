using System.Text.Json;
using NakedStack.Api.Agents;
using NakedStack.Api.ConceptMap;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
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

        maps.MapGet("/list", async (string? language, CancellationToken ct) =>
        {
            var lang = string.IsNullOrWhiteSpace(language) ? "it" : language;
            return Results.Ok(new ConceptMapListResponse
            {
                Items = await ConceptMapsRepository.GetListAsync(lang, ct),
            });
        });

        maps.MapPut("/{id:long}/topic", async (long id, UpdateConceptMapTopicRequest body, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Topic)) return ApiResults.BadRequest("Topic is required");
            var parentPageId = await ConceptMapsRepository.GetParentPageIdAsync(id, ct);
            var updated = await ConceptMapsRepository.UpdateTopicAsync(id, body.Topic.Trim(), ct);
            if (!updated) return ApiResults.NotFound("Concept map not found");
            await ContentProfiles.MarkAncestorsStaleAsync(parentPageId, ct);
            return Results.NoContent();
        });

        maps.MapPost("/{id:long}/favorite", async (long id, CancellationToken ct) =>
        {
            var favorite = await ConceptMapsRepository.ToggleFavoriteAsync(id, ct);
            if (favorite is null) return ApiResults.NotFound("Concept map not found");
            return Results.Ok(new ConceptMapFavoriteResponse { IsFavorite = favorite.Value });
        });

        maps.MapGet("/trash", async (string? language, CancellationToken ct) =>
        {
            var lang = string.IsNullOrWhiteSpace(language) ? "it" : language;
            return Results.Ok(new ConceptMapListResponse
            {
                Items = await ConceptMapsRepository.GetDeletedListAsync(lang, ct),
            });
        });

        maps.MapPost("/{id:long}/restore", async (long id, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var parentPageId = await ConceptMapsRepository.GetParentPageIdAsync(id, ct);
            var restored = await ConceptMapsRepository.RestoreAsync(id, ct);
            if (!restored) return ApiResults.NotFound("Concept map not found");

            // Reindicizza le descrizioni dei nodi salvate per la mappa ripristinata.
            var descriptions = await NodeDescriptionsRepository.GetAllAsync(id, ct);
            foreach (var description in descriptions)
            {
                await rag.IndexNodeDescriptionSafeAsync(id, description.NodeId, description.NodeLabel, description.Description);
            }
            await ContentProfiles.MarkAncestorsStaleAsync(parentPageId, ct);
            return Results.NoContent();
        });

        maps.MapDelete("/{id:long}/permanent", async (long id, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var parentPageId = await ConceptMapsRepository.GetParentPageIdAsync(id, ct);
            var deleted = await ConceptMapsRepository.DeleteAsync(id, ct);
            if (!deleted) return ApiResults.NotFound("Concept map not found");
            await ContentProfiles.MarkAncestorsStaleAsync(parentPageId, ct);
            return Results.NoContent();
        });

        maps.MapDelete("/{id:long}", async (long id, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var parentPageId = await ConceptMapsRepository.GetParentPageIdAsync(id, ct);
            var deleted = await ConceptMapsRepository.SoftDeleteAsync(id, ct);
            if (!deleted) return ApiResults.NotFound("Concept map not found");
            await ContentProfiles.MarkAncestorsStaleAsync(parentPageId, ct);
            return Results.NoContent();
        });

        maps.MapPost("/", async (GenerateConceptMapRequest body, ConceptMapGenerator generator, ContentProfileService ContentProfiles, CancellationToken ct) =>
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

            ConceptMapPayload payload;
            try
            {
                payload = await generator.GenerateAsync(body.Topic, lang, ct);
            }
            catch (JsonException)
            {
                return ApiResults.Error("Failed to parse concept map data");
            }

            long? conceptMapId = null;
            var version = 1;
            string? parentPageId = null;
            if (!string.IsNullOrWhiteSpace(body.TopicId))
            {
                // Se il topicId e una pagina esistente, il grafico viene contenuto in quella pagina.
                var parentPage = await PagesRepository.GetPageAsync(body.TopicId, ct);
                parentPageId = parentPage?.Id;
                var saved = await ConceptMapsRepository.SaveAsync(body.TopicId, lang, payload, parentPageId, ct);
                conceptMapId = saved.Id;
                version = saved.Version;
            }
            await ContentProfiles.MarkAncestorsStaleAsync(parentPageId, ct);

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
