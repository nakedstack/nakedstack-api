using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill della biblioteca: un'azione concreta che un agente puo eseguire sui contenuti.</summary>
public interface ILibrarySkill
{
    SkillInfo Info { get; }

    Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct);
}
