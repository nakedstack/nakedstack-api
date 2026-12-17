using NakedStack.Api.Rendering;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Bibliotecario: accoglie l'utente e, se manca un contesto, chiede di cosa vuole parlare con opzioni.</summary>
public sealed class LibrarianAgent : IAgent
{
    public AgentInfo Info => new()
    {
        Id = "librarian",
        Name = "Bibliotecario",
        Role = "Accoglienza e orientamento",
        Description = "l'utente saluta, chiede aiuto o non ha ancora indicato un argomento preciso: chiedi di cosa vuole parlare e orientalo nella biblioteca",
        Skills = new List<SkillInfo>(),
    };

    public bool RequiresPage => false;

    public Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var question = context.Page is not null
            ? PageQuestion(context.Language, context.Page.Title)
            : TopicQuestion(context.Language);
        return Task.FromResult(new AgentResult
        {
            Reply = question.Prompt,
            ReplyBlocks = MarkdownRenderer.RenderDocument(question.Prompt),
            NeedsTopic = context.Page is null,
            Question = question,
        });
    }

    private static AgentQuestion TopicQuestion(string language) => new()
    {
        Prompt = language switch
        {
            "en" => "What would you like to talk about?",
            "es" => "¿De qué quieres hablar?",
            "fr" => "De quoi voulez-vous parler ?",
            _ => "Di cosa vuoi parlare?",
        },
        Options = language switch
        {
            "en" => Options("Search a topic", "Create a new page", "Create a concept map", "Create a folder"),
            "es" => Options("Buscar un tema", "Crear una página nueva", "Crear un mapa conceptual", "Crear una carpeta"),
            "fr" => Options("Chercher un sujet", "Créer une nouvelle page", "Créer une carte conceptuelle", "Créer un dossier"),
            _ => Options("Cerca un argomento", "Crea una nuova pagina", "Crea una mappa concettuale", "Crea una cartella"),
        },
        AllowFreeText = true,
    };

    private static AgentQuestion PageQuestion(string language, string title) => new()
    {
        Prompt = language switch
        {
            "en" => $"You are reading \"{title}\". What do you want to do?",
            "es" => $"Estás leyendo \"{title}\". ¿Qué quieres hacer?",
            "fr" => $"Vous lisez \"{title}\". Que voulez-vous faire ?",
            _ => $"Stai leggendo \"{title}\". Cosa vuoi fare?",
        },
        Options = language switch
        {
            "en" => Options("Explain this page", "Add content", "Create a new page", "Create a concept map"),
            "es" => Options("Explicar esta página", "Añadir contenido", "Crear una página nueva", "Crear un mapa conceptual"),
            "fr" => Options("Expliquer cette page", "Ajouter du contenu", "Créer une nouvelle page", "Créer une carte conceptuelle"),
            _ => Options("Spiega questa pagina", "Aggiungi contenuto", "Crea una nuova pagina", "Crea una mappa concettuale"),
        },
        AllowFreeText = true,
    };

    private static List<AgentQuestionOption> Options(params string[] labels)
        => labels.Select((label, i) => new AgentQuestionOption
        {
            Id = $"opzione-{i + 1}",
            Label = label,
        }).ToList();
}
