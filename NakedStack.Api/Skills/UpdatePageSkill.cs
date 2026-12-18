using NakedStack.Api.Agents;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill per aggiornare una pagina esistente: aggiunge, modifica o riscrive i blocchi.</summary>
public sealed class UpdatePageSkill : ILibrarySkill
{
    private readonly RagService _rag;
    private readonly ContentProfileService _ContentProfiles;
    private readonly PageLinkService _pageLink;

    public UpdatePageSkill(RagService rag, ContentProfileService ContentProfiles, PageLinkService pageLink)
    {
        _rag = rag;
        _ContentProfiles = ContentProfiles;
        _pageLink = pageLink;
    }

    public SkillInfo Info => new()
    {
        Id = "update_page",
        Name = "Aggiorna pagina",
        Description = "aggiunge, modifica o riscrive i blocchi di una pagina esistente",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.PageId))
            return new SkillResult { Success = false, Message = "Pagina non indicata." };

        var blocks = await BlocksRepository.ApplyOpsAsync(context.PageId, context.BlockOps, ct);
        await _rag.IndexPageSafeAsync(context.PageId);
        await _pageLink.LinkRelatedPagesAsync(context.PageId, ct);
        await _ContentProfiles.MarkAncestorsStaleAsync(context.PageId, ct);
        return new SkillResult
        {
            Message = "Ho aggiornato la pagina.",
            PageId = context.PageId,
            Blocks = blocks,
            IsEmpty = BlocksRepository.IsEmptyPage(blocks),
        };
    }
}
