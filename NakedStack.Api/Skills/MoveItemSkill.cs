using NakedStack.Api.Agents;
using NakedStack.Api.Data;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Skills;

/// <summary>Skill per spostare una pagina, una cartella o un grafico in un'altra cartella o in radice.</summary>
public sealed class MoveItemSkill : ILibrarySkill
{
    private readonly ContentProfileService _ContentProfiles;

    public MoveItemSkill(ContentProfileService ContentProfiles)
    {
        _ContentProfiles = ContentProfiles;
    }

    public SkillInfo Info => new()
    {
        Id = "move_item",
        Name = "Sposta elemento",
        Description = "sposta una pagina, una cartella o un grafico in un'altra cartella o in radice",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.ItemKind) || string.IsNullOrWhiteSpace(context.ItemId))
            return new SkillResult { Success = false, Message = "Elemento da spostare non indicato." };

        var parentId = string.IsNullOrWhiteSpace(context.ParentId) ? null : context.ParentId;

        if (context.ItemKind == "graph")
        {
            if (!long.TryParse(context.ItemId, out var conceptMapId))
                return new SkillResult { Success = false, Message = "Grafico non valido." };
            if (parentId is not null)
            {
                var parent = await PagesRepository.GetPageAsync(parentId, ct);
                if (parent is null) return new SkillResult { Success = false, Message = "Cartella di destinazione non trovata." };
            }
            var graph = await ConceptMapsRepository.GetByIdAsync(conceptMapId, ct);
            if (graph is null) return new SkillResult { Success = false, Message = "Grafico non trovato." };
            var oldGraphParentId = graph.ParentPageId;
            var moved = await ConceptMapsRepository.UpdateParentPageAsync(conceptMapId, parentId, ct);
            if (!moved) return new SkillResult { Success = false, Message = "Grafico non trovato." };
            await _ContentProfiles.MarkAncestorsStaleAsync(oldGraphParentId, ct);
            await _ContentProfiles.MarkAncestorsStaleAsync(parentId, ct);
            var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
            return new SkillResult
            {
                Message = "Ho spostato il grafico.",
                Tree = tree,
                Favorites = favorites,
            };
        }

        var page = await PagesRepository.GetPageAsync(context.ItemId, ct);
        if (page is null) return new SkillResult { Success = false, Message = "Pagina o cartella non trovata." };

        if (parentId is not null)
        {
            if (parentId == page.Id)
                return new SkillResult { Success = false, Message = "Non posso spostare un elemento dentro se stesso." };
            var parent = await PagesRepository.GetPageAsync(parentId, ct);
            if (parent is null)
                return new SkillResult { Success = false, Message = "Cartella di destinazione non trovata." };
            if (await PagesRepository.IsInSubtreeAsync(page.Id, parentId, ct))
                return new SkillResult { Success = false, Message = "Non posso spostare una cartella dentro un suo discendente." };
        }

        var oldParentId = page.ParentId;
        var updated = await PagesRepository.UpdatePageAsync(page.Id, new UpdatePageRequest
        {
            ParentId = parentId,
        }, ct);
        if (updated is null) return new SkillResult { Success = false, Message = "Spostamento non riuscito." };

        await _ContentProfiles.MarkAncestorsStaleAsync(oldParentId, ct);
        await _ContentProfiles.MarkAncestorsStaleAsync(page.Id, ct);

        var (nextTree, nextFavorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
        return new SkillResult
        {
            Message = $"Ho spostato \"{updated.Title}\".",
            Tree = nextTree,
            Favorites = nextFavorites,
        };
    }
}
