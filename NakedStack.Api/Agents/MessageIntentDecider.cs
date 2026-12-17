using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>
/// Classifica con JEV ogni messaggio dell'utente: saluto, richiesta, domanda, risposta, insulto o altro.
/// La classificazione guida il router nella scelta dell'agente corretto.
/// </summary>
public sealed class MessageIntentDecider
{
    private static readonly string[] InsultWords =
    {
        "idiota", "stupido", "cretino", "imbecille", "scemo", "deficiente", "ritardato",
        "stronzo", "merda", "cazzo", "vaffanculo", "idiot", "stupid", "moron", "asshole", "fuck",
    };

    private readonly JevClient _jev;
    private readonly ILogger<MessageIntentDecider> _logger;

    public MessageIntentDecider(JevClient jev, ILogger<MessageIntentDecider> logger)
    {
        _jev = jev;
        _logger = logger;
    }

    public async Task<string> DecideAsync(AgentContext context, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var state = BuildState(context);
        try
        {
            var (choice, _) = await _jev.ChoiceAsync(
                state,
                "Che tipo di messaggio ha inviato l'utente?",
                new Dictionary<string, string>
                {
                    [MessageIntents.Greeting] = "l'utente saluta, si presenta, ringrazia, si congeda o fa una domanda di cortesia",
                    [MessageIntents.Request] = "l'utente chiede di fare qualcosa: creare, aggiungere, riscrivere, organizzare, cercare, generare una pagina, una cartella, una mappa o un contenuto",
                    [MessageIntents.Question] = "l'utente fa una domanda o chiede una spiegazione, un chiarimento o un'informazione",
                    [MessageIntents.Answer] = "l'utente risponde a una domanda, fornisce un'informazione, conferma, nega o corregge qualcosa",
                    [MessageIntents.Insult] = "l'utente insulta, offende, provoca o usa un linguaggio ostile",
                    [MessageIntents.Other] = "il messaggio non rientra nelle categorie precedenti: rumore, testo casuale, messaggio vuoto o incomprensibile",
                }, ct);
            if (MessageIntents.All.Contains(choice))
            {
                context.Trace.AddJev("intent", "Classificazione intento", choice, sw.ElapsedMilliseconds);
                return choice;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Classificazione JEV del messaggio fallita, uso la regola di riserva");
        }
        var fallback = Fallback(context);
        context.Trace.AddJev("intent", "Classificazione intento", fallback, sw.ElapsedMilliseconds);
        return fallback;
    }

    private static string Fallback(AgentContext context)
    {
        var message = context.Message.Trim();
        if (message.Length == 0) return MessageIntents.Other;

        var lower = message.ToLowerInvariant();
        if (lower is "ciao" or "salve" or "buongiorno" or "buonasera" or "hello" or "hi"
            or "grazie" or "thanks" or "arrivederci" or "bye" or "a presto")
            return MessageIntents.Greeting;

        if (InsultWords.Any(word => lower.Contains(word))) return MessageIntents.Insult;

        if (message.EndsWith('?')) return MessageIntents.Question;

        if (context.History.Count > 0)
        {
            var last = context.History[^1];
            if (last.Role == "assistant" && last.Content.TrimEnd().EndsWith('?'))
                return MessageIntents.Answer;
        }

        if (lower.StartsWith("crea") || lower.StartsWith("aggiungi") || lower.StartsWith("riscrivi")
            || lower.StartsWith("cerca") || lower.StartsWith("genera") || lower.StartsWith("organizza")
            || lower.StartsWith("scrivi") || lower.StartsWith("sposta"))
            return MessageIntents.Request;

        return MessageIntents.Other;
    }

    private static string BuildState(AgentContext context)
    {
        var sb = new StringBuilder();
        if (context.Page is not null)
        {
            sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
        }
        if (!string.IsNullOrWhiteSpace(context.MemoryContext))
        {
            sb.AppendLine($"Contesto ripreso dalla memoria: \"{context.MemoryTitle}\"");
        }
        if (context.History.Count > 0)
        {
            sb.AppendLine("Storico recente:");
            foreach (var entry in context.History.TakeLast(4))
            {
                sb.AppendLine($"- {entry.Role}: {entry.Content}");
            }
        }
        sb.AppendLine($"Messaggio dell'utente: {context.Message}");
        return sb.ToString();
    }
}
