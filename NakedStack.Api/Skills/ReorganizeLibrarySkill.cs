using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NakedStack.Api.Agents;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.ConceptMap;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Skills;

/// <summary>
/// Riorganizza la biblioteca: JEV decide se serve, il modello propone cartelle e spostamenti,
/// le skill creano le cartelle e spostano pagine, cartelle e grafici.
/// </summary>
public sealed class ReorganizeLibrarySkill : ILibrarySkill
{
    private readonly JevClient _jev;
    private readonly LlmClient _client;
    private readonly CreateFolderSkill _createFolder;
    private readonly MoveItemSkill _moveItem;
    private readonly ContentProfileService _contentProfiles;

    public ReorganizeLibrarySkill(
        JevClient jev,
        LlmClient client,
        CreateFolderSkill createFolder,
        MoveItemSkill moveItem,
        ContentProfileService contentProfiles)
    {
        _jev = jev;
        _client = client;
        _createFolder = createFolder;
        _moveItem = moveItem;
        _contentProfiles = contentProfiles;
    }

    public SkillInfo Info => new()
    {
        Id = "reorganize_library",
        Name = "Riorganizza biblioteca",
        Description = "analizza la struttura e sposta pagine, cartelle e grafici in cartelle coerenti con i temi",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        var graphs = await ConceptMapsRepository.GetListAsync(context.Language, ct);
        var structure = await BuildStructureAsync(pages, graphs, ct);

        // 1. JEV decide se la biblioteca ha bisogno di riorganizzazione.
        var needsReorg = false;
        try
        {
            var sw = Stopwatch.StartNew();
            var score = await _jev.PredicateAsync(
                structure,
                "la biblioteca ha bisogno di riorganizzazione",
                "esistono argomenti di temi diversi mescolati nella stessa cartella o in radice, oppure elementi collocati in una cartella non coerente con il loro tema",
                "la struttura e gia organizzata per temi coerenti e non servono spostamenti",
                ct);
            needsReorg = score >= 0.6;
            context.Trace?.AddJev("reorganize_check", "Verifica organizzazione", needsReorg ? "serve riorganizzare" : "gia organizzata", sw.ElapsedMilliseconds);
        }
        catch (Exception)
        {
            return new SkillResult { Message = "Non sono riuscito a verificare l'organizzazione della biblioteca." };
        }

        if (!needsReorg)
        {
            return new SkillResult { Message = "La biblioteca e gia organizzata." };
        }

        // 2. Il modello propone un piano di riorganizzazione.
        var plan = await BuildPlanAsync(structure, context.Language, ct);
        if (plan is null || (plan.Folders.Count == 0 && plan.Moves.Count == 0))
        {
            return new SkillResult { Message = "Non ho trovato spostamenti utili da fare." };
        }
        context.Trace?.AddJev("reorganize_plan", "Piano riorganizzazione", $"{plan.Folders.Count} cartelle, {plan.Moves.Count} spostamenti");

        // 3. Applica il piano: crea cartelle e sposta elementi.
        var folderByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folderById = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages.Where(p => p.Kind == PageKinds.Folder))
        {
            folderById[page.Id] = page;
            var key = Normalize(page.Title);
            if (key.Length > 0 && !folderByName.ContainsKey(key)) folderByName[key] = page.Id;
        }

        var createdFolders = 0;
        foreach (var folder in plan.Folders)
        {
            var name = folder.Name?.Trim() ?? string.Empty;
            if (name.Length == 0) continue;
            var key = Normalize(name);
            if (key.Length == 0 || folderByName.ContainsKey(key)) continue;

            var parentId = folder.ParentId;
            if (!string.IsNullOrWhiteSpace(parentId) && !folderById.ContainsKey(parentId)) parentId = null;

            var created = await _createFolder.ExecuteAsync(new SkillContext
            {
                Title = name,
                ParentId = parentId,
                Language = context.Language,
                Trace = context.Trace,
            }, ct);
            if (created.Success && created.PageId is not null)
            {
                folderByName[key] = created.PageId;
                folderById[created.PageId] = new Page
                {
                    Id = created.PageId,
                    Title = created.PageTitle ?? name,
                    Kind = PageKinds.Folder,
                    ParentId = parentId,
                };
                createdFolders++;
            }
        }

