using NakedStack.Api.Data;
using NakedStack.Contracts.Agents;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Agents;

/// <summary>Esegue la pipeline completa di una richiesta: contesto, JEV, routing, agente e risposta.</summary>
public sealed class AskService
{
    private readonly AgentRouter _router;
    private readonly DetailLevelDecider _detailLevel;

    public AskService(AgentRouter router, DetailLevelDecider detailLevel)
    {
        _router = router;
        _detailLevel = detailLevel;
    }

    public async Task<AskResponse> AskAsync(
        AskRequest body,
        WorkTrace trace,
        CancellationToken ct,
        Action<string>? onToken = null,
        Action<BlockStreamEvent>? onBlockStream = null)
    {
        Page? page = null;
        List<Block> blocks = new();
        if (!string.IsNullOrWhiteSpace(body.PageId) && Guid.TryParse(body.PageId, out _))
        {
            page = await PagesRepository.GetPageAsync(body.PageId, ct);
            if (page is not null) blocks = await BlocksRepository.GetBlocksAsync(body.PageId, ct);
        }

        // Se l'utente riprende un contenuto dalla memoria, caricalo come contesto.
        string? memoryContext = null;
        string? memoryTitle = null;
        string? memorySourceType = null;
        string? memorySourceId = null;
        string? memoryPageId = null;
        if (body.MemoryId is > 0)
        {
            var memory = await RagRepository.GetMemoryItemAsync(body.MemoryId.Value, ct);
            if (memory is not null)
            {
                memoryContext = memory.Content;
                memoryTitle = memory.Title;
                memorySourceType = memory.SourceType;
                memorySourceId = memory.SourceId;
                memoryPageId = memory.PageId;
            }
        }

        var context = new AgentContext
        {
            Message = body.Message,
            History = body.History,
            Language = body.Language,
            DetailLevel = body.DetailLevel,
            AnsweringQuestion = body.AnsweringQuestion,
            Page = page,
            Blocks = blocks,
            MemoryContext = memoryContext,
            MemoryTitle = memoryTitle,
            MemorySourceType = memorySourceType,
            MemorySourceId = memorySourceId,
            MemoryPageId = memoryPageId,
            Trace = trace,
            OnToken = onToken,
            OnBlockStream = onBlockStream,
        };

        // JEV decide il livello di dettaglio della richiesta.
        await _detailLevel.ApplyAsync(context, ct);

        var agent = await _router.RouteAsync(context, ct);
        trace.AddAgent(agent.Info);
        var result = await agent.HandleAsync(context, ct);

        return new AskResponse
        {
            Reply = result.Reply,
            ReplyBlocks = result.ReplyBlocks,
            Sources = result.Sources,
            AgentId = agent.Info.Id,
            AgentName = agent.Info.Name,
            AgentRole = agent.Info.Role,
            NeedsTopic = result.NeedsTopic,
            DetailLevel = context.DetailLevel,
            Intent = context.Intent,
            Stored = result.Stored,
            Question = result.Question,
            BlockOps = result.BlockOps,
            HasBlockChanges = result.HasBlockChanges,
            Preview = result.Preview,
            Decision = result.Decision,
            PageTitle = result.PageTitle,
            RelatedPage = result.RelatedPage,
            Skill = result.Skill,
            Activity = trace.Steps.ToList(),
        };
    }
}
