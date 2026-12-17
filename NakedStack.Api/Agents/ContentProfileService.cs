using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>
/// Genera e mantiene il profilo di pagine e cartelle (sintesi, tag, temi, argomenti, toni,
/// riflessioni e altri tratti) per aiutare JEV a capire cosa contiene ogni elemento.
/// </summary>
public sealed class ContentProfileService
{
    private const int MaxContentChars = 6000;

    private readonly LlmClient _client;
    private readonly ILogger<ContentProfileService> _logger;

    public ContentProfileService(LlmClient client, ILogger<ContentProfileService> logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>Restituisce il profilo aggiornato di una pagina o cartella, rigenerandolo se necessario.</summary>
    public async Task<ContentProfile?> GetProfileAsync(string pageId, CancellationToken ct = default)
    {
        var page = await PagesRepository.GetPageAsync(pageId, ct);
        if (page is null) return null;

        var (content, signature) = await BuildContentAsync(page, ct);
        if (page.Profile is not null && page.Profile.Signature == signature)
        {
            return page.Profile;
        }

        return await GenerateAndSaveAsync(page, content, signature, ct);
    }

    /// <summary>Rigenera sempre il profilo di una pagina o cartella.</summary>
    public async Task<ContentProfile?> RefreshAsync(string pageId, CancellationToken ct = default)
    {
        var page = await PagesRepository.GetPageAsync(pageId, ct);
        if (page is null) return null;
        var (content, signature) = await BuildContentAsync(page, ct);
        return await GenerateAndSaveAsync(page, content, signature, ct);
    }

    /// <summary>Marca come non aggiornati i profili della pagina e delle sue antenate.</summary>
    public async Task MarkAncestorsStaleAsync(string? pageId, CancellationToken ct = default)
    {
        var current = pageId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
        {
            var page = await PagesRepository.GetPageAsync(current, ct);
            if (page is null) break;
            await PagesRepository.ClearContentProfileAsync(page.Id, ct);
            current = page.ParentId;
        }
    }

    /// <summary>Testo compatto del profilo da passare a JEV per le decisioni di collocazione e riorganizzazione.</summary>
    public static string BuildProfileText(ContentProfile? profile)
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
        if (profile.KeyConcepts.Count > 0) parts.Add($"concetti chiave: {string.Join(", ", profile.KeyConcepts)}");
        if (profile.BestPractices.Count > 0) parts.Add($"buone pratiche: {string.Join("; ", profile.BestPractices)}");
        if (profile.Tools.Count > 0) parts.Add($"strumenti: {string.Join(", ", profile.Tools)}");
        if (profile.Technologies.Count > 0) parts.Add($"tecnologie: {string.Join(", ", profile.Technologies)}");
        if (profile.PlacementHints.Count > 0) parts.Add($"quando usarla: {string.Join("; ", profile.PlacementHints)}");
        if (profile.NotBelongsHere.Count > 0) parts.Add($"non appartiene: {string.Join("; ", profile.NotBelongsHere)}");
        if (!string.IsNullOrWhiteSpace(profile.Summary)) parts.Add($"sintesi: {profile.Summary}");
        return parts.Count > 0 ? $" ({string.Join("; ", parts)})" : string.Empty;
    }

