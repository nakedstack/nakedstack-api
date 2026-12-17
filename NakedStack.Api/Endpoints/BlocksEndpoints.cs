using NakedStack.Api.Agents;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint REST per i blocchi delle pagine. Ogni mutazione restituisce lo stato aggiornato della pagina.</summary>
public static class BlocksEndpoints
{
    public static void MapBlocksEndpoints(this WebApplication app)
    {
        var blocks = app.MapGroup("/api/blocks");

        blocks.MapPost("/", async (CreateBlockRequest body, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.PageId) || string.IsNullOrWhiteSpace(body.Type))
                return ApiResults.BadRequest("page_id and type are required");
            if (!Guid.TryParse(body.PageId, out _))
                return ApiResults.BadRequest("page_id must be a valid UUID");
            if (!BlockTypes.All.Contains(body.Type))
                return ApiResults.BadRequest($"Unknown block type: {body.Type}");

            if (!string.IsNullOrWhiteSpace(body.AfterId))
            {
                var draft = new BlockDraft { Type = body.Type, Content = body.Content ?? new BlockContent(), Text = body.Text ?? string.Empty };
                var (created, all) = await BlocksRepository.InsertDraftsAsync(body.PageId, new List<BlockDraft> { draft }, body.AfterId, ct);
                var inserted = created.FirstOrDefault();
                if (inserted is null) return ApiResults.Error("Block insert failed");
                await rag.IndexPageSafeAsync(body.PageId);
                await ContentProfiles.MarkAncestorsStaleAsync(body.PageId, ct);
                return Results.Json(new CreateBlockResponse { Block = inserted, Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) }, statusCode: 201);
            }

            var block = await BlocksRepository.CreateBlockAsync(body, ct);
            var blocks = await BlocksRepository.GetBlocksAsync(body.PageId, ct);
            await rag.IndexPageSafeAsync(body.PageId);
            await ContentProfiles.MarkAncestorsStaleAsync(body.PageId, ct);
            return Results.Json(new CreateBlockResponse { Block = block, Blocks = blocks, IsEmpty = BlocksRepository.IsEmptyPage(blocks) }, statusCode: 201);
        });

        // Inserisce piu blocchi (bozze AI) dopo after_id o in fondo, in un'unica transazione.
        blocks.MapPost("/bulk", async (BulkBlocksRequest body, string? pageId, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(pageId) || !Guid.TryParse(pageId, out _))
                return ApiResults.BadRequest("page_id is required");
            if (body.Blocks is null || body.Blocks.Count == 0)
                return ApiResults.BadRequest("blocks are required");

            var (_, all) = await BlocksRepository.InsertDraftsAsync(pageId, body.Blocks, body.AfterId, ct);
            await rag.IndexPageSafeAsync(pageId);
            await ContentProfiles.MarkAncestorsStaleAsync(pageId, ct);
            return Results.Ok(new BlocksResponse { Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) });
        });

        // Sostituisce tutti i blocchi della pagina con le bozze fornite.
        blocks.MapPut("/replace", async (ReplaceBlocksRequest body, string? pageId, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(pageId) || !Guid.TryParse(pageId, out _))
                return ApiResults.BadRequest("page_id is required");
            if (body.Blocks is null)
                return ApiResults.BadRequest("blocks are required");

            var all = await BlocksRepository.ReplaceAllAsync(pageId, body.Blocks, ct);
            await rag.IndexPageSafeAsync(pageId);
            await ContentProfiles.MarkAncestorsStaleAsync(pageId, ct);
            return Results.Ok(new BlocksResponse { Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) });
        });

        // Sposta active_id nella posizione di over_id e restituisce lo stato aggiornato.
        blocks.MapPut("/reorder", async (ReorderBlocksRequest body, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.PageId) || string.IsNullOrWhiteSpace(body.ActiveId) || string.IsNullOrWhiteSpace(body.OverId))
                return ApiResults.BadRequest("page_id, active_id and over_id are required");

            var all = await BlocksRepository.MoveAsync(body.PageId, body.ActiveId, body.OverId, ct);
            await rag.IndexPageSafeAsync(body.PageId);
            await ContentProfiles.MarkAncestorsStaleAsync(body.PageId, ct);
            return Results.Ok(new BlocksResponse { Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) });
        });

        blocks.MapPut("/{id}", async (string id, UpdateBlockRequest body, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            if (body.Type is not null && !BlockTypes.All.Contains(body.Type))
                return ApiResults.BadRequest($"Unknown block type: {body.Type}");

            var block = await BlocksRepository.UpdateBlockAsync(id, body, ct);
            if (block is null) return ApiResults.NotFound("Block not found");
            var all = await BlocksRepository.GetBlocksAsync(block.PageId, ct);
            var contentChanged = body.Content is not null || body.Text is not null || body.Type is not null;
            if (contentChanged)
            {
                await rag.IndexPageSafeAsync(block.PageId);
                await ContentProfiles.MarkAncestorsStaleAsync(block.PageId, ct);
            }
            return Results.Ok(new UpdateBlockResponse { Block = block, Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) });
        });

        // Elimina il blocco; se era l'ultimo, ricrea un paragrafo vuoto come segnaposto.
        blocks.MapDelete("/{id}", async (string id, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var pageId = await BlocksRepository.GetPageIdAsync(id, ct);
            await BlocksRepository.DeleteBlockAsync(id, ct);
            var all = pageId is null ? new List<Block>() : await BlocksRepository.GetBlocksAsync(pageId, ct);
            if (pageId is not null && all.Count == 0)
            {
                await BlocksRepository.CreateBlockAsync(new CreateBlockRequest { PageId = pageId, Type = BlockTypes.Paragraph, Position = 0 }, ct);
                all = await BlocksRepository.GetBlocksAsync(pageId, ct);
            }
            if (pageId is not null)
            {
                await rag.IndexPageSafeAsync(pageId);
                await ContentProfiles.MarkAncestorsStaleAsync(pageId, ct);
            }
            return Results.Ok(new DeleteBlockResponse { Blocks = all, IsEmpty = BlocksRepository.IsEmptyPage(all) });
        });
    }
}
