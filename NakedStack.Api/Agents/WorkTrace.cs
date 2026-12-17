using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>
/// Raccoglie le fasi di lavoro di una richiesta (JEV, agenti, sotto agenti, skill)
/// e le notifica in tempo reale al chiamante tramite il callback opzionale.
/// </summary>
public sealed class WorkTrace
{
    private readonly List<WorkStep> _steps = new();
    private readonly Action<WorkStep>? _onStep;

    public WorkTrace(Action<WorkStep>? onStep = null)
    {
        _onStep = onStep;
    }

    public IReadOnlyList<WorkStep> Steps => _steps;

    public void Add(string kind, string id, string name, string? detail = null, string status = "done", long durationMs = 0)
    {
        var step = new WorkStep
        {
            Kind = kind,
            Id = id,
            Name = name,
            Detail = detail,
            Status = status,
            DurationMs = durationMs,
        };
        _steps.Add(step);
        _onStep?.Invoke(step);
    }

    public void AddJev(string id, string name, string? detail = null, long durationMs = 0)
        => Add("jev", id, name, detail, "done", durationMs);

    public void AddAgent(AgentInfo info, string? detail = null)
        => Add("agent", info.Id, info.Name, detail ?? info.Role);

    public void AddSkill(SkillInfo info, string? detail = null, long durationMs = 0, string status = "done")
        => Add("skill", info.Id, info.Name, detail ?? info.Description, status, durationMs);
}
