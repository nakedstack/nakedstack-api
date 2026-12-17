using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Contracts.Pages;
using NakedStack.Contracts.Rag;

namespace NakedStack.Api.Agents;

/// <summary>
/// Trova una pagina esistente che parla davvero dello stesso argomento della richiesta.
/// Usa la ricerca vettoriale, la verifica JEV di pertinenza e il confronto sul titolo.
/// </summary>
public sealed class PageTopicMatcher
{
    private readonly JevClient _jev;
    private readonly ILogger<PageTopicMatcher> _logger;

    public PageTopicMatcher(JevClient jev, ILogger<PageTopicMatcher> logger)
    {
        _jev = jev;
        _logger = logger;
    }

    public async Task<Page?> FindExistingPageAsync(
        string topic,
        IReadOnlyList<RagChunk> chunks,
        string? linkedPageId = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(linkedPageId))
        {
            var linked = await PagesRepository.GetPageAsync(linkedPageId, ct);
            if (linked is not null) return linked;
        }

        foreach (var chunk in chunks)
        {
            if (chunk.SourceType != "page" || string.IsNullOrWhiteSpace(chunk.PageId)) continue;
            if ((chunk.RerankScore ?? 0) < 0.5 && chunk.Score < 0.5) continue;
            var page = await PagesRepository.GetPageAsync(chunk.PageId, ct);
            if (page is null) continue;
            if (await IsSameTopicAsync(topic, page, ct)) return page;
        }

        return await FindPageByTitleAsync(topic, ct);
    }

    private async Task<bool> IsSameTopicAsync(string topic, Page page, CancellationToken ct)
    {
        try
        {
            var state = $"Domanda o argomento dell'utente: {topic}\nPagina trovata: \"{page.Title}\"";
            var score = await _jev.PredicateAsync(
                state,
                "la pagina trovata parla dello stesso argomento specifico della domanda dell'utente",
                "la pagina tratta lo stesso argomento specifico della domanda",
                "la pagina tratta un argomento diverso o solo genericamente correlato",
                ct);
            return score >= 0.7;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Verifica JEV della pagina esistente fallita");
            return false;
        }
    }

    private static async Task<Page?> FindPageByTitleAsync(string topic, CancellationToken ct)
    {
        var normalized = NormalizeTitle(topic);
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
}
