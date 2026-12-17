using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>
/// Genera e mantiene il profilo delle cartelle (sintesi, tag, temi, argomenti, toni,
/// riflessioni e altri tratti) per aiutare JEV a capire cosa contiene ogni cartella.
/// </summary>
public sealed class FolderProfileService
{
    private const int MaxContentChars = 6000;

    private readonly LlmClient _client;
    private readonly ILogger<FolderProfileService> _logger;

    public FolderProfileService(LlmClient client, ILogger<FolderProfileService> logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>Restituisce il profilo aggiornato della cartella, rigenerandolo se necessario.</summary>
    public async Task<FolderProfile?> GetProfileAsync(string folderId, CancellationToken ct = default)
    {
        var folder = await PagesRepository.GetPageAsync(folderId, ct);
        if (folder is null || folder.Kind != PageKinds.Folder) return null;

        var (content, signature) = await BuildContentAsync(folderId, ct);
        if (folder.Profile is not null && folder.Profile.Signature == signature)
        {
            return folder.Profile;
        }

        return await GenerateAndSaveAsync(folder, content, signature, ct);
    }

    /// <summary>Rigenera sempre il profilo della cartella.</summary>
    public async Task<FolderProfile?> RefreshAsync(string folderId, CancellationToken ct = default)
    {
        var folder = await PagesRepository.GetPageAsync(folderId, ct);
        if (folder is null || folder.Kind != PageKinds.Folder) return null;
        var (content, signature) = await BuildContentAsync(folderId, ct);
        return await GenerateAndSaveAsync(folder, content, signature, ct);
    }

    /// <summary>Marca come non aggiornati i profili delle cartelle antenate della pagina indicata.</summary>
    public async Task MarkAncestorsStaleAsync(string? pageId, CancellationToken ct = default)
    {
        var current = pageId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
        {
            var page = await PagesRepository.GetPageAsync(current, ct);
            if (page is null) break;
            if (page.Kind == PageKinds.Folder)
            {
                await PagesRepository.ClearFolderProfileAsync(page.Id, ct);
            }
            current = page.ParentId;
        }
    }

    /// <summary>Testo compatto del profilo da passare a JEV per le decisioni di collocazione e riorganizzazione.</summary>
    public static string BuildProfileText(FolderProfile? profile)
    {
        if (profile is null) return string.Empty;
        var parts = new List<string>();
        if (profile.Tags.Count > 0) parts.Add($"tag: {string.Join(", ", profile.Tags)}");
        if (profile.Themes.Count > 0) parts.Add($"temi: {string.Join(", ", profile.Themes)}");
        if (profile.Topics.Count > 0) parts.Add($"argomenti: {string.Join(", ", profile.Topics)}");
        if (profile.Keywords.Count > 0) parts.Add($"parole chiave: {string.Join(", ", profile.Keywords)}");
        if (!string.IsNullOrWhiteSpace(profile.Audience)) parts.Add($"pubblico: {profile.Audience}");
        if (!string.IsNullOrWhiteSpace(profile.Difficulty)) parts.Add($"difficolta: {profile.Difficulty}");
        if (profile.ContentTypes.Count > 0) parts.Add($"tipi: {string.Join(", ", profile.ContentTypes)}");
        if (profile.PlacementHints.Count > 0) parts.Add($"quando usarla: {string.Join("; ", profile.PlacementHints)}");
        if (profile.NotBelongsHere.Count > 0) parts.Add($"non appartiene: {string.Join("; ", profile.NotBelongsHere)}");
        if (!string.IsNullOrWhiteSpace(profile.Summary)) parts.Add($"sintesi: {profile.Summary}");
        return parts.Count > 0 ? $" ({string.Join("; ", parts)})" : string.Empty;
    }

    private async Task<FolderProfile?> GenerateAndSaveAsync(Page folder, string content, string signature, CancellationToken ct)
    {
        try
        {
            var prompt = BuildPrompt(folder.Title, content);
            var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
                new LlmClient.CompletionOptions { Temperature = 0.3, MaxTokens = 2048, JsonObject = true }, ct);

            FolderProfile profile;
            try
            {
                profile = JsonSerializer.Deserialize<FolderProfile>(raw, NakedStackJson.Options) ?? new FolderProfile();
            }
            catch (JsonException)
            {
                profile = new FolderProfile { Summary = "Profilo non disponibile." };
            }

            profile.Summary = profile.Summary?.Trim() ?? string.Empty;
            profile.Tags = CleanList(profile.Tags, 8);
            profile.Themes = CleanList(profile.Themes, 5);
            profile.Topics = CleanList(profile.Topics, 5);
            profile.Keywords = CleanList(profile.Keywords, 8);
            profile.Synonyms = CleanList(profile.Synonyms, 5);
            profile.Entities = CleanList(profile.Entities, 5);
            profile.ContentTypes = CleanList(profile.ContentTypes, 5);
            profile.Tones = CleanList(profile.Tones, 3);
            profile.Reflections = CleanList(profile.Reflections, 3);
            profile.Questions = CleanList(profile.Questions, 3);
            profile.OpenQuestions = CleanList(profile.OpenQuestions, 3);
            profile.Prerequisites = CleanList(profile.Prerequisites, 3);
            profile.RelatedTopics = CleanList(profile.RelatedTopics, 5);
            profile.UseCases = CleanList(profile.UseCases, 3);
            profile.Examples = CleanList(profile.Examples, 3);
            profile.Risks = CleanList(profile.Risks, 3);
            profile.NextSteps = CleanList(profile.NextSteps, 3);
            profile.Sources = CleanList(profile.Sources, 3);
            profile.PlacementHints = CleanList(profile.PlacementHints, 3);
            profile.NotBelongsHere = CleanList(profile.NotBelongsHere, 3);
            profile.Audience = profile.Audience?.Trim() ?? string.Empty;
            profile.Difficulty = profile.Difficulty?.Trim() ?? string.Empty;
            profile.Language = profile.Language?.Trim() ?? string.Empty;
            profile.Maturity = profile.Maturity?.Trim() ?? string.Empty;
            profile.Signature = signature;

            await PagesRepository.UpdateFolderProfileAsync(folder.Id, profile, ct);
            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Generazione profilo cartella fallita per {FolderId}", folder.Id);
            return folder.Profile;
        }
    }

