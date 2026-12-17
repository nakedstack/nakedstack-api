using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Rag;

/// <summary>
/// Memoria vettoriale dell'applicazione (RAG):
/// - indicizza pagine, descrizioni dei nodi e risposte della chat come embedding;
/// - recupera i passaggi piu pertinenti a una domanda (ricerca vettoriale pgvector);
/// - riordina i candidati con JEV (predicate di pertinenza) prima di passarli al modello.
/// </summary>
public sealed class RagService
{
    private const int ChunkTargetChars = 1000;
    // Limite di input del modello di embedding (cohere/embed-multilingual-v3.0: 2048 caratteri).
    private const int MaxChunkChars = 1800;
    private const int CandidateMultiplier = 3;

    private readonly EmbeddingsClient _embeddings;
    private readonly JevClient _jev;
    private readonly ILogger<RagService> _logger;

    public RagService(EmbeddingsClient embeddings, JevClient jev, ILogger<RagService> logger)
    {
        _embeddings = embeddings;
        _jev = jev;
        _logger = logger;
    }

    // ---- Indicizzazione ----

    /// <summary>Indicizza una pagina: un chunk per gruppo di blocchi (circa 1000 caratteri ciascuno).</summary>
    public async Task<int> IndexPageAsync(string pageId, CancellationToken ct = default)
    {
        var page = await PagesRepository.GetPageAsync(pageId, ct);
        if (page is null)
        {
            await RagRepository.DeleteBySourcePrefixAsync("page", $"{pageId}:", ct);
            return 0;
        }

        var blocks = await BlocksRepository.GetBlocksAsync(pageId, ct);
        var chunks = BuildPageChunks(page.Title, blocks);

        // Elimina solo i chunk della pagina, senza toccare chat e informazioni collegate alla pagina.
        await RagRepository.DeleteBySourcePrefixAsync("page", $"{pageId}:", ct);
        var indexed = 0;
        for (var i = 0; i < chunks.Count; i++)
        {
            foreach (var part in SplitText(chunks[i], MaxChunkChars))
            {
                var embedding = await _embeddings.EmbedAsync(part, ct);
                await RagRepository.UpsertChunkAsync("page", $"{pageId}:{indexed}", pageId, page.Title, part, embedding, ct);
                indexed++;
            }
        }
        return indexed;
    }

    /// <summary>Indicizza la descrizione di un nodo della mappa concettuale.</summary>
    public async Task IndexNodeDescriptionAsync(long conceptMapId, string nodeId, string nodeLabel, string description, CancellationToken ct = default)
    {
        var content = $"Concetto: {nodeLabel}\n\n{description}";
        if (content.Length > MaxChunkChars) content = content[..MaxChunkChars];
        var embedding = await _embeddings.EmbedAsync(content, ct);
        await RagRepository.UpsertChunkAsync("node", $"{conceptMapId}:{nodeId}", null, nodeLabel, content, embedding, ct);
    }

