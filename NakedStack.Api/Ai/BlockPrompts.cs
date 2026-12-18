using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NakedStack.Contracts;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Ai;

/// <summary>Prompt e parser per le azioni AI sui blocchi di pagina (porting di src/lib/ai/block-prompts.ts).</summary>
public static class BlockPrompts
{
    private const string BlockTypesAvailable =
        "paragraph, heading_1, heading_2, heading_3, bulleted_list_item, numbered_list_item, quote, code, divider, callout, toggle, image, table";

    private const string JsonSchemaDescription = """
        Rispondi SEMPRE con un oggetto JSON valido (nessun testo fuori dal JSON), con questa struttura:
        {
          "reply": "<stringa: messaggio all'utente in linguaggio naturale>",
          "blockOps": [
            {
              "type": "append" | "insert_after" | "update_block" | "replace_all",
              "afterId": "<solo per insert_after: alias del blocco esistente dopo cui inserire, es. b3>",
              "blockId": "<solo per update_block: alias del blocco esistente da modificare, es. b2>",
              "blocks": [
                {
                  "type": "<blockType>",
                  "content": {
                    "rich_text": [{ "text": "<testo>", "annotations": {} }],
                    /* opzionale per code: */ "language": "<linguaggio>",
                    /* opzionale per callout: */ "icon": "<icona>",
                    /* opzionale per image: */ "url": "<url>",
                    /* per table: */ "table": [["Intestazione 1", "Intestazione 2"], ["Cella 1", "Cella 2"]]
                  }
                }
              ]
            }
          ]
        }

        Tipi di blocco disponibili: paragraph, heading_1, heading_2, heading_3, bulleted_list_item, numbered_list_item, quote, code, divider, callout, toggle, image, table.

        Ogni blocco esistente nel CONTENUTO ATTUALE ha un alias tra parentesi quadre, es. [b2]: usalo in afterId e blockId.

        Regole per blockOps:
        - "update_block": modifica un blocco esistente. In blockId metti l'alias del blocco; in blocks metti UN solo blocco con lo stesso tipo e il TESTO COMPLETO aggiornato (non solo la parte nuova). Usalo quando l'aggiunta va inserita dentro un blocco esistente: una frase o un periodo in piu dentro un paragrafo, una voce in piu in un elenco, una precisazione in un callout.
        - "insert_after": inserisce nuovi blocchi subito dopo il blocco indicato in afterId. Usalo quando l'aggiunta e un nuovo paragrafo, una nuova sezione o un nuovo elemento che sta bene in un punto preciso della pagina, non in fondo.
        - "append": aggiunge i blocchi in fondo alla pagina. Usalo solo se il contenuto appartiene alla fine della pagina.
        - "replace_all": sostituisce tutto il contenuto della pagina (solo per riscrittura).
        - Per action "chat": blockOps deve essere un array vuoto [].
        - rich_text è un array di span: [{ "text": "...", "annotations": {} }]
        - Per enfasi usa: { "text": "...", "annotations": { "bold": true } }
        - Per codice inline: { "text": "...", "annotations": { "code": true } }
        - divider non ha rich_text: "content": {}
        - image richiede "url" e opzionalmente "caption"
        - table usa "content": { "table": [["Intestazione 1", "Intestazione 2"], ["Cella 1", "Cella 2"]] }: la prima riga e l'intestazione
        - Per callout: "icon" e un nome testuale tra lightbulb, info, warning, note, tip, check, star, question, flag, bookmark, pin, sparkle, quote, code, list, bug, fire, heart, thumbs_up, thumbs_down, lightning (mai emoji o caratteri unicode)
        - Non usare emoji in reply. Non usare markdown in reply (è testo semplice).
        """;

    /// <summary>Alias stabile di un blocco per il prompt: b1, b2, ... in ordine di posizione.</summary>
    public static string AliasOf(int index) => $"b{index + 1}";

