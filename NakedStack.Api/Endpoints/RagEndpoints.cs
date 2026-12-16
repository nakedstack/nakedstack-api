using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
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
    }
}
