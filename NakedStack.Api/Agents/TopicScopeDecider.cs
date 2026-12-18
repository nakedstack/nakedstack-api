using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;

namespace NakedStack.Api.Agents;

/// <summary>Esito della verifica di pertinenza del messaggio rispetto alla pagina aperta.</summary>
public sealed record TopicScopeDecision(bool IsOffTopic, bool CreateNewPage);

/// <summary>
/// Decide con JEV se il messaggio dell'utente riguarda un argomento diverso dalla pagina aperta
/// e, in tal caso, se conviene creare una pagina dedicata separata invece di mischiare i temi.
/// </summary>
public sealed class TopicScopeDecider
{
    private const double OffTopicThreshold = 0.7;

    private readonly JevClient _jev;
    private readonly ILogger<TopicScopeDecider> _logger;

    public TopicScopeDecider(JevClient jev, ILogger<TopicScopeDecider> logger)
    {
        _jev = jev;
        _logger = logger;
    }

    public async Task<TopicScopeDecision> DecideAsync(AgentContext context, CancellationToken ct = default)
    {
        if (context.Page is null) return new TopicScopeDecision(false, false);

        var sw = Stopwatch.StartNew();
        try
        {
            var state = BuildState(context);
            var offTopic = await _jev.PredicateAsync(
                state,
                "il messaggio dell'utente riguarda un argomento diverso da quello della pagina aperta",
                "il messaggio tratta un argomento distinto, non collegato al tema della pagina aperta",
                "il messaggio riguarda la pagina aperta, il suo argomento o un suo approfondimento",
                ct);
            var isOffTopic = offTopic >= OffTopicThreshold;
            context.Trace.AddJev("topic_scope", "Pertinenza alla pagina", isOffTopic ? "fuori tema" : "in tema", sw.ElapsedMilliseconds);
            if (!isOffTopic) return new TopicScopeDecision(false, false);

            var choiceSw = Stopwatch.StartNew();
            var (choice, _) = await _jev.ChoiceAsync(
                state,
                "L'argomento del messaggio e diverso dalla pagina aperta: cosa deve fare l'assistente?",
                new Dictionary<string, string>
                {
                    ["new_page"] = "l'argomento e nuovo o distinto e va trattato in modo separato dalla pagina aperta, creando una pagina dedicata o il contenuto adatto",
                    ["answer_only"] = "l'utente fa solo una domanda rapida su un altro argomento, senza voler creare o modificare contenuti",
                }, ct);
            var createNewPage = choice == "new_page";
            context.Trace.AddJev("topic_action", "Azione fuori tema", createNewPage ? "nuova pagina" : "solo risposta", choiceSw.ElapsedMilliseconds);
            return new TopicScopeDecision(true, createNewPage);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Verifica JEV di pertinenza alla pagina fallita");
            return new TopicScopeDecision(false, false);
        }
    }

    private static string BuildState(AgentContext context)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Pagina aperta: \"{context.Page!.Title}\" (tipo: {context.Page.Kind})");
        var content = BlockPrompts.SerializeBlocksForAi(context.Blocks);
        if (content.Length > 1500) content = content[..1500] + "...";
        sb.AppendLine("Contenuto della pagina aperta:");
        sb.AppendLine(content);
        if (context.History.Count > 0)
        {
            sb.AppendLine("Storico recente:");
            foreach (var entry in context.History.TakeLast(4))
            {
                sb.AppendLine($"- {entry.Role}: {entry.Content}");
            }
        }
        sb.AppendLine();
        sb.AppendLine($"Messaggio dell'utente: {context.Message}");
        return sb.ToString();
    }
}
