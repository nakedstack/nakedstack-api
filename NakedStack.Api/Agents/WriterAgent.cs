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

namespace NakedStack.Api.Agents;

/// <summary>
/// Scrittore: aggiunge, riscrive o crea contenuto nella pagina aperta o in una nuova pagina.
/// Senza una pagina aperta puo creare direttamente una nuova pagina con le proprie skill.
/// </summary>
public sealed class WriterAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly PageAiDecider _decider;
    private readonly PagePlacementDecider _placement;
    private readonly RagService _rag;
    private readonly CreatePageSkill _createPage;
    private readonly UpdatePageSkill _updatePage;

    public WriterAgent(
        LlmClient client,
        PageAiDecider decider,
        PagePlacementDecider placement,
        RagService rag,
        CreatePageSkill createPage,
        UpdatePageSkill updatePage)
    {
        _client = client;
        _decider = decider;
        _placement = placement;
        _rag = rag;
        _createPage = createPage;
        _updatePage = updatePage;
    }

    public AgentInfo Info => new()
    {
        Id = "writer",
        Name = "Scrittore",
        Role = "Contenuti della pagina",
        Description = "l'utente vuole aggiungere, riscrivere o creare contenuto nella pagina aperta o in una nuova pagina",
        Skills = new List<SkillInfo> { _createPage.Info, _updatePage.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        if (context.Page is null)
        {
            return await CreatePageFromScratchAsync(context, ct);
        }

        var page = context.Page;
        var blocks = context.Blocks;
        var pages = await PagesRepository.GetPagesAsync(ct);

        var decisionSw = Stopwatch.StartNew();
        var decision = await _decider.DecideAsync(context, pages, ct);
        var action = decision.Action;
        context.Trace.AddJev("page_action", "Azione sulla pagina", action, decisionSw.ElapsedMilliseconds);
        if (action == AiActions.Generate)
        {
            context.Trace.AddJev("placement", "Collocazione", decision.ParentPageTitle ?? "radice");
        }
        context.Trace.AddSkill(action == AiActions.Generate ? _createPage.Info : _updatePage.Info, "anteprima", 0, "proposed");

        var isSeparate = decision.IntegrationAction == IntegrationActions.SeparatePage;
        var systemPrompt = action == AiActions.Generate
            ? BlockPrompts.BuildNewPagePrompt(
                context.Language,
                context.DetailLevel,
                isSeparate ? "Nessuna pagina aperta" : page.Title,
                isSeparate ? new List<Block>() : blocks,
                decision.ParentPageTitle)
            : BlockPrompts.BuildPrompt(action, context.Language, context.DetailLevel, page.Title, blocks);

        var memoryContext = context.BuildMemoryContext();
        if (memoryContext.Length > 0) systemPrompt += $"\n\n{memoryContext}";

        var (ragChunks, ragContext) = await _rag.RetrieveContextAsync(context.Message, 5, ct);
        if (!string.IsNullOrWhiteSpace(context.ForgottenPageId))
        {
            ragChunks = ragChunks.Where(c => c.PageId != context.ForgottenPageId).ToList();
            ragContext = RagService.FormatContext(ragChunks);
        }
        if (ragContext.Length > 0) systemPrompt += $"\n\n{ragContext}";

        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        AgentBlockStreaming.EmitStart(context, action, page.Id);
        var raw = await AgentBlockStreaming.CompleteAsync(_client, context, messages, new LlmClient.CompletionOptions
        {
            Temperature = action == AiActions.Chat ? 0.7 : 0.4,
            MaxTokens = 4096,
            Role = LlmRoles.Chat,
        }, page.Id, ct);

        var response = BlockPrompts.ParseResponse(raw);
        response.DecidedAction = action;
        response.Decision = decision;
        if (action == AiActions.Generate)
        {
            response.PageTitle = string.IsNullOrWhiteSpace(response.PageTitle) ? page.Title : response.PageTitle!.Trim();
        }
        BlockPrompts.ResolveAliases(response.BlockOps, blocks);
        response.HasBlockChanges = response.BlockOps.Count > 0 && response.BlockOps.Any(op => op.Blocks.Count > 0);
        response.Preview = AiPreviewBuilder.Build(blocks, response.BlockOps, action, response.PageTitle);

        return new AgentResult
        {
            Reply = response.Reply,
            ReplyBlocks = MarkdownRenderer.RenderDocument(response.Reply),
            BlockOps = response.BlockOps,
            HasBlockChanges = response.HasBlockChanges,
            Preview = response.Preview,
            Decision = response.Decision,
            PageTitle = response.PageTitle,
        };
    }

    /// <summary>Senza una pagina aperta, genera e crea direttamente una nuova pagina nell'albero.</summary>
    private async Task<AgentResult> CreatePageFromScratchAsync(AgentContext context, CancellationToken ct)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        var state = BuildScratchState(pages, context.Message);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            state, pages, "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var systemPrompt = BlockPrompts.BuildNewPagePrompt(
            context.Language, context.DetailLevel, "Nessuna pagina aperta", new List<Block>(), parentTitle);
        var memoryContext = context.BuildMemoryContext();
        if (memoryContext.Length > 0) systemPrompt += $"\n\n{memoryContext}";
        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        var options = new LlmClient.CompletionOptions
        {
            Temperature = 0.4,
            MaxTokens = 4096,
            Role = LlmRoles.Chat,
        };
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

        var createSw = Stopwatch.StartNew();
        var created = await _createPage.ExecuteAsync(new SkillContext
        {
            ExistingPageId = earlyPageId,
            Title = title,
            ParentId = parentId,
            Blocks = drafts,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createPage.Info, null, createSw.ElapsedMilliseconds);

        return new AgentResult
        {
            Reply = created.Message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(created.Message),
            Skill = created.ToOutcome(_createPage.Info),
        };
    }

    private static string BuildScratchState(List<Page> pages, string message)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Nessuna pagina aperta: l'utente si trova fuori da una pagina esistente.");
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
