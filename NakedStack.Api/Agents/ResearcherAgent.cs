using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Agents;

/// <summary>
/// Ricercatore: cerca nella biblioteca, risponde su argomenti generali o nuovi.
/// Se l'argomento esiste gia in una pagina la segnala o integra il contenuto;
/// se e nuovo crea una nuova pagina strutturata.
/// </summary>
public sealed class ResearcherAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly SearchLibrarySkill _search;
    private readonly CreatePageSkill _createPage;
    private readonly PagePlacementDecider _placement;
    private readonly PageTopicMatcher _pageMatcher;
    private readonly ParentPageIntegrationDecider _integration;
    private readonly PageContentIntegrator _integrator;

    public ResearcherAgent(
        LlmClient client,
        SearchLibrarySkill search,
        CreatePageSkill createPage,
        PagePlacementDecider placement,
        PageTopicMatcher pageMatcher,
        ParentPageIntegrationDecider integration,
        PageContentIntegrator integrator)
    {
        _client = client;
        _search = search;
        _createPage = createPage;
        _placement = placement;
        _pageMatcher = pageMatcher;
        _integration = integration;
        _integrator = integrator;
    }

    public AgentInfo Info => new()
    {
        Id = "researcher",
        Name = "Ricercatore",
        Role = "Ricerca nella biblioteca",
        Description = "l'utente chiede informazioni su un argomento generale, nuovo o diverso dalla pagina aperta; cerca nella biblioteca, segnala la pagina esistente o ne crea una nuova",
        Skills = new List<SkillInfo> { _search.Info, _createPage.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var searchSw = Stopwatch.StartNew();
        var searchQuery = string.IsNullOrWhiteSpace(context.MemoryTitle)
            ? context.Message
            : context.MemoryTitle;
        var search = await _search.ExecuteAsync(new SkillContext { Query = searchQuery, TopK = 5, Trace = context.Trace }, ct);
        var chunks = FilterForgottenPage(search.Chunks, context.ForgottenPageId);
        var searchContext = RagService.FormatContext(chunks);
        context.Trace.AddSkill(_search.Info, $"{chunks.Count} passaggi", searchSw.ElapsedMilliseconds);

        var existingPage = await _pageMatcher.FindExistingPageAsync(context.MemoryTitle ?? context.Message, chunks, null, ct);
        if (existingPage is not null)
        {
            return await HandleExistingPageAsync(context, existingPage, searchContext, chunks, ct);
        }

        if (context.AnswerOnly)
        {
            return await AnswerOnlyAsync(context, searchContext, chunks, null, ct);
        }

        var pages = await PagesRepository.GetPagesAsync(ct);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            BuildPlacementState(pages, context.Message), pages,
            "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var newContent = BuildNewContent(context.Message, searchContext);
        if (!string.IsNullOrWhiteSpace(parentId))
        {
            var parent = await PagesRepository.GetPageAsync(parentId, ct);
            if (parent is not null && parent.Kind == PageKinds.Page)
            {
                var parentBlocks = await BlocksRepository.GetBlocksAsync(parent.Id, ct);
                var decision = await _integration.DecideAsync(parent, parentBlocks, newContent, context, ct);
                if (decision.Action == IntegrationActions.AnswerOnly)
                {
                    return await AnswerOnlyAsync(context, searchContext, chunks, parent, ct);
                }
                var outcome = await _integrator.ApplyDecisionAsync(parent, parentBlocks, newContent, decision, context, ct);
                return BuildIntegrationResult(outcome, chunks, parent);
            }
        }

        var created = await _integrator.CreatePageAsync(parentId, parentTitle, newContent, context, ct);
        return BuildIntegrationResult(created, chunks, null);
    }

    private async Task<AgentResult> HandleExistingPageAsync(
        AgentContext context,
        Page existingPage,
        string searchContext,
        List<RagChunk> chunks,
        CancellationToken ct)
    {
        var blocks = await BlocksRepository.GetBlocksAsync(existingPage.Id, ct);
        var newContent = BuildNewContent(context.Message, searchContext);
        var decision = await _integration.DecideAsync(existingPage, blocks, newContent, context, ct);
        if (decision.Action == IntegrationActions.AnswerOnly)
        {
            return await AnswerOnlyAsync(context, searchContext, chunks, existingPage, ct);
        }
        var outcome = await _integrator.ApplyDecisionAsync(existingPage, blocks, newContent, decision, context, ct);
        return BuildIntegrationResult(outcome, chunks, existingPage);
    }

    private async Task<AgentResult> AnswerOnlyAsync(
        AgentContext context,
        string searchContext,
        List<RagChunk> chunks,
        Page? relatedPage,
        CancellationToken ct)
    {
        var reply = await AnswerAsync(context, searchContext, ct);
        await _search.IndexAnswerAsync(context.Page?.Id, context.Message, reply);
        return new AgentResult
        {
            Reply = MarkdownRenderer.ToPlainText(reply),
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
            Sources = chunks,
            RelatedPage = relatedPage is not null
                ? new RelatedPage { Id = relatedPage.Id, Title = relatedPage.Title }
                : null,
        };
    }

    private static AgentResult BuildIntegrationResult(
        PageIntegrationOutcome outcome,
        List<RagChunk> chunks,
        Page? relatedPage)
    {
        var reply = string.IsNullOrWhiteSpace(outcome.Reply) ? "Ho aggiornato la biblioteca." : outcome.Reply;
        return new AgentResult
        {
            Reply = MarkdownRenderer.ToPlainText(reply),
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
            Sources = chunks,
            Skill = outcome.Skill,
            RelatedPage = outcome.RelatedPage
                ?? (relatedPage is not null ? new RelatedPage { Id = relatedPage.Id, Title = relatedPage.Title } : null),
        };
    }

    private async Task<string> AnswerAsync(AgentContext context, string searchContext, CancellationToken ct)
    {
        var contextText = BuildReferenceContext(context, searchContext);
        var systemPrompt = Prompts.BuildChatSystemPrompt(context.Language, context.DetailLevel, contextText);

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        return await _client.CompleteStreamingAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, context.OnToken, ct);
    }

    private static string BuildNewContent(string message, string searchContext)
        => string.IsNullOrWhiteSpace(searchContext)
            ? message
            : $"{message}\n\nCONTESTO DI RIFERIMENTO:\n{searchContext}";

    private static string BuildReferenceContext(AgentContext context, string searchContext)
        => string.Join("\n\n", new[] { context.BuildMemoryContext(), context.ExtraContext ?? string.Empty, searchContext }.Where(s => s.Length > 0));

    private static List<RagChunk> FilterForgottenPage(List<RagChunk> chunks, string? forgottenPageId)
    {
        if (string.IsNullOrWhiteSpace(forgottenPageId)) return chunks;
        return chunks.Where(c => c.PageId != forgottenPageId).ToList();
    }

    private static string BuildPlacementState(List<Page> pages, string message)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Pagine esistenti nell'organizzazione (titolo e genitore):");
        if (pages.Count == 0)
        {
            sb.AppendLine("(nessuna pagina)");
        }
        else
        {
            var byId = pages.ToDictionary(p => p.Id, p => p.Title);
            foreach (var p in pages)
            {
                var parent = p.ParentId is not null && byId.TryGetValue(p.ParentId, out var parentTitle) ? parentTitle : "(radice)";
                sb.AppendLine($"- \"{p.Title}\" (genitore: {parent})");
            }
        }
        sb.AppendLine();
        sb.AppendLine($"Richiesta dell'utente: {message}");
        return sb.ToString();
    }
}
