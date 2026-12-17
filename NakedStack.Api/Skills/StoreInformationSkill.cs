using NakedStack.Api.Rag;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill di archiviazione: salva nella memoria vettoriale l'informazione fornita dall'utente.</summary>
public sealed class StoreInformationSkill : ILibrarySkill
{
    private readonly RagService _rag;

    public StoreInformationSkill(RagService rag) => _rag = rag;

    public SkillInfo Info => new()
    {
        Id = "store_information",
        Name = "Archivia informazione",
        Description = "salva nella memoria vettoriale l'informazione fornita dall'utente",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        await _rag.IndexMemorySafeAsync(context.PageId, context.Query);
        return new SkillResult { Message = string.Empty };
    }
}
