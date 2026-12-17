using System.Diagnostics;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Memoria: archivia le informazioni fornite dall'utente senza generare una risposta.</summary>
public sealed class MemoryAgent : IAgent
{
    private readonly StoreInformationSkill _store;

    public MemoryAgent(StoreInformationSkill store) => _store = store;

    public AgentInfo Info => new()
    {
        Id = "memory",
        Name = "Memoria",
        Role = "Archiviazione informazioni",
        Description = "l'utente fornisce un'informazione o risponde a una domanda: salva l'informazione nella memoria senza rispondere",
        Skills = new List<SkillInfo> { _store.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        await _store.ExecuteAsync(new SkillContext
        {
            Query = context.Message,
            PageId = context.Page?.Id,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_store.Info, null, sw.ElapsedMilliseconds);

        return new AgentResult { Reply = string.Empty, Stored = true };
    }
}
