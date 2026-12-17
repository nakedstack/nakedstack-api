using NakedStack.Api.Rag;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill di ricerca: interroga la memoria vettoriale e restituisce i passaggi piu pertinenti.</summary>
public sealed class SearchLibrarySkill : ILibrarySkill
{
    private readonly RagService _rag;

    public SearchLibrarySkill(RagService rag) => _rag = rag;

    public SkillInfo Info => new()
    {
        Id = "search_library",
        Name = "Ricerca nella biblioteca",
        Description = "cerca nella memoria vettoriale i passaggi piu pertinenti a una domanda",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var (chunks, ragContext) = await _rag.RetrieveContextAsync(context.Query, context.TopK, ct);
        return new SkillResult { Chunks = chunks, Context = ragContext };
    }

    /// <summary>Indicizza una risposta della chat come conoscenza acquisita.</summary>
    public Task IndexAnswerAsync(string? pageId, string question, string answer)
        => _rag.IndexChatAnswerSafeAsync(pageId, question, answer);
}
