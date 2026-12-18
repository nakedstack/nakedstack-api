using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Agents;

/// <summary>
/// Ricercatore: cerca nella biblioteca, risponde su argomenti generali o nuovi.
/// Se l'argomento esiste gia in una pagina la segnala; se e nuovo crea una nuova pagina strutturata.
/// </summary>
public sealed class ResearcherAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly SearchLibrarySkill _search;
    private readonly CreatePageSkill _createPage;
    private readonly PagePlacementDecider _placement;
    private readonly PageTopicMatcher _pageMatcher;

    public ResearcherAgent(
        LlmClient client,
        SearchLibrarySkill search,
        CreatePageSkill createPage,
        PagePlacementDecider placement,
        PageTopicMatcher pageMatcher)
    {
        _client = client;
        _search = search;
        _createPage = createPage;
        _placement = placement;
        _pageMatcher = pageMatcher;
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

        // L'argomento esiste gia in una pagina oppure l'utente vuole solo una risposta: rispondi senza creare duplicati.
        if (existingPage is not null || context.AnswerOnly)
        {
            var reply = await AnswerAsync(context, searchContext, ct);
            await _search.IndexAnswerAsync(context.Page?.Id, context.Message, reply);
            return new AgentResult
            {
                Reply = MarkdownRenderer.ToPlainText(reply),
                ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
                Sources = chunks,
                RelatedPage = existingPage is not null
                    ? new RelatedPage { Id = existingPage.Id, Title = existingPage.Title }
                    : null,
            };
        }

        // Argomento nuovo: genera una pagina strutturata e collocala nell'albero.
        var pages = await PagesRepository.GetPagesAsync(ct);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            BuildPlacementState(pages, context.Message), pages,
            "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var systemPrompt = BlockPrompts.BuildNewPagePrompt(
            context.Language, context.DetailLevel, "Nessuna pagina aperta", new List<Block>(), parentTitle);
        var reference = BuildReferenceContext(context, searchContext);
        if (reference.Length > 0)
        {
            systemPrompt += $"\n\nCONTESTO DI RIFERIMENTO (usa queste informazioni per il contenuto, NON ripeterle testualmente):\n{reference}";
        }

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        var raw = await _client.CompleteAsync(messages, new LlmClient.CompletionOptions
        {
            Temperature = 0.4,
            MaxTokens = 4096,
            Role = LlmRoles.Chat,
        }, ct);

        var response = BlockPrompts.ParseResponse(raw);
        var title = string.IsNullOrWhiteSpace(response.PageTitle)
            ? await GenerateTitleAsync(context, response.Reply, ct)
            : response.PageTitle!.Trim();
        var drafts = response.BlockOps.SelectMany(op => op.Blocks).ToList();
        if (drafts.Count == 0) drafts = MarkdownBlocks.ToBlocks(response.Reply);

        var createSw = Stopwatch.StartNew();
        var created = await _createPage.ExecuteAsync(new SkillContext
        {
            Title = title,
            ParentId = parentId,
            Blocks = drafts,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createPage.Info, null, createSw.ElapsedMilliseconds);

        var replyText = string.IsNullOrWhiteSpace(response.Reply) ? created.Message : response.Reply;
        return new AgentResult
        {
            Reply = MarkdownRenderer.ToPlainText(replyText),
            ReplyBlocks = MarkdownRenderer.RenderDocument(replyText),
            Sources = chunks,
            Skill = created.ToOutcome(_createPage.Info),
        };
    }

    private static List<RagChunk> FilterForgottenPage(List<RagChunk> chunks, string? forgottenPageId)
    {
        if (string.IsNullOrWhiteSpace(forgottenPageId)) return chunks;
        return chunks.Where(c => c.PageId != forgottenPageId).ToList();
    }

    private async Task<string> AnswerAsync(AgentContext context, string searchContext, CancellationToken ct)
    {
        var contextText = BuildReferenceContext(context, searchContext);
        var systemPrompt = Prompts.BuildChatSystemPrompt(context.Language, context.DetailLevel, contextText);

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        return await _client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
    }

    private static string BuildReferenceContext(AgentContext context, string searchContext)
        => string.Join("\n\n", new[] { context.BuildMemoryContext(), context.ExtraContext ?? string.Empty, searchContext }.Where(s => s.Length > 0));

    private static string? CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var cleaned = title.Trim();
        var prefixes = new[]
        {
            "Riprendiamo l'argomento:", "Riprendiamo l'argomento",
            "Riprendi l'argomento:", "Riprendi l'argomento",
        };
        foreach (var prefix in prefixes)
        {
            if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[prefix.Length..].Trim();
                break;
            }
        }
        cleaned = cleaned.Trim(' ', '?', '!', '.');
        return cleaned.Length > 0 ? cleaned : null;
    }

    private async Task<string> GenerateTitleAsync(AgentContext context, string reply, CancellationToken ct)
    {
        var topic = CleanTitle(context.MemoryTitle) ?? CleanTitle(context.Message) ?? context.Message;
        var prompt = Prompts.BuildTitlePrompt(topic, reply);
        var title = (await _client.CompleteAsync(new[]
        {
            new LlmClient.Message("system", "Sei un assistente che genera titoli concisi per argomenti di studio. Rispondi SOLO con il titolo."),
            new LlmClient.Message("user", prompt),
        }, new LlmClient.CompletionOptions { Temperature = 0.5, MaxTokens = 60 }, ct)).Trim();
        var cleaned = CleanTitle(title) ?? topic;
        return cleaned.Length > 0 ? cleaned : "Argomento";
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
