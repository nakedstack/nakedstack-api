using NakedStack.Api.Data;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Endpoints;

/// <summary>Endpoint REST per i blocchi delle pagine.</summary>
public static class BlocksEndpoints
{
    public static void MapBlocksEndpoints(this WebApplication app)
    {
        var blocks = app.MapGroup("/api/blocks");

        blocks.MapPost("/", async (CreateBlockRequest body, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.PageId) || string.IsNullOrWhiteSpace(body.Type))
                return ApiResults.BadRequest("page_id and type are required");
            if (!Guid.TryParse(body.PageId, out _))
                return ApiResults.BadRequest("page_id must be a valid UUID");
            if (!BlockTypes.All.Contains(body.Type))
                return ApiResults.BadRequest($"Unknown block type: {body.Type}");

            var block = await BlocksRepository.CreateBlockAsync(body, ct);
            return Results.Json(block, statusCode: 201);
        });

        blocks.MapPut("/reorder", async (ReorderBlocksRequest body, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.PageId) || body.OrderedIds is null)
                return ApiResults.BadRequest("page_id and ordered_ids are required");

            await BlocksRepository.ReorderBlocksAsync(body.PageId, body.OrderedIds, ct);
            return Results.NoContent();
        });

        blocks.MapPut("/{id}", async (string id, UpdateBlockRequest body, CancellationToken ct) =>
        {
            if (body.Type is not null && !BlockTypes.All.Contains(body.Type))
                return ApiResults.BadRequest($"Unknown block type: {body.Type}");

            var block = await BlocksRepository.UpdateBlockAsync(id, body, ct);
            return block is null ? ApiResults.NotFound("Block not found") : Results.Ok(block);
        });

        blocks.MapDelete("/{id}", async (string id, CancellationToken ct) =>
        {
            await BlocksRepository.DeleteBlockAsync(id, ct);
            return Results.NoContent();
        });
    }
}
