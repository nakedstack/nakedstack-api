using System.Diagnostics;
using NakedStack.Api.Ai;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Tutor: risponde a domande sulla pagina aperta usando il contenuto e la memoria vettoriale.</summary>
public sealed class TutorAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly SearchLibrarySkill _search;

    public TutorAgent(LlmClient client, SearchLibrarySkill search)
    {
        _client = client;
        _search = search;
    }

    public AgentInfo Info => new()
    {
        Id = "tutor",
        Name = "Tutor",
        Role = "Spiegazioni sulla pagina",
        Description = "l'utente fa una domanda o chiede un approfondimento su un concetto della pagina aperta; non vuole modificare la pagina",
        Skills = new List<SkillInfo> { _search.Info },
    };

    public bool RequiresPage => true;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var page = context.Page ?? throw new InvalidOperationException("TutorAgent richiede una pagina aperta");
        var searchSw = Stopwatch.StartNew();
        var search = await _search.ExecuteAsync(new SkillContext { Query = context.Message, TopK = 5, Trace = context.Trace }, ct);
        context.Trace.AddSkill(_search.Info, $"{search.Chunks.Count} passaggi", searchSw.ElapsedMilliseconds);

        var pageContext = $"Pagina corrente: \"{page.Title}\"\n\nContenuto della pagina:\n{BlockPrompts.SerializeBlocksForAi(context.Blocks)}";
        var contextText = string.Join("\n\n", new[] { pageContext, context.BuildMemoryContext(), search.Context }.Where(s => s.Length > 0));
        var systemPrompt = Prompts.BuildChatSystemPrompt(context.Language, context.DetailLevel, contextText);

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        var reply = await _client.CompleteStreamingAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, context.OnToken, ct);
        await _search.IndexAnswerAsync(page.Id, context.Message, reply);
        return new AgentResult
        {
            Reply = MarkdownRenderer.ToPlainText(reply),
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
            Sources = search.Chunks,
        };
    }
}
