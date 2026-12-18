using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Chat;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Contesto di una richiesta all'assistente: messaggio, storico e pagina eventualmente aperta.</summary>
public sealed class AgentContext
{
    public string Message { get; init; } = string.Empty;
    public List<ChatEntry> History { get; set; } = new();
    public string Language { get; init; } = "it";

    /// <summary>Livello di dettaglio; viene deciso da JEV a partire dalla richiesta.</summary>
    public string DetailLevel { get; set; } = "base";

    /// <summary>Pagina o cartella aperta nella vista corrente; null fuori da una pagina esistente.</summary>
    public Page? Page { get; set; }
    public List<Block> Blocks { get; set; } = new();

    /// <summary>Contesto aggiuntivo fornito dal chiamante (es. /api/chat).</summary>
    public string? ExtraContext { get; init; }

    /// <summary>True quando il messaggio risponde a una domanda di chiarimento dell'assistente.</summary>
    public bool AnsweringQuestion { get; init; }

    /// <summary>Intento del messaggio deciso da JEV: greeting, request, question, answer, insult o other.</summary>
    public string Intent { get; set; } = MessageIntents.Other;

    /// <summary>True quando l'argomento fuori tema va solo spiegato, senza creare una nuova pagina.</summary>
    public bool AnswerOnly { get; set; }

    /// <summary>Id della pagina aperta dimenticata perche fuori tema, da escludere dalla ricerca.</summary>
    public string? ForgottenPageId { get; set; }

    /// <summary>Contenuto della memoria vettoriale ripreso dall'utente, se presente.</summary>
    public string? MemoryContext { get; init; }
    public string? MemoryTitle { get; init; }
    public string? MemorySourceType { get; init; }
    public string? MemorySourceId { get; init; }
    public string? MemoryPageId { get; init; }

    /// <summary>Traccia delle attivita svolte per questa richiesta.</summary>
    public WorkTrace Trace { get; init; } = new();

    /// <summary>Callback opzionale per inviare in tempo reale i frammenti della risposta testuale.</summary>
    public Action<string>? OnToken { get; init; }

    /// <summary>Callback opzionale per inviare in tempo reale i blocchi generati dall'AI.</summary>
    public Action<BlockStreamEvent>? OnBlockStream { get; init; }

    /// <summary>True quando la reply dell'integrazione e la risposta finale da mostrare in streaming.</summary>
    public bool StreamIntegrationReply { get; set; } = true;

    public bool HasPage => Page is not null;

    /// <summary>Dimentica la pagina aperta e lo storico: il messaggio va affrontato come argomento separato.</summary>
    public void ForgetPage()
    {
        Page = null;
        Blocks = new List<Block>();
        History = new List<ChatEntry>();
    }

    /// <summary>Testo di contesto per riprendere un argomento dalla memoria.</summary>
    public string BuildMemoryContext()
    {
        if (string.IsNullOrWhiteSpace(MemoryContext)) return string.Empty;
        return $"Contesto ripreso dalla memoria (argomento da continuare): \"{MemoryTitle}\"\n{MemoryContext}";
    }
}
