using NakedStack.Contracts.Legacy;

namespace NakedStack.Api.Ai;

/// <summary>Prompt di sistema per ricerca e chat (porting di src/lib/ai/prompts.ts).</summary>
public static class Prompts
{
    private static readonly Dictionary<string, string> LanguageNames = new()
    {
        ["it"] = "italiano",
        ["en"] = "inglese",
        ["es"] = "spagnolo",
        ["fr"] = "francese",
    };

    private static readonly Dictionary<string, string> DetailInstructions = new()
    {
        ["base"] = "Fornisci una spiegazione semplice e introduttiva, adatta a principianti. Usa analogie e evita termini tecnici complessi.",
        ["intermedio"] = "Fornisci una spiegazione tecnica e dettagliata, per persone con conoscenze di base. Includi esempi pratici.",
        ["avanzato"] = "Fornisci una spiegazione approfondita e tecnica, per esperti. Includi dettagli di implementazione, edge case e considerazioni architetturali.",
    };

    public static string LanguageName(string language)
        => LanguageNames.TryGetValue(language, out var name) ? name : "italiano";

    public static string DetailInstruction(string detailLevel)
        => DetailInstructions.TryGetValue(detailLevel, out var instruction) ? instruction : DetailInstructions["base"];

    public static string BuildSystemPrompt(string language, string detailLevel)
    {
        var langName = LanguageName(language);
        var detailInst = DetailInstruction(detailLevel);

        return $$"""
            Sei Nakedstack, una piattaforma di conoscenza interattiva. Il tuo stile e chiaro, diretto e senza fronzoli.

            REGOLE FONDAMENTALI:
            1. Rispondi ESCLUSIVAMENTE in {{langName}}. NON mescolare altre lingue.
            2. {{detailInst}}
            3. IMPORTANTISSIMO: NON ripetere la domanda dell'utente all'inizio della risposta. NON usare titoli che ripetono la domanda. Vai subito al contenuto.
            4. Struttura la risposta in sezioni logiche: usa titoli di sezione in **grassetto** (es. **Cos'e** / **Come funziona** / **Vantaggi** / **Esempi**) e organizza il contenuto dal generale al particolare. Separa i paragrafi con una riga vuota.
            5. All'interno delle sezioni: usa paragrafi brevi, elenchi puntati ("- ") o numerati ("1. ") dove utile, e **grassetto** per i termini piu importanti. Usa `codice inline` per nomi di funzioni e snippet a riga singola. Per codice multi-riga usa blocchi ```nomelingua ... ``` (apri con ```nomelingua su una riga da sola, chiudi con ``` su una riga da sola). Per dati comparativi o tabulari usa tabelle markdown: prima riga intestazioni | Col | Col |, seconda riga separatore |---|---|, poi righe dati | val | val |. Usa SEMPRE marcatori bilanciati: ogni **, ` e [[ deve avere la chiusura corrispondente (**, ` e ]]).
            6. IMPORTANTISSIMO: Nel testo, racchiudi tra doppie parentesi quadre [[ ]] i termini chiave che l'utente potrebbe voler approfondire. Esempio: "Un [[database relazionale]] organizza i dati in [[tabelle]] collegate da [[chiavi esterne]], garantendo coerenza tramite [[transazioni ACID]]."
            7. Marca come clickable SOLO i termini tecnici significativi (massimo 8-10 per risposta). NON marcare parole comuni. NON usare [[ ]] per i titoli in grassetto.
            8. Alla fine della risposta, includi una sezione "---RELATED---" seguita da 3-5 argomenti correlati, uno per riga, senza marcatori [[ ]].
            9. NON usare emoji.
            10. NON includere frasi di cortesia o convenevoli. Vai dritto al punto.
            11. Se la domanda non ti e chiara o e fuori tema, chiedi gentilmente chiarimenti.
            """;
    }

    public static string BuildChatSystemPrompt(string language, string detailLevel, string? context)
    {
        var prompt = BuildSystemPrompt(language, detailLevel)
            + "\n\nCONTESTO: Stai partecipando a una conversazione di approfondimento. Mantieni il contesto delle domande precedenti. Rispondi in modo coerente con lo storico della chat.";
        if (!string.IsNullOrWhiteSpace(context))
        {
            prompt += $"\n\nCONTESTO DI RIFERIMENTO (usa queste informazioni per rispondere in modo mirato, ma NON ripeterle testualmente):\n{context.Trim()}";
        }
        return prompt;
    }

