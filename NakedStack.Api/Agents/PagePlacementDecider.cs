using NakedStack.Api.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Decide con JEV dove collocare una nuova pagina, cartella o grafico nell'albero.</summary>
public sealed class PagePlacementDecider
{
    private readonly JevClient _jev;
    private readonly FolderProfileService _folderProfiles;
    private readonly ILogger<PagePlacementDecider> _logger;

    public PagePlacementDecider(JevClient jev, FolderProfileService folderProfiles, ILogger<PagePlacementDecider> logger)
    {
        _jev = jev;
        _folderProfiles = folderProfiles;
        _logger = logger;
    }

    /// <summary>Sceglie la pagina genitore piu adatta; null significa radice.</summary>
    public async Task<(string? ParentId, string? ParentTitle)> ChooseParentAsync(
        string state, List<Page> pages, string question, CancellationToken ct = default)
    {
        if (pages.Count == 0) return (null, null);

        try
        {
            var criteria = new Dictionary<string, string>
            {
                ["root"] = "la nuova voce e un argomento principale, senza una cartella o pagina genitore pertinente",
            };
            var byKey = new Dictionary<string, Page>();
            for (var i = 0; i < pages.Count; i++)
            {
                var key = $"p{i}";
                var page = pages[i];
                byKey[key] = page;
                if (page.Kind == PageKinds.Folder)
                {
                    var profile = await _folderProfiles.GetProfileAsync(page.Id, ct);
                    var profileText = FolderProfileService.BuildProfileText(profile);
                    criteria[key] = $"la nuova voce e un approfondimento o sottotema della cartella \"{page.Title}\"{profileText}";
                }
                else
                {
                    criteria[key] = $"la nuova voce e un approfondimento o sottotema della pagina \"{page.Title}\"";
                }
            }

            var (parentKey, _) = await _jev.ChoiceAsync(state, question, criteria, ct);
            if (byKey.TryGetValue(parentKey, out var parent))
            {
                return (parent.Id, parent.Title);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scelta genitore JEV fallita, uso la radice");
        }

        return (null, null);
    }
}
