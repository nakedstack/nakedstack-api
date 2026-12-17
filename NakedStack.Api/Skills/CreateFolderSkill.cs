using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Skills;

/// <summary>Skill per creare una cartella: un contenitore per organizzare pagine e grafici.</summary>
public sealed class CreateFolderSkill : ILibrarySkill
{
    private readonly RagService _rag;

    public CreateFolderSkill(RagService rag) => _rag = rag;

    public SkillInfo Info => new()
    {
        Id = "create_folder",
        Name = "Crea cartella",
        Description = "crea una nuova cartella per organizzare pagine e grafici nell'albero",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var title = string.IsNullOrWhiteSpace(context.Title) ? "Nuova cartella" : context.Title.Trim();
        var folder = await PagesRepository.CreatePageAsync(new CreatePageRequest
        {
            Title = title,
            ParentId = context.ParentId,
            Kind = PageKinds.Folder,
        }, ct);
        await BlocksRepository.CreateBlockAsync(new CreateBlockRequest
        {
            PageId = folder.Id,
            Type = BlockTypes.Paragraph,
            Position = 0,
        }, ct);
        await _rag.IndexPageSafeAsync(folder.Id);

        var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
        return new SkillResult
        {
            Message = $"Ho creato la cartella \"{folder.Title}\".",
            PageId = folder.Id,
            PageTitle = folder.Title,
            PageKind = folder.Kind,
            Tree = tree,
            Favorites = favorites,
        };
    }
}
