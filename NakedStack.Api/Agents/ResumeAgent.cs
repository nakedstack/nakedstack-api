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

/// <summary>
/// Ripresa: quando l'utente riprende un argomento dalla memoria, continua la conversazione
/// nel modale e propone cosa fare; crea una pagina solo se l'utente lo chiede.
/// </summary>
public sealed class ResumeAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly SearchLibrarySkill _search;
    private readonly CreatePageSkill _createPage;
    private readonly UpdatePageSkill _updatePage;
    private readonly PagePlacementDecider _placement;
    private readonly PageTopicMatcher _pageMatcher;
    private readonly ParentPageIntegrationDecider _integration;
    private readonly PageContentIntegrator _integrator;
    private readonly RelatedPageContentDecider _relatedPages;
    private readonly ContentProfileService _contentProfiles;

    public ResumeAgent(
        LlmClient client,
        SearchLibrarySkill search,
        CreatePageSkill createPage,
        UpdatePageSkill updatePage,
        PagePlacementDecider placement,
        PageTopicMatcher pageMatcher,
        ParentPageIntegrationDecider integration,
        PageContentIntegrator integrator,
        RelatedPageContentDecider relatedPages,
        ContentProfileService contentProfiles)
    {
        _client = client;
        _search = search;
        _createPage = createPage;
        _updatePage = updatePage;
        _placement = placement;
        _pageMatcher = pageMatcher;
        _integration = integration;
        _integrator = integrator;
        _relatedPages = relatedPages;
        _contentProfiles = contentProfiles;
    }

    public AgentInfo Info => new()
    {
        Id = "resume",
        Name = "Ripresa",
        Role = "Ripresa argomenti",
        Description = "l'utente riprende un argomento dalla memoria: continua la conversazione e propone cosa fare, creando una pagina solo se richiesto",
        Skills = new List<SkillInfo> { _search.Info, _createPage.Info, _updatePage.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var memoryTitle = CleanTitle(context.MemoryTitle) ?? CleanTitle(context.Message) ?? "Argomento";
        var memoryContent = ExtractMemoryContent(context.MemorySourceType, context.MemoryContext ?? string.Empty);
        var existingPage = await FindExistingPageAsync(context, memoryTitle, memoryContent, ct);

        // Se l'utente chiede esplicitamente una pagina, creala (o segnala quella esistente).
        if (WantsPageCreation(context.Message))
        {
            if (existingPage is not null)
            {
                var existingReply = ReplyExisting(context.Language, existingPage.Title);
                return new AgentResult
                {
                    Reply = existingReply,
                    ReplyBlocks = MarkdownRenderer.RenderDocument(existingReply),
                    RelatedPage = new RelatedPage { Id = existingPage.Id, Title = existingPage.Title },
                };
            }
            return await CreatePageFromMemoryAsync(context, memoryTitle, memoryContent, ct);
        }

        // Altrimenti continua la conversazione nel modale usando il contenuto della memoria.
        var contextText = string.Join("\n\n", new[] { context.BuildMemoryContext(), context.ExtraContext ?? string.Empty }.Where(s => s.Length > 0));
        var systemPrompt = Prompts.BuildChatSystemPrompt(context.Language, context.DetailLevel, contextText);
        var messages = new List<LlmClient.Message> { new("system", systemPrompt) };
        messages.AddRange(context.History.Select(m => new LlmClient.Message(m.Role, m.Content)));
        messages.Add(new LlmClient.Message("user", context.Message));

        var reply = await _client.CompleteStreamingAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.7, MaxTokens = 2048 }, context.OnToken, ct);

        // Integra l'approfondimento nel contenuto selezionato, per qualsiasi tipologia di memoria.
        var integration = await IntegrateAsync(context, memoryTitle, memoryContent, reply, ct);

        var followUp = FollowUpQuestion(context.Language, existingPage is not null);
        var fullReply = $"{MarkdownRenderer.ToPlainText(reply)}\n\n{followUp.Prompt}";
        var fullReplyBlocks = MarkdownRenderer.RenderDocument($"{reply}\n\n{followUp.Prompt}");

        var includeSkill = context.MemorySourceType == "page";
        return new AgentResult
        {
            Reply = fullReply,
            ReplyBlocks = fullReplyBlocks,
            Question = followUp,
            RelatedPage = integration?.RelatedPage
                ?? (existingPage is not null ? new RelatedPage { Id = existingPage.Id, Title = existingPage.Title } : null),
            Skill = includeSkill ? integration?.Skill : null,
        };
    }

    /// <summary>Integra l'approfondimento nel contenuto selezionato in base alla tipologia di memoria.</summary>
    private async Task<PageIntegrationOutcome?> IntegrateAsync(
        AgentContext context, string memoryTitle, string memoryContent, string reply, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;

        // La risposta principale e gia stata mostrata in streaming: l'integrazione non la ripete.
        context.StreamIntegrationReply = false;

        switch (context.MemorySourceType)
        {
            case "chat":
            case "memory":
                if (string.IsNullOrWhiteSpace(context.MemorySourceId)) return null;
                var memorySw = Stopwatch.StartNew();
                await _search.IntegrateMemoryAsync(
                    context.MemorySourceType,
                    context.MemorySourceId,
                    context.MemoryPageId,
                    context.MemoryTitle ?? memoryTitle,
                    context.MemoryContext ?? string.Empty,
                    reply);
                context.Trace.AddSkill(_search.Info, "integrazione memoria", memorySw.ElapsedMilliseconds);
                if (!string.IsNullOrWhiteSpace(context.MemoryPageId))
                {
                    return await IntegrateIntoPageAsync(context, context.MemoryPageId, reply, ct);
                }
                return null;

            case "node":
                await IntegrateNodeAsync(context, memoryContent, reply, ct);
                return null;

            case "page":
                if (string.IsNullOrWhiteSpace(context.MemoryPageId)) return null;
                return await IntegrateIntoPageAsync(context, context.MemoryPageId, reply, ct);

            default:
                return null;
        }
    }

    private async Task<PageIntegrationOutcome?> IntegrateIntoPageAsync(
        AgentContext context, string pageId, string reply, CancellationToken ct)
    {
        var page = await PagesRepository.GetPageAsync(pageId, ct);
        if (page is null) return null;
        var blocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
        var decision = await _integration.DecideAsync(page, blocks, reply, context, ct);
        if (decision.Action == IntegrationActions.AnswerOnly)
        {
            return new PageIntegrationOutcome(string.Empty, null, new RelatedPage { Id = page.Id, Title = page.Title });
        }
        return await _integrator.ApplyDecisionAsync(page, blocks, reply, decision, context, ct);
    }

    /// <summary>Aggiorna la descrizione del nodo e reindicizza il chunk della memoria.</summary>
    private async Task IntegrateNodeAsync(AgentContext context, string memoryContent, string reply, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.MemorySourceId)) return;
        var parts = context.MemorySourceId.Split(':', 2);
        if (parts.Length != 2 || !long.TryParse(parts[0], out var conceptMapId)) return;
        var nodeId = parts[1];

        var map = await ConceptMapsRepository.GetByIdAsync(conceptMapId, ct);
        if (map is null) return;
        var node = map.Payload.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return;

        var combined = string.IsNullOrWhiteSpace(memoryContent)
            ? reply.Trim()
            : $"{memoryContent.Trim()}\n\n{reply.Trim()}";

        var sw = Stopwatch.StartNew();
        await NodeDescriptionsRepository.SaveAsync(conceptMapId, nodeId, node.Label, node.Group, combined, ct);
        await _search.IndexNodeDescriptionAsync(conceptMapId, nodeId, node.Label, combined);
        context.Trace.AddSkill(_search.Info, "descrizione nodo aggiornata", sw.ElapsedMilliseconds);
        if (!string.IsNullOrWhiteSpace(map.ParentPageId))
        {
            await _contentProfiles.MarkAncestorsStaleAsync(map.ParentPageId, ct);
        }
    }

    private async Task<AgentResult> CreatePageFromMemoryAsync(
        AgentContext context, string memoryTitle, string memoryContent, CancellationToken ct)
    {
        var title = await GenerateTitleAsync(memoryTitle, memoryContent, ct);
        var pages = await PagesRepository.GetPagesAsync(ct);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            BuildPlacementState(pages, memoryTitle), pages,
            "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        string? earlyPageId = null;
        if (context.OnBlockStream is not null)
        {
            var page = await PagesRepository.CreatePageAsync(new CreatePageRequest
            {
                Title = title,
                ParentId = parentId,
                Kind = PageKinds.Page,
            }, ct);
            earlyPageId = page.Id;
            context.OnBlockStream.Invoke(new BlockStreamEvent
            {
                Kind = BlockStreamKinds.PageCreated,
                PageId = page.Id,
                Title = title,
                Action = AiActions.Generate,
            });
        }

        var createSw = Stopwatch.StartNew();
        var created = await _createPage.ExecuteAsync(new SkillContext
        {
            ExistingPageId = earlyPageId,
            Title = title,
            ParentId = parentId,
            Blocks = MarkdownBlocks.ToBlocks(memoryContent),
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createPage.Info, null, createSw.ElapsedMilliseconds);
        if (!string.IsNullOrWhiteSpace(created.PageId))
        {
            await _relatedPages.UpdateRelatedPagesAsync(created.PageId, memoryContent, context, ct);
        }

        var reply = ReplyCreated(context.Language, created.PageTitle ?? title);
        return new AgentResult
        {
            Reply = reply,
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
            Skill = created.ToOutcome(_createPage.Info),
        };
    }

    private async Task<Page?> FindExistingPageAsync(
        AgentContext context, string memoryTitle, string memoryContent, CancellationToken ct)
    {
        if (context.MemorySourceType == "node" && !string.IsNullOrWhiteSpace(context.MemorySourceId))
        {
            var parts = context.MemorySourceId.Split(':', 2);
            if (parts.Length == 2 && long.TryParse(parts[0], out var conceptMapId))
            {
                var map = await ConceptMapsRepository.GetByIdAsync(conceptMapId, ct);
                if (map?.ParentPageId is not null)
                {
                    var parentPage = await PagesRepository.GetPageAsync(map.ParentPageId, ct);
                    if (parentPage is not null) return parentPage;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(context.MemoryPageId))
        {
            var linked = await PagesRepository.GetPageAsync(context.MemoryPageId, ct);
            if (linked is not null) return linked;
        }

        var query = string.IsNullOrWhiteSpace(memoryContent) ? memoryTitle : $"{memoryTitle} {memoryContent}";
        var searchSw = Stopwatch.StartNew();
        var search = await _search.ExecuteAsync(new SkillContext { Query = query, TopK = 5, Trace = context.Trace }, ct);
        context.Trace.AddSkill(_search.Info, $"{search.Chunks.Count} passaggi", searchSw.ElapsedMilliseconds);

        return await _pageMatcher.FindExistingPageAsync(memoryTitle, search.Chunks, null, ct);
    }

    private static string ExtractMemoryContent(string? sourceType, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;

        if (sourceType == "chat")
        {
            const string marker = "Risposta:";
            var index = content.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0) return content[(index + marker.Length)..].Trim();
        }

        if (sourceType is "node" or "page")
        {
            var marker = sourceType == "node" ? "Concetto:" : "Pagina:";
            if (content.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
            {
                var blank = content.IndexOf("\n\n", StringComparison.Ordinal);
                if (blank >= 0) return content[(blank + 2)..].Trim();
            }
        }

        return content.Trim();
    }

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

    private static bool WantsPageCreation(string message)
    {
        var lower = message.ToLowerInvariant();
        return lower.Contains("crea una pagina") || lower.Contains("creiamo una pagina") || lower.Contains("crea pagina")
            || lower.Contains("nuova pagina") || lower.Contains("create a page") || lower.Contains("crear una página")
            || lower.Contains("créer une page");
    }

    private async Task<string> GenerateTitleAsync(string memoryTitle, string memoryContent, CancellationToken ct)
    {
        var prompt = Prompts.BuildTitlePrompt(memoryTitle, memoryContent);
        var title = (await _client.CompleteAsync(new[]
        {
            new LlmClient.Message("system", "Sei un assistente che genera titoli concisi per argomenti di studio. Rispondi SOLO con il titolo."),
            new LlmClient.Message("user", prompt),
        }, new LlmClient.CompletionOptions { Temperature = 0.5, MaxTokens = 60 }, ct)).Trim();
        var cleaned = CleanTitle(title) ?? memoryTitle;
        return cleaned.Length > 0 ? cleaned : "Argomento";
    }

    private static string BuildPlacementState(List<Page> pages, string title)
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
        sb.AppendLine($"Argomento da riprendere: {title}");
        return sb.ToString();
    }

    private static AgentQuestion FollowUpQuestion(string language, bool hasExistingPage)
    {
        var options = new List<AgentQuestionOption>
        {
            new()
            {
                Id = "approfondisci",
                Label = language switch
                {
                    "en" => "Go deeper in chat",
                    "es" => "Profundiza en el chat",
                    "fr" => "Approfondir dans le chat",
                    _ => "Approfondisci in chat",
                },
            },
            new()
            {
                Id = "esempio",
                Label = language switch
                {
                    "en" => "Give an example",
                    "es" => "Dar un ejemplo",
                    "fr" => "Donner un exemple",
                    _ => "Fai un esempio",
                },
            },
            new()
            {
                Id = "riassumi",
                Label = language switch
                {
                    "en" => "Summarize",
                    "es" => "Resumir",
                    "fr" => "Résumer",
                    _ => "Riassumi",
                },
            },
        };

        if (!hasExistingPage)
        {
            options.Insert(1, new AgentQuestionOption
            {
                Id = "crea-pagina",
                Label = language switch
                {
                    "en" => "Create a page on this topic",
                    "es" => "Crear una página sobre este tema",
                    "fr" => "Créer une page sur ce sujet",
                    _ => "Crea una pagina su questo argomento",
                },
            });
        }

        return new AgentQuestion
        {
            Prompt = language switch
            {
                "en" => "Do you want to know more about this topic?",
                "es" => "¿Quieres saber más sobre este tema?",
                "fr" => "Voulez-vous en savoir plus sur ce sujet ?",
                _ => "Vuoi sapere altro su questo argomento?",
            },
            Options = options,
            AllowFreeText = true,
        };
    }

    private static string ReplyExisting(string language, string title) => language switch
    {
        "en" => $"I resumed the topic \"{title}\". The existing page is ready: you can continue from there.",
        "es" => $"He retomado el tema \"{title}\". La página existente está lista: puedes continuar desde allí.",
        "fr" => $"J'ai repris le sujet \"{title}\". La page existante est prête : vous pouvez continuer à partir de là.",
        _ => $"Ho ripreso l'argomento \"{title}\". La pagina esistente e pronta: puoi continuare da li.",
    };

    private static string ReplyCreated(string language, string title) => language switch
    {
        "en" => $"I created the page \"{title}\" with the existing content of the topic.",
        "es" => $"He creado la página \"{title}\" con el contenido existente del tema.",
        "fr" => $"J'ai créé la page \"{title}\" avec le contenu existant du sujet.",
        _ => $"Ho creato la pagina \"{title}\" con il contenuto esistente dell'argomento.",
    };
}
