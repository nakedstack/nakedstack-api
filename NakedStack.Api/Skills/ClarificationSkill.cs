using System.Text.Json;
using NakedStack.Api.Ai;
using NakedStack.Contracts;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Skills;

/// <summary>Skill di chiarimento: formula una domanda all'utente con opzioni di risposta.</summary>
public sealed class ClarificationSkill : ILibrarySkill
{
    private readonly LlmClient _client;

    public ClarificationSkill(LlmClient client) => _client = client;

    public SkillInfo Info => new()
    {
        Id = "ask_clarification",
        Name = "Domanda di chiarimento",
        Description = "formula una domanda all'utente con opzioni di risposta per ottenere chiarimenti o indirizzarlo",
    };

    public async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct)
    {
        var prompt = BuildPrompt(context);
        var raw = await _client.CompleteAsync(new[] { new LlmClient.Message("user", prompt) },
            new LlmClient.CompletionOptions { Temperature = 0.4, MaxTokens = 512, JsonObject = true }, ct);

        AgentQuestion question;
        try
        {
            question = JsonSerializer.Deserialize<AgentQuestion>(raw, NakedStackJson.Options) ?? new AgentQuestion();
        }
        catch (JsonException)
        {
            question = new AgentQuestion { Prompt = FallbackPrompt(context.Language), AllowFreeText = true };
        }

        if (string.IsNullOrWhiteSpace(question.Prompt)) question.Prompt = FallbackPrompt(context.Language);
        question.Options ??= new List<AgentQuestionOption>();
        question.Options = question.Options
            .Where(o => !string.IsNullOrWhiteSpace(o.Label))
            .Select((o, i) => new AgentQuestionOption
            {
                Id = string.IsNullOrWhiteSpace(o.Id) ? $"opzione-{i + 1}" : o.Id,
                Label = o.Label.Trim(),
                Description = string.IsNullOrWhiteSpace(o.Description) ? null : o.Description.Trim(),
            })
            .Take(4)
            .ToList();
        question.AllowFreeText = true;

        return new SkillResult
        {
            Message = question.Prompt,
            Question = question,
        };
    }

    private static string BuildPrompt(SkillContext context)
    {
        var langName = Prompts.LanguageName(context.Language);
        return $$"""
            Sei il Bibliotecario di nakedstack. Devi fare una domanda di chiarimento all'utente
            per capire meglio cosa vuole, ottenere informazioni mancanti o indirizzarlo correttamente.

            Lingua: {{langName}}.

            CONTESTO:
            {{context.Content}}

            MESSAGGIO DELL'UTENTE:
            {{context.Query}}

            CAPACITA DELLA BIBLIOTECA:
            - cercare e spiegare argomenti nella memoria vettoriale
            - creare una nuova pagina su un argomento
            - aggiungere o riscrivere contenuto in una pagina
            - creare una cartella per organizzare pagine e grafici
            - creare o aggiornare una mappa concettuale

            Genera una domanda di chiarimento con 2-4 opzioni di risposta concrete e distinguibili.
            Rispondi SOLO con un JSON valido con questa struttura:
            {
              "prompt": "<domanda breve>",
              "options": [
                { "id": "opzione-1", "label": "<testo breve>", "description": "<spiegazione opzionale>" }
              ],
              "allowFreeText": true
            }

            Regole:
            - Le opzioni devono essere risposte concrete che l'utente puo scegliere.
            - Se non ci sono opzioni sensate, restituisci "options": [] e "allowFreeText": true.
            - Non usare emoji.
            - Non ripetere la domanda dell'utente.
            - Non usare markdown.
            """;
    }

    private static string FallbackPrompt(string language) => language switch
    {
        "en" => "Can you tell me more about what you need?",
        "es" => "¿Puedes darme más detalles sobre lo que necesitas?",
        "fr" => "Pouvez-vous me donner plus de détails sur ce que vous voulez ?",
        _ => "Puoi darmi piu dettagli su cosa vuoi fare?",
    };
}
