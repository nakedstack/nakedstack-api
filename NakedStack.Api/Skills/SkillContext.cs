using NakedStack.Api.Agents;
using NakedStack.Contracts.Ai;

namespace NakedStack.Api.Skills;

/// <summary>Parametri di una skill: dipende dalla skill, i campi non usati restano vuoti.</summary>
public sealed class SkillContext
{
    public string Query { get; init; } = string.Empty;
    public int TopK { get; init; } = 5;
    public string Language { get; init; } = "it";
    public string DetailLevel { get; init; } = "base";

    /// <summary>Pagina esistente su cui operare.</summary>
    public string? PageId { get; init; }

    /// <summary>Pagina gia creata in anticipo da completare (titolo, blocchi, indicizzazione).</summary>
    public string? ExistingPageId { get; init; }

    /// <summary>Tipo di elemento da spostare: page, folder o graph.</summary>
    public string? ItemKind { get; init; }

    /// <summary>Id dell'elemento da spostare (pagina, cartella o grafico).</summary>
    public string? ItemId { get; init; }

    /// <summary>Pagina o cartella genitore per una nuova pagina, cartella o grafico.</summary>
    public string? ParentId { get; init; }

    public string Title { get; init; } = string.Empty;
    public List<BlockDraft> Blocks { get; init; } = new();
    public List<AiBlockOp> BlockOps { get; init; } = new();

    /// <summary>Identificatore del grafico (topic_id) su cui operare o da creare.</summary>
    public string? GraphTopicId { get; init; }
    public long? ConceptMapId { get; init; }

    /// <summary>Richiesta testuale dell'utente per le skill che generano contenuto.</summary>
    public string? Content { get; init; }

    /// <summary>Traccia delle attivita per il feedback visivo.</summary>
    public WorkTrace? Trace { get; init; }
}
