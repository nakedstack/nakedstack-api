using NakedStack.Api.Data;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint REST per pagine, cestino, preferiti e antenati. Restituiscono sempre stato completo e dati pronti alla UI.</summary>
public static class PagesEndpoints
{
    public static void MapPagesEndpoints(this WebApplication app)
    {
        var pages = app.MapGroup("/api/pages");

        pages.MapGet("/", async (CancellationToken ct) =>
        {
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new PageTreeResponse
            {
                Tree = tree,
                Favorites = favorites,
                FirstPageId = tree.FirstOrDefault()?.Id ?? string.Empty,
            });
        });

        // Crea la pagina insieme al primo blocco paragrafo: il client riceve lo stato completo.
        pages.MapPost("/", async (CreatePageRequest body, CancellationToken ct) =>
        {
            var page = await PagesRepository.CreatePageAsync(body, ct);
            var block = await BlocksRepository.CreateBlockAsync(new CreateBlockRequest
            {
                PageId = page.Id,
                Type = BlockTypes.Paragraph,
                Position = 0,
            }, ct);
            return Results.Json(new CreatePageResponse { Page = page, Block = block }, statusCode: 201);
        });

        pages.MapGet("/trash", async (CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetDeletedPagesAsync(ct)));

        pages.MapGet("/{id}", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.GetPageAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var blocks = await BlocksRepository.GetBlocksAsync(id, ct);
            return Results.Ok(new PageWithBlocks { Page = page, Blocks = blocks, IsEmpty = BlocksRepository.IsEmptyPage(blocks) });
        });

        pages.MapPut("/{id}", async (string id, UpdatePageRequest body, CancellationToken ct) =>
        {
            var page = await PagesRepository.UpdatePageAsync(id, body, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new UpdatePageResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        // Soft-delete: restituisce l'albero aggiornato e la pagina su cui navigare.
        // Se non resta nessuna pagina, ne crea una nuova con il primo blocco.
        pages.MapDelete("/{id}", async (string id, CancellationToken ct) =>
        {
            var tree = await PagesRepository.GetPageTreeAsync(ct);
            var nextPageId = PagesRepository.FindNextPageId(tree, id);
            await PagesRepository.DeletePageAsync(id, ct);
            var updatedTree = await PagesRepository.GetPageTreeAsync(ct);

            if (string.IsNullOrEmpty(nextPageId))
            {
                var fresh = await PagesRepository.CreatePageAsync(new CreatePageRequest { Title = "Untitled" }, ct);
                await BlocksRepository.CreateBlockAsync(new CreateBlockRequest { PageId = fresh.Id, Type = BlockTypes.Paragraph, Position = 0 }, ct);
                nextPageId = fresh.Id;
                updatedTree = await PagesRepository.GetPageTreeAsync(ct);
            }

            var favorites = PagesRepository.Flatten(updatedTree).Where(p => p.IsFavorite).ToList();
            return Results.Ok(new DeletePageResponse { NextPageId = nextPageId, Tree = updatedTree, Favorites = favorites });
        });

        pages.MapGet("/{id}/ancestors", async (string id, CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetPageAncestorsAsync(id, ct)));

        pages.MapPost("/{id}/favorite", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.ToggleFavoriteAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new ToggleFavoriteResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        pages.MapPost("/{id}/restore", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.RestorePageAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new RestorePageResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        pages.MapDelete("/{id}/permanent", async (string id, CancellationToken ct) =>
        {
            await PagesRepository.PermanentDeletePageAsync(id, ct);
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new PermanentDeleteResponse { Tree = tree, Favorites = favorites });
        });
    }
}