    private async Task<(string Content, string Signature)> BuildContentAsync(string folderId, CancellationToken ct)
    {
        var subtreeIds = await PagesRepository.GetSubtreeIdsAsync(folderId, ct);
        var subtreeSet = subtreeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pages = await PagesRepository.GetPagesAsync(ct);
        var graphs = await ConceptMapsRepository.GetListAsync("it", ct);

        var sb = new StringBuilder();
        var included = 0;

        // Descrizione della cartella stessa, se presente nei suoi blocchi.
        var folderBlocks = await BlocksRepository.GetBlocksAsync(folderId, ct);
        var folderText = string.Join("\n", folderBlocks.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (folderText.Length > 0)
        {
            if (folderText.Length > 600) folderText = folderText[..600] + "...";
            sb.AppendLine("Descrizione cartella:");
            sb.AppendLine(folderText);
            sb.AppendLine();
        }

        foreach (var page in pages)
        {
            if (page.Id == folderId || !subtreeSet.Contains(page.Id)) continue;
            if (page.Kind == PageKinds.Folder)
            {
                sb.AppendLine($"Cartella: {page.Title}");
                continue;
            }

            var blocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
            var text = string.Join("\n", blocks.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            if (text.Length > 600) text = text[..600] + "...";
            sb.AppendLine($"Pagina: {page.Title}");
            if (text.Length > 0) sb.AppendLine(text);
            sb.AppendLine();
            included++;
            if (sb.Length > MaxContentChars) break;
        }

        foreach (var graph in graphs)
        {
            if (graph.ParentPageId is null || !subtreeSet.Contains(graph.ParentPageId)) continue;
            sb.AppendLine($"Grafico: {graph.Topic}");
            included++;
            if (sb.Length > MaxContentChars) break;
        }

        var content = sb.ToString().Trim();
        if (content.Length > MaxContentChars) content = content[..MaxContentChars];
        if (included == 0 && folderText.Length == 0) content = "(cartella vuota)";

        var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        return (content, signature);
    }

    private static string BuildPrompt(string folderTitle, string content) => $$"""
        Sei l'Archivista di nakedstack. Analizza il contenuto di questa cartella e genera un profilo
        ricco per aiutare JEV a capire cosa contiene, come e organizzato e quando usarlo.

        Cartella: "{{folderTitle}}"

        CONTENUTO:
        {{content}}

        Rispondi SOLO con un JSON valido:
        {
          "summary": "<sintesi breve in italiano>",
          "tags": ["<tag>", "..."],
          "themes": ["<tema>", "..."],
          "topics": ["<argomento>", "..."],
          "keywords": ["<parola chiave>", "..."],
          "synonyms": ["<sinonimo>", "..."],
          "entities": ["<entita: tecnologia, persona, organizzazione, standard>", "..."],
          "contentTypes": ["<tipo: definizione, tutorial, esempio, esercizio, riferimento, nota, confronto, checklist>", "..."],
          "tones": ["<tono>", "..."],
          "reflections": ["<riflessione o pensiero>", "..."],
          "questions": ["<domanda a cui risponde la cartella>", "..."],
          "openQuestions": ["<domanda aperta o dubbio>", "..."],
          "prerequisites": ["<prerequisito>", "..."],
          "relatedTopics": ["<argomento correlato>", "..."],
          "useCases": ["<caso d'uso>", "..."],
          "examples": ["<esempio>", "..."],
          "risks": ["<rischio, limite o avvertenza>", "..."],
          "nextSteps": ["<prossimo passo o approfondimento>", "..."],
          "sources": ["<fonte o riferimento>", "..."],
          "placementHints": ["<quando una nuova pagina dovrebbe essere collocata qui>", "..."],
          "notBelongsHere": ["<argomento che non appartiene a questa cartella>", "..."],
          "audience": "<pubblico target>",
          "difficulty": "<base | intermedio | avanzato>",
          "language": "<lingua dominante>",
          "maturity": "<bozza | in corso | completa>"
        }

        Regole:
        - Massimo 8 tag, 5 temi, 5 argomenti, 8 parole chiave, 5 sinonimi, 5 entita, 5 tipi di contenuto.
        - Massimo 3 toni, 3 riflessioni, 3 domande, 3 domande aperte, 3 prerequisiti, 5 argomenti correlati.
        - Massimo 3 casi d'uso, 3 esempi, 3 rischi, 3 prossimi passi, 3 fonti, 3 suggerimenti di collocazione, 3 cose che non appartengono.
        - `placementHints` indica quando una nuova pagina dovrebbe essere collocata in questa cartella.
        - `notBelongsHere` indica argomenti che non appartengono a questa cartella.
        - Non usare emoji.
        - Lingua: italiano.
        """;

    private static List<string> CleanList(List<string>? values, int max)
        => (values ?? new List<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
}
