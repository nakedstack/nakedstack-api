using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Esito della decisione di integrazione del contenuto rispetto a una pagina genitore.</summary>
public sealed record ParentPageIntegrationDecision(string Action, string Reason);

/// <summary>
/// Decide con JEV come integrare il nuovo contenuto rispetto alla pagina genitore:
/// aggiornare paragrafi, frasi o periodi esistenti, aggiungere alla pagina, creare una pagina figlia,
/// creare una pagina separata oppure rispondere soltanto.
/// </summary>
public sealed class ParentPageIntegrationDecider
{
    private readonly JevClient _jev;
    private readonly ContentProfileService _contentProfiles;
    private readonly ILogger<ParentPageIntegrationDecider> _logger;

    public ParentPageIntegrationDecider(
        JevClient jev,
        ContentProfileService contentProfiles,
        ILogger<ParentPageIntegrationDecider> logger)
    {
        _jev = jev;
        _contentProfiles = contentProfiles;
        _logger = logger;
    }

    public async Task<ParentPageIntegrationDecision> DecideAsync(
        Page parentPage,
        List<Block> parentBlocks,
        string newContent,
        AgentContext context,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var profile = await _contentProfiles.GetProfileAsync(parentPage.Id, ct);
            var state = BuildState(parentPage, parentBlocks, profile, newContent, context.Message);
            var (choice, _) = await _jev.ChoiceAsync(
                state,
                "Come va gestito il nuovo contenuto rispetto alla pagina genitore?",
                new Dictionary<string, string>
                {
                    [IntegrationActions.ExpandExisting] = "il nuovo contenuto approfondisce, completa o corregge un paragrafo, una frase o un periodo gia presente nella pagina genitore; va aggiornato il blocco esistente con update_block o inserito subito dopo con insert_after",
                    [IntegrationActions.AppendParent] = "il nuovo contenuto e una nuova sezione o un nuovo paragrafo che appartiene alla pagina genitore ma non approfondisce un blocco esistente; va aggiunto alla pagina genitore con append",
                    [IntegrationActions.ChildPage] = "il nuovo contenuto e un sottotema distinto che merita una pagina figlia separata, collegata alla pagina genitore con un blocco subpage",
                    [IntegrationActions.SeparatePage] = "il nuovo contenuto e un argomento diverso e non collegato alla pagina genitore; va creata una pagina separata altrove",
                    [IntegrationActions.AnswerOnly] = "l'utente vuole solo una risposta, senza modificare la biblioteca",
                }, ct);
            var action = IntegrationActions.All.Contains(choice) ? choice : IntegrationActions.AppendParent;
            context.Trace.AddJev("content_integration", "Integrazione contenuto", action, sw.ElapsedMilliseconds);
            return new ParentPageIntegrationDecision(action, $"JEV: {action}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Decisione JEV di integrazione contenuto fallita, uso append_parent");
            context.Trace.AddJev("content_integration", "Integrazione contenuto", IntegrationActions.AppendParent, sw.ElapsedMilliseconds);
            return new ParentPageIntegrationDecision(IntegrationActions.AppendParent, "Regola di riserva");
        }
    }

    private static string BuildState(
        Page parentPage,
        List<Block> parentBlocks,
        ContentProfile? profile,
        string newContent,
        string userMessage)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Pagina genitore: \"{parentPage.Title}\" (tipo: {parentPage.Kind})");
        var blocks = BlockPrompts.SerializeBlocksForAi(parentBlocks);
        if (blocks.Length > 3000) blocks = blocks[..3000] + "...";
        sb.AppendLine("Contenuto della pagina genitore:");
        sb.AppendLine(blocks);
        var profileText = ContentProfileService.BuildProfileText(profile);
        if (profileText.Length > 0)
        {
            sb.AppendLine($"Profilo della pagina genitore:{profileText}");
        }
        var content = newContent;
        if (content.Length > 2000) content = content[..2000] + "...";
        sb.AppendLine("Nuovo contenuto o argomento da integrare:");
        sb.AppendLine(content);
        sb.AppendLine();
        sb.AppendLine($"Messaggio dell'utente: {userMessage}");
        return sb.ToString();
    }
}