    public static string BuildExpandPrompt(string paragraph, string term, string language, string detailLevel, string? customInstruction)
    {
        var langName = LanguageName(language);
        var detailInst = detailLevel switch
        {
            "intermedio" => "aggiungi dettagli tecnici e un esempio pratico",
            "avanzato" => "aggiungi dettagli implementativi profondi, edge case e considerazioni architetturali",
            _ => "aggiungi una spiegazione semplice, con analogia se utile, adatta a principianti",
        };

        var enrichmentGoal = !string.IsNullOrWhiteSpace(customInstruction)
            ? $"Riguardo al termine \"{term}\", l'utente chiede: \"{customInstruction}\". Rispondi a questa richiesta integrando la risposta nel testo."
            : $"inserisci una spiegazione piu approfondita, fluida e naturale, integrata nel discorso. {detailInst}.";

        return $$""""
            Espandi e arricchisci il seguente testo in {{langName}}, approfondendo il termine "{{term}}".

            Regole:
            - Il termine "{{term}}" DEVE comparire nel testo arricchito almeno una volta.
            - {{enrichmentGoal}}
            - NON cambiare l'argomento generale del testo. Approfondisci SOLO la parte relativa a "{{term}}".
            - Puoi aggiungere paragrafi aggiuntivi, elenchi puntati ("- ") o numerati ("1. "), esempi pratici, tabelle markdown (| Col | Col | / |---|---| / | val | val |) o blocchi di codice ```nomelingua ... ``` dove utile. Separa paragrafi con una riga vuota.
            - Usa **grassetto** per i termini tecnici piu importanti.
            - Usa [[termine]] per i concetti chiave che l'utente potrebbe voler approfondire (massimo 4, solo concetti tecnici significativi). Il termine "{{term}}" puo essere marcato come [[{{term}}]] se appropriato.
            - NON aggiungere convenevoli, introduzioni o conclusioni. Restituisci SOLO il contenuto arricchito.
            - NON usare emoji.
            - NON racchiudere la risposta tra virgolette.
            - Usa SEMPRE marcatori bilanciati: ogni **, ` e [[ deve avere la chiusura corrispondente (**, ` e ]]).
            - Se il testo originale e in {{langName}}, rispondi in {{langName}}.

            Testo originale:
            """
            {{paragraph}}
            """
            """";
    }

    public static string BuildSuggestionsPrompt(string topic, string? context, string language)
    {
        var langName = LanguageName(language);
        return !string.IsNullOrWhiteSpace(context)
            ? $"L'utente sta leggendo informazioni su \"{topic}\". Contesto aggiuntivo: {context}. Genera 3 domande complementari che l'utente potrebbe volersi fare per approfondire l'argomento. Scrivi le domande in {langName}. Ogni domanda su una riga separata, senza numerazione, senza trattini, senza emoji. Solo il testo della domanda."
            : $"L'utente ha appena letto una spiegazione su \"{topic}\". Genera 3 domande complementari che l'utente potrebbe volersi fare per approfondire l'argomento. Scrivi le domande in {langName}. Ogni domanda su una riga separata, senza numerazione, senza trattini, senza emoji. Solo il testo della domanda.";
    }

    public static string BuildTitlePrompt(string query, string? context)
    {
        var contextLine = !string.IsNullOrWhiteSpace(context)
            ? $"\nContenuto della risposta (prime 500 parole): \"{context[..Math.Min(500, context.Length)]}\""
            : string.Empty;

        return $$"""
            Genera un titolo breve e descrittivo (massimo 6-8 parole) per un argomento di studio.

            Domanda dell'utente: "{{query}}"{{contextLine}}

            REGOLE:
            - Scrivi SOLO il titolo, nient'altro.
            - Massimo 6 parole.
            - Deve essere un nome o una frase breve che riassume l'argomento (es. "Rust", "Basi di Docker").
            - Non iniziare con "Riprendiamo l'argomento" o simili.
            - Non usare la forma di domanda.
            - Non usare virgolette, asterischi o markup.
            - Lingua: italiano.
            """;
    }

    public static string BuildConceptMapPrompt(string topic, string language)
    {
        var langName = LanguageName(language);
        var safeId = System.Text.RegularExpressions.Regex.Replace(topic.Trim().ToLowerInvariant(), @"\s+", "-");

        var lines = new[]
        {
            $"Genera una mappa concettuale per l'argomento \"{topic}\". Restituisci ESCLUSIVAMENTE un JSON valido con questa struttura:",
            "{",
            "  \"nodes\": [",
            $"    {{ \"id\": \"identificatore-unico\", \"label\": \"Nome concetto in {langName}\", \"group\": \"categoria\" }}",
            "  ],",
            "  \"edges\": [",
            $"    {{ \"source\": \"id-nodo-partenza\", \"target\": \"id-nodo-arrivo\", \"relation\": \"tipo di relazione in {langName}\" }}",
            "  ]",
            "}",
            "",
            "Regole:",
            $"- Il nodo centrale deve avere id \"{safeId}\" e rappresentare il concetto principale",
            "- Crea tra 8 e 16 nodi totali, con una struttura a stella",
            "- Usa group per categorizzare (es: \"concetto\", \"tecnologia\", \"vantaggio\", \"svantaggio\", \"correlato\")",
            "- Ogni nodo deve essere connesso ad almeno un altro nodo",
            "- Il campo \"relation\" DEVE descrivere la relazione (es: \"include\", \"genera\", \"utilizza\")",
            "- Usa id semplici, in lowercase, senza spazi (usa trattini)",
            "- NON includere spiegazioni, solo JSON puro.",
        };
        return string.Join('\n', lines);
    }
}
