using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.ConceptMap;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Archivista: crea cartelle, sposta elementi e riorganizza la biblioteca per temi.</summary>
public sealed class OrganizerAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly JevClient _jev;
    private readonly PagePlacementDecider _placement;
    private readonly CreateFolderSkill _createFolder;
    private readonly MoveItemSkill _moveItem;
    private readonly ReorganizeLibrarySkill _reorganize;
    private readonly ContentProfileService _ContentProfiles;

    public OrganizerAgent(
        LlmClient client,
        JevClient jev,
        PagePlacementDecider placement,
        CreateFolderSkill createFolder,
        MoveItemSkill moveItem,
        ReorganizeLibrarySkill reorganize,
        ContentProfileService ContentProfiles)
    {
        _client = client;
        _jev = jev;
        _placement = placement;
        _createFolder = createFolder;
        _moveItem = moveItem;
        _reorganize = reorganize;
        _ContentProfiles = ContentProfiles;
    }

    public AgentInfo Info => new()
    {
        Id = "organizer",
        Name = "Archivista",
        Role = "Cartelle e organizzazione",
        Description = "l'utente vuole creare una cartella, spostare una pagina, una cartella o un grafico, oppure riorganizzare la biblioteca per temi",
        Skills = new List<SkillInfo> { _createFolder.Info, _moveItem.Info, _reorganize.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        var graphs = await ConceptMapsRepository.GetListAsync(context.Language, ct);
        var state = BuildState(context, pages, graphs);

        var skillId = "create_folder";
        try
        {
            var sw = Stopwatch.StartNew();
            var (choice, _) = await _jev.ChoiceAsync(
                state,
                "Cosa vuole fare l'utente con l'organizzazione della biblioteca?",
                new Dictionary<string, string>
                {
                    ["create_folder"] = "l'utente vuole creare una nuova cartella o sezione",
                    ["move_item"] = "l'utente vuole spostare una pagina, una cartella o un grafico in un'altra cartella",
                    ["reorganize_library"] = "l'utente vuole riorganizzare la biblioteca o mettere in ordine pagine, cartelle e grafici",
                }, ct);
            if (choice is "create_folder" or "move_item" or "reorganize_library") skillId = choice;
            context.Trace.AddJev("organizer_action", "Azione organizzazione", skillId, sw.ElapsedMilliseconds);
        }
        catch (Exception)
        {
            var lower = context.Message.ToLowerInvariant();
            if (lower.Contains("riorganizza") || lower.Contains("riordina") || lower.Contains("organizza")) skillId = "reorganize_library";
            else if (lower.Contains("sposta") || lower.Contains("muovi")) skillId = "move_item";
        }

        if (skillId == "reorganize_library")
        {
            var sw = Stopwatch.StartNew();
            var result = await _reorganize.ExecuteAsync(new SkillContext
            {
                Language = context.Language,
                Trace = context.Trace,
            }, ct);
            context.Trace.AddSkill(_reorganize.Info, null, sw.ElapsedMilliseconds);
            return new AgentResult
            {
                Reply = result.Message,
                ReplyBlocks = MarkdownRenderer.RenderDocument(result.Message),
                Skill = result.ToOutcome(_reorganize.Info),
            };
        }

        if (skillId == "move_item")
        {
            return await MoveItemAsync(context, pages, graphs, ct);
        }

        return await CreateFolderAsync(context, pages, state, ct);
    }

    private async Task<AgentResult> CreateFolderAsync(AgentContext context, List<Page> pages, string state, CancellationToken ct)
    {
        var title = await GenerateFolderTitleAsync(context, ct);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            state, pages, "Dove va collocata la nuova cartella nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var createSw = Stopwatch.StartNew();
        var result = await _createFolder.ExecuteAsync(new SkillContext
        {
            Title = title,
            ParentId = parentId,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createFolder.Info, null, createSw.ElapsedMilliseconds);

        return new AgentResult
        {
            Reply = result.Message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(result.Message),
            Skill = result.ToOutcome(_createFolder.Info),
        };
    }

    private async Task<AgentResult> MoveItemAsync(AgentContext context, List<Page> pages, List<ConceptMapSummary> graphs, CancellationToken ct)
    {
        var request = await ExtractMoveRequestAsync(context, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ItemTitle))
        {
            return AskClarification("Quale elemento vuoi spostare?");
        }

        var item = FindItem(request.ItemTitle, pages, graphs);
        if (item is null)
        {
            return AskClarification($"Non ho trovato \"{request.ItemTitle}\". Quale elemento vuoi spostare?");
        }

        var folder = await FindFolderAsync(request.TargetFolderName, pages, ct);
        string? targetId = folder?.Id;
        if (folder is null && !string.IsNullOrWhiteSpace(request.TargetFolderName))
        {
            var created = await _createFolder.ExecuteAsync(new SkillContext
            {
                Title = request.TargetFolderName.Trim(),
                ParentId = null,
                Language = context.Language,
                Trace = context.Trace,
            }, ct);
            if (created.Success && created.PageId is not null) targetId = created.PageId;
        }

        var moveSw = Stopwatch.StartNew();
        var result = await _moveItem.ExecuteAsync(new SkillContext
        {
            ItemKind = item.Value.Kind,
            ItemId = item.Value.Id,
            ParentId = targetId,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_moveItem.Info, null, moveSw.ElapsedMilliseconds);

        var destination = folder is not null
            ? $" in \"{folder.Title}\""
            : targetId is not null
                ? $" in \"{request.TargetFolderName}\""
                : " in radice";
        var message = result.Success
            ? $"Ho spostato \"{item.Value.Title}\"{destination}."
            : result.Message;

        return new AgentResult
        {
            Reply = message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(message),
            Skill = result.ToOutcome(_moveItem.Info),
        };
    }

    private async Task<MoveRequest?> ExtractMoveRequestAsync(AgentContext context, CancellationToken ct)
    {
        var prompt = $$"""
            Estrai dal messaggio il titolo dell'elemento da spostare e il nome della cartella di destinazione.
            Messaggio: "{{context.Message}}"
            Rispondi SOLO con un JSON valido: { "itemTitle": "...", "targetFolderName": "..." }
            """;
        var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.2, MaxTokens = 120, JsonObject = true }, ct);
        try
        {
            return JsonSerializer.Deserialize<MoveRequest>(raw, NakedStackJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string Kind, string Id, string Title)? FindItem(string title, List<Page> pages, List<ConceptMapSummary> graphs)
    {
        var normalized = Normalize(title);
        if (normalized.Length == 0) return null;

        var page = pages.FirstOrDefault(p => Normalize(p.Title) == normalized)
            ?? pages.FirstOrDefault(p => Normalize(p.Title).Contains(normalized) || normalized.Contains(Normalize(p.Title)));
        if (page is not null)
        {
            var kind = page.Kind == PageKinds.Folder ? "folder" : "page";
            return (kind, page.Id, page.Title);
        }

        var graph = graphs.FirstOrDefault(g => Normalize(g.Topic) == normalized)
            ?? graphs.FirstOrDefault(g => Normalize(g.Topic).Contains(normalized) || normalized.Contains(Normalize(g.Topic)));
        if (graph is not null) return ("graph", graph.ConceptMapId.ToString(), graph.Topic);

        return null;
    }

    private async Task<Page?> FindFolderAsync(string name, List<Page> pages, CancellationToken ct)
    {
        var normalized = Normalize(name);
        if (normalized.Length == 0) return null;
        var folders = pages.Where(p => p.Kind == PageKinds.Folder).ToList();
        var byTitle = folders.FirstOrDefault(p => Normalize(p.Title) == normalized)
            ?? folders.FirstOrDefault(p => Normalize(p.Title).Contains(normalized) || normalized.Contains(Normalize(p.Title)));
        if (byTitle is not null) return byTitle;

        foreach (var folder in folders)
        {
            var profile = await _ContentProfiles.GetProfileAsync(folder.Id, ct);
            if (profile is null) continue;
            var labels = profile.Tags
                .Concat(profile.Themes)
                .Concat(profile.Topics)
                .Concat(profile.Keywords)
                .Concat(profile.Synonyms)
                .Concat(profile.Entities)
                .Concat(profile.KeyConcepts)
                .Concat(profile.BestPractices)
                .Concat(profile.Tools)
                .Concat(profile.Technologies)
                .Concat(profile.Aliases)
                .Concat(profile.Abbreviations)
                .Concat(profile.Acronyms)
                .Concat(profile.PlacementHints)
                .Concat(new[] { profile.Summary });
            if (labels.Any(label =>
            {
                var candidate = Normalize(label);
                return candidate.Length >= 3 && (candidate.Contains(normalized) || normalized.Contains(candidate));
            }))
            {
                return folder;
            }
        }
        return null;
    }

    private static string Normalize(string value)
        => new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static AgentResult AskClarification(string prompt)
    {
        var question = new AgentQuestion
        {
            Prompt = prompt,
            Options = new List<AgentQuestionOption>(),
            AllowFreeText = true,
        };
        return new AgentResult
        {
            Reply = prompt,
            ReplyBlocks = MarkdownRenderer.RenderDocument(prompt),
            Question = question,
        };
    }

    private async Task<string> GenerateFolderTitleAsync(AgentContext context, CancellationToken ct)
    {
        var prompt = $$"""
            Genera un titolo breve (massimo 4 parole) per una cartella che raccoglie pagine sull'argomento richiesto.
            Richiesta: "{{context.Message}}"
            Rispondi SOLO con il titolo, senza virgolette ne markup.
            """;
        var title = (await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.3, MaxTokens = 30 }, ct)).Trim();
        return title.Length > 0 ? title : "Nuova cartella";
    }

    private static string BuildState(AgentContext context, List<Page> pages, List<ConceptMapSummary> graphs)
    {
        var sb = new StringBuilder();
        if (context.Page is not null) sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
        sb.AppendLine("Pagine e cartelle esistenti (titolo, tipo e genitore):");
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
                sb.AppendLine($"- \"{p.Title}\" ({p.Kind}, genitore: {parent})");
            }
        }
        sb.AppendLine("Grafici esistenti (argomento e genitore):");
        if (graphs.Count == 0) sb.AppendLine("(nessuno)");
        else
        {
            var byId = pages.ToDictionary(p => p.Id, p => p.Title);
            foreach (var g in graphs)
            {
                var parent = g.ParentPageId is not null && byId.TryGetValue(g.ParentPageId, out var parentTitle) ? parentTitle : "(radice)";
                sb.AppendLine($"- \"{g.Topic}\" (genitore: {parent})");
            }
        }
        sb.AppendLine();
        sb.AppendLine($"Messaggio dell'utente: {context.Message}");
        return sb.ToString();
    }

    private sealed class MoveRequest
    {
        public string ItemTitle { get; set; } = string.Empty;
        public string TargetFolderName { get; set; } = string.Empty;
    }
}
