using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Catalogo degli agenti registrati: la biblioteca cresce aggiungendo nuovi IAgent al container.</summary>
public sealed class AgentRegistry
{
    private readonly IReadOnlyList<IAgent> _agents;

    public AgentRegistry(IEnumerable<IAgent> agents)
    {
        _agents = agents.ToList();
    }

    public IReadOnlyList<IAgent> All => _agents;

    public IAgent? Find(string id) => _agents.FirstOrDefault(a => a.Info.Id == id);

    public List<AgentInfo> Describe() => _agents.Select(a => a.Info).ToList();
}
