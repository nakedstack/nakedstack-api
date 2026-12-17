using NakedStack.Api.Data;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Ai;

/// <summary>
/// Decide con JEV (/decisions) l'operazione AI da eseguire su una pagina:
/// - chat: rispondere senza modificare nulla;
/// - append: aggiungere contenuto alla pagina corrente;
/// - rewrite: riscrivere la pagina corrente;
/// - generate: creare una nuova pagina (con titolo e pagina genitore) per un argomento nuovo.
/// </summary>
public sealed class PageAiDecider
{
    private readonly JevClient _jev;
    private readonly ILogger<PageAiDecider> _logger;

    public PageAiDecider(JevClient jev, ILogger<PageAiDecider> logger)
    {
        _jev = jev;
        _logger = logger;
    }

    public async Task<AiDecision> DecideAsync(Page page, List<Block> blocks, string message, CancellationToken ct = default)
    {
        var pages = await PagesRepository.GetPagesAsync(ct);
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

            // 2. Se serve una nuova pagina, JEV sceglie dove collocarla nell'albero.
            if (action == AiActions.Generate && pages.Count > 0)
            {
                var criteria = new Dictionary<string, string> { ["root"] = "la nuova pagina e un argomento principale, senza una pagina genitore pertinente" };
                var byKey = new Dictionary<string, Page>();
                for (var i = 0; i < pages.Count; i++)
                {
                    var key = $"p{i}";
                    byKey[key] = pages[i];
                    criteria[key] = $"la nuova pagina e un approfondimento o sottotema della pagina \"{pages[i].Title}\"";
                }

                var (parentKey, _) = await _jev.ChoiceAsync(state, "Dove va collocata la nuova pagina nell'organizzazione per argomenti?", criteria, ct);
                // Se JEV non sceglie un genitore valido, la nuova pagina va in radice.
                if (byKey.TryGetValue(parentKey, out var parent))
                {
                    decision.ParentPageId = parent.Id;
                    decision.ParentPageTitle = parent.Title;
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

    private static string BuildState(Page page, List<Block> blocks, List<Page> pages, string message)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Pagina corrente: \"{page.Title}\"");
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
