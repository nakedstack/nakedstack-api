using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>
/// Bibliotecario che smista le richieste: classifica l'intento del messaggio con JEV e sceglie l'agente adatto.
/// Copre saluti, richieste, domande, risposte, insulti e messaggi non classificabili.
/// </summary>
public sealed class AgentRouter
{
    private readonly JevClient _jev;
    private readonly AgentRegistry _registry;
    private readonly MessageIntentDecider _intentDecider;
    private readonly TopicScopeDecider _topicScope;
    private readonly ILogger<AgentRouter> _logger;

    public AgentRouter(
        JevClient jev,
        AgentRegistry registry,
        MessageIntentDecider intentDecider,
        TopicScopeDecider topicScope,
        ILogger<AgentRouter> logger)
    {
        _jev = jev;
        _registry = registry;
        _intentDecider = intentDecider;
        _topicScope = topicScope;
        _logger = logger;
    }

    public async Task<IAgent> RouteAsync(AgentContext context, CancellationToken ct = default)
    {
        // 1. JEV classifica il tipo di messaggio: saluto, richiesta, domanda, risposta, insulto o altro.
        var intent = await _intentDecider.DecideAsync(context, ct);
        // Quando l'utente riprende un contenuto dalla memoria, e sempre una richiesta di continuazione.
        if (!string.IsNullOrWhiteSpace(context.MemoryContext) && intent is MessageIntents.Greeting or MessageIntents.Other)
        {
            intent = MessageIntents.Request;
        }
        // Quando l'utente sta rispondendo a una domanda dell'assistente, il messaggio e una risposta
        // anche se la classificazione non lo riconosce (es. selezione multipla di opzioni).
        if (context.AnsweringQuestion && intent == MessageIntents.Other)
        {
            intent = MessageIntents.Answer;
        }
        context.Intent = intent;
        var routeSw = Stopwatch.StartNew();

        // 2. Insulti: il Moderatore risponde con calma e riporta sulla biblioteca.
        if (intent == MessageIntents.Insult)
        {
            var guardian = _registry.Find("guardian");
            if (guardian is not null) return ReturnAgent(context, guardian, routeSw);
        }

        // 3. Risposte: se e una risposta a una domanda dell'AI continua il flusso;
        //    altrimenti e un'informazione da archiviare senza rispondere.
        if (intent == MessageIntents.Answer && !context.AnsweringQuestion)
        {
            var memory = _registry.Find("memory");
            if (memory is not null) return ReturnAgent(context, memory, routeSw);
        }

        // 4. Saluti e messaggi non classificabili: il Bibliotecario orienta con opzioni.
        if (intent is MessageIntents.Greeting or MessageIntents.Other)
        {
            var librarian = _registry.Find("librarian");
            if (librarian is not null) return ReturnAgent(context, librarian, routeSw);
        }

        // 5. Pertinenza alla pagina aperta: se il messaggio parla di un altro argomento,
        //    JEV decide se creare una pagina dedicata e il contesto della pagina viene dimenticato.
        if (context.HasPage && !context.AnsweringQuestion && string.IsNullOrWhiteSpace(context.MemoryContext))
        {
            var scope = await _topicScope.DecideAsync(context, ct);
            if (scope.IsOffTopic)
            {
                context.ForgottenPageId = context.Page?.Id;
                context.ForgetPage();
                context.AnswerOnly = !scope.CreateNewPage;
                if (context.AnswerOnly)
                {
                    var researcher = _registry.Find("researcher");
                    if (researcher is not null) return ReturnAgent(context, researcher, routeSw);
                }
            }
        }

        var state = BuildState(context);

        // 6. Senza pagina aperta, se l'utente non indica un argomento concreto, il Bibliotecario chiede di cosa parlare.
        if (!context.HasPage)
        {
            try
            {
                var topicSw = Stopwatch.StartNew();
                var hasTopic = await _jev.PredicateAsync(
                    state,
                    "l'utente ha indicato un argomento o una domanda concreta",
                    "il messaggio contiene un argomento, una domanda o una richiesta specifica su cui lavorare",
                    "il messaggio e un saluto, un ringraziamento, una richiesta generica di aiuto o non indica alcun argomento",
                    ct);
                context.Trace.AddJev("topic_check", "Argomento nel messaggio", hasTopic < 0.5 ? "assente" : "presente", topicSw.ElapsedMilliseconds);
                if (hasTopic < 0.5)
                {
                    var librarian = _registry.Find("librarian");
                    if (librarian is not null) return ReturnAgent(context, librarian, routeSw);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Predicato JEV fallito, continuo con la scelta dell'agente");
            }
        }

        // 7. Chiarimenti: se la richiesta e ambigua o incompleta, il Clarificatore fa una domanda con opzioni.
        try
        {
            var clarificationSw = Stopwatch.StartNew();
            var needsClarification = await _jev.PredicateAsync(
                state,
                "la richiesta dell'utente e ambigua, incompleta o non abbastanza specifica per essere gestita direttamente",
                "mancano informazioni essenziali (argomento, azione o destinazione) oppure la richiesta puo essere interpretata in modi diversi",
                "la richiesta e chiara e sufficientemente specifica per essere gestita direttamente",
                ct);
            context.Trace.AddJev("clarification", "Verifica chiarimenti", needsClarification >= 0.6 ? "serve chiarimento" : "non serve", clarificationSw.ElapsedMilliseconds);
            if (needsClarification >= 0.6)
            {
                var clarifier = _registry.Find("clarifier");
                if (clarifier is not null) return ReturnAgent(context, clarifier, routeSw);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Predicato di chiarimento JEV fallito, continuo con la scelta dell'agente");
        }

        // 8. Ripresa: se l'utente sta riprendendo un contenuto dalla memoria, JEV decide se usare l'agente di ripresa.
        if (!string.IsNullOrWhiteSpace(context.MemoryContext))
        {
            try
            {
                var resumeSw = Stopwatch.StartNew();
                var isResume = await _jev.PredicateAsync(
                    state,
                    "l'utente sta riprendendo o continuando un argomento dalla memoria",
                    "il messaggio riprende o continua un argomento dalla memoria (domanda, approfondimento, esempio, riassunto o creazione pagina)",
                    "il messaggio non riguarda il contenuto ripreso dalla memoria",
                    ct);
                context.Trace.AddJev("resume_check", "Verifica ripresa", isResume >= 0.5 ? "ripresa" : "non ripresa", resumeSw.ElapsedMilliseconds);
                if (isResume >= 0.5)
                {
                    var resume = _registry.Find("resume");
                    if (resume is not null) return ReturnAgent(context, resume, routeSw);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Predicato di ripresa JEV fallito, continuo con la scelta dell'agente");
            }
        }

        // 9. Scelta dell'agente specializzato con JEV.
        var candidates = _registry.All
            .Where(a => a.Info.Id is not ("clarifier" or "guardian" or "memory" or "librarian"))
            .Where(a => !a.RequiresPage || context.HasPage)
            .ToList();
        if (candidates.Count == 0)
        {
            return ReturnAgent(context, _registry.Find("librarian") ?? throw new InvalidOperationException("Nessun agente disponibile"), routeSw);
        }

        var criteria = candidates.ToDictionary(a => a.Info.Id, a => a.Info.Description);
        try
        {
            var routingSw = Stopwatch.StartNew();
            var (choice, _) = await _jev.ChoiceAsync(state, "Quale agente della biblioteca deve gestire la richiesta?", criteria, ct);
            var agent = _registry.Find(choice);
            if (agent is not null && (!agent.RequiresPage || context.HasPage))
            {
                context.Trace.AddJev("routing", "Scelta agente", agent.Info.Name, routingSw.ElapsedMilliseconds);
                return agent;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scelta agente JEV fallita, uso la regola di riserva");
        }

        return ReturnAgent(context, Fallback(context, candidates), routeSw);
    }

    private static IAgent ReturnAgent(AgentContext context, IAgent agent, Stopwatch sw)
    {
        context.Trace.AddJev("routing", "Scelta agente", agent.Info.Name, sw.ElapsedMilliseconds);
        return agent;
    }

    private static IAgent Fallback(AgentContext context, List<IAgent> candidates)
    {
        if (!string.IsNullOrWhiteSpace(context.MemoryContext))
        {
            var resume = candidates.FirstOrDefault(a => a.Info.Id == "resume");
            if (resume is not null) return resume;
        }

        if (!context.HasPage)
        {
            var lower = context.Message.Trim().ToLowerInvariant();
            if (lower.StartsWith("crea") || lower.StartsWith("scrivi") || lower.StartsWith("aggiungi"))
            {
                var writer = candidates.FirstOrDefault(a => a.Info.Id == "writer");
                if (writer is not null) return writer;
            }

            return candidates.FirstOrDefault(a => a.Info.Id == "researcher") ?? candidates[0];
        }

        var isQuestion = context.Message.TrimEnd().EndsWith('?');
        var preferredId = isQuestion ? "tutor" : "writer";
        return candidates.FirstOrDefault(a => a.Info.Id == preferredId) ?? candidates[0];
    }

    private static string BuildState(AgentContext context)
    {
        var sb = new StringBuilder();
        if (context.Page is not null)
        {
            sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\" (tipo: {context.Page.Kind})");
            var content = BlockPrompts.SerializeBlocksForAi(context.Blocks);
            if (content.Length > 1500) content = content[..1500] + "...";
            sb.AppendLine("Contenuto della pagina:");
            sb.AppendLine(content);
        }
        else
        {
            sb.AppendLine("Nessuna pagina aperta: l'utente si trova fuori da una pagina esistente.");
        }
        if (!string.IsNullOrWhiteSpace(context.MemoryContext))
        {
            sb.AppendLine($"Contesto ripreso dalla memoria: \"{context.MemoryTitle}\"");
            var memory = context.MemoryContext;
            if (memory.Length > 1500) memory = memory[..1500] + "...";
            sb.AppendLine(memory);
        }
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
