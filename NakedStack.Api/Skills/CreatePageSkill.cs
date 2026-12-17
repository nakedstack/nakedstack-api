using NakedStack.Api.Agents;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Skills;

/// <summary>Skill per creare una nuova pagina con i blocchi generati dall'agente e mantenere la biblioteca organizzata.</summary>
public sealed class CreatePageSkill : ILibrarySkill
{
    private readonly RagService _rag;
    private readonly ReorganizeLibrarySkill _reorganize;
    private readonly ContentProfileService _ContentProfiles;

    public CreatePageSkill(RagService rag, ReorganizeLibrarySkill reorganize, ContentProfileService ContentProfiles)
    {
        _rag = rag;
        _reorganize = reorganize;
        _ContentProfiles = ContentProfiles;
    }

    public SkillInfo Info => new()
    {
        Id = "create_page",
        Name = "Crea pagina",
        Description = "crea una nuova pagina con titolo, contenuto e posizione nell'albero, mantenendo la biblioteca organizzata",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var title = string.IsNullOrWhiteSpace(context.Title) ? "Nuova pagina" : context.Title.Trim();
        var page = await PagesRepository.CreatePageAsync(new CreatePageRequest
        {
            Title = title,
            ParentId = context.ParentId,
            Kind = PageKinds.Page,
        }, ct);

        var drafts = context.Blocks.Count > 0
            ? context.Blocks
            : new List<BlockDraft> { new() { Type = BlockTypes.Paragraph } };
        await BlocksRepository.InsertDraftsAsync(page.Id, drafts, null, ct);
        await _rag.IndexPageSafeAsync(page.Id);

        // Dopo la creazione verifica se la biblioteca va riorganizzata per temi.
        var reorg = await _reorganize.ExecuteAsync(new SkillContext
        {
            Language = context.Language,
            Trace = context.Trace,
        }, ct);

        await _ContentProfiles.MarkAncestorsStaleAsync(page.Id, ct);

        var tree = reorg.Tree;
        var favorites = reorg.Favorites;
        if (tree is null || favorites is null)
        {
            (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
        }

        var message = $"Ho creato la pagina \"{page.Title}\".";
        if (reorg.Success && reorg.Message.StartsWith("Ho riorganizzato", StringComparison.OrdinalIgnoreCase))
        {
            message += $" {reorg.Message}";
        }

        return new SkillResult
        {
            Message = message,
            PageId = page.Id,
            PageTitle = page.Title,
            PageKind = page.Kind,
            Tree = tree,
            Favorites = favorites,
        };
    }
}
