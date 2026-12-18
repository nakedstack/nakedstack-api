using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>
/// Mantiene i collegamenti tra pagine nel contenuto: blocchi subpage tra genitore e figlia,
/// aggiornamento dei titoli, collegamenti tra pagine correlate e pulizia dei link.
/// </summary>
public sealed class PageLinkService
{
    private readonly RagService _rag;
    private readonly ContentProfileService _contentProfiles;

    public PageLinkService(RagService rag, ContentProfileService contentProfiles)
    {
        _rag = rag;
        _contentProfiles = contentProfiles;
    }

    /// <summary>Collega una pagina figlia alla pagina genitore, solo se il genitore e una pagina.</summary>
    public async Task LinkParentChildAsync(string parentId, string childId, string childTitle, CancellationToken ct = default)
    {
        var parent = await PagesRepository.GetPageAsync(parentId, ct);
        if (parent is null || parent.Kind != PageKinds.Page) return;
        await EnsureChildLinkAsync(parent.Id, childId, childTitle, ct);
        await EnsureParentLinkAsync(childId, parent.Id, parent.Title, ct);
    }

    /// <summary>Aggiunge in fondo alla pagina genitore un blocco subpage verso la figlia, se manca.</summary>
    public async Task EnsureChildLinkAsync(string parentPageId, string childPageId, string childTitle, CancellationToken ct = default)
    {
        var blocks = await BlocksRepository.GetBlocksAsync(parentPageId, ct);
        if (HasLink(blocks, childPageId)) return;
        await AppendLinkAsync(parentPageId, childPageId, childTitle, ct);
    }

    /// <summary>Aggiunge in testa alla pagina figlia un blocco subpage verso la genitore, se manca.</summary>
    public async Task EnsureParentLinkAsync(string childPageId, string parentPageId, string parentTitle, CancellationToken ct = default)
    {
        var blocks = await BlocksRepository.GetBlocksAsync(childPageId, ct);
        if (HasLink(blocks, parentPageId)) return;
        await PrependLinkAsync(childPageId, parentPageId, parentTitle, ct);
    }

    /// <summary>Aggiunge un collegamento generico da una pagina a un'altra, se manca.</summary>
    public async Task EnsurePageLinkAsync(string fromPageId, string toPageId, string toTitle, CancellationToken ct = default)
    {
        if (fromPageId == toPageId) return;
        var blocks = await BlocksRepository.GetBlocksAsync(fromPageId, ct);
        if (HasLink(blocks, toPageId)) return;
        await AppendLinkAsync(fromPageId, toPageId, toTitle, ct);
    }

    /// <summary>Aggiorna il testo dei blocchi subpage che puntano a una pagina rinominata.</summary>
    public async Task UpdateLinkTitlesAsync(string pageId, string newTitle, CancellationToken ct = default)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        foreach (var page in pages)
        {
            var blocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
            var links = blocks
                .Where(b => b.Type == BlockTypes.Subpage && b.Content.PageId == pageId && b.Text != newTitle)
                .ToList();
            if (links.Count == 0) continue;
            foreach (var link in links)
            {
                await BlocksRepository.UpdateBlockAsync(link.Id, new UpdateBlockRequest { Text = newTitle }, ct);
            }
            await _rag.IndexPageSafeAsync(page.Id);
            await _contentProfiles.MarkAncestorsStaleAsync(page.Id, ct);
        }
    }

    /// <summary>Rimuove i blocchi subpage che puntano a una pagina eliminata definitivamente.</summary>
    public async Task RemoveLinksToPageAsync(string pageId, CancellationToken ct = default)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
        foreach (var page in pages)
        {
            if (page.Id == pageId) continue;
            var blocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
            var links = blocks
                .Where(b => b.Type == BlockTypes.Subpage && b.Content.PageId == pageId)
                .ToList();
            if (links.Count == 0) continue;
            foreach (var link in links)
            {
                await BlocksRepository.DeleteBlockAsync(link.Id, ct);
            }
            await _rag.IndexPageSafeAsync(page.Id);
            await _contentProfiles.MarkAncestorsStaleAsync(page.Id, ct);
        }
    }

    /// <summary>Collega la pagina ad altre pagine con profilo coerente, evitando duplicati.</summary>
    public async Task LinkRelatedPagesAsync(string pageId, CancellationToken ct = default)
    {
        var page = await PagesRepository.GetPageAsync(pageId, ct);
        if (page is null) return;
        var profile = await _contentProfiles.GetProfileAsync(pageId, ct);
        if (profile is null) return;
        var sourceLabels = CollectLabels(profile);
        if (sourceLabels.Count == 0) return;

        var pages = await PagesRepository.GetPagesAsync(ct);
        var added = 0;
        foreach (var other in pages)
        {
            if (added >= 5) break;
            if (other.Id == pageId || other.Kind != PageKinds.Page) continue;
            if (other.Profile is null) continue;
            var otherLabels = CollectLabels(other.Profile);
            if (sourceLabels.Intersect(otherLabels).Count() < 2) continue;
            await EnsurePageLinkAsync(pageId, other.Id, other.Title, ct);
            added++;
        }
    }

    private async Task AppendLinkAsync(string pageId, string targetPageId, string targetTitle, CancellationToken ct)
    {
        var draft = new BlockDraft
        {
            Type = BlockTypes.Subpage,
            Text = targetTitle,
            Content = new BlockContent { PageId = targetPageId },
        };
        await BlocksRepository.InsertDraftsAsync(pageId, new List<BlockDraft> { draft }, null, ct);
        await _rag.IndexPageSafeAsync(pageId);
        await _contentProfiles.MarkAncestorsStaleAsync(pageId, ct);
    }

    private async Task PrependLinkAsync(string pageId, string targetPageId, string targetTitle, CancellationToken ct)
    {
        var draft = new BlockDraft
        {
            Type = BlockTypes.Subpage,
            Text = targetTitle,
            Content = new BlockContent { PageId = targetPageId },
        };
        var (created, all) = await BlocksRepository.InsertDraftsAsync(pageId, new List<BlockDraft> { draft }, null, ct);
        if (created.Count > 0 && all.Count > 1)
        {
            var createdIds = created.Select(b => b.Id).ToHashSet();
            var ordered = created.Select(b => b.Id)
                .Concat(all.Where(b => !createdIds.Contains(b.Id)).Select(b => b.Id))
                .ToList();
            await BlocksRepository.ReorderBlocksAsync(pageId, ordered, ct);
        }
        await _rag.IndexPageSafeAsync(pageId);
        await _contentProfiles.MarkAncestorsStaleAsync(pageId, ct);
    }

    private static bool HasLink(IEnumerable<Block> blocks, string targetPageId)
        => blocks.Any(b => b.Type == BlockTypes.Subpage && b.Content.PageId == targetPageId);

    private static HashSet<string> CollectLabels(ContentProfile profile)
    {
        var labels = new List<string>();
        labels.AddRange(profile.Tags);
        labels.AddRange(profile.Themes);
        labels.AddRange(profile.Topics);
        labels.AddRange(profile.Keywords);
        labels.AddRange(profile.Synonyms);
        labels.AddRange(profile.Aliases);
        labels.AddRange(profile.KeyConcepts);
        labels.AddRange(profile.RelatedTopics);
        return labels
            .Select(Normalize)
            .Where(l => l.Length >= 3)
            .ToHashSet();
    }

    private static string Normalize(string value)
        => new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