    /// <summary>Indicizza una risposta della chat come conoscenza acquisita (spezzata in chunk entro il limite del modello).</summary>
    public async Task IndexChatAnswerAsync(string? pageId, string question, string answer, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(answer)) return;
        var content = $"Domanda: {question}\n\nRisposta: {answer}";
        var parts = SplitText(content, MaxChunkChars);
        for (var i = 0; i < parts.Count; i++)
        {
            var embedding = await _embeddings.EmbedAsync(parts[i], ct);
            await RagRepository.UpsertChunkAsync("chat", $"{Guid.NewGuid()}:{i}", pageId, question, parts[i], embedding, ct);
        }
    }

    /// <summary>Indicizza un'informazione fornita dall'utente come conoscenza acquisita.</summary>
    public async Task IndexMemoryAsync(string? pageId, string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        var parts = SplitText(content, MaxChunkChars);
        for (var i = 0; i < parts.Count; i++)
        {
            var embedding = await _embeddings.EmbedAsync(parts[i], ct);
            await RagRepository.UpsertChunkAsync("memory", $"{Guid.NewGuid()}:{i}", pageId, "Informazione dell'utente", parts[i], embedding, ct);
        }
    }

    /// <summary>Integra un nuovo approfondimento nel contenuto di un chunk esistente della memoria.</summary>
    public async Task IntegrateMemoryAsync(
        string sourceType, string sourceId, string? pageId, string title, string existingContent, string addition, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(addition)) return;
        var combined = string.IsNullOrWhiteSpace(existingContent)
            ? addition.Trim()
            : $"{existingContent.Trim()}\n\n{addition.Trim()}";
        if (combined.Length > MaxChunkChars) combined = combined[^MaxChunkChars..].TrimStart();
        var embedding = await _embeddings.EmbedAsync(combined, ct);
        await RagRepository.UpsertChunkAsync(sourceType, sourceId, pageId, title, combined, embedding, ct);
    }

    /// <summary>Spezza un testo in parti di lunghezza massima indicata, preferendo i confini di paragrafo.</summary>
    private static List<string> SplitText(string text, int maxChars)
    {
        var parts = new List<string>();
        var remaining = text.Trim();
        while (remaining.Length > maxChars)
        {
            var cut = remaining.LastIndexOf("\n\n", maxChars, StringComparison.Ordinal);
            if (cut < maxChars / 2) cut = remaining.LastIndexOf(' ', maxChars);
            if (cut < maxChars / 2) cut = maxChars;
            parts.Add(remaining[..cut].Trim());
            remaining = remaining[cut..].Trim();
        }
        if (remaining.Length > 0) parts.Add(remaining);
        return parts;
    }

    /// <summary>Reindicizza tutte le pagine esistenti.</summary>
    public async Task<ReindexResponse> ReindexAllAsync(CancellationToken ct = default)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        var totalChunks = 0;
        foreach (var page in pages)
        {
            totalChunks += await IndexPageAsync(page.Id, ct);
        }
        return new ReindexResponse { Pages = pages.Count, Chunks = totalChunks };
    }

    /// <summary>Indicizza una pagina ignorando gli errori (da chiamare dopo le mutazioni).</summary>
    public async Task IndexPageSafeAsync(string pageId)
    {
        try
        {
            await IndexPageAsync(pageId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indicizzazione RAG fallita per la pagina {PageId}", pageId);
        }
    }

    /// <summary>Indicizza una risposta chat ignorando gli errori.</summary>
    public async Task IndexChatAnswerSafeAsync(string? pageId, string question, string answer)
    {
        try
        {
            await IndexChatAnswerAsync(pageId, question, answer);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indicizzazione RAG fallita per una risposta chat");
        }
    }

    /// <summary>Indicizza un'informazione dell'utente ignorando gli errori.</summary>
    public async Task IndexMemorySafeAsync(string? pageId, string content)
    {
        try
        {
            await IndexMemoryAsync(pageId, content);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indicizzazione RAG fallita per un'informazione dell'utente");
        }
    }

    /// <summary>Integra un approfondimento nella memoria ignorando gli errori.</summary>
    public async Task IntegrateMemorySafeAsync(
        string sourceType, string sourceId, string? pageId, string title, string existingContent, string addition)
    {
        try
        {
            await IntegrateMemoryAsync(sourceType, sourceId, pageId, title, existingContent, addition);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Integrazione RAG fallita per il contenuto {SourceId}", sourceId);
        }
    }

    /// <summary>Indicizza una descrizione nodo ignorando gli errori.</summary>
    public async Task IndexNodeDescriptionSafeAsync(long conceptMapId, string nodeId, string nodeLabel, string description)
    {
        try
        {
            await IndexNodeDescriptionAsync(conceptMapId, nodeId, nodeLabel, description);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Indicizzazione RAG fallita per il nodo {NodeId}", nodeId);
        }
    }

    // ---- Recupero ----

    /// <summary>
    /// Recupera i passaggi piu pertinenti: ricerca vettoriale (topK * 3 candidati) e, se richiesto,
    /// rerank con JEV tramite domande predicate di pertinenza.
    /// </summary>
    public async Task<List<RagChunk>> RetrieveAsync(string query, int topK = 5, bool rerank = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return new List<RagChunk>();
        topK = Math.Clamp(topK, 1, 20);

        var queryEmbedding = await _embeddings.EmbedAsync(query, ct);
        var candidates = await RagRepository.SearchAsync(queryEmbedding, topK * CandidateMultiplier, ct);
        if (candidates.Count == 0) return candidates;

        if (rerank)
        {
            try
            {
                var state = BuildRerankState(query, candidates);
                var predicates = new Dictionary<string, (string, string, string)>();
                for (var i = 0; i < candidates.Count; i++)
                {
                    var key = $"p{i}";
                    predicates[key] = (
                        $"il passaggio {i + 1} e pertinente e utile per rispondere alla domanda",
                        $"il passaggio {i + 1} contiene informazioni che rispondono alla domanda",
                        $"il passaggio {i + 1} non riguarda la domanda");
                }
                var scores = await _jev.PredicatesAsync(state, predicates, ct);
                for (var i = 0; i < candidates.Count; i++)
                {
                    if (scores.TryGetValue($"p{i}", out var score)) candidates[i].RerankScore = Math.Round(score, 4);
                }
                candidates = candidates
                    .OrderByDescending(c => c.RerankScore ?? 0)
                    .ThenByDescending(c => c.Score)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Rerank JEV fallito, uso il solo ordine vettoriale");
            }
        }

        return candidates.Take(topK).ToList();
    }

    /// <summary>Recupera i passaggi e li formatta come contesto per il prompt.</summary>
    public async Task<(List<RagChunk> Chunks, string Context)> RetrieveContextAsync(string query, int topK = 5, CancellationToken ct = default)
    {
        try
        {
            var chunks = await RetrieveAsync(query, topK, rerank: true, ct);
            return (chunks, FormatContext(chunks));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Recupero RAG fallito per la query");
            return (new List<RagChunk>(), string.Empty);
        }
    }

    public static string FormatContext(List<RagChunk> chunks)
    {
        if (chunks.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("CONOSCENZA RECUPERATA DALLA MEMORIA (passaggi piu pertinenti, usali come contesto e citali se utili):");
        for (var i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            sb.AppendLine($"[{i + 1}] ({c.SourceType}) {c.Title}");
            sb.AppendLine(c.Content);
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    // ---- Helpers ----

    private static List<string> BuildPageChunks(string title, List<Contracts.Pages.Block> blocks)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        var header = string.IsNullOrWhiteSpace(title) ? string.Empty : $"Pagina: {title}\n\n";

        void Flush()
        {
            var text = current.ToString().Trim();
            if (text.Length > 0)
            {
                chunks.Add(header + text);
            }
            current.Clear();
        }

        foreach (var block in blocks)
        {
            var line = block.Text.Trim();
            if (line.Length == 0) continue;
            if (current.Length > 0 && current.Length + line.Length > ChunkTargetChars) Flush();
            current.AppendLine(line);
        }
        Flush();

        if (chunks.Count == 0 && !string.IsNullOrWhiteSpace(title))
        {
            chunks.Add(header.Trim());
        }
        return chunks;
    }

    private static string BuildRerankState(string query, List<RagChunk> candidates)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Domanda: {query}");
        sb.AppendLine();
        for (var i = 0; i < candidates.Count; i++)
        {
            var content = candidates[i].Content;
            if (content.Length > 700) content = content[..700];
            sb.AppendLine($"Passaggio {i + 1}: {content}");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
