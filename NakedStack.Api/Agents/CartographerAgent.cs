using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Cartografo: crea mappe concettuali e aggiunge concetti a quelle esistenti.</summary>
public sealed class CartographerAgent : IAgent
{
    private readonly JevClient _jev;
    private readonly LlmClient _client;
    private readonly CreateGraphSkill _createGraph;
    private readonly UpdateGraphSkill _updateGraph;
    private readonly ILogger<CartographerAgent> _logger;

    public CartographerAgent(
        JevClient jev,
        LlmClient client,
        CreateGraphSkill createGraph,
        UpdateGraphSkill updateGraph,
        ILogger<CartographerAgent> logger)
    {
        _jev = jev;
        _client = client;
        _createGraph = createGraph;
        _updateGraph = updateGraph;
        _logger = logger;
    }

    public AgentInfo Info => new()
    {
        Id = "cartographer",
        Name = "Cartografo",
        Role = "Mappe concettuali",
        Description = "l'utente chiede di creare una mappa concettuale o di aggiungere concetti a una mappa esistente",
        Skills = new List<SkillInfo> { _createGraph.Info, _updateGraph.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var topic = await ExtractTopicAsync(context, ct);
        var existing = context.Page is not null
            ? await ConceptMapsRepository.GetLatestAsync(context.Page.Id, context.Language, ct)
            : null;

        var skillId = "create_graph";
        var choiceSw = Stopwatch.StartNew();
        try
        {
            var (choice, _) = await _jev.ChoiceAsync(
                BuildState(context, existing),
                "Cosa vuole fare l'utente con la mappa concettuale?",
                new Dictionary<string, string>
                {
                    ["create_graph"] = "l'utente vuole creare una nuova mappa concettuale su un argomento",
                    ["update_graph"] = "l'utente vuole aggiungere o modificare concetti in una mappa concettuale esistente",
                }, ct);
            if (choice == "update_graph" && existing is not null) skillId = "update_graph";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scelta skill del Cartografo fallita, creo una nuova mappa");
        }
        context.Trace.AddJev("graph_action", "Azione grafico", skillId, choiceSw.ElapsedMilliseconds);

        var skillSw = Stopwatch.StartNew();
        SkillResult result;
        if (skillId == "update_graph" && existing is not null)
        {
            result = await _updateGraph.ExecuteAsync(new SkillContext
            {
                ConceptMapId = existing.Id,
                GraphTopicId = existing.TopicId,
                Content = context.Message,
                Language = context.Language,
                Trace = context.Trace,
            }, ct);
        }
        else
        {
            var topicId = context.Page is not null && string.Equals(topic, context.Page.Title, StringComparison.OrdinalIgnoreCase)
                ? context.Page.Id
                : Guid.NewGuid().ToString();
            result = await _createGraph.ExecuteAsync(new SkillContext
            {
                Title = topic,
                GraphTopicId = topicId,
                ParentId = context.Page?.Id,
                Language = context.Language,
                Trace = context.Trace,
            }, ct);
        }

        var skill = skillId == "update_graph" ? _updateGraph.Info : _createGraph.Info;
        context.Trace.AddSkill(skill, null, skillSw.ElapsedMilliseconds);
        return new AgentResult
        {
            Reply = result.Message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(result.Message),
            Skill = result.ToOutcome(skill),
        };
    }

    private async Task<string> ExtractTopicAsync(AgentContext context, CancellationToken ct)
    {
        var prompt = $$"""
            Estrai l'argomento esplicito della richiesta dell'utente in massimo 6 parole.
            Se la richiesta non nomina un argomento esplicito (es. "crea una mappa concettuale" o "crea una mappa di questa pagina"), rispondi esattamente con: NESSUNO
            Richiesta: "{{context.Message}}"
            Rispondi SOLO con l'argomento oppure NESSUNO.
            """;
        var extracted = (await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.2, MaxTokens = 40 }, ct)).Trim();
        if (extracted.Length == 0 || extracted.Equals("NESSUNO", StringComparison.OrdinalIgnoreCase))
        {
            return context.Page?.Title ?? context.Message;
        }
        return extracted;
    }

    private static string BuildState(AgentContext context, ConceptMapsRepository.StoredConceptMap? existing)
    {
        var sb = new StringBuilder();
        if (context.Page is not null) sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
        sb.AppendLine(existing is not null
            ? $"Esiste gia una mappa concettuale per questa pagina: \"{existing.Payload.Topic}\" ({existing.Payload.Nodes.Count} nodi)."
            : "Non esiste una mappa concettuale per questa pagina.");
        sb.AppendLine($"Messaggio dell'utente: {context.Message}");
        return sb.ToString();
    }
}
