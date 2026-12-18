using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rag;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>
/// Dopo l'azione principale, verifica le altre pagine che trattano lo stesso argomento
/// e decide con JEV se aggiornarne il contenuto o aggiungere un collegamento.
/// </summary>
public sealed class RelatedPageContentDecider
{
    private const int MaxCandidates = 3;

    private readonly JevClient _jev;
    private readonly LlmClient _client;
    private readonly RagService _rag;
    private readonly UpdatePageSkill _updatePage;
    private readonly PageLinkService _pageLink;
    private readonly ILogger<RelatedPageContentDecider> _logger;

    public RelatedPageContentDecider(
        JevClient jev,
        LlmClient client,
        RagService rag,
        UpdatePageSkill updatePage,
        PageLinkService pageLink,
        ILogger<RelatedPageContentDecider> logger)
    {
        _jev = jev;
        _client = client;
        _rag = rag;
        _updatePage = updatePage;
        _pageLink = pageLink;
        _logger = logger;
    }

    public async Task UpdateRelatedPagesAsync(string sourcePageId, string newContent, AgentContext context, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newContent)) return;
        try
        {
            var (chunks, _) = await _rag.RetrieveContextAsync(context.Message, 5, ct);
            var candidateIds = chunks
                .Where(c => c.SourceType == "page" && !string.IsNullOrWhiteSpace(c.PageId) && c.PageId != sourcePageId)
                .Select(c => c.PageId!)
                .Distinct()
                .Take(MaxCandidates)
                .ToList();

            foreach (var candidateId in candidateIds)
            {
                var page = await PagesRepository.GetPageAsync(candidateId, ct);
                if (page is null || page.Kind != PageKinds.Page) continue;
                var blocks = await BlocksRepository.GetBlocksAsync(page.Id, ct);
                var state = BuildState(page, blocks, newContent, context.Message);
                var (choice, _) = await _jev.ChoiceAsync(
                    state,
                    "Cosa va fatto con questa pagina correlata?",
                    new Dictionary<string, string>
                    {
                        ["update_content"] = "la pagina contiene paragrafi, frasi o periodi da aggiornare con il nuovo contenuto",
                        ["add_link"] = "la pagina e correlata ma non va modificata nel contenuto; va aggiunto un collegamento",
                        ["none"] = "la pagina non va modificata ne collegata",
                    }, ct);
                if (choice == "update_content")
                {
                    await UpdatePageContentAsync(page, blocks, newContent, context, ct);
                }
                else if (choice == "add_link")
                {
                    await _pageLink.EnsurePageLinkAsync(sourcePageId, page.Id, page.Title, ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Verifica pagine correlate fallita");
        }
    }

    private async Task UpdatePageContentAsync(Page page, List<Block> blocks, string newContent, AgentContext context, CancellationToken ct)
    {
        var systemPrompt = BlockPrompts.BuildAppendPrompt(context.Language, context.DetailLevel, page.Title, blocks);
        var messages = new List<LlmClient.Message>
        {
            new("system", systemPrompt),
            new("user", newContent),
        };
        var raw = await _client.CompleteAsync(messages, new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 4096 }, ct);
        var response = BlockPrompts.ParseResponse(raw);
        BlockPrompts.ResolveAliases(response.BlockOps, blocks);
        if (response.BlockOps.Count == 0) return;

        var sw = Stopwatch.StartNew();
        await _updatePage.ExecuteAsync(new SkillContext
        {
            PageId = page.Id,
            BlockOps = response.BlockOps,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_updatePage.Info, "pagina correlata aggiornata", sw.ElapsedMilliseconds);
    }

    private static string BuildState(Page page, List<Block> blocks, string newContent, string userMessage)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Pagina correlata: \"{page.Title}\"");
        var serialized = BlockPrompts.SerializeBlocksForAi(blocks);
        if (serialized.Length > 2500) serialized = serialized[..2500] + "...";
        sb.AppendLine("Contenuto della pagina correlata:");
        sb.AppendLine(serialized);
        var content = newContent;
        if (content.Length > 1500) content = content[..1500] + "...";
        sb.AppendLine("Nuovo contenuto:");
        sb.AppendLine(content);
        sb.AppendLine();
        sb.AppendLine($"Messaggio dell'utente: {userMessage}");
        return sb.ToString();
    }
}
