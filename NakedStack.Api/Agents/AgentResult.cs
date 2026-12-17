using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Rag;
using NakedStack.Contracts.Rendering;

namespace NakedStack.Api.Agents;

/// <summary>Esito dell'elaborazione di un agente.</summary>
public sealed class AgentResult
{
    public string Reply { get; init; } = string.Empty;
    public List<RenderNode> ReplyBlocks { get; init; } = new();
    public List<RagChunk> Sources { get; init; } = new();
    public List<AiBlockOp> BlockOps { get; init; } = new();
    public bool HasBlockChanges { get; init; }
    public AiPreview? Preview { get; init; }
    public AiDecision? Decision { get; init; }
    public string? PageTitle { get; init; }
    public bool NeedsTopic { get; init; }
    public bool Stored { get; init; }
    public AgentQuestion? Question { get; init; }
    public RelatedPage? RelatedPage { get; init; }
    public SkillOutcome? Skill { get; init; }
}
