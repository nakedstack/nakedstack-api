using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Contracts.Legacy;

namespace NakedStack.Api.Agents;

/// <summary>
/// Decide con JEV il livello di dettaglio della richiesta dell'utente:
/// base (introduttivo), intermedio (tecnico con esempi) o avanzato (implementativo).
/// </summary>
public sealed class DetailLevelDecider
{
    private readonly JevClient _jev;
    private readonly ILogger<DetailLevelDecider> _logger;

    public DetailLevelDecider(JevClient jev, ILogger<DetailLevelDecider> logger)
    {
        _jev = jev;
        _logger = logger;
    }

    /// <summary>Imposta il livello di dettaglio deciso da JEV sul contesto; in caso di errore mantiene quello corrente.</summary>
    public async Task ApplyAsync(AgentContext context, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var state = BuildState(context);
            var (choice, _) = await _jev.ChoiceAsync(
                state,
                "Quale livello di dettaglio sta chiedendo l'utente per questa richiesta?",
                new Dictionary<string, string>
                {
                    [DetailLevels.Base] = "l'utente chiede una spiegazione semplice, introduttiva o di primo orientamento",
                    [DetailLevels.Intermediate] = "l'utente chiede dettagli tecnici, esempi pratici o un approfondimento di livello medio",
                    [DetailLevels.Advanced] = "l'utente chiede dettagli implementativi, edge case, architettura o un approfondimento da esperto",
                }, ct);
            if (DetailLevels.All.Contains(choice))
            {
                context.DetailLevel = choice;
            }
            context.Trace.AddJev("detail_level", "Livello di dettaglio", context.DetailLevel, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Decisione JEV del livello di dettaglio fallita, mantengo {DetailLevel}", context.DetailLevel);
            context.Trace.AddJev("detail_level", "Livello di dettaglio", context.DetailLevel, sw.ElapsedMilliseconds);
        }
    }

    private static string BuildState(AgentContext context)
    {
        var sb = new StringBuilder();
        if (context.Page is not null)
        {
            sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
            var content = BlockPrompts.SerializeBlocksForAi(context.Blocks);
            if (content.Length > 800) content = content[..800] + "...";
            sb.AppendLine($"Contenuto: {content}");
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
