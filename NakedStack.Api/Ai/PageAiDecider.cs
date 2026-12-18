using System.Text;
using NakedStack.Api.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Ai;

/// <summary>
/// Decide con JEV l'operazione AI da eseguire su una pagina:
/// - chat: rispondere senza modificare nulla;
/// - append: aggiungere o aggiornare contenuto nella pagina corrente;
/// - rewrite: riscrivere la pagina corrente;
/// - generate: creare una nuova pagina (con titolo e pagina genitore) per un argomento nuovo.
/// L'azione append/generate viene raffinata da ParentPageIntegrationDecider in base al contesto della pagina.
/// </summary>
public sealed class PageAiDecider
{
    private readonly JevClient _jev;
    private readonly PagePlacementDecider _placement;
    private readonly ParentPageIntegrationDecider _integration;
    private readonly ILogger<PageAiDecider> _logger;

    public PageAiDecider(
        JevClient jev,
        PagePlacementDecider placement,
        ParentPageIntegrationDecider integration,
        ILogger<PageAiDecider> logger)
    {
        _jev = jev;
        _placement = placement;
        _integration = integration;
        _logger = logger;
    }

    public async Task<AiDecision> DecideAsync(AgentContext context, List<Page> pages, CancellationToken ct = default)
    {
        var page = context.Page ?? throw new InvalidOperationException("PageAiDecider richiede una pagina aperta");
        var blocks = context.Blocks;
        var message = context.Message;
        var state = BuildState(page, blocks, pages, message);

        try
        {
            // 1. Azione: chat, append, rewrite o generate (nuova pagina).
            var (action, _) = await _jev.ChoiceAsync(state, "Cosa vuole fare l'utente con la richiesta?", new Dictionary<string, string>
            {
                ["chat"] = "l'utente fa una domanda su un concetto gia presente nella pagina corrente",
                ["append"] = "l'utente vuole aggiungere informazioni alla pagina corrente, che parla dello stesso argomento",
                ["rewrite"] = "l'utente vuole riscrivere o riorganizzare la pagina corrente",
                ["generate"] = "l'utente chiede di spiegare o scrivere un argomento nuovo, diverso da quello della pagina corrente: serve una nuova pagina",
            }, ct);

            if (action is not ("chat" or "append" or "rewrite" or "generate"))
            {
                action = AiActions.Chat;
            }

            var decision = new AiDecision { Action = action };

            // 2. Per append e generate, valuta il contesto della pagina genitore.
            if (action is AiActions.Append or AiActions.Generate)
            {
                var integration = await _integration.DecideAsync(page, blocks, message, context, ct);
                decision.IntegrationAction = integration.Action;
                switch (integration.Action)
                {
                    case IntegrationActions.ExpandExisting:
                    case IntegrationActions.AppendParent:
                        decision.Action = AiActions.Append;
                        break;
                    case IntegrationActions.ChildPage:
                        decision.Action = AiActions.Generate;
                        decision.ParentPageId = page.Id;
                        decision.ParentPageTitle = page.Title;
                        break;
                    case IntegrationActions.SeparatePage:
                        decision.Action = AiActions.Generate;
                        var otherPages = pages.Where(p => p.Id != page.Id).ToList();
                        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
                            state, otherPages, "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", ct);
                        decision.ParentPageId = parentId;
                        decision.ParentPageTitle = parentTitle;
                        break;
                    default:
                        decision.Action = AiActions.Chat;
                        break;
                }
            }

            return decision;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Decisione JEV fallita, uso la regola di riserva");
            return Fallback(message);
        }
    }

    /// <summary>Regola di riserva se JEV non e raggiungibile: domanda -> chat, altrimenti append.</summary>
    private static AiDecision Fallback(string message)
    {
        var trimmed = message.Trim();
        var isQuestion = trimmed.EndsWith('?') || trimmed.StartsWith("cos", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("come", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("perche", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("perché", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("che cosa", StringComparison.OrdinalIgnoreCase);
        return new AiDecision { Action = isQuestion ? AiActions.Chat : AiActions.Append, Reason = "Regola di riserva" };
    }

    /// <summary>Stato testuale per JEV: pagina corrente, contenuto, albero delle pagine e richiesta.</summary>
    public static string BuildState(Page page, List<Block> blocks, List<Page> pages, string message)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Pagina corrente: \"{page.Title}\" (tipo: {page.Kind})");
        sb.AppendLine("Contenuto della pagina corrente:");
        sb.AppendLine(BlockPrompts.SerializeBlocksForAi(blocks));
        sb.AppendLine();
        sb.AppendLine("Pagine esistenti nell'organizzazione (titolo e genitore):");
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
                sb.AppendLine($"- \"{p.Title}\" (genitore: {parent})");
            }
        }
        sb.AppendLine();
        sb.AppendLine($"Richiesta dell'utente: {message}");
        return sb.ToString();
    }
}
