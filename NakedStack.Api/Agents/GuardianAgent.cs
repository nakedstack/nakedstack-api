using NakedStack.Api.Rendering;
using NakedStack.Contracts.Agents;

namespace NakedStack.Api.Agents;

/// <summary>Moderatore: risponde con calma agli insulti e riporta la conversazione sulla biblioteca.</summary>
public sealed class GuardianAgent : IAgent
{
    public AgentInfo Info => new()
    {
        Id = "guardian",
        Name = "Moderatore",
        Role = "Tono e rispetto",
        Description = "l'utente insulta o usa un linguaggio ostile: rispondi con calma e riporta la conversazione sulla biblioteca",
        Skills = new List<SkillInfo>(),
    };

    public bool RequiresPage => false;

    public Task<AgentResult> HandleAsync(AgentContext context, CancellationToken ct)
    {
        var reply = context.Language switch
        {
            "en" => "I am here to help with the library: tell me what you want to search, create or explore.",
            "es" => "Estoy a tu disposición para la biblioteca: dime qué quieres buscar, crear o profundizar.",
            "fr" => "Je reste à votre disposition pour la bibliothèque : dites-moi ce que vous voulez chercher, créer ou approfondir.",
            _ => "Resto a disposizione per la biblioteca: dimmi cosa vuoi cercare, creare o approfondire.",
        };
        return Task.FromResult(new AgentResult
        {
            Reply = reply,
            ReplyBlocks = MarkdownRenderer.RenderDocument(reply),
        });
    }
}
