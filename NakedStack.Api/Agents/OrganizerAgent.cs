using System.Diagnostics;
using System.Text;
using NakedStack.Api.Ai;
using NakedStack.Api.Data;
using NakedStack.Api.Rendering;
using NakedStack.Api.Skills;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Archivista: crea cartelle e organizza pagine e grafici nell'albero.</summary>
public sealed class OrganizerAgent : IAgent
{
    private readonly LlmClient _client;
    private readonly PagePlacementDecider _placement;
    private readonly CreateFolderSkill _createFolder;

    public OrganizerAgent(LlmClient client, PagePlacementDecider placement, CreateFolderSkill createFolder)
    {
        _client = client;
        _placement = placement;
        _createFolder = createFolder;
    }

    public AgentInfo Info => new()
    {
        Id = "organizer",
        Name = "Archivista",
        Role = "Cartelle e organizzazione",
        Description = "l'utente vuole creare una cartella o una sezione per organizzare pagine e grafici nell'albero",
        Skills = new List<SkillInfo> { _createFolder.Info },
    };

    public bool RequiresPage => false;

    public async Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var title = await GenerateFolderTitleAsync(context, ct);
        var pages = await PagesRepository.GetPagesAsync(ct);
        var state = BuildState(context, pages);
        var placementSw = Stopwatch.StartNew();
        var (parentId, parentTitle) = await _placement.ChooseParentAsync(
            state, pages, "Dove va collocata la nuova cartella nell'organizzazione per argomenti?", ct);
        context.Trace.AddJev("placement", "Collocazione", parentTitle ?? "radice", placementSw.ElapsedMilliseconds);

        var createSw = Stopwatch.StartNew();
        var result = await _createFolder.ExecuteAsync(new SkillContext
        {
            Title = title,
            ParentId = parentId,
            Language = context.Language,
            Trace = context.Trace,
        }, ct);
        context.Trace.AddSkill(_createFolder.Info, null, createSw.ElapsedMilliseconds);

        return new AgentResult
        {
            Reply = result.Message,
            ReplyBlocks = MarkdownRenderer.RenderDocument(result.Message),
            Skill = result.ToOutcome(_createFolder.Info),
        };
    }

    private async Task<string> GenerateFolderTitleAsync(AgentContext context, CancellationToken ct)
    {
        var prompt = $$"""
            Genera un titolo breve (massimo 4 parole) per una cartella che raccoglie pagine sull'argomento richiesto.
            Richiesta: "{{context.Message}}"
            Rispondi SOLO con il titolo, senza virgolette ne markup.
            """;
        var title = (await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.3, MaxTokens = 30 }, ct)).Trim();
        return title.Length > 0 ? title : "Nuova cartella";
    }

    private static string BuildState(AgentContext context, List<Page> pages)
    {
        var sb = new StringBuilder();
        if (context.Page is not null) sb.AppendLine($"Pagina aperta: \"{context.Page.Title}\"");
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
        sb.AppendLine($"Messaggio dell'utente: {context.Message}");
        return sb.ToString();
    }
}
