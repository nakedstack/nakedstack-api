using NakedStack.Api.Ai;
using NakedStack.Contracts.Ai;

namespace NakedStack.Api.Agents;

/// <summary>Collega lo streaming strutturato dei blocchi al contesto dell'agente.</summary>
internal static class AgentBlockStreaming
{
    public static bool HasConsumer(AgentContext context)
        => context.OnToken is not null || context.OnBlockStream is not null;

    public static BlockStreamParser CreateParser(AgentContext context, string? pageId = null, bool streamReply = true)
    {
        return new BlockStreamParser(evt =>
        {
            if (evt.Kind == BlockStreamKinds.Reply)
            {
                if (streamReply && !string.IsNullOrEmpty(evt.Delta)) context.OnToken?.Invoke(evt.Delta);
                return;
            }
            evt.PageId ??= pageId;
            context.OnBlockStream?.Invoke(evt);
        });
    }

    public static void EmitStart(AgentContext context, string action, string? pageId)
    {
        context.OnBlockStream?.Invoke(new BlockStreamEvent
        {
            Kind = BlockStreamKinds.Start,
            Action = action,
            PageId = pageId,
        });
    }

    /// <summary>
    /// Completa la richiesta in streaming quando c'e un consumatore, altrimenti usa la chiamata normale.
    /// </summary>
    public static async Task<string> CompleteAsync(
        LlmClient client,
        AgentContext context,
        IEnumerable<LlmClient.Message> messages,
        LlmClient.CompletionOptions options,
        string? pageId,
        CancellationToken ct,
        bool streamReply = true)
    {
        if (!HasConsumer(context))
            return await client.CompleteAsync(messages, options, ct);

        var parser = CreateParser(context, pageId, streamReply);
        var raw = await client.CompleteStreamingAsync(messages, options, parser.Push, ct);
        parser.Complete();
        return raw;
    }
}