    private async Task<ContentProfile?> GenerateAndSaveAsync(Page page, string content, string signature, CancellationToken ct)
    {
        try
        {
            var prompt = BuildPrompt(page.Title, page.Kind, content);
            var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
                new LlmClient.CompletionOptions { Temperature = 0.3, MaxTokens = 4096, JsonObject = true }, ct);

            ContentProfile profile;
            try
            {
                profile = JsonSerializer.Deserialize<ContentProfile>(raw, NakedStackJson.Options) ?? new ContentProfile();
            }
            catch (JsonException)
            {
                profile = new ContentProfile { Summary = "Profilo non disponibile." };
            }

            Sanitize(profile, signature);
            await PagesRepository.UpdateContentProfileAsync(page.Id, profile, ct);
            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Generazione profilo contenuto fallita per {PageId}", page.Id);
            return page.Profile;
        }
    }

    private static void Sanitize(ContentProfile profile, string signature)
    {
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

        profile.KeyConcepts = CleanList(profile.KeyConcepts, 5);
        profile.Glossary = CleanList(profile.Glossary, 5);
        profile.CommonMisconceptions = CleanList(profile.CommonMisconceptions, 3);
        profile.BestPractices = CleanList(profile.BestPractices, 3);
        profile.AntiPatterns = CleanList(profile.AntiPatterns, 3);
        profile.Comparisons = CleanList(profile.Comparisons, 3);
        profile.History = CleanList(profile.History, 3);
        profile.Standards = CleanList(profile.Standards, 3);
        profile.Tools = CleanList(profile.Tools, 5);
        profile.Technologies = CleanList(profile.Technologies, 5);
        profile.Languages = CleanList(profile.Languages, 5);
        profile.Frameworks = CleanList(profile.Frameworks, 5);
        profile.Libraries = CleanList(profile.Libraries, 5);
        profile.Commands = CleanList(profile.Commands, 5);
        profile.Formulas = CleanList(profile.Formulas, 3);
        profile.CodeSnippets = CleanList(profile.CodeSnippets, 3);
        profile.DataStructures = CleanList(profile.DataStructures, 5);
        profile.Algorithms = CleanList(profile.Algorithms, 5);
        profile.Patterns = CleanList(profile.Patterns, 5);
        profile.Architectures = CleanList(profile.Architectures, 3);
        profile.Security = CleanList(profile.Security, 3);
        profile.Performance = CleanList(profile.Performance, 3);
        profile.Testing = CleanList(profile.Testing, 3);
        profile.Deployment = CleanList(profile.Deployment, 3);
        profile.Troubleshooting = CleanList(profile.Troubleshooting, 3);
        profile.Faq = CleanList(profile.Faq, 3);
        profile.Checklists = CleanList(profile.Checklists, 3);
        profile.DecisionCriteria = CleanList(profile.DecisionCriteria, 3);
        profile.Tradeoffs = CleanList(profile.Tradeoffs, 3);
        profile.Limitations = CleanList(profile.Limitations, 3);
        profile.Alternatives = CleanList(profile.Alternatives, 3);
        profile.Dependencies = CleanList(profile.Dependencies, 5);
        profile.Compatibility = CleanList(profile.Compatibility, 3);
        profile.Versions = CleanList(profile.Versions, 3);
        profile.Licenses = CleanList(profile.Licenses, 3);
        profile.Costs = CleanList(profile.Costs, 3);
        profile.Complexity = CleanList(profile.Complexity, 3);
        profile.LearningPath = CleanList(profile.LearningPath, 3);
        profile.Exercises = CleanList(profile.Exercises, 3);
        profile.Projects = CleanList(profile.Projects, 3);
        profile.References = CleanList(profile.References, 3);
        profile.Aliases = CleanList(profile.Aliases, 5);
        profile.Abbreviations = CleanList(profile.Abbreviations, 5);
        profile.Acronyms = CleanList(profile.Acronyms, 5);
        profile.Metrics = CleanList(profile.Metrics, 3);
        profile.Benchmarks = CleanList(profile.Benchmarks, 3);
        profile.CounterExamples = CleanList(profile.CounterExamples, 3);
        profile.Analogies = CleanList(profile.Analogies, 3);
        profile.Quotes = CleanList(profile.Quotes, 3);
        profile.OpenProblems = CleanList(profile.OpenProblems, 3);
        profile.ResearchDirections = CleanList(profile.ResearchDirections, 3);
        profile.Ethics = CleanList(profile.Ethics, 3);
        profile.Regulations = CleanList(profile.Regulations, 3);
        profile.Accessibility = CleanList(profile.Accessibility, 3);
        profile.Scalability = CleanList(profile.Scalability, 3);
        profile.Reliability = CleanList(profile.Reliability, 3);
        profile.Observability = CleanList(profile.Observability, 3);
        profile.Maintainability = CleanList(profile.Maintainability, 3);
        profile.Usability = CleanList(profile.Usability, 3);
        profile.Interoperability = CleanList(profile.Interoperability, 3);
        profile.Portability = CleanList(profile.Portability, 3);
        profile.Extensibility = CleanList(profile.Extensibility, 3);
        profile.Modularity = CleanList(profile.Modularity, 3);
        profile.Reusability = CleanList(profile.Reusability, 3);
        profile.Testability = CleanList(profile.Testability, 3);
        profile.Documentation = CleanList(profile.Documentation, 3);
        profile.Community = CleanList(profile.Community, 3);
        profile.Ecosystem = CleanList(profile.Ecosystem, 3);
        profile.Stability = CleanList(profile.Stability, 3);
        profile.Popularity = CleanList(profile.Popularity, 3);
        profile.Adoption = CleanList(profile.Adoption, 3);
        profile.LearningCurve = CleanList(profile.LearningCurve, 3);

        profile.Signature = signature;
    }

    private async Task<(string Content, string Signature)> BuildContentAsync(Page page, CancellationToken ct)
    {
        var subtreeIds = await PagesRepository.GetSubtreeIdsAsync(page.Id, ct);
        var subtreeSet = subtreeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pages = await PagesRepository.GetPagesAsync(ct);
        var graphs = await ConceptMapsRepository.GetListAsync("it", ct);

        var sb = new StringBuilder();
        var included = 0;

        // Contenuto della pagina o descrizione della cartella.
        var ownBlocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
        var ownText = string.Join("\n", ownBlocks.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (ownText.Length > 0)
        {
            if (ownText.Length > 800) ownText = ownText[..800] + "...";
            sb.AppendLine(page.Kind == PageKinds.Folder ? "Descrizione cartella:" : "Contenuto:");
            sb.AppendLine(ownText);
            sb.AppendLine();
            included++;
        }

        foreach (var child in pages)
        {
            if (child.Id == page.Id || !subtreeSet.Contains(child.Id)) continue;
            if (child.Kind == PageKinds.Folder)
            {
                sb.AppendLine($"Cartella: {child.Title}");
                continue;
            }

            var blocks = await BlocksRepository.GetBlocksAsync(child.Id, ct);
            var text = string.Join("\n", blocks.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            if (text.Length > 600) text = text[..600] + "...";
            sb.AppendLine($"Pagina: {child.Title}");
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
        if (included == 0) content = "(contenuto vuoto)";

        var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        return (content, signature);
    }

    private static string BuildPrompt(string title, string kind, string content) => $$"""
        Sei l'Archivista di nakedstack. Analizza il contenuto di questo elemento ({{(kind == PageKinds.Folder ? "cartella" : "pagina")}})
        e genera un profilo ricco per aiutare JEV a capire cosa contiene, come e organizzato e quando usarlo.

        Titolo: "{{title}}"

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
          "questions": ["<domanda a cui risponde>", "..."],
          "openQuestions": ["<domanda aperta o dubbio>", "..."],
          "prerequisites": ["<prerequisito>", "..."],
          "relatedTopics": ["<argomento correlato>", "..."],
          "useCases": ["<caso d'uso>", "..."],
          "examples": ["<esempio>", "..."],
          "risks": ["<rischio, limite o avvertenza>", "..."],
          "nextSteps": ["<prossimo passo o approfondimento>", "..."],
          "sources": ["<fonte o riferimento>", "..."],
          "placementHints": ["<quando una nuova pagina dovrebbe essere collocata qui>", "..."],
          "notBelongsHere": ["<argomento che non appartiene a questo elemento>", "..."],
          "audience": "<pubblico target>",
          "difficulty": "<base | intermedio | avanzato>",
          "language": "<lingua dominante>",
          "maturity": "<bozza | in corso | completa>",
          "keyConcepts": ["<concetto chiave>", "..."],
          "glossary": ["<termine: definizione>", "..."],
          "commonMisconceptions": ["<errore comune>", "..."],
          "bestPractices": ["<buona pratica>", "..."],
          "antiPatterns": ["<anti-pattern>", "..."],
          "comparisons": ["<confronto>", "..."],
          "history": ["<storia o evoluzione>", "..."],
          "standards": ["<standard o normativa>", "..."],
          "tools": ["<strumento>", "..."],
          "technologies": ["<tecnologia>", "..."],
          "languages": ["<linguaggio>", "..."],
          "frameworks": ["<framework>", "..."],
          "libraries": ["<libreria>", "..."],
          "commands": ["<comando>", "..."],
          "formulas": ["<formula>", "..."],
          "codeSnippets": ["<snippet di codice>", "..."],
          "dataStructures": ["<struttura dati>", "..."],
          "algorithms": ["<algoritmo>", "..."],
          "patterns": ["<pattern di progettazione>", "..."],
          "architectures": ["<architettura>", "..."],
          "security": ["<nota di sicurezza>", "..."],
          "performance": ["<nota di prestazioni>", "..."],
          "testing": ["<nota di test>", "..."],
          "deployment": ["<nota di deploy>", "..."],
          "troubleshooting": ["<risoluzione problemi>", "..."],
          "faq": ["<domanda frequente>", "..."],
          "checklists": ["<checklist>", "..."],
          "decisionCriteria": ["<criterio di decisione>", "..."],
          "tradeoffs": ["<compromesso>", "..."],
          "limitations": ["<limite>", "..."],
          "alternatives": ["<alternativa>", "..."],
          "dependencies": ["<dipendenza>", "..."],
          "compatibility": ["<compatibilita>", "..."],
          "versions": ["<versione>", "..."],
          "licenses": ["<licenza>", "..."],
          "costs": ["<costo>", "..."],
          "complexity": ["<complessita>", "..."],
          "learningPath": ["<percorso di apprendimento>", "..."],
          "exercises": ["<esercizio>", "..."],
          "projects": ["<progetto>", "..."],
          "references": ["<riferimento>", "..."],
          "aliases": ["<alias>", "..."],
          "abbreviations": ["<abbreviazione>", "..."],
          "acronyms": ["<acronimo>", "..."],
          "metrics": ["<metrica>", "..."],
          "benchmarks": ["<benchmark>", "..."],
          "counterExamples": ["<controesempio>", "..."],
          "analogies": ["<analogia>", "..."],
          "quotes": ["<citazione>", "..."],
          "openProblems": ["<problema aperto>", "..."],
          "researchDirections": ["<direzione di ricerca>", "..."],
          "ethics": ["<nota etica>", "..."],
          "regulations": ["<regolamento>", "..."],
          "accessibility": ["<nota di accessibilita>", "..."],
          "scalability": ["<nota di scalabilita>", "..."],
          "reliability": ["<nota di affidabilita>", "..."],
          "observability": ["<nota di osservabilita>", "..."],
          "maintainability": ["<nota di manutenibilita>", "..."],
          "usability": ["<nota di usabilita>", "..."],
          "interoperability": ["<nota di interoperabilita>", "..."],
          "portability": ["<nota di portabilita>", "..."],
          "extensibility": ["<nota di estendibilita>", "..."],
          "modularity": ["<nota di modularita>", "..."],
          "reusability": ["<nota di riusabilita>", "..."],
          "testability": ["<nota di testabilita>", "..."],
          "documentation": ["<nota di documentazione>", "..."],
          "community": ["<nota di comunita>", "..."],
          "ecosystem": ["<nota di ecosistema>", "..."],
          "stability": ["<nota di stabilita>", "..."],
          "popularity": ["<nota di popolarita>", "..."],
          "adoption": ["<nota di adozione>", "..."],
          "learningCurve": ["<nota di curva di apprendimento>", "..."]
        }

        Regole:
        - Compila solo i campi pertinenti al contenuto; lascia vuoti gli altri.
        - Massimo 8 tag, 5 temi, 5 argomenti, 8 parole chiave, 5 sinonimi, 5 entita, 5 tipi di contenuto.
        - Massimo 3 elementi per le liste brevi (toni, riflessioni, domande, rischi, esempi, ecc.).
        - `placementHints` indica quando una nuova pagina dovrebbe essere collocata in questo elemento.
        - `notBelongsHere` indica argomenti che non appartengono a questo elemento.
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
