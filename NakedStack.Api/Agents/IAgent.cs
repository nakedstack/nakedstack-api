using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Agente della biblioteca: una competenza specializzata con le proprie skill.</summary>
public interface IAgent
{
    AgentInfo Info { get; }

    /// <summary>True se l'agente puo lavorare solo quando c'e una pagina aperta.</summary>
    bool RequiresPage { get; }

    Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct);
}
