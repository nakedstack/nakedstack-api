using NakedStack.Api.Agents;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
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
        pages.MapPost("/", async (CreatePageRequest body, RagService rag, ContentProfileService ContentProfiles, PageLinkService pageLink, CancellationToken ct) =>
        {
            var page = await PagesRepository.CreatePageAsync(body, ct);
            var block = await BlocksRepository.CreateBlockAsync(new CreateBlockRequest
            {
                PageId = page.Id,
                Type = BlockTypes.Paragraph,
                Position = 0,
            }, ct);
            await rag.IndexPageSafeAsync(page.Id);
            await ContentProfiles.MarkAncestorsStaleAsync(page.Id, ct);
            if (!string.IsNullOrWhiteSpace(page.ParentId))
            {
                await pageLink.LinkParentChildAsync(page.ParentId, page.Id, page.Title, ct);
            }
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

        pages.MapPut("/{id}", async (string id, UpdatePageRequest body, RagService rag, ContentProfileService ContentProfiles, PageLinkService pageLink, CancellationToken ct) =>
        {
            var before = await PagesRepository.GetPageAsync(id, ct);
            var page = await PagesRepository.UpdatePageAsync(id, body, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            await rag.IndexPageSafeAsync(id);
            await ContentProfiles.MarkAncestorsStaleAsync(id, ct);
            if (before is not null && before.Title != page.Title)
            {
                await pageLink.UpdateLinkTitlesAsync(page.Id, page.Title, ct);
            }
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new UpdatePageResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        // Soft-delete: restituisce l'albero aggiornato e la pagina su cui navigare.
        // Se non resta nessuna pagina, nextPageId e vuoto e il client mostra la pagina vuota.
        pages.MapDelete("/{id}", async (string id, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var page = await PagesRepository.GetPageAsync(id, ct);
            var parentId = page?.ParentId;
            var tree = await PagesRepository.GetPageTreeAsync(ct);
            var nextPageId = PagesRepository.FindNextPageId(tree, id);
            await PagesRepository.DeletePageAsync(id, ct);
            await ContentProfiles.MarkAncestorsStaleAsync(parentId, ct);
            var updatedTree = await PagesRepository.GetPageTreeAsync(ct);

            var favorites = PagesRepository.Flatten(updatedTree).Where(p => p.IsFavorite).ToList();
            return Results.Ok(new DeletePageResponse { NextPageId = nextPageId, Tree = updatedTree, Favorites = favorites });
        });

        pages.MapGet("/{id}/ancestors", async (string id, CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetPageAncestorsAsync(id, ct)));

        // Profilo aggiornato di una cartella: sintesi, tag, temi, toni e riflessioni.
        pages.MapGet("/{id}/profile", async (string id, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var profile = await ContentProfiles.GetProfileAsync(id, ct);
            return profile is null ? ApiResults.NotFound("Folder not found") : Results.Ok(profile);
        });

        pages.MapPost("/{id}/favorite", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.ToggleFavoriteAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new ToggleFavoriteResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        pages.MapPost("/{id}/restore", async (string id, RagService rag, ContentProfileService ContentProfiles, CancellationToken ct) =>
        {
            var page = await PagesRepository.RestorePageAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var subtreeIds = await PagesRepository.GetSubtreeIdsAsync(id, ct);
            foreach (var pageId in subtreeIds)
            {
                await rag.IndexPageSafeAsync(pageId);
            }
            await ContentProfiles.MarkAncestorsStaleAsync(id, ct);
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new RestorePageResponse { Page = page, Tree = tree, Favorites = favorites });
        });

        pages.MapDelete("/{id}/permanent", async (string id, ContentProfileService ContentProfiles, PageLinkService pageLink, CancellationToken ct) =>
        {
            var page = await PagesRepository.GetPageAsync(id, ct);
            var parentId = page?.ParentId;
            await pageLink.RemoveLinksToPageAsync(id, ct);
            await PagesRepository.PermanentDeletePageAsync(id, ct);
            await ContentProfiles.MarkAncestorsStaleAsync(parentId, ct);
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return Results.Ok(new PermanentDeleteResponse { Tree = tree, Favorites = favorites });
        });
    }
}
