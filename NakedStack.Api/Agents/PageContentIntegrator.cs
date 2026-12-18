using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Esito dell'integrazione di un contenuto in una pagina o della creazione di una nuova pagina.</summary>
public sealed record PageIntegrationOutcome(string Reply, SkillOutcome? Skill, RelatedPage? RelatedPage);

/// <summary>
/// Applica la decisione di integrazione del contenuto: aggiorna la pagina genitore,
/// crea una pagina figlia collegata o crea una pagina separata.
/// </summary>
public sealed class PageContentIntegrator
{
    private readonly LlmClient _client;
    private readonly ParentPageIntegrationDecider _integration;
    private readonly UpdatePageSkill _updatePage;
    private readonly CreatePageSkill _createPage;
    private readonly PagePlacementDecider _placement;
    private readonly RelatedPageContentDecider _relatedPages;

    public PageContentIntegrator(
        LlmClient client,
        ParentPageIntegrationDecider integration,
        UpdatePageSkill updatePage,
        CreatePageSkill createPage,
        PagePlacementDecider placement,
        RelatedPageContentDecider relatedPages)
    {
        _client = client;
        _integration = integration;
        _updatePage = updatePage;
        _createPage = createPage;
        _placement = placement;
        _relatedPages = relatedPages;
    }

    public async Task<PageIntegrationOutcome> IntegrateAsync(
        Page parentPage,
        List<Block> parentBlocks,
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var decision = await _integration.DecideAsync(parentPage, parentBlocks, newContent, context, ct);
        return await ApplyDecisionAsync(parentPage, parentBlocks, newContent, decision, context, ct);
    }

    public async Task<PageIntegrationOutcome> ApplyDecisionAsync(
        Page parentPage,
        List<Block> parentBlocks,
        string newContent,
        ParentPageIntegrationDecision decision,
        AgentContext context,
        CancellationToken ct = default)
    {
        return decision.Action switch
        {
            IntegrationActions.ExpandExisting or IntegrationActions.AppendParent
                => await UpdatePageAsync(parentPage, parentBlocks, newContent, context, ct),
            IntegrationActions.ChildPage
                => await CreateChildPageAsync(parentPage, newContent, context, ct),
            IntegrationActions.SeparatePage
                => await CreateSeparatePageAsync(newContent, context, ct),
            _ => new PageIntegrationOutcome(string.Empty, null, new RelatedPage { Id = parentPage.Id, Title = parentPage.Title }),
        };
    }

    public async Task<PageIntegrationOutcome> UpdatePageAsync(
        Page page,
        List<Block> blocks,
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var systemPrompt = BlockPrompts.BuildAppendPrompt(context.Language, context.DetailLevel, page.Title, blocks);
        var messages = new List<LlmClient.Message>
        {
            new("system", systemPrompt),
            new("user", newContent),
        };
        AgentBlockStreaming.EmitStart(context, AiActions.Append, page.Id);
        var raw = await AgentBlockStreaming.CompleteAsync(_client, context, messages,
            new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 4096 }, page.Id, ct,
            streamReply: context.StreamIntegrationReply);
        var response = BlockPrompts.ParseResponse(raw);
        BlockPrompts.ResolveAliases(response.BlockOps, blocks);
        if (response.BlockOps.Count == 0)
        {
            return new PageIntegrationOutcome(response.Reply, null, new RelatedPage { Id = page.Id, Title = page.Title });
        }

        var sw = Stopwatch.StartNew();
        var updated = await _updatePage.ExecuteAsync(new SkillContext
        {
            PageId = page.Id,
            BlockOps = response.BlockOps,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_updatePage.Info, null, sw.ElapsedMilliseconds);
        await _relatedPages.UpdateRelatedPagesAsync(page.Id, newContent, context, ct);

        var reply = string.IsNullOrWhiteSpace(response.Reply) ? updated.Message : response.Reply;
        return new PageIntegrationOutcome(reply, updated.ToOutcome(_updatePage.Info), new RelatedPage { Id = page.Id, Title = page.Title });
    }

    public async Task<PageIntegrationOutcome> CreateChildPageAsync(
        Page parentPage,
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var outcome = await CreatePageAsync(parentPage.Id, parentPage.Title, newContent, context, ct);
        await _relatedPages.UpdateRelatedPagesAsync(outcome.Skill?.PageId ?? parentPage.Id, newContent, context, ct);
        return outcome;
    }

    public async Task<PageIntegrationOutcome> CreateSeparatePageAsync(
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        var sw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            BuildPlacementState(pages, context.Message), pages,
            "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", sw.ElapsedMilliseconds);
        var outcome = await CreatePageAsync(parentId, parentTitle, newContent, context, ct);
        await _relatedPages.UpdateRelatedPagesAsync(outcome.Skill?.PageId ?? string.Empty, newContent, context, ct);
        return outcome;
    }

    public async Task<PageIntegrationOutcome> CreatePageAsync(
        string? parentId,
        string? parentTitle,
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var systemPrompt = BlockPrompts.BuildNewPagePrompt(
            context.Language, context.DetailLevel, "Nessuna pagina aperta", new List<Block>(), parentTitle);
        var messages = new List<LlmClient.Message>
        {
            new("system", systemPrompt),
            new("user", newContent),
        };
        var options = new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 4096 };
        AgentBlockStreaming.EmitStart(context, AiActions.Generate, null);

        string raw;
        string? earlyPageId = null;
        if (context.OnBlockStream is not null)
        {
            var stream = new PageCreationStream(context, async title =>
            {
                var page = await PagesRepository.CreatePageAsync(new CreatePageRequest
                {
                    Title = title,
                    ParentId = parentId,
                    Kind = PageKinds.Page,
                }, ct);
                return page.Id;
            });
            var parser = stream.CreateParser(streamReply: false);
            try
            {
                raw = await _client.CompleteStreamingAsync(messages, options, parser.Push, ct);
                parser.Complete();
                earlyPageId = await stream.CompleteAsync();
            }
            catch
            {
                try { earlyPageId = await stream.CompleteAsync(); } catch { /* la pagina potrebbe non esistere */ }
                if (!string.IsNullOrWhiteSpace(earlyPageId))
                {
                    try { await PagesRepository.PermanentDeletePageAsync(earlyPageId, ct); } catch { /* ignora */ }
                }
                throw;
            }
        }
        else
        {
            raw = await _client.CompleteAsync(messages, options, ct);
        }

        var response = BlockPrompts.ParseResponse(raw);
        var title = string.IsNullOrWhiteSpace(response.PageTitle) ? "Nuova pagina" : response.PageTitle!.Trim();
        var drafts = response.BlockOps.SelectMany(op => op.Blocks).ToList();
        if (drafts.Count == 0) drafts = MarkdownBlocks.ToBlocks(response.Reply);

        var sw = Stopwatch.StartNew();
        var created = await _createPage.ExecuteAsync(new SkillContext
        {
            ExistingPageId = earlyPageId,
            Title = title,
            ParentId = parentId,
            Blocks = drafts,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createPage.Info, null, sw.ElapsedMilliseconds);

        var reply = string.IsNullOrWhiteSpace(response.Reply) ? created.Message : response.Reply;
        return new PageIntegrationOutcome(reply, created.ToOutcome(_createPage.Info), null);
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