        var moved = 0;
        var movedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var move in plan.Moves)
        {
            var itemKind = move.ItemKind?.Trim().ToLowerInvariant() ?? "page";
            var itemId = move.ItemId?.Trim() ?? string.Empty;
            if (itemId.Length == 0) continue;
            if (!movedIds.Add($"{itemKind}:{itemId}")) continue;

            string? targetId = null;
            if (!string.IsNullOrWhiteSpace(move.TargetFolderId) && folderById.ContainsKey(move.TargetFolderId))
            {
                targetId = move.TargetFolderId;
            }
            else if (!string.IsNullOrWhiteSpace(move.TargetFolderName))
            {
                var key = Normalize(move.TargetFolderName);
                if (key.Length > 0 && folderByName.TryGetValue(key, out var folderId)) targetId = folderId;
            }

            if (itemKind == "graph")
            {
                if (!long.TryParse(itemId, out var conceptMapId)) continue;
                var graph = graphs.FirstOrDefault(g => g.ConceptMapId == conceptMapId);
                if (graph is null) continue;
                if (string.Equals(graph.ParentPageId, targetId, StringComparison.OrdinalIgnoreCase)) continue;
                var result = await _moveItem.ExecuteAsync(new SkillContext
                {
                    ItemKind = "graph",
                    ItemId = itemId,
                    ParentId = targetId,
                    Trace = context.Trace,
                }, ct);
                if (result.Success) moved++;
                continue;
            }

            var page = pages.FirstOrDefault(p => p.Id == itemId);
            if (page is null) continue;
            if (string.Equals(page.ParentId, targetId, StringComparison.OrdinalIgnoreCase)) continue;
            if (targetId is not null && (targetId == page.Id || await PagesRepository.IsInSubtreeAsync(page.Id, targetId, ct))) continue;

            var moveResult = await _moveItem.ExecuteAsync(new SkillContext
            {
                ItemKind = page.Kind == PageKinds.Folder ? "folder" : "page",
                ItemId = itemId,
                ParentId = targetId,
                Trace = context.Trace,
            }, ct);
            if (moveResult.Success) moved++;
        }

        var (tree, favorites) = await PagesRepository.GetTreeAndFavoritesAsync(ct);
        var summary = new List<string>();
        if (createdFolders > 0) summary.Add($"{createdFolders} cartelle create");
        if (moved > 0) summary.Add($"{moved} elementi spostati");
        var message = summary.Count > 0
            ? $"Ho riorganizzato la biblioteca: {string.Join(", ", summary)}."
            : "La biblioteca era gia organizzata.";

        return new SkillResult
        {
            Message = message,
            Tree = tree,
            Favorites = favorites,
        };
    }

    private async Task<ReorganizePlan?> BuildPlanAsync(string structure, string language, CancellationToken ct)
    {
        var prompt = $$"""
            Sei l'Archivista di nakedstack. Devi riorganizzare la biblioteca per temi.

            STRUTTURA ATTUALE:
            {{structure}}

            REGOLE:
            - Raggruppa gli argomenti per tema in cartelle.
            - Usa le cartelle esistenti se il nome e coerente con il tema.
            - Crea nuove cartelle solo se necessario.
            - Sposta pagine, cartelle e grafici nella cartella tematica piu adatta.
            - Non spostare una cartella dentro se stessa o un suo discendente.
            - Non creare cartelle vuote.
            - Non spostare elementi che sono gia nella cartella giusta.
            - Usa gli id esatti forniti nella struttura.

            Rispondi SOLO con un JSON valido:
            {
              "folders": [ { "name": "Database", "parentId": null } ],
              "moves": [ { "itemKind": "page", "itemId": "uuid", "targetFolderName": "Database" } ]
            }

            Lingua: {{Prompts.LanguageName(language)}}.
            """;

        var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.3, MaxTokens = 2048, JsonObject = true }, ct);
        try
        {
            return JsonSerializer.Deserialize<ReorganizePlan>(raw, NakedStackJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string> BuildStructureAsync(List<Page> pages, List<ConceptMapSummary> graphs, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var byId = pages.ToDictionary(p => p.Id, p => p.Title);

        sb.AppendLine("Cartelle:");
        var folders = pages.Where(p => p.Kind == PageKinds.Folder).ToList();
        if (folders.Count == 0) sb.AppendLine("(nessuna)");
        else
        {
            foreach (var folder in folders)
            {
                var parent = folder.ParentId is not null && byId.TryGetValue(folder.ParentId, out var parentTitle) ? parentTitle : "(radice)";
                var profile = await _contentProfiles.GetProfileAsync(folder.Id, ct);
                var profileText = ContentProfileService.BuildProfileText(profile);
                sb.AppendLine($"- \"{folder.Title}\" (id: {folder.Id}, genitore: {parent}){profileText}");
            }
        }

        sb.AppendLine("Pagine:");
        var contentPages = pages.Where(p => p.Kind != PageKinds.Folder).ToList();
        if (contentPages.Count == 0) sb.AppendLine("(nessuna)");
        else
        {
            foreach (var page in contentPages)
            {
                var parent = page.ParentId is not null && byId.TryGetValue(page.ParentId, out var parentTitle) ? parentTitle : "(radice)";
                var profile = await _contentProfiles.GetProfileAsync(page.Id, ct);
                var profileText = ContentProfileService.BuildProfileText(profile);
                sb.AppendLine($"- \"{page.Title}\" (id: {page.Id}, genitore: {parent}){profileText}");
            }
        }

        sb.AppendLine("Grafici:");
        if (graphs.Count == 0) sb.AppendLine("(nessuno)");
        else
        {
            foreach (var graph in graphs)
            {
                var parent = graph.ParentPageId is not null && byId.TryGetValue(graph.ParentPageId, out var parentTitle) ? parentTitle : "(radice)";
                sb.AppendLine($"- \"{graph.Topic}\" (id: {graph.ConceptMapId}, genitore: {parent})");
            }
        }

        return sb.ToString();
    }

    private static string Normalize(string value)
        => new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private sealed class ReorganizePlan
    {
        public List<PlanFolder> Folders { get; set; } = new();
        public List<PlanMove> Moves { get; set; } = new();
    }

    private sealed class PlanFolder
    {
        public string Name { get; set; } = string.Empty;
        public string? ParentId { get; set; }
    }

    private sealed class PlanMove
    {
        public string ItemKind { get; set; } = "page";
        public string ItemId { get; set; } = string.Empty;
        public string? TargetFolderId { get; set; }
        public string? TargetFolderName { get; set; }
    }
}
