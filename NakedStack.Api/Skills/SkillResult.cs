using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Skills;

/// <summary>Esito di una skill: messaggio per l'utente e stato aggiornato della biblioteca.</summary>
public sealed class SkillResult
{
    public bool Success { get; init; } = true;
    public string Message { get; init; } = string.Empty;
    public List<RagChunk> Chunks { get; init; } = new();
    public string Context { get; init; } = string.Empty;

    public string? PageId { get; init; }
    public string? PageTitle { get; init; }
    public string? PageKind { get; init; }

    public string? GraphTopicId { get; init; }
    public string? GraphTitle { get; init; }
    public long? ConceptMapId { get; init; }

    public List<Block> Blocks { get; init; } = new();
    public bool IsEmpty { get; init; }
    public AgentQuestion? Question { get; init; }
    public List<PageTreeNode>? Tree { get; init; }
    public List<PageTreeNode>? Favorites { get; init; }

    public SkillOutcome ToOutcome(SkillInfo skill) => new()
    {
        SkillId = skill.Id,
        SkillName = skill.Name,
        Message = Message,
        PageId = PageId,
        PageTitle = PageTitle,
        PageKind = PageKind,
        GraphTopicId = GraphTopicId,
        GraphTitle = GraphTitle,
        ConceptMapId = ConceptMapId,
        Tree = Tree,
        Favorites = Favorites,
        Blocks = Blocks,
        IsEmpty = IsEmpty,
    };
}