    /// <summary>Converte i blocchi esistenti in testo leggibile per il prompt, con alias per riferirli nelle operazioni.</summary>
    public static string SerializeBlocksForAi(IEnumerable<Block> blocks)
    {
        var ordered = blocks.OrderBy(b => b.Position).ToList();
        if (ordered.Count == 0) return "(pagina vuota — nessun blocco presente)";

        var sb = new StringBuilder();
        for (var i = 0; i < ordered.Count; i++)
        {
            var block = ordered[i];
            if (block.Type == BlockTypes.Table)
            {
                var rows = block.Content.Table ?? new List<List<string>>();
                var tableText = string.Join("\n", rows.Select(row => "| " + string.Join(" | ", row) + " |"));
                sb.AppendLine($"[{AliasOf(i)}] [table]");
                sb.AppendLine(tableText);
                continue;
            }
            var text = SerializeRichText(block.Content.RichText);
            if (block.Type == BlockTypes.Subpage)
            {
                sb.AppendLine($"[{AliasOf(i)}] [subpage] \"{text}\" (id: {block.Content.PageId ?? string.Empty})");
                continue;
            }
            var prefix = block.Type switch
            {
                BlockTypes.Heading1 => "# ",
                BlockTypes.Heading2 => "## ",
                BlockTypes.Heading3 => "### ",
                BlockTypes.BulletedListItem => "- ",
                BlockTypes.NumberedListItem => "1. ",
                BlockTypes.Quote => "> ",
                BlockTypes.Code => "```\n",
                BlockTypes.Divider => "---",
                BlockTypes.Callout => $"[{block.Content.Icon ?? string.Empty}] ",
                BlockTypes.Toggle => "> ",
                BlockTypes.Image => $"[immagine: {block.Content.Url ?? string.Empty}]",
                BlockTypes.Subpage => $"[sottopagina: {block.Content.PageId ?? string.Empty}]",
                _ => string.Empty,
            };
            var suffix = block.Type == BlockTypes.Code ? "\n```" : string.Empty;
            sb.AppendLine($"[{AliasOf(i)}] [{block.Type}] {prefix}{text}{suffix}".Trim());
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Serializza il testo di un blocco mantenendo le annotazioni inline per il modello.</summary>
    private static string SerializeRichText(IEnumerable<RichTextSpan>? spans)
    {
        if (spans is null) return string.Empty;
        var sb = new StringBuilder();
        foreach (var span in spans)
        {
            var text = span.Text;
            if (string.IsNullOrEmpty(text)) continue;
            if (span.Annotations.Code) text = $"`{text}`";
            if (span.Annotations.Bold) text = $"**{text}**";
            if (span.Annotations.Italic) text = $"*{text}*";
            if (span.Annotations.Underline) text = $"__{text}__";
            if (span.Annotations.Strikethrough) text = $"~~{text}~~";
            sb.Append(text);
        }
        return sb.ToString();
    }

    private static string BaseInstructions(string language, string detailLevel)
    {
        var detail = detailLevel switch
        {
            "intermedio" => "Tecnico e con esempi pratici, per chi ha basi.",
            "avanzato" => "Approfondito e architetturale. Dettagli di implementazione ed edge case.",
            _ => "Semplice e introduttivo. Usa analogie, evita gergo tecnico.",
        };
        return $"""
            Sei Nakedstack, un assistente per la gestione della conoscenza.
            Lingua: {Prompts.LanguageName(language)}. Livello: {detail}
            Non usare emoji nella reply. Non usare markdown nella reply (è testo semplice per il pannello chat).
            """;
    }

    public static string BuildChatOnlyPrompt(string language, string detailLevel, string pageTitle, IEnumerable<Block> blocks)
        => $"""
            {BaseInstructions(language, detailLevel)}

            CONTESTO PAGINA: "{pageTitle}"
            CONTENUTO ATTUALE:
            {SerializeBlocksForAi(blocks)}

            Stai rispondendo a una domanda in modalità chat. NON modificare i blocchi della pagina.
            {JsonSchemaDescription}
            Poiché questa è modalità "chat", blockOps deve essere [].
            """;

    public static string BuildGeneratePrompt(string language, string detailLevel, string pageTitle, IEnumerable<Block> blocks)
        => $"""
            {BaseInstructions(language, detailLevel)}

            CONTESTO PAGINA: "{pageTitle}"
            CONTENUTO ATTUALE:
            {SerializeBlocksForAi(blocks)}

            L'utente vuole generare nuovo contenuto da aggiungere in fondo alla pagina.
            Crea blocchi ben strutturati: usa heading_1/2/3 per i titoli, paragraph per il testo,
            bulleted_list_item per elenchi, code per snippet, callout per note importanti.
            {JsonSchemaDescription}
            Usa type "append" nei blockOps.
            """;

    public static string BuildAppendPrompt(string language, string detailLevel, string pageTitle, IEnumerable<Block> blocks)
        => $"""
            {BaseInstructions(language, detailLevel)}

            CONTESTO PAGINA: "{pageTitle}"
            CONTENUTO ATTUALE:
            {SerializeBlocksForAi(blocks)}

            L'utente vuole aggiungere nuove informazioni alla pagina, basate sulla sua richiesta.
            Analizza il contenuto esistente per evitare duplicati e scegli il punto giusto in cui integrare l'aggiunta.
            L'aggiunta NON deve finire sempre in fondo: scegli l'operazione in base a dove il contenuto sta meglio.
            - Se l'informazione completa o precisa un blocco esistente (un periodo in piu dentro un paragrafo, una voce in piu in un elenco, una precisazione in un callout), usa "update_block" con il testo completo del blocco aggiornato.
            - Se devi modificare una frase o un periodo dentro un paragrafo esistente, riscrivi l'intero paragrafo con "update_block" mantenendo invariato il resto del testo e cambiando solo la frase o il periodo interessato.
            - Le annotazioni inline sono mostrate con **grassetto**, `codice`, *corsivo*, __sottolineato__ e ~~barrato~~: quando riscrivi un blocco, preservale nel rich_text del blocco aggiornato.
            - Se l'informazione e un nuovo paragrafo, una nuova sezione o un nuovo elemento che appartiene a un punto preciso della pagina, usa "insert_after" con l'alias del blocco che deve precederlo.
            - Usa "append" solo se il contenuto appartiene davvero alla fine della pagina.
            Crea blocchi coerenti con lo stile esistente.
            {JsonSchemaDescription}
            """;

    public static string BuildRewritePrompt(string language, string detailLevel, string pageTitle, IEnumerable<Block> blocks)
        => $"""
            {BaseInstructions(language, detailLevel)}

            CONTESTO PAGINA: "{pageTitle}"
            CONTENUTO ATTUALE:
            {SerializeBlocksForAi(blocks)}

            L'utente vuole riscrivere completamente il contenuto della pagina.
            Mantieni le informazioni fondamentali, migliora struttura e chiarezza.
            Usa heading_1 per il titolo principale, poi organizza in sezioni con heading_2/3.
            {JsonSchemaDescription}
            Usa type "replace_all" nei blockOps.
            """;

    /// <summary>Prompt per generare una nuova pagina dedicata a un argomento: titolo + blocchi.</summary>
    public static string BuildNewPagePrompt(string language, string detailLevel, string currentPageTitle, IEnumerable<Block> currentBlocks, string? parentTitle)
    {
        var parentLine = string.IsNullOrWhiteSpace(parentTitle)
            ? "La nuova pagina sara un argomento principale (radice)."
            : $"La nuova pagina sara una sottopagina di \"{parentTitle}\".";
        return $$"""
            {{BaseInstructions(language, detailLevel)}}

            PAGINA CORRENTE: "{{currentPageTitle}}"
            CONTENUTO DELLA PAGINA CORRENTE (solo per capire il contesto, NON copiarlo):
            {{SerializeBlocksForAi(currentBlocks)}}

            L'utente chiede un argomento nuovo: genera una NUOVA PAGINA dedicata.
            {{parentLine}}
            Restituisci un JSON con questa struttura:
            {
              "reply": "<messaggio breve all'utente>",
              "pageTitle": "<titolo breve della nuova pagina, max 6 parole>",
              "blockOps": [
                { "type": "append", "blocks": [ { "type": "<blockType>", "content": { "rich_text": [{ "text": "<testo>", "annotations": {} }] } } ] }
              ]
            }
            Regole:
            - pageTitle: titolo chiaro e conciso dell'argomento, senza virgolette ne markup.
            - Non ripetere il titolo della pagina come heading_1: il titolo e gia mostrato in cima alla pagina. Inizia con un paragrafo introduttivo o direttamente con heading_2 per le sezioni.
            - Crea blocchi ben strutturati: heading_2/3 per le sezioni, paragraph per il testo, bulleted_list_item per elenchi, code per snippet, callout per note importanti.
            - Usa type "append" nei blockOps.
            - Non usare emoji. Non usare markdown nella reply.
            """;
    }

    public static string BuildRewriteSelectionPrompt(string language, string detailLevel, string pageTitle)
        => $$"""
            {{BaseInstructions(language, detailLevel)}}

            CONTESTO PAGINA: "{{pageTitle}}"

            L'utente ti fornisce un testo selezionato e vuole che tu lo rielabori.
            Rispondi con questo JSON:
            {
              "reply": "<messaggio breve all'utente, max 10 parole>",
              "inlineResult": "<testo rielaborato>",
              "blockOps": []
            }

            Regole per inlineResult:
            - Contieni SOLO il testo rielaborato, senza commenti o prefissi
            - Stessa lingua del testo originale
            - Non usare virgolette attorno al risultato
            - Non usare markdown a meno che il testo originale non lo usasse
            - Mantieni la lunghezza simile all'originale (±30%)
            """;

    /// <summary>Mappa azione → costruttore del prompt (Open/Closed).</summary>
    public static readonly IReadOnlyDictionary<string, Func<string, string, string, IEnumerable<Block>, string>> ActionHandlers =
        new Dictionary<string, Func<string, string, string, IEnumerable<Block>, string>>
        {
            [AiActions.Chat] = BuildChatOnlyPrompt,
            [AiActions.Generate] = BuildGeneratePrompt,
            [AiActions.Append] = BuildAppendPrompt,
            [AiActions.Rewrite] = BuildRewritePrompt,
            [AiActions.RewriteSelection] = (lang, detail, title, _) => BuildRewriteSelectionPrompt(lang, detail, title),
        };

    public static string BuildPrompt(string action, string language, string detailLevel, string pageTitle, IEnumerable<Block> blocks)
    {
        var handler = ActionHandlers.TryGetValue(action, out var found) ? found : ActionHandlers[AiActions.Chat];
        return handler(language, detailLevel, pageTitle, blocks);
    }

    private static string ExtractJson(string raw)
    {
        var fenced = Regex.Match(raw, @"```(?:json)?\s*(\{[\s\S]*?\})\s*```");
        if (fenced.Success) return fenced.Groups[1].Value;
        var bare = Regex.Match(raw, @"\{[\s\S]*\}");
        return bare.Success ? bare.Value : raw;
    }

    /// <summary>Rimuove i marcatori markdown iniziali (##, -, 1., &gt;, ```) dal testo di un blocco.</summary>
    private static string StripLeadingMarkdown(string blockType, string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var trimmed = text.TrimStart();
        var stripped = blockType switch
        {
            BlockTypes.Heading1 or BlockTypes.Heading2 or BlockTypes.Heading3 => Regex.Replace(trimmed, @"^#{1,6}\s+", string.Empty),
            BlockTypes.BulletedListItem => Regex.Replace(trimmed, @"^[-*•]\s+", string.Empty),
            BlockTypes.NumberedListItem => Regex.Replace(trimmed, @"^\d+[.)]\s+", string.Empty),
            BlockTypes.Quote => Regex.Replace(trimmed, @"^>\s?", string.Empty),
            BlockTypes.Code => Regex.Replace(trimmed, @"^```[a-zA-Z0-9_+-]*\s*\n?", string.Empty),
            _ => trimmed,
        };
        return stripped;
    }

    public static AiPageResponse ParseResponse(string raw)
    {
        try
        {
            var json = ExtractJson(raw);
            var parsed = JsonSerializer.Deserialize<AiPageResponse>(json, NakedStackJson.Options);
            if (parsed is null) throw new JsonException("empty");
            parsed.BlockOps ??= new List<AiBlockOp>();
            parsed.Reply ??= raw;
            foreach (var op in parsed.BlockOps)
            {
                op.Blocks ??= new List<BlockDraft>();
                foreach (var draft in op.Blocks)
                {
                    draft.Content ??= new BlockContent();
                    draft.Text = string.Concat(draft.Content.RichText?.Select(s => s.Text) ?? Enumerable.Empty<string>());
                    // Il modello a volte antepone i marcatori markdown al testo: vanno rimossi,
                    // perche il tipo di blocco (heading, lista, codice) li rende gia da se.
                    draft.Text = StripLeadingMarkdown(draft.Type, draft.Text);
                    if (draft.Content.RichText is not null && draft.Content.RichText.Count > 0)
                    {
                        draft.Content.RichText[0].Text = StripLeadingMarkdown(draft.Type, draft.Content.RichText[0].Text);
                    }
                }
            }
            parsed.HasBlockChanges = parsed.BlockOps.Count > 0 && parsed.BlockOps.Any(op => op.Blocks.Count > 0);
            return parsed;
        }
        catch
        {
            return new AiPageResponse { Reply = raw, BlockOps = new List<AiBlockOp>(), HasBlockChanges = false };
        }
    }

    /// <summary>
    /// Traduce gli alias usati dal modello (b1, b2, ...) negli id reali dei blocchi esistenti.
    /// Le operazioni che riferiscono un blocco inesistente vengono scartate; insert_after senza
    /// riferimento valido diventa append.
    /// </summary>
    public static void ResolveAliases(List<AiBlockOp> ops, IReadOnlyList<Block> existingBlocks)
    {
        var ordered = existingBlocks.OrderBy(b => b.Position).ToList();
        var byAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++) byAlias[AliasOf(i)] = ordered[i].Id;

        var valid = new List<AiBlockOp>();
        foreach (var op in ops)
        {
            if (op.Blocks is null || op.Blocks.Count == 0) continue;

            if (op.Type == AiBlockOpTypes.UpdateBlock)
            {
                if (op.BlockId is not null && byAlias.TryGetValue(op.BlockId.Trim(), out var targetId))
                {
                    op.BlockId = targetId;
                    op.Blocks = new List<BlockDraft> { op.Blocks[0] };
                    valid.Add(op);
                }
                continue;
            }

            if (op.Type == AiBlockOpTypes.InsertAfter)
            {
                if (op.AfterId is not null && byAlias.TryGetValue(op.AfterId.Trim(), out var afterId))
                {
                    op.AfterId = afterId;
                }
                else
                {
                    // Riferimento assente o non valido: il contenuto va comunque inserito, in fondo.
                    op.Type = AiBlockOpTypes.Append;
                    op.AfterId = null;
                }
                valid.Add(op);
                continue;
            }

            if (op.Type == AiBlockOpTypes.ReplaceAll)
            {
                valid.Add(op);
                continue;
            }

            // append (o tipo sconosciuto): in fondo alla pagina.
            op.Type = AiBlockOpTypes.Append;
            op.AfterId = null;
            valid.Add(op);
        }

        ops.Clear();
        ops.AddRange(valid);
    }
}
