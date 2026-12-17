using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Chiarimenti: quando la richiesta e ambigua o incompleta, fa una domanda con opzioni di risposta.</summary>
public sealed class ClarificationAgent : IAgent
{
    private readonly ClarificationSkill _clarification;

    public ClarificationAgent(ClarificationSkill clarification) => _clarification = clarification;

    public AgentInfo Info => new()
    {
        Id = "clarifier",
        Name = "Chiarimenti",
        Role = "Domande di chiarimento",
        Description = "la richiesta e ambigua o manca di informazioni essenziali: fai una domanda all'utente con opzioni di risposta",
        Skills = new List<SkillInfo> { _clarification.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var summary = await BuildContextSummaryAsync(context, ct);
        var sw = Stopwatch.StartNew();
        var result = await _clarification.ExecuteAsync(new SkillContext
        {
            Query = context.Message,
            Content = summary,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_clarification.Info, null, sw.ElapsedMilliseconds);

        return new AgentResult
        {
            Reply = result.Message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(result.Message),
            Question = result.Question,
        };
    }

    private static async Task<string> BuildContextSummaryAsync(AgentContext context, CancellationToken ct)
    {
        var sb = new StringBuilder();
        if (context.Page is not null)
        {
            sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
            var content = BlockPrompts.SerializeBlocksForAi(context.Blocks);
            if (content.Length > 1000) content = content[..1000] + "...";
            sb.AppendLine($"Contenuto: {content}");
        }
        else
        {
            sb.AppendLine("Nessuna pagina aperta.");
        }

        var memoryContext = context.BuildMemoryContext();
        if (memoryContext.Length > 0)
        {
            sb.AppendLine(memoryContext);
        }

        if (context.History.Count > 0)
        {
            sb.AppendLine("Storico recente:");
            foreach (var entry in context.History.TakeLast(4))
            {
                sb.AppendLine($"- {entry.Role}: {entry.Content}");
            }
        }

        var pages = await PagesRepository.GetPagesAsync(ct);
        if (pages.Count > 0)
        {
            sb.AppendLine("Pagine esistenti:");
            foreach (var page in pages.Take(10))
            {
                sb.AppendLine($"- {page.Title}");
            }
        }

        return sb.ToString();
    }
}
