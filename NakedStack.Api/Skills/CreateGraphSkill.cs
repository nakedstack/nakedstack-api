using NakedStack.Api.ConceptMap;
using NakedStack.Api.Data;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill per creare una nuova mappa concettuale su un argomento, eventualmente dentro una pagina.</summary>
public sealed class CreateGraphSkill : ILibrarySkill
{
    private readonly ConceptMapGenerator _generator;

    public CreateGraphSkill(ConceptMapGenerator generator) => _generator = generator;

    public SkillInfo Info => new()
    {
        Id = "create_graph",
        Name = "Crea grafico",
        Description = "genera una nuova mappa concettuale per un argomento e la colloca nella pagina indicata",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var topic = context.Title.Trim();
        if (topic.Length == 0)
            return new SkillResult { Success = false, Message = "Argomento mancante per la mappa concettuale." };

        var topicId = string.IsNullOrWhiteSpace(context.GraphTopicId) ? Guid.NewGuid().ToString() : context.GraphTopicId!;
        var payload = await _generator.GenerateAsync(topic, context.Language, ct);
        var saved = await ConceptMapsRepository.SaveAsync(topicId, context.Language, payload, context.ParentId, ct);
        return new SkillResult
        {
            Message = $"Ho creato la mappa concettuale \"{topic}\".",
            GraphTopicId = topicId,
            GraphTitle = topic,
            ConceptMapId = saved.Id,
        };
    }
}
