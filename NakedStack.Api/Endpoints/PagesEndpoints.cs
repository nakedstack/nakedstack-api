using NakedStack.Api.Data;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint REST per pagine, cestino, preferiti e antenati.</summary>
public static class PagesEndpoints
{
    public static void MapPagesEndpoints(this WebApplication app)
    {
        var pages = app.MapGroup("/api/pages");

        pages.MapGet("/", async (CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetPageTreeAsync(ct)));

        pages.MapPost("/", async (CreatePageRequest body, CancellationToken ct) =>
        {
            var page = await PagesRepository.CreatePageAsync(body, ct);
            return Results.Json(page, statusCode: 201);
        });

        pages.MapGet("/trash", async (CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetDeletedPagesAsync(ct)));

        pages.MapGet("/{id}", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.GetPageAsync(id, ct);
            if (page is null) return ApiResults.NotFound("Not found");
            var blocks = await BlocksRepository.GetBlocksAsync(id, ct);
            return Results.Ok(new PageWithBlocks { Page = page, Blocks = blocks });
        });

        pages.MapPut("/{id}", async (string id, UpdatePageRequest body, CancellationToken ct) =>
        {
            var page = await PagesRepository.UpdatePageAsync(id, body, ct);
            return page is null ? ApiResults.NotFound("Not found") : Results.Ok(page);
        });

        pages.MapDelete("/{id}", async (string id, CancellationToken ct) =>
        {
            await PagesRepository.DeletePageAsync(id, ct);
            return Results.NoContent();
        });

        pages.MapGet("/{id}/ancestors", async (string id, CancellationToken ct) =>
            Results.Ok(await PagesRepository.GetPageAncestorsAsync(id, ct)));

        pages.MapPost("/{id}/favorite", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.ToggleFavoriteAsync(id, ct);
            return page is null ? ApiResults.NotFound("Not found") : Results.Ok(page);
        });

        pages.MapPost("/{id}/restore", async (string id, CancellationToken ct) =>
        {
            var page = await PagesRepository.RestorePageAsync(id, ct);
            return page is null ? ApiResults.NotFound("Not found") : Results.Ok(page);
        });

        pages.MapDelete("/{id}/permanent", async (string id, CancellationToken ct) =>
        {
            await PagesRepository.PermanentDeletePageAsync(id, ct);
            return Results.NoContent();
        });
    }
}
