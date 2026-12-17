using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Api.Rendering;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint della memoria vettoriale (RAG): ricerca, statistiche, reindicizzazione.</summary>
public static class RagEndpoints
{
    public static void MapRagEndpoints(this WebApplication app)
    {
        var rag = app.MapGroup("/api/rag");

        // Ricerca semantica: embedding della query, similarita pgvector, rerank con JEV.
        rag.MapPost("/search", async (RagSearchRequest body, RagService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query)) return ApiResults.BadRequest("query is required");
            var chunks = await service.RetrieveAsync(body.Query, body.TopK, body.Rerank, ct);
            return Results.Ok(new RagSearchResponse { Query = body.Query, Chunks = chunks });
        });

        rag.MapGet("/stats", async (EmbeddingsClient embeddings, JevClient jev, CancellationToken ct) =>
        {
            var (chunks, pages) = await RagRepository.StatsAsync(ct);
            return Results.Ok(new RagStatsResponse
            {
                Chunks = chunks,
                Pages = pages,
                EmbeddingModel = embeddings.Model,
                DecisionModel = jev.Model,
            });
        });

        // Reindicizza tutte le pagine esistenti nella memoria vettoriale.
        rag.MapPost("/reindex", async (RagService service, CancellationToken ct) =>
            Results.Ok(await service.ReindexAllAsync(ct)));

        // Elenco dei contenuti indicizzati nella memoria vettoriale, con la pagina collegata.
        rag.MapGet("/memory", async (string? sourceType, int? limit, int? offset, CancellationToken ct) =>
        {
            var items = await RagRepository.ListMemoryAsync(sourceType, limit ?? 100, offset ?? 0, ct);
            foreach (var item in items)
            {
                item.ContentBlocks = MarkdownRenderer.RenderDocument(item.Content);
            }
            var total = await RagRepository.CountMemoryAsync(sourceType, ct);
            return Results.Ok(new RagMemoryListResponse { Items = items, Total = total });
        });

        // Elimina un singolo contenuto dalla memoria vettoriale.
        rag.MapDelete("/memory/{id:long}", async (long id, CancellationToken ct) =>
        {
            var deleted = await RagRepository.DeleteChunkAsync(id, ct);
            return deleted ? Results.NoContent() : ApiResults.NotFound("Chunk not found");
        });

        // Elimina i contenuti orfani: pagine o mappe eliminate o mancanti.
        rag.MapPost("/memory/cleanup", async (CancellationToken ct) =>
        {
            var deleted = await RagRepository.DeleteOrphansAsync(ct);
            return Results.Ok(new RagCleanupResponse { Deleted = deleted });
        });
    }
}
