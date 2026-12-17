using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Agents;

/// <summary>
/// Ricercatore: cerca nella biblioteca, risponde su argomenti generali o nuovi.
/// Se l'argomento esiste gia in una pagina la segnala; se e nuovo crea una nuova pagina.
/// </summary>
public sealed class ResearcherAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly SearchLibrarySkill _search;
    private readonly CreatePageSkill _createPage;
    private readonly PagePlacementDecider _placement;

    public ResearcherAgent(
        LlmClient client,
        SearchLibrarySkill search,
        CreatePageSkill createPage,
        PagePlacementDecider placement)
    {
        _client = client;
        _search = search;
        _createPage = createPage;
        _placement = placement;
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
        context.Trace.AddSkill(_search.Info, $"{search.Chunks.Count} passaggi", searchSw.ElapsedMilliseconds);

        var existingPage = await FindExistingPageAsync(search.Chunks, context.MemoryTitle ?? context.Message, ct);

        var contextText = string.Join("\n\n", new[] { context.BuildMemoryContext(), context.ExtraContext ?? string.Empty, search.Context }.Where(s => s.Length > 0));
        var systemPrompt = Prompts.BuildChatSystemPrompt(context.Language, context.DetailLevel, contextText);

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        var reply = await _client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, ct);
        await _search.IndexAnswerAsync(context.Page?.Id, context.Message, reply);

        // L'argomento e gia discusso in una pagina: rispondi e segnala la pagina all'utente.
        if (existingPage is not null)
        {
            return new AgentResult
            {
                Reply = MarkdownRenderer.ToPlainText(reply),
                ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
                Sources = search.Chunks,
                RelatedPage = new RelatedPage { Id = existingPage.PageId!, Title = existingPage.Title },
            };
        }

        // Argomento nuovo: crea una pagina nella biblioteca con il contenuto della risposta.
        var title = await GenerateTitleAsync(context, reply, ct);
        var pages = await PagesRepository.GetPagesAsync(ct);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            BuildPlacementState(pages, context.Message), pages,
            "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var createSw = Stopwatch.StartNew();
        var created = await _createPage.ExecuteAsync(new SkillContext
        {
            Title = title,
            ParentId = parentId,
            Blocks = MarkdownBlocks.ToBlocks(reply),
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createPage.Info, null, createSw.ElapsedMilliseconds);

        return new AgentResult
        {
            Reply = MarkdownRenderer.ToPlainText(reply),
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
            Sources = search.Chunks,
            Skill = created.ToOutcome(_createPage.Info),
        };
    }

    /// <summary>Trova una pagina esistente e non eliminata pertinente alla domanda.</summary>
    private static async Task<RagChunk?> FindExistingPageAsync(List<RagChunk> chunks, string? title, CancellationToken ct)
    {
        foreach (var chunk in chunks)
        {
            if (chunk.SourceType != "page" || string.IsNullOrWhiteSpace(chunk.PageId)) continue;
            if ((chunk.RerankScore ?? 0) < 0.6 && chunk.Score < 0.55) continue;
            var page = await PagesRepository.GetPageAsync(chunk.PageId, ct);
            if (page is not null) return chunk;
        }

        var titleMatch = await FindPageByTitleAsync(title, ct);
        if (titleMatch is not null)
        {
            return new RagChunk { SourceType = "page", PageId = titleMatch.Id, Title = titleMatch.Title };
        }
        return null;
    }

    private static async Task<Page?> FindPageByTitleAsync(string? title, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var normalized = NormalizeTitle(title);
        if (normalized.Length < 3) return null;
        var pages = await PagesRepository.GetPagesAsync(ct);
        foreach (var page in pages)
        {
            var candidate = NormalizeTitle(page.Title);
            if (candidate.Length < 3) continue;
            if (candidate == normalized || candidate.Contains(normalized) || normalized.Contains(candidate))
                return page;
        }
        return null;
    }

    private static string NormalizeTitle(string title)
        => new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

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
